using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.Json;
using F5.Shared;

/// <summary>Персистентный маркер запроса Windows restart: повтор доставки не вызывает повторную перезагрузку.</summary>
static class RestartOperation {
    [DllImport("kernel32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool GetFirmwareType(out uint type);
    internal static bool FirmwareReady(){try{return OperatingSystem.IsWindows()&&GetFirmwareType(out var type)&&type==2;}catch{return false;}}
    sealed record Attempt(DateTimeOffset Boot,DateTimeOffset Started,JobResult? Result=null,string? Kind=null,string? Consent=null);
    static DateTimeOffset BootTime(){
        using var search=new ManagementObjectSearcher("SELECT LastBootUpTime FROM Win32_OperatingSystem");
        using var rows=search.Get();
        foreach(ManagementObject row in rows){using(row){if(row["LastBootUpTime"] is string value)return ManagementDateTimeConverter.ToDateTime(value).ToUniversalTime();}}
        throw new IOException("Не удалось определить время запуска Windows.");
    }
    static void WriteNew(string path,Attempt attempt){
        using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        JsonSerializer.Serialize(f,attempt);f.Flush(true);
    }
    static void SaveResult(string path,Attempt attempt){
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{WriteNew(tmp,attempt);File.Move(tmp,path,true);}
        finally{try{File.Delete(tmp);}catch{}}
    }
    static Attempt Read(string path,string kind,DateTimeOffset now){
        using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(f.Length>65536)throw new InvalidDataException("Restart marker too large");
        var a=JsonSerializer.Deserialize<Attempt>(f)??throw new InvalidDataException("Missing restart marker");
        if(a.Boot==default||a.Started==default||a.Boot>a.Started.AddMinutes(2)||a.Started>now.AddMinutes(2)||
            a.Kind!=null&&a.Kind!=kind||a.Result!=null&&(a.Result.State is not ("completed" or "failed" or "declined" or "cancelled")||a.Result.Summary==null))
            throw new InvalidDataException("Invalid restart marker");
        return a;
    }
    static async Task<int> RequestWindows(bool firmware,string jobId){
        // No /f; /t 0 avoids implicit forced application termination with positive timeout.
        var si=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"shutdown.exe")){UseShellExecute=false,CreateNoWindow=true};
        foreach(var arg in new[]{"/r","/t","0","/d","p:4:1","/c","F5 DeviceOps job:"+jobId})si.ArgumentList.Add(arg);
        if(firmware)si.ArgumentList.Add("/fw");
        using var p=Process.Start(si)??throw new IOException("Не запущена системная перезагрузка.");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await p.WaitForExitAsync(timeout.Token);return p.ExitCode;
    }
    internal static Task<JobResult> Run(Job job,Action<string> progress,CancellationToken cancel)=>
        RunCore(job,Path.Combine(Operations.Root,"journal"),progress,BootTime,()=>DateTimeOffset.UtcNow,FirmwareReady,firmware=>RequestWindows(firmware,job.Id),()=>Task.Delay(TimeSpan.FromSeconds(10)),()=>RestartGuestConsent.Ask(job.RestartConsent,job.Kind),cancel);

