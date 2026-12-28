using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Net.Http.Json;
using System.Text.Json;
using F5.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

/// <summary>Оркестратор службы: heartbeat, очереди заданий и блокировка обслуживания.</summary>
sealed class Worker(ILogger<Worker> log, GuestInternetSessionWitness witness):BackgroundService {
    readonly ServiceRecovery.DiscoveryWindow discovery=new();
    protected override async Task ExecuteAsync(CancellationToken stoppingToken){
        var path=Path.Combine(Operations.Root,"settings.json");
        var (cfg,u)=ServiceTransport.Load(path);
        while(!stoppingToken.IsCancellationRequested){
            using var session=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var recovered=await RunSession(cfg,u,path,session);
            if(recovered==null||stoppingToken.IsCancellationRequested)break;
            cfg=recovered;u=ServiceTransport.Validate(cfg);
        }
    }

    /// <summary>Время жизни одного проверенного адреса, включая REST, IPC и SignalR.</summary>
    async Task<ServiceSettings?> RunSession(ServiceSettings cfg,Uri u,string settingsPath,CancellationTokenSource session){
        var stoppingToken=session.Token;
        ServiceSettings? recovered=null;
        discovery.Reset();
        var connectionRetry=new ConnectionRetry();
        using var http=new HttpClient(LocalTls.Handler(u,cfg.TlsPin)){Timeout=TimeSpan.FromSeconds(10)};
        Task<HttpResponseMessage> Post(string path,object body)=>ServiceTransport.Post(http,u,cfg,path,body,stoppingToken);
        var journal=new EventJournal(Path.Combine(Operations.Root,"journal"),code=>log.LogWarning("Local event journal: {Code}",code));journal.Bind(cfg.Id);bool connected=false; var hardwareCollector=new HardwareMonitor(cfg.Id);
        using var central=new CentralClient(u,cfg.Id,cfg.Token,cfg.TlsPin);
        FileStream? operationGate=null;
        using var wake=new SemaphoreSlim(0,1);
        void Wake(){try{wake.Release();}catch(SemaphoreFullException){}catch(ObjectDisposedException){}}
        var consoleInternet=new GuestConsoleBridge(witness,Wake);
        var localWake=new LocalWake();var localBridge=LocalAgentBridge.Run(u,cfg.Id,cfg.Token,http,localWake,consoleInternet,stoppingToken,log,code=>journal.Add(code),cfg.AllowInsecureLab);
        long lastProgressWake=0,zapretUntil=0;
        bool ZapretAllowed()=>!stoppingToken.IsCancellationRequested&&Environment.TickCount64<Volatile.Read(ref zapretUntil);
        await using var realtime=new JobSignal(cfg.Server,cfg.Id,cfg.Token,true,()=>{Wake();localWake.Pulse();},relay:true,tlsPin:cfg.TlsPin,diagnostic:code=>{log.LogWarning("Optional realtime channel: {Code}",code);journal.Add(code);});
        // Independent monitoring loop; slow WMI does not block the heartbeat or maintenance.

        var peripheralMonitoring=PeripheralInventory.Run(cfg.Id,cfg.TlsPin??u.GetLeftPart(UriPartial.Authority),()=>Volatile.Read(ref connected),Post,log,stoppingToken);
        var restartMonitoring=RestartEventCollector.Run(cfg.Id,Path.Combine(Operations.Root,"journal"),Post,log,stoppingToken);
        var monitoring=ServiceBackgroundTasks.MonitorHardware(hardwareCollector,()=>Volatile.Read(ref connected),Post,journal,log,stoppingToken);
        var network=new NetworkMonitor();
        var learning=new F5.Network.AltLearning();
        string? activeGuestRequest=null;
        using var publicHttp=new HttpClient(new SocketsHttpHandler{AllowAutoRedirect=false,PooledConnectionLifetime=TimeSpan.FromSeconds(4)}){Timeout=TimeSpan.FromSeconds(4)};
        var trace=network.Trace(stoppingToken);
        var keepAlive=new CabinetKeepAlive(u);
        var cabinetMonitoring=keepAlive.Run(log,stoppingToken);

        Task? lightingPackage=null,browserPackage=null;
        var browserCheck=DateTimeOffset.MinValue;
        int maintenanceActive=0;
        var preparationMonitoring=ServiceBackgroundTasks.MonitorPreparation(cfg.Id,()=>Volatile.Read(ref connected),()=>Volatile.Read(ref maintenanceActive)==0,log,stoppingToken);
        var addressReports=new StationAddressReports(cfg.Id,Post,log,stoppingToken,u.Scheme=="https"&&!cfg.AllowInsecureLab);
        var networkMonitoring=ServiceBackgroundTasks.MonitorNetwork(network,publicHttp,addressReports.Updated,()=>Volatile.Read(ref maintenanceActive)==0,()=>Volatile.Read(ref connected),Post,journal,log,stoppingToken);
        using var softwareGate=new SemaphoreSlim(1,1);
        Task<string> RefreshSoftware()=>ServiceBackgroundTasks.RefreshSoftware(softwareGate,Post,journal,stoppingToken);

        var softwareMonitoring=ServiceBackgroundTasks.MonitorSoftware(()=>Volatile.Read(ref connected),()=>Volatile.Read(ref maintenanceActive)!=0,RefreshSoftware,journal,log,stoppingToken);

        var componentLogging=ServiceBackgroundTasks.FlushComponentLogs(cfg.Id,Post,journal,stoppingToken);

        Task<(F5.Network.NetworkSetup.Readiness Zapret,F5.Network.NetworkSetup.Readiness Warp)>? profileCheck=null;
        F5.Network.NetworkSetup.Readiness zapret=new(false,"checking"),warp=new(false,"checking");
        long nextProfiles=0;
        var repair=new UpdateSshRepair(Operations.Root,cfg.Id,ReleaseVersion.Current);
        bool repairPending=false;
        try{repairPending=u.Scheme=="https"&&!cfg.AllowInsecureLab&&repair.Observe();}
        catch(Exception e){log.LogWarning("SSH update marker: {Type}",e.GetType().Name);journal.Add("ssh-repair-failed");}
        Task? sshRepair=null;
        long nextSshInspection=Environment.TickCount64+Random.Shared.Next(60_000,150_000);
        var sshRefresh=ServiceBackgroundTasks.RefreshSsh(u,cfg,log,stoppingToken,()=>Volatile.Read(ref maintenanceActive)==0);
        WebsitePolicyReport? webReport=null;DateTimeOffset webChecked=DateTimeOffset.MinValue;
        Task<StationCompatibilityObservation>? compatibilityProbe=null;StationCompatibilityObservation? compatibility=null;long nextCompatibility=0;
        Job? active=null;JobCancellation? cancellation=null;Task<JobResult>? work=null;string? progress=null;
        ServiceRecovery.PendingResult? pending=null;
        void FinishDelivery(){
            active=null;pending=null;
            Volatile.Write(ref maintenanceActive,0);Volatile.Write(ref progress,null);
        }
        bool CanRecover()=>ServiceRecovery.Available(operationGate!=null,
            work!=null||sshRepair!=null||File.Exists(Path.Combine(Operations.Root,"migration.json")),active?.Id,pending);
        async Task<ServiceSettings?> RecoverAddress(){
            var candidate=await ServiceRecovery.Find(cfg,u,stoppingToken);
            if(candidate==null||!CanRecover())return null;

            // Если сервер переехал, можно повторить только доставку уже готового результата.
            // До окончательного ответа сохраняем задание, результат и блокировку обслуживания.
            var jobId=pending?.JobId;
            if(pending!=null){
                var origin=ServiceRecovery.ValidateChange(settingsPath,cfg,candidate);
                using var delivery=new HttpClient(LocalTls.Handler(origin,cfg.TlsPin)){Timeout=http.Timeout};
                if(!await pending.Send(delivery,origin,candidate,journal,log,stoppingToken))return null;
                FinishDelivery();
            }
            stoppingToken.ThrowIfCancellationRequested();
            if(!CanRecover())return null;
            ServiceRecovery.Persist(settingsPath,cfg,candidate);
            journal.Add("server-address-recovered",jobId);
            log.LogInformation("Trusted F5 server address recovered; reconnecting session.");
            return candidate;
        }
        while(!stoppingToken.IsCancellationRequested){
            bool heartbeatPending=false;
            try {
                var retryDelay=connectionRetry.Remaining(Environment.TickCount64);
                if(retryDelay>TimeSpan.Zero)await Task.Delay(retryDelay,stoppingToken);
                // The updater holds this gate while swapping binaries. Keep it through the entire job.
                if(operationGate==null){try{operationGate=new FileStream(Path.Combine(Operations.Root,StationFiles.OperationLock),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}catch(IOException){await Task.Delay(1000,stoppingToken);continue;}}
                if(work is {IsCompleted:true}&&active!=null){
                    JobResult result;
                    try{result=ResultRetry.Normalize(await work);}
                    catch(Exception e){result=new("failed","Фоновая операция: "+e.GetType().Name);}
                    pending=new(active.Id,result);
                    work=null;cancellation?.Dispose();cancellation=null;
                }
                if(pending!=null&&pending.Due(Environment.TickCount64)){
                    if(await pending.Send(http,u,cfg,journal,log,stoppingToken))FinishDelivery();
                    else Volatile.Write(ref progress,"Ожидание подтверждения результата");
                }
                if(sshRepair is {IsCompleted:true}){
                    await sshRepair;sshRepair=null;Volatile.Write(ref maintenanceActive,0);
                }
                var migrationPaused=sshRepair!=null||File.Exists(Path.Combine(Operations.Root,"migration.json"));
                if(active==null&&!migrationPaused){
                    try{BrowserPolicy.Reconcile();}
                    catch(Exception error){log.LogWarning("Browser override check: {Type}",error.GetType().Name);}
                }
                // At most one read-only probe per service session; a slow WMI provider never delays heartbeat.
                if(compatibilityProbe is {IsCompleted:true}){
                    if(compatibilityProbe.IsCompletedSuccessfully)compatibility=compatibilityProbe.Result;else _=compatibilityProbe.Exception;
                    compatibilityProbe=null;
                }
                if(compatibilityProbe==null&&Environment.TickCount64>=nextCompatibility){nextCompatibility=Environment.TickCount64+60000;compatibilityProbe=Task.Run(()=>ClubSoftwareProbe.Read(cfg.Id));}
                if(profileCheck is {IsCompleted:true}){
                    if(profileCheck.IsCompletedSuccessfully)(zapret,warp)=profileCheck.Result;
                    else{_=profileCheck.Exception;zapret=warp=new(false,"blocked");}
                    profileCheck=null;
                }
                if(profileCheck==null&&Environment.TickCount64>=nextProfiles){
                    nextProfiles=Environment.TickCount64+30000;
                    profileCheck=Task.Run(()=>F5.Network.NetworkSetup.Preview(central.CanFetchNetwork&&!cfg.AllowInsecureLab,stoppingToken));
                }
                var automationStatus=migrationPaused?"paused":WorkerLaunch.Status();
                var altChecks=learning.Pending();
                var heartbeat=new ServiceHeartbeat(ReleaseVersion.Current,active?.Id,Volatile.Read(ref progress),automationStatus=="ready",migrationPaused&&active==null,RestartOperation.FirmwareReady(),FixesReady:true,ApexNetworkReady:zapret.CanPrepare,NetworkProbe:new(zapret.Evidence,warp.Evidence),ZapretStageReady:true,CombinedNetworkReady:true,ExtendedWebsiteRules:true,ClubNetworkInstallers:central.CanFetchNetwork,WarpFallbackReady:warp.CanPrepare,WindowsHealthReady:true,WindowsServicingReady:true,StorageHealthReady:true,BootHealthReady:true,GameNetworkReady:true,BrowserRollbackReady:true,WebsitePolicyReport:webReport,Compatibility:StationCompatibility.Fresh(compatibility,DateTimeOffset.UtcNow)?compatibility:null,RestartConsentReady:true,LauncherWorkflowReady:automationStatus=="on-demand"||automationStatus=="ready"&&LauncherClientUpdate.WorkerReady(),BrowserModes:BrowserPolicy.Report(),Updater:UpdaterEvidence.Observe(Operations.Root),AutomationStatus:automationStatus,LauncherOpenReady:!migrationPaused&&AppDispatch.CanOpen,DesktopAppsReady:!migrationPaused&&AppDispatch.Ready,AppsStatus:migrationPaused?"paused":AppDispatch.Status,AltCatalog:AltCheck.Catalog,AltChecks:altChecks,AgentImageState:AgentImageObservation.Observe());
                heartbeatPending=true;
                using var resp=await consoleInternet.Heartbeat(http,u,cfg,heartbeat,stoppingToken);
                resp.EnsureSuccessStatusCode();var data=await resp.Content.ReadFromJsonAsync<PollResponse>(cancellationToken:stoppingToken);if(data==null)throw new InvalidDataException("Empty heartbeat response");try{InstallerProtocol.Write(Path.Combine(Operations.Root,StationFiles.ServiceHealth),new {version=ReleaseVersion.Current,utc=DateTimeOffset.UtcNow});}catch(Exception e){log.LogWarning("Local health marker: {Type}",e.GetType().Name);}
                heartbeatPending=false;discovery.Reset();connectionRetry.Reset();
                learning.Ack(altChecks);
                Volatile.Write(ref activeGuestRequest,data.Job is {} candidate&&GuestConnection.IsGuest(candidate.Origin)?candidate.Id:null);
                keepAlive.Update(data.CabinetRelays);
                // Never reuse a previous affirmative answer across an offline or stale session.
                Volatile.Write(ref zapretUntil,data.ZapretAllowed?Environment.TickCount64+45_000:0);
                if(!migrationPaused&&data.Job==null)
                    learning.Observe(()=>Volatile.Read(ref connected)&&Volatile.Read(ref maintenanceActive)==0,ZapretAllowed,stoppingToken);
                if(work is {IsCompleted:false}&&cancellation?.Observe(data)==true)
                    Volatile.Write(ref progress,"Запрошена отмена. Ждём безопасной остановки текущего действия.");
                if(!Volatile.Read(ref connected)){journal.Add("connected");Volatile.Write(ref connected,true);}
                // Keep vendor downloads out of the installation and heartbeat critical paths.
                if(!migrationPaused&&(lightingPackage==null||DateTimeOffset.UtcNow>=browserCheck)&&
                    StationProvisioning.Ready(Operations.Root,u,cfg.AllowInsecureLab)){
                    if(browserPackage is not {IsCompleted:false}&&DateTimeOffset.UtcNow>=browserCheck){
                        browserCheck=DateTimeOffset.UtcNow.AddMinutes(10);
                        browserPackage=Task.Run(()=>ChromeDriverPackage.Prepare(code=>journal.Add(code),log,stoppingToken));
                    }
                    lightingPackage??=Task.Run(()=>StationProvisioning.Lighting(code=>journal.Add(code),log,stoppingToken));
                }
                if(!migrationPaused&&data.WebsitePolicy is {} policy&&(webReport?.Revision!=policy.Revision||DateTimeOffset.UtcNow-webChecked>TimeSpan.FromMinutes(1))){
                    try{webReport=WebsitePolicyAgent.Apply(policy);webChecked=DateTimeOffset.UtcNow;}
                    catch(Exception policyError){webChecked=DateTimeOffset.UtcNow;log.LogWarning("Website policy apply: {Type}",policyError.GetType().Name);}
                }
                if(active==null&&!migrationPaused&&data.Job==null&&u.Scheme=="https"&&!cfg.AllowInsecureLab){
                    try{
                        if((repairPending||repair.SetupCommitted())&&repair.Claim()){
                            repairPending=false;
                            Volatile.Write(ref maintenanceActive,1);
                            sshRepair=Task.Run(async()=>{try{await repair.Run(u,cfg,journal,log,stoppingToken);await addressReports.SendRecheck();}finally{Wake();}});
                        }else if(!repairPending&&Environment.TickCount64>=nextSshInspection&&automationStatus is "ready" or "on-demand"){
                            nextSshInspection=Environment.TickCount64+Random.Shared.Next(840_000,960_000);
                            Volatile.Write(ref maintenanceActive,1);
                            sshRepair=Task.Run(async()=>{try{await repair.Inspect(u,cfg,Post,journal,log,stoppingToken);}finally{Wake();}});
                        }
                    }catch(Exception e){
                        repairPending=false;log.LogWarning("SSH update commit: {Type}",e.GetType().Name);journal.Add("ssh-repair-failed");
                    }
                }
                if(active==null&&!migrationPaused&&data.Job is {} j){
                    active=j;
                    cancellation=new JobCancellation(j);
                    cancellation.Observe(data);
                    var cancel=cancellation.Token;
                    var plan=new F5.Network.AltPlan(learning,data.AltHints,j.Kind==CommandId.FixApexWarp);
                    bool MayConnect()=>ZapretAllowed()&&(!GuestConnection.IsGuest(j.Origin)||
                        Volatile.Read(ref activeGuestRequest)==j.Id&&(j.Origin!=GuestConnection.ConsoleOrigin||consoleInternet.Permits(j)));
                    Volatile.Write(ref maintenanceActive,1);journal.Add("job-started",j.Id);
                    Volatile.Write(ref progress,cancel.IsCancellationRequested?"Запрошена отмена":"Подготовка");
                    work=Task.Run(async()=>{
                        var result=await Operations.Run(j,central,message=>{
                            if(Interlocked.Exchange(ref progress,message)==message)return;
                            var now=Environment.TickCount64;var last=Interlocked.Read(ref lastProgressWake);
                            if(now-last>=2000&&Interlocked.CompareExchange(ref lastProgressWake,now,last)==last)Wake();
                        },()=>ServiceBackgroundTasks.RefreshSoftware(softwareGate,Post,journal,stoppingToken,
                            j.Kind==CommandId.UpdateSoftwareScan?j.Id:null,j.Kind==CommandId.UpdateSoftwareScan?cancel:default),cfg.Id,cancel,MayConnect,plan);
                        if(j.Kind==MaintenanceJobs.PreparationRecheck&&result.State=="completed")
                            await addressReports.SendRecheck();
                        if(MaintenanceJobs.NeedsAutomation(j.Kind)&&result.State=="completed"){
                            Volatile.Write(ref progress,"Обновление инвентаризации после установки");
                            try{await RefreshSoftware();}catch(Exception){journal.Add("software-failed");}
                        }
                        return result;
                    });
                    _=work.ContinueWith(_=>Wake(),CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
                }
            }catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception e){
                if(heartbeatPending){
                    Volatile.Write(ref zapretUntil,0);
                    journal.Add(ConnectionRetry.HeartbeatFailure(e,false));
                }
                if(Volatile.Read(ref connected)){journal.Add("disconnected");Volatile.Write(ref connected,false);}
                log.LogWarning("Service communication/operation error: {ExceptionType}",e.GetType().Name);
                connectionRetry.Failed(Environment.TickCount64,Random.Shared.Next(0,1001));
                if(discovery.TryBegin(heartbeatPending,e,Environment.TickCount64,CanRecover())){
                    try{recovered=await RecoverAddress();}
                    catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
                    catch(Exception recoveryError){log.LogWarning("Server discovery recovery: {Type}",recoveryError.GetType().Name);}
                }
            }
            finally{if(active==null&&sshRepair==null){operationGate?.Dispose();operationGate=null;}}
            if(recovered!=null)break;
            if(Volatile.Read(ref connected)&&!stoppingToken.IsCancellationRequested)await journal.Flush(batch=>Post("events",batch));
            try{await wake.WaitAsync(TimeSpan.FromSeconds(10),stoppingToken);}catch(OperationCanceledException){break;}
        }
        if(cancellation!=null&&work!=null){
            var remaining=cancellation;
            _=work.ContinueWith(_=>remaining.Dispose(),CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }else cancellation?.Dispose();
        session.Cancel();
        try
        {
            if (sshRepair != null) await ServiceRecovery.Drain(stoppingToken, sshRepair);
        }
        finally { operationGate?.Dispose(); }
        await ServiceRecovery.Drain(stoppingToken, lightingPackage ?? Task.CompletedTask,
            browserPackage ?? Task.CompletedTask, localBridge, monitoring, preparationMonitoring,
            restartMonitoring, peripheralMonitoring, networkMonitoring, trace, cabinetMonitoring,
            softwareMonitoring, componentLogging, sshRefresh);
        // Network and SSH monitors can schedule an address check until they terminate.
        await ServiceRecovery.Drain(stoppingToken, addressReports.Stop());
        // A running installer is not killed deliberately. The durable journal prevents automatic replay.
        return recovered;
    }
}
