using System.Diagnostics;
using System.Management;
using System.Text.Json;
using F5.Shared;

// A durable boot marker prevents a restart request from being replayed after loss of power or network.
static class RestartOperation {
    sealed record Attempt(DateTimeOffset Boot, DateTimeOffset Started, JobResult? Result = null);
    static DateTimeOffset BootTime(){
        using var search=new ManagementObjectSearcher("SELECT LastBootUpTime FROM Win32_OperatingSystem");
        using var rows=search.Get();
        foreach(ManagementObject row in rows){using(row){if(row["LastBootUpTime"] is string value)return ManagementDateTimeConverter.ToDateTime(value).ToUniversalTime();}}
        throw new IOException("Не удалось определить время запуска Windows.");
    }
    static void Save(string path,Attempt attempt,bool initial=false){
        var tmp=path+".tmp";using(var f=new FileStream(tmp,FileMode.Create,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(f,attempt);f.Flush(true);}File.Move(tmp,path,!initial);
    }
    internal static async Task<JobResult> Run(Job job,Action<string> progress){
        var dir=Path.Combine(Operations.Root,"journal");Directory.CreateDirectory(dir);var path=Path.Combine(dir,job.Id+".restart.json");
        Attempt? a=null;
        JobResult Finish(string state,string text){var result=new JobResult(state,text);if(a!=null)Save(path,a with{Result=result});return result;}
        try{
            if(File.Exists(path)){
                a=JsonSerializer.Deserialize<Attempt>(File.ReadAllText(path))??throw new InvalidDataException("Некорректный журнал перезагрузки.");
                if(a.Result!=null)return a.Result;
            }else{
                var age=DateTimeOffset.UtcNow-job.Created;if(age>TimeSpan.FromMinutes(2)||age<TimeSpan.FromMinutes(-2))return new("declined","Срок подтверждения перезагрузки истёк.");
                a=new(BootTime(),DateTimeOffset.UtcNow);Save(path,a,true);
                progress("Запрос штатной перезагрузки Windows");
                // No /f; /t 0 avoids implicit forced application termination with positive shutdown.exe timeout.
                var si=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"shutdown.exe")){UseShellExecute=false,CreateNoWindow=true};
                foreach(var arg in new[]{"/r","/t","0","/d","p:4:1","/c","F5 DeviceOps: подтверждённое обслуживание"})si.ArgumentList.Add(arg);
                using var p=Process.Start(si)??throw new IOException("Не запущена системная перезагрузка.");
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));await p.WaitForExitAsync(timeout.Token);
                if(p.ExitCode!=0)return Finish("failed","Windows отклонила перезагрузку: код "+p.ExitCode);
            }
            progress("Ожидание нового запуска Windows и heartbeat");
            // In the same boot, never reissue shutdown, even if the service itself was restarted.
            while(true){
                if(BootTime()>a.Boot)return Finish("completed","Подтверждён новый запуск Windows; служба F5 снова на связи.");
                if(DateTimeOffset.UtcNow-a.Started>TimeSpan.FromMinutes(3))return Finish("failed","Новый запуск Windows не подтверждён. Возможна блокировка приложением; проверьте ПК. Повтор не выполнялся.");
                await Task.Delay(TimeSpan.FromSeconds(10));
            }
        }catch(Exception){return new("failed","Перезагрузка не подтверждена: ошибка системной операции или журнала. Автоматического повтора нет.");}
    }
}