    /// <summary>Сначала захватывает ID и сохраняет маркер, затем один раз вызывает системную операцию.</summary>
    static async Task<JobResult> RunCore(Job job,string dir,Action<string> progress,Func<DateTimeOffset> boot,
        Func<DateTimeOffset> now,Func<bool> firmwareReady,Func<bool,Task<int>> request,Func<Task> wait,Func<Task<string>>? consent=null,CancellationToken cancel=default){
        if(!Guid.TryParseExact(job.Id,"N",out _)||!MaintenanceJobs.Restart(job.Kind))return new("declined","Недопустимый запрос перезагрузки.");
        try{
            Directory.CreateDirectory(dir);var path=Path.Combine(dir,job.Id+".restart.json");
            // Serializes readers/final writes across service processes; no automatic removal of the durable marker.
            using var gate=new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            Attempt a;
            JobResult Finish(string state,string text){
                var result=new JobResult(state,text+(a.Consent==null?"":" · "+RestartGuestConsent.Label(a.Consent)));
                SaveResult(path,a with{Result=result});return result;
            }
            if(File.Exists(path)){
                a=Read(path,job.Kind,now());
                if(a.Result!=null)return a.Result;
            }else{
                var age=now()-job.Created;if(age>TimeSpan.FromMinutes(2)||age<TimeSpan.FromMinutes(-2))return new("declined","Срок подтверждения перезагрузки истёк.");
                bool firmware=job.Kind==CommandId.RestartFirmware;
                if(firmware&&!firmwareReady())return new("declined","Запуск настроек UEFI на этой станции не подтверждён.");
                a=new(boot(),now(),Kind:job.Kind);
                if(a.Boot==default||a.Boot>a.Started.AddMinutes(2))throw new InvalidDataException("Invalid boot timestamp");
                WriteNew(path,a);
                if(job.CancelRequested||cancel.IsCancellationRequested)return Finish("cancelled","Отменено до запроса перезагрузки Windows.");
                if(job.RestartConsent=="silent"){
                    if(job.Origin!=F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin||string.IsNullOrWhiteSpace(job.RestartReason))return Finish("declined","Не подтверждена причина перезагрузки.");
                    a=a with{Consent="silent"};SaveResult(path,a);
                }else if(job.RestartConsent!=null){
                    if(job.RestartConsent is not ("ask" or "urgent")||consent==null)return Finish("declined","Неизвестная политика согласования перезагрузки.");
                    progress(job.RestartConsent=="urgent"?"Срочная перезагрузка: предупреждение гостя":"Ожидание согласия на гостевом ПК (до 30 секунд)");
                    var decision=await consent();a=a with{Consent=decision};SaveResult(path,a);
                    if(cancel.IsCancellationRequested)return Finish("cancelled","Отменено до запроса перезагрузки Windows.");
                    if(!RestartGuestConsent.Allows(job.RestartConsent,decision))return Finish("declined","Перезагрузка не выполнена.");
                    if(now()-job.Created>TimeSpan.FromMinutes(2))return Finish("declined","Срок подтверждения перезагрузки истёк.");
                }
                progress(firmware?"Запрос перезагрузки в настройки UEFI":"Запрос штатной перезагрузки Windows");
                if(cancel.IsCancellationRequested)return Finish("cancelled","Отменено до запроса перезагрузки Windows.");
                var exit=await request(firmware);
                if(exit!=0)return Finish("failed","Windows отклонила перезагрузку: код "+exit);
            }
            progress("Ожидание нового запуска Windows и heartbeat");
            while(true){
                if(boot()>a.Boot)return Finish("completed",job.Kind==CommandId.RestartFirmware?"Windows снова запущена после запроса UEFI. Фактическое посещение настроек прошивки удалённо не подтверждается.":"Подтверждён новый запуск Windows; служба F5 снова на связи.");
                if(now()-a.Started>TimeSpan.FromMinutes(3))return Finish("failed","Новый запуск Windows не подтверждён. Возможна блокировка приложением; проверьте ПК. Повтор не выполнялся.");
                await wait();
            }
        }catch{return new("failed","Перезагрузка не подтверждена: ошибка системной операции или журнала. Автоматического повтора нет.");}
    }

