using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using F5.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

if(args is ["--network-package-self-test"]){F5.Network.ZapretPackageStage.SelfTest();SshManagement.SelfTest();WindowsHealth.SelfTest();WindowsServicing.SelfTest();StorageHealth.SelfTest();BootHealth.SelfTest();GameNetworkDiagnostic.SelfTest();BrowserPolicyRollback.SelfTest();NetworkMonitor.SelfTest();WebsitePolicyAgent.SelfTest();ResultRetry.SelfTest();await LocalTransport.SelfTestAsync();await EventJournal.SelfTestAsync();await ComponentEventSpool.SelfTestAsync();await DurableJobJournal.SelfTestAsync();await RestartOperation.SelfTestAsync();return;}
var builder=Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o=>o.ServiceName="F5DeviceOpsService");
builder.Services.AddHostedService<Worker>();
await builder.Build().RunAsync();

record ServiceSettings(string Server,string Id,string Token,bool AllowInsecureLab = false,bool IncludeProcessNames = false);
sealed class Worker(ILogger<Worker> log):BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken stoppingToken){
        var cfg=JsonSerializer.Deserialize<ServiceSettings>(File.ReadAllText(Path.Combine(Operations.Root,"settings.json")),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new InvalidDataException("Invalid settings");
        if(!Uri.TryCreate(cfg.Server,UriKind.Absolute,out var u)||u.Scheme is not ("http" or "https")||(u.Scheme!="https"&&!(u.IsLoopback&&cfg.AllowInsecureLab))||u.AbsolutePath!="/"||u.UserInfo.Length!=0||u.Query.Length!=0||u.Fragment.Length!=0||!Guid.TryParseExact(cfg.Id,"N",out _)||cfg.Token.Length!=64||!cfg.Token.All(Uri.IsHexDigit))throw new InvalidDataException("Invalid service settings");
        using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(10)};
        async Task<HttpResponseMessage> Post(string path,object body){using var req=new HttpRequestMessage(HttpMethod.Post,$"{u.GetLeftPart(UriPartial.Authority)}/api/v1/service/{cfg.Id}/{path}");req.Headers.Authorization=new("Bearer",cfg.Token);req.Content=JsonContent.Create(body);return await http.SendAsync(req,stoppingToken);}
        var journal=new EventJournal(Path.Combine(Operations.Root,"journal"),code=>log.LogWarning("Local event journal: {Code}",code));journal.Bind(cfg.Id);bool connected=false; var hardwareCollector=new HardwareMonitor();
        var localWake=new LocalWake();var localBridge=LocalAgentBridge.Run(u,cfg.Id,cfg.Token,http,localWake,stoppingToken,log,code=>journal.Add(code));
        using var central=new CentralClient(u,cfg.Id,cfg.Token);
        FileStream? operationGate=null;
        using var wake=new SemaphoreSlim(0,1);
        void Wake(){try{wake.Release();}catch(SemaphoreFullException){}catch(ObjectDisposedException){}}
        long lastProgressWake=0;
        await using var realtime=new JobSignal(cfg.Server,cfg.Id,cfg.Token,true,()=>{Wake();localWake.Pulse();},relay:true);
        // Independent monitoring loop; slow WMI does not block the heartbeat or maintenance.
        async Task Monitor(){try{await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(5,31)),stoppingToken);}catch(OperationCanceledException){return;}while(!stoppingToken.IsCancellationRequested){try{if(Volatile.Read(ref connected)){var sample=await hardwareCollector.Collect(stoppingToken,false);using var result=await Post("hardware",sample);if(result.StatusCode!=HttpStatusCode.TooManyRequests)result.EnsureSuccessStatusCode();}}catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}catch(Exception e){journal.Add("hardware-failed");log.LogWarning("Hardware monitoring: {ExceptionType}",e.GetType().Name);}try{await Task.Delay(TimeSpan.FromSeconds(60),stoppingToken);}catch(OperationCanceledException){break;}}}
        var monitoring=Monitor();
        var network=new NetworkMonitor();
        using var publicHttp=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(4)};
        var trace=network.Trace(stoppingToken);
        async Task MonitorNetwork(){while(!stoppingToken.IsCancellationRequested){try{await Task.Delay(TimeSpan.FromSeconds(10),stoppingToken);if(Volatile.Read(ref connected)){var sample=await network.Collect(publicHttp,stoppingToken);using var result=await Post("network-traffic",sample);if(result.StatusCode!=HttpStatusCode.NotFound&&result.StatusCode!=HttpStatusCode.TooManyRequests)result.EnsureSuccessStatusCode();}}catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}catch(Exception e){journal.Add("network-monitor-failed");log.LogWarning("Network monitoring: {ExceptionType}",e.GetType().Name);}}}
        var networkMonitoring=MonitorNetwork();
        using var softwareGate=new SemaphoreSlim(1,1);int maintenanceActive=0;
        async Task<string> RefreshSoftware(){await softwareGate.WaitAsync(stoppingToken);try{var sample=await SoftwareInventory.Collect();using var response=await Post("software",sample);response.EnsureSuccessStatusCode();journal.Add("software-completed");return "Инвентаризация ПО, лаунчеров и игр отправлена на сервер.";}finally{softwareGate.Release();}}
        async Task SoftwareMonitor(){try{await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(5,60)),stoppingToken);}catch(OperationCanceledException){return;}while(!stoppingToken.IsCancellationRequested){try{if(Volatile.Read(ref connected)&&Volatile.Read(ref maintenanceActive)==0)await RefreshSoftware();}catch(Exception e) when(!stoppingToken.IsCancellationRequested){journal.Add("software-failed");log.LogWarning("Software inventory: {ExceptionType}",e.GetType().Name);}catch(OperationCanceledException){return;}try{await Task.Delay(TimeSpan.FromMinutes(Volatile.Read(ref connected)?30:1),stoppingToken);}catch(OperationCanceledException){return;}}}
        var softwareMonitoring=SoftwareMonitor();
        async Task ComponentLogs(){while(!stoppingToken.IsCancellationRequested){try{await Task.Delay(TimeSpan.FromSeconds(30+Random.Shared.Next(0,10)),stoppingToken);foreach(var source in new[]{"worker","updater"})await ComponentEventSpool.Flush(Operations.Root,source,cfg.Id,batch=>Post("component-events/"+source,batch),code=>journal.Add(code));}catch(OperationCanceledException){break;}}}
        var componentLogging=ComponentLogs();
        async Task RefreshSsh(){
            while(!stoppingToken.IsCancellationRequested){
                try{await Task.Delay(TimeSpan.FromMinutes(1),stoppingToken);if(!File.Exists(Path.Combine(Operations.Root,"managed-ssh.json")))continue;var ip=await SshManagement.Discover(u,cfg.Id,cfg.Token,stoppingToken);if(ip!=null)await ManagedSsh.Run(Operations.Root,"refresh",ip,null,stoppingToken);}
                catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
                catch(Exception){log.LogWarning("Managed SSH address refresh was not confirmed.");}
            }
        }
        var sshRefresh=RefreshSsh();
        WebsitePolicyReport? webReport=null;DateTimeOffset webChecked=DateTimeOffset.MinValue;
        Job? active=null;Task<JobResult>? work=null;JobResult? pending=null;string? progress=null;var resultRetry=new ResultRetry();
        while(!stoppingToken.IsCancellationRequested){
            try {
                // The updater holds this gate while swapping binaries. Keep it through the entire job.
                if(operationGate==null){try{operationGate=new FileStream(Path.Combine(Operations.Root,"operation.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}catch(IOException){await Task.Delay(1000,stoppingToken);continue;}}
                if(work is {IsCompleted:true}){try{pending=ResultRetry.Normalize(await work);}catch(Exception e){pending=new("failed","Фоновая операция: "+e.GetType().Name);}work=null;resultRetry.Reset();}
                if(active!=null&&pending!=null&&resultRetry.Due(Environment.TickCount64)){
                    try{using var r=await Post($"jobs/{active.Id}/result",pending);
                        if(r.StatusCode==HttpStatusCode.NotFound){log.LogWarning("Job {JobId}: result no longer accepted by server",active.Id);}
                        else{r.EnsureSuccessStatusCode();log.LogInformation("Job {JobId}: {State}",active.Id,pending.State);journal.Add("job-"+pending.State,active.Id);}
                        active=null;pending=null;resultRetry.Reset();Volatile.Write(ref maintenanceActive,0);Volatile.Write(ref progress,null);
                    }catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){throw;}
                    catch(Exception e){resultRetry.Failed(Environment.TickCount64);journal.Add("result-delivery-failed",active?.Id);log.LogWarning("Result delivery will retry: {Type}",e.GetType().Name);Volatile.Write(ref progress,"Ожидание подтверждения результата");}
                }
                var migrationPaused=File.Exists(Path.Combine(Operations.Root,"migration.json"));
                using var resp=await Post("heartbeat",new ServiceHeartbeat(ReleaseVersion.Current,active?.Id,Volatile.Read(ref progress),!migrationPaused&&InteractiveInstall.IsReady(),migrationPaused&&active==null,RestartOperation.FirmwareReady(),FixesReady:true,ApexNetworkReady:F5.Network.ApexNetwork.Ready(),ZapretStageReady:true,WarpFallbackReady:F5.Network.WarpFallback.Ready(),WindowsHealthReady:true,WindowsServicingReady:true,StorageHealthReady:true,BootHealthReady:true,GameNetworkReady:true,BrowserRollbackReady:true,WebsitePolicyReport:webReport));resp.EnsureSuccessStatusCode();var data=await resp.Content.ReadFromJsonAsync<PollResponse>(cancellationToken:stoppingToken);if(data==null)throw new InvalidDataException("Empty heartbeat response");try{InstallerProtocol.Write(Path.Combine(Operations.Root,"service-health.json"),new {version=ReleaseVersion.Current,utc=DateTimeOffset.UtcNow});}catch(Exception e){log.LogWarning("Local health marker: {Type}",e.GetType().Name);}
                if(!migrationPaused&&data?.WebsitePolicy is {} policy&&(webReport?.Revision!=policy.Revision||DateTimeOffset.UtcNow-webChecked>TimeSpan.FromMinutes(1))){webReport=WebsitePolicyAgent.Apply(policy);webChecked=DateTimeOffset.UtcNow;}
                if(!Volatile.Read(ref connected)){journal.Add("connected");Volatile.Write(ref connected,true);}
                if(active==null&&!migrationPaused&&data?.Job is {} j){active=j;Volatile.Write(ref maintenanceActive,1);journal.Add("job-started",j.Id);Volatile.Write(ref progress,"Подготовка");work=Task.Run(async()=>{var result=await Operations.Run(j,central,message=>{
                    if(Interlocked.Exchange(ref progress,message)==message)return;
                    var now=Environment.TickCount64;var last=Interlocked.Read(ref lastProgressWake);
                    if(now-last>=2000&&Interlocked.CompareExchange(ref lastProgressWake,now,last)==last)Wake();
                },RefreshSoftware);if(MaintenanceJobs.NeedsAutomation(j.Kind)&&result.State=="completed"){Volatile.Write(ref progress,"Обновление инвентаризации после установки");try{await RefreshSoftware();}catch(Exception){journal.Add("software-failed");}}return result;});_=work.ContinueWith(_=>Wake(),CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);}
            }catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception e){if(Volatile.Read(ref connected)){journal.Add("disconnected");Volatile.Write(ref connected,false);}log.LogWarning("Service communication/operation error: {ExceptionType}",e.GetType().Name);}
            finally{if(active==null){operationGate?.Dispose();operationGate=null;}}
            await journal.Flush(batch=>Post("events",batch));
            try{await wake.WaitAsync(TimeSpan.FromSeconds(10),stoppingToken);}catch(OperationCanceledException){break;}
        }
        operationGate?.Dispose();
        await localBridge;
        await monitoring;
        await networkMonitoring;
        await trace;
        await softwareMonitoring;
        await componentLogging;
        await sshRefresh;
        // A running installer is not killed deliberately. The durable journal prevents automatic replay.
    }
}
