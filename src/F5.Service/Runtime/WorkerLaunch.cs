using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
using System.Text.Json;

// Only a currently authenticated, installed Agent can advertise an interactive desktop.
// The service never starts a UI process in session zero or accepts an executable path.
internal static class WorkerLaunch {
    sealed record Availability(bool Available,long At);
    static Availability? observed;
    // A late pipe reply can only affect the request it observed.
    sealed class StartSignal(string id){
        internal string Id=>id;
        internal volatile bool Declined,NeedsAdmin;
        internal volatile ManagedInstallerOffer? Offer;
    }
    static StartSignal? pending;
    static string Folder=>Path.Combine(Operations.Root,"automation");
    static string PathFor(string folder,string id)=>Path.Combine(folder,id+".demand.json");

    static bool Recent(Availability? state)=>state!=null&&Environment.TickCount64-state.At<35_000;
    internal static bool Available=>Volatile.Read(ref observed) is {Available:true} s&&Recent(s);

    internal static string? Observe(bool available,string? refused,WorkerStartReport? issue=null,ManagedInstallerOffer? offer=null){
        Volatile.Write(ref observed,new(available,Environment.TickCount64));
        var request=Volatile.Read(ref pending);
        if(request==null)return null;
        if(request.Id==refused||!available)request.Declined=true;
        else if(issue!=null&&issue.Id==request.Id&&issue.Valid()&&!request.Declined&&!request.NeedsAdmin){
            request.Offer=offer;
            request.NeedsAdmin=true;
        }
        return request.Declined||request.NeedsAdmin?null:request.Id;
    }
    internal static string Status(){
        var status=InteractiveInstall.State();
        var s=Volatile.Read(ref observed);
        if(status is not ("missing" or "stale"))return status=="ready"&&Recent(s)&&!s!.Available?"occupied":status;
        if(Volatile.Read(ref pending)!=null)return "starting";
        return Recent(s)?s!.Available?"on-demand":"occupied":status;
    }
    // A local operation already has an elevated, PIN-authorized helper. Reuse its
    // interactive session for this single accepted job, avoiding a second UAC prompt.
    internal static string? LocalStart(string kind,string body){
        if(!MaintenanceJobs.NeedsAutomation(kind)||InteractiveInstall.State()=="ready")return null;
        return AcceptedJob(body);
    }
    static string? AcceptedJob(string body){
        try{
            using var response=JsonDocument.Parse(body);
            var rows=response.RootElement;
            if(rows.ValueKind==JsonValueKind.Array&&rows.GetArrayLength()==1&&rows[0].ValueKind==JsonValueKind.Object&&
               rows[0].TryGetProperty("status",out var status)&&status.ValueKind==JsonValueKind.String&&status.ValueEquals("queued")&&
               rows[0].TryGetProperty("jobId",out var key)&&key.ValueKind==JsonValueKind.String&&Guid.TryParseExact(key.GetString(),"N",out _))
                return key.GetString();
        }catch(JsonException){}
        return null;
    }
    sealed class DemandFile(string path):IDisposable {
        public void Dispose(){
            try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    // The installed console client has already attempted normal Windows launch.
    // A cancelled prompt, a stale report or a user-supplied job never qualifies.
    internal static ManagedInstallerOffer? OfferFor(Job? current,string? cancelled,uint pid,WorkerStartReport? issue,DateTimeOffset now){
        if(pid==0||current==null||!ManagedInstallerOffer.Approved(current)||current.Id==cancelled||
           issue==null||!issue.Valid()||issue.Id!=current.Id)return null;
        return new(current.Id,current.Kind,pid,now.AddSeconds(25));
    }
    internal static async Task<IDisposable?> Prepare(Job job,Action<string> progress,CancellationToken cancel=default){
        cancel.ThrowIfCancellationRequested();
        if(!MaintenanceJobs.NeedsAutomation(job.Kind))return null;
        var state=Status();
        if(state=="ready")return null;
        if(state!="on-demand"||!Guid.TryParseExact(job.Id,"N",out _))
            throw new InvalidOperationException("FlaUI недоступен. Проверьте текущий сеанс Agent и незавершённые задания.");
        return await AwaitStart(job,progress,Folder,InteractiveInstall.State,cancel);
    }
    static async Task<IDisposable> AwaitStart(Job job,Action<string> progress,string folder,Func<string> status,CancellationToken cancel=default){
        cancel.ThrowIfCancellationRequested();
        Directory.CreateDirectory(folder);
        var demand=new WorkerDemand(job.Id,job.Kind,DateTimeOffset.UtcNow.AddMinutes(50));
        var path=PathFor(folder,job.Id);
        var file=new DemandFile(path);
        string offerPath=Path.Combine(folder,ManagedInstallerOffer.FileName);
        DemandFile? offered=null;
        try{
            InstallerProtocol.Write(path,demand);
            var signal=new StartSignal(job.Id);
            if(job.Origin!="local-service")Volatile.Write(ref pending,signal);
            progress("Автозапуск FlaUI Worker. Ожидаем разрешение Windows и проверку UI Automation.");
            var until=Environment.TickCount64+90_000;
            bool notified=false;
            do{
                cancel.ThrowIfCancellationRequested();
                if(signal.Declined)
                    throw new InvalidOperationException("FlaUI не подтвердил запуск. Проверьте журнал агента, доступ к рабочему столу и запрос Windows. На свободном ПК можно запустить FlaUI Worker вручную из Setup. Установщик не запущен.");
                var current=status();
                if(current=="ready"){
                    if(notified)progress("FlaUI Worker готов. Продолжаем выполнение задания.");
                    return file;
                }
                if(current is not ("missing" or "stale"))InteractiveInstall.RequireReady();
                if(signal.NeedsAdmin&&!notified){
                    notified=true;
                    if(job.Origin==F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin&&signal.Offer is {} offer&&offer.Matches(demand,offer.Client,DateTimeOffset.UtcNow)){
                        cancel.ThrowIfCancellationRequested();
                        offered=new DemandFile(offerPath);
                        InstallerProtocol.Write(offerPath,offer);
                        progress("FlaUI Worker · код 21. Проверяем доступность административного сеанса F5 для этой установки.");
                    }else progress("FlaUI Worker запущен без прав администратора (код 21). На свободном ПК откройте Setup Center от имени администратора и выберите «Запустить FlaUI Worker». Ожидаем готовности до 90 секунд с начала запуска.");
                }
                await Task.Delay(350,cancel);
            }while(Environment.TickCount64<until);
            if(signal.NeedsAdmin)throw new TimeoutException("FlaUI Worker не получил права администратора (код 21). За 90 секунд готовность не подтверждена. Установщик не запущен. Перед повтором откройте Setup Center от имени администратора и выберите «Запустить FlaUI Worker».");
            throw new TimeoutException("FlaUI не подтвердил готовность за 90 секунд. Проверьте журнал агента, локальный сеанс и запрос Windows. Можно запустить FlaUI Worker из Setup от имени администратора. Установщик не запущен.");
        }catch{file.Dispose();throw;}
        finally{Volatile.Write(ref pending,null);offered?.Dispose();}
    }

    internal static async Task SelfTest(string folder){
        var now=DateTimeOffset.UtcNow;
        var id=Guid.NewGuid().ToString("N");
        var job=new Job(id,CommandId.UpdateGhub,now,Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin);
        var path=PathFor(folder,id);
        var demand=new WorkerDemand(id,job.Kind,now.AddSeconds(5));
        if(!demand.Matches(id,now)||demand.Matches(Guid.NewGuid().ToString("N"),now)||demand.Matches(id,now.AddSeconds(5))||
           (demand with{Kind=CommandId.UpdateNvidiaCheck}).Matches(id,now)||
           AcceptedJob(JsonSerializer.Serialize(new[]{new{status="queued",jobId=id}}))!=id||
           AcceptedJob("[{}]")!=null||AcceptedJob("[{\"status\":\"busy\"}]")!=null||
           await Prepare(job with{Kind=CommandId.UpdateSoftwareScan},_=>{})!=null)
            throw new InvalidOperationException("Worker activation scope");
        try{
            foreach(var origin in new[]{F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,"local-service"}){
                int checks=0;
                using var ready=await AwaitStart(job with{Origin=origin},_=>{},folder,()=>{
                    if(!InstallerProtocol.Read<WorkerDemand>(path).Matches(id,DateTimeOffset.UtcNow)||
                       Observe(true,null)!=(origin==F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin?id:null))throw new InvalidOperationException("Worker activation channel");
                    return ++checks==1?"missing":"ready";
                });
                if(checks!=2||Observe(true,null)!=null)throw new InvalidOperationException("Worker activation not withdrawn");
            }
            if(File.Exists(path))throw new InvalidOperationException("Worker demand leaked");
            var messages=new List<string>();
            var issue=new WorkerStartReport(id,21);
            var delivered=job with{State="delivered"};
            var holder=OfferFor(delivered,null,123,issue,now)??throw new Exception("No managed installer offer");
            if(OfferFor(delivered,id,123,issue,now)!=null||OfferFor(delivered,null,0,issue,now)!=null||
               OfferFor(delivered,null,123,issue with{ExitCode=2},now)!=null||
               OfferFor(delivered with{Kind=CommandId.UpdateNvidiaApp},null,123,issue,now)!=null||
               OfferFor(delivered with{Kind=CommandId.UpdateNvidiaApp,ConfirmNvidiaAppTerms=true},null,123,issue,now)==null||
               OfferFor(delivered with{Kind=CommandId.UpdateNvidiaDriver,ConfirmNvidiaBundle=true},null,123,issue,now)==null||
               OfferFor(delivered with{Origin="local-service"},null,123,issue,now)!=null||
               OfferFor(delivered with{Kind=CommandId.UpdateSteam},null,123,issue,now)!=null||
               OfferFor(delivered with{CancelRequested=true},null,123,issue,now)!=null||
               OfferFor(job,null,123,issue,now)!=null)
                throw new InvalidOperationException("Managed installer authorization");
            var envelope=Path.Combine(folder,ManagedInstallerOffer.FileName);
            int probes=0;
            using(var started=await AwaitStart(delivered,messages.Add,folder,()=>{
                ++probes;
                if(probes==1&&Observe(true,null)!=id)throw new Exception("Worker startup request");
                if(probes==2&&Observe(true,null,issue,holder)!=null)throw new Exception("Duplicate privilege request");
                if(probes<3)return "missing";
                if(InstallerProtocol.Read<ManagedInstallerOffer>(envelope)!=holder)
                    throw new Exception("Missing one-job fallback");
                return "ready";
            })){
                if(File.Exists(envelope)||!File.Exists(path)||!messages.Any(m=>m.Contains("код 21")))
                    throw new InvalidOperationException("Managed installer lifecycle");
            }
            messages.Clear();
            int polls=0;
            using(var ready=await AwaitStart(job,messages.Add,folder,()=>{
                if(++polls==1){
                    if(Observe(true,null,issue with{Id=Guid.NewGuid().ToString("N")})!=id||
                       Observe(true,null,issue with{ExitCode=2})!=id||Observe(true,null,issue)!=null)
                        throw new InvalidOperationException("Worker startup issue scope");
                }else if(Observe(true,null)!=null)throw new InvalidOperationException("Worker launch repeated");
                return polls<3?"missing":"ready";
            })){
                if(messages.Count!=3||!messages[1].Contains("код 21")||!messages[1].Contains("Setup Center")||
                   !messages[2].Contains("готов")||Observe(true,null,issue)!=null)
                    throw new InvalidOperationException("Worker startup progress or reset");
            }
            try{
                using var unexpected=await AwaitStart(job,_=>Observe(true,id),folder,()=>"ready");
                throw new Exception("Worker refusal ignored");
            }catch(InvalidOperationException e) when(e.Message.Contains("Установщик не запущен")&&e.Message.Contains("FlaUI Worker")){}
            if(File.Exists(path)||Observe(true,null)!=null)throw new InvalidOperationException("Worker refusal leaked");
            using var cancel=new CancellationTokenSource();
            try{
                using var unexpected=await AwaitStart(job,_=>{},folder,()=>{cancel.Cancel();return "missing";},cancel.Token);
                throw new Exception("Worker demand cancellation ignored");
            }catch(OperationCanceledException e) when(e.CancellationToken==cancel.Token){}
            if(File.Exists(path)||Observe(true,null)!=null)throw new InvalidOperationException("Cancelled worker demand leaked");
        }finally{observed=null;pending=null;}
    }
}