    /// <summary>Проверяет аварийное прерывание, повторную доставку, повреждение и истечение срока без shutdown.exe.</summary>
    internal static async Task SelfTestAsync(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-restart-"+Guid.NewGuid().ToString("N"));
        try{
            var clock=DateTimeOffset.UtcNow;var boot=clock.AddHours(-1);int calls=0;
            var job=new Job(Guid.NewGuid().ToString("N"),CommandId.RestartPc,clock);
            Task<JobResult> RunTest(Job j,Func<bool,Task<int>> action,bool firmware=true)=>
                RunCore(j,dir,_=>{},()=>boot,()=>clock,()=>firmware,action,()=>{clock=clock.AddMinutes(4);return Task.CompletedTask;});
            Task<int> Unexpected(bool _){calls++;return Task.FromResult(0);}
            var failed=await RunTest(job,_=>{calls++;throw new IOException("interrupted");});
            if(failed.State!="failed"||calls!=1)throw new InvalidOperationException("Restart interruption test");
            // A later actual boot is recognized; the system operation is never invoked again.
            clock=clock.AddMinutes(1);boot=clock;
            var recovered=await RunTest(job,Unexpected);var repeated=await RunTest(job,Unexpected);
            if(recovered.State!="completed"||repeated!=recovered||calls!=1)throw new InvalidOperationException("Restart replay protection");
            if((await RunTest(job with{Kind=CommandId.RestartFirmware},Unexpected)).State!="failed"||calls!=1)throw new InvalidOperationException("Restart kind changed");
            var corrupt=job with{Id=Guid.NewGuid().ToString("N"),Created=clock};
            File.WriteAllText(Path.Combine(dir,corrupt.Id+".restart.json"),"{");
            if((await RunTest(corrupt,Unexpected)).State!="failed"||calls!=1)throw new InvalidOperationException("Corrupt restart replayed");
            var expired=job with{Id=Guid.NewGuid().ToString("N"),Created=clock.AddMinutes(-3)};
            if((await RunTest(expired,Unexpected)).State!="declined"||calls!=1)throw new InvalidOperationException("Expired restart accepted");
            var fw=job with{Id=Guid.NewGuid().ToString("N"),Created=clock,Kind=CommandId.RestartFirmware};
            if((await RunTest(fw,Unexpected,false)).State!="declined"||calls!=1)throw new InvalidOperationException("Unsupported firmware accepted");
            var refused=job with{Id=Guid.NewGuid().ToString("N"),Created=clock,RestartConsent="ask"};
            var refusedResult=await RunCore(refused,dir,_=>{},()=>boot,()=>clock,()=>true,Unexpected,()=>Task.CompletedTask,()=>Task.FromResult("refused"));
            if(refusedResult.State!="declined"||calls!=1||(await RunTest(refused,Unexpected)).State!="declined")throw new Exception("Guest refusal replayed");
            var silent=fw with{Id=Guid.NewGuid().ToString("N"),RestartConsent="silent",Origin=F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,RestartReason="Обслуживание"};
            var invoked=0;
            var silentResult=await RunCore(silent,dir,_=>{},()=>boot,()=>clock,()=>true,firmware=>{
                if(!firmware)throw new Exception("Missing firmware flag");
                invoked++;boot=clock=clock.AddSeconds(10);return Task.FromResult(0);
            },()=>Task.CompletedTask,()=>throw new Exception("Unexpected guest prompt"));
            if(silentResult.State!="completed"||invoked!=1||await RunTest(silent,Unexpected)!=silentResult)throw new Exception("Silent restart replay");
            if((await RunTest(silent with{Id=Guid.NewGuid().ToString("N"),Origin="local-service"},Unexpected)).State!="declined")throw new Exception("Silent restart origin");
            using var cancel=new CancellationTokenSource();
            var withdrawn=refused with{Id=Guid.NewGuid().ToString("N"),Created=clock};
            var abort=await RunCore(withdrawn,dir,_=>{},()=>boot,()=>clock,()=>true,Unexpected,()=>Task.CompletedTask,
                ()=>{cancel.Cancel();return Task.FromResult("accepted");},cancel.Token);
            if(abort.State!="cancelled"||await RunTest(withdrawn,Unexpected)!=abort||calls!=1)
                throw new Exception("Cancelled restart replayed");
            RestartGuestConsent.SelfTest();
            var sameBoot=job with{Id=Guid.NewGuid().ToString("N"),Created=clock};
            if((await RunTest(sameBoot,Unexpected)).State!="failed"||(await RunTest(sameBoot,Unexpected)).State!="failed"||calls!=2)throw new InvalidOperationException("Same boot retry");
        }finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
