using F5.Shared;

internal sealed class DeploymentOperationGate { internal readonly SemaphoreSlim Value=new(1,1); }

/// <summary>Один контролируемый переход за раз, только уже доверенная старая станция в настроенном клубе.</summary>
internal sealed class AutomaticLegacyTransition(Database db,Store store,BootstrapEnrollment bootstrap,Releases releases,
    ReleasePersistenceGate persistence,LegacyTransitionAuthorizations permits,LegacyTransitionLedger ledger,DeploymentOperationGate deployment,
    InitializationGate initialization,BundledStationRelease stationRelease,string dataDir,string? pilot,ILogger<AutomaticLegacyTransition> log):BackgroundService {
    internal record Status(string State,string Target,int Failures,DateTimeOffset? UpdatedAt,string Detail,bool Automatic,bool CanReset);
    static bool Old(string? version)=>ReleaseVersion.UpdateCompatible(version)&&Version.Parse(version!)<Version.Parse(ReleaseVersion.Current);
    static bool Current(AgentView? station)=>station is {ServiceOnline:true,Online:true}&&station.ServiceVersion==ReleaseVersion.Current&&
        station.Snapshot?.AgentVersion==ReleaseVersion.Current&&station.Updater is {State:"idle" or "completed"} u&&u.Version==ReleaseVersion.Current;
    bool Candidate(AgentView pc,BootstrapDefaults policy)=>policy.AutoLegacyMigration&&pc.ServiceOnline&&Old(pc.ServiceVersion)&&
        (pc.Snapshot?.AgentVersion==null||pc.Snapshot.AgentVersion==pc.ServiceVersion)&&pc.Club.Equals(policy.Club,StringComparison.OrdinalIgnoreCase)&&
        Releases.Allowed(pilot,pc.Id)&&!store.PcBusy(pc.Id)&&releases.Target(pc.Id)?.State is not ("downloading" or "applying")&&persistence.LegacyCandidate(pc.Id);
    StationSshTrust.Candidate? Trusted(string id,SshProfile? policy){
        using var c=db.Open();return StationSshTrust.MaintenanceTarget(c,null,id,policy,DateTimeOffset.UtcNow);
    }
    internal Status View(string id,bool owner){
        var row=ledger.View(id);var pc=store.Views().FirstOrDefault(x=>x.Id==id);var policy=bootstrap.RemoteDefaults();
        if(Current(pc)){ledger.ConfirmHealthy(pc!,DateTimeOffset.UtcNow);row=ledger.View(id);}
        var automatic=bootstrap.ReleaseDefaults()?.AutoLegacyMigration==true;
        var state=row.State;var detail=row.Detail;
        if(state=="waiting"&&Current(pc)){state="not-required";detail="Компоненты уже обновлены.";}
        else if(state=="waiting"&&!automatic){state="disabled";detail="Автоматический переход и подтверждённые повторы отключены политикой.";}
        else if(state=="waiting"&&row.Failures==0&&!persistence.LegacyCandidate(id)){state="not-required";detail="Отдельный совместимый переход не требуется.";}
        else if(state=="waiting"&&pc!=null&&policy!=null&&Candidate(pc,policy)&&Trusted(id,policy.Ssh)!=null){state="eligible";}
        return new(state,row.Target,row.Failures,row.UpdatedAt,detail,automatic,owner&&(state is "review" or "quarantined"));
    }
    internal bool Reset(string id)=>ledger.Reset(id,DateTimeOffset.UtcNow);
    protected override async Task ExecuteAsync(CancellationToken stoppingToken){
        await initialization.WaitReady(stoppingToken);
        var lastHealthyCheck=DateTimeOffset.MinValue;var lastRetryCheck=DateTimeOffset.MinValue;
        while(!stoppingToken.IsCancellationRequested){
            try{
                var now=DateTimeOffset.UtcNow;var stations=store.Views();
                if(now-lastHealthyCheck>=TimeSpan.FromSeconds(30)){foreach(var pc in stations.Where(Current))ledger.ConfirmHealthy(pc,now);lastHealthyCheck=now;}
                if(now-lastRetryCheck>=TimeSpan.FromSeconds(20)){
                    if(await deployment.Value.WaitAsync(0,stoppingToken)){try{RetryConfirmedHttps(stations,now);}finally{deployment.Value.Release();}lastRetryCheck=now;}
                }
                if(OperatingSystem.IsWindows()&&bootstrap.RemoteDefaults() is {AutoLegacyMigration:true,ReleasePublicKey:{} key} policy){
                    var next=stations.Where(pc=>Candidate(pc,policy)&&ledger.Eligible(pc.Id,now))
                        .OrderBy(pc=>ledger.View(pc.Id).UpdatedAt??DateTimeOffset.MinValue).ThenBy(pc=>pc.Id,StringComparer.Ordinal).FirstOrDefault();
                    if(next!=null&&await deployment.Value.WaitAsync(0,stoppingToken)){
                        try{await StationSshTrust.WithLegacyProbe(()=>Attempt(next,policy,key,stoppingToken),stoppingToken);}
                        finally{deployment.Value.Release();}
                    }
                }
            }catch(OperationCanceledException)when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception e){log.LogWarning("Legacy migration unavailable: {Kind}",e.GetType().Name);}
            try{await Task.Delay(TimeSpan.FromSeconds(5),stoppingToken);}catch(OperationCanceledException)when(stoppingToken.IsCancellationRequested){break;}
        }
    }
    void RetryConfirmedHttps(AgentView[] stations,DateTimeOffset now){
        if(bootstrap.ReleaseDefaults() is not {AutoLegacyMigration:true,ReleasePublicKey:{} key} policy)return;
        var byId=stations.ToDictionary(s=>s.Id,StringComparer.Ordinal);
        foreach(var target in releases.Views().Where(t=>t.Version==ReleaseVersion.Current&&t.RollbackVerified&&t.State=="rolled-back"&&t.RepairId==null)
                     .OrderBy(t=>t.Updated)){
            if(!byId.TryGetValue(target.Id,out var pc)||!pc.Club.Equals(policy.Club,StringComparison.OrdinalIgnoreCase)||
               !Releases.Allowed(pilot,pc.Id)||!pc.ServiceOnline||!Old(pc.ServiceVersion)||
               pc.ServiceLastSeen is not {} seen||seen<=target.Updated||store.PcBusy(pc.Id)||
               pc.Snapshot?.AgentVersion is {} agent&&agent!=pc.ServiceVersion)continue;
            if(!ledger.RecordHttpsRollback(target,now)||!ledger.Eligible(pc.Id,now)||target.AttemptId==null||stationRelease.VerifiedKey!=key)continue;
            if(releases.Retry([new(target.Id,target.Version,target.State,target.Updated,target.AttemptId)]))break;
        }
    }
    async Task Attempt(AgentView station,BootstrapDefaults policy,string key,CancellationToken ct){
        var id=station.Id;var now=DateTimeOffset.UtcNow;
        void Wait(string detail)=>ledger.Waiting(id,DateTimeOffset.UtcNow,detail);
        if(Trusted(id,policy.Ssh) is not {} row){Wait("Ожидается свежий доверенный SSH-вход.");return;}
        bool Identity(){
            var current=bootstrap.RemoteDefaults();var pc=store.Views().FirstOrDefault(x=>x.Id==id);
            if(!initialization.Ready||current is not {AutoLegacyMigration:true}||current.ReleasePublicKey!=key||pc==null||!Candidate(pc,current)||
               pc.ServiceVersion!=station.ServiceVersion||!SshManagement.OnLink(row.Ip))return false;
            var target=Trusted(id,current.Ssh);
            return target!=null&&target.Ip==row.Ip&&target.Machine==row.Machine&&target.HostPublicKey==row.HostPublicKey&&
                target.ServerPublicKey==row.ServerPublicKey&&target.AdminUser==row.AdminUser;
        }
        try{
            using var kit=SshUpdaterRelease.OpenLegacy(dataDir,ReleaseVersion.Current,key);
            if(kit==null){Wait("Ожидается проверенный подписанный комплект Agent, Service и Updater.");return;}
            await Task.Run(()=>UpdaterTransitionKit.VerifyMigrationArchive(kit.Archive,kit.Manifest,ct),ct);
            if(!Identity()){Wait("Станция или политика изменилась.");return;}
            var diagnostic=await SshDeployment.DiagnoseCandidate(dataDir,row,ct);
            if(diagnostic is not {Service:"running",AgentFiles:"present",ServiceFiles:"present",UpdaterVersion:{}}||
               !Old(diagnostic.UpdaterVersion)||!Identity()){Wait("Ожидается свободная станция с согласованным установленным клиентом.");return;}
            var evidence=await SshDeployment.ProbeLegacyMigration(dataDir,row,ct);
            if(evidence==null||!evidence.Valid(DateTimeOffset.UtcNow)||!Identity()||!persistence.LegacyAllowed(id,evidence.Context,evidence.History)){Wait("Ожидается подтверждение технического режима и отсутствия сеансов.");return;}
            var until=evidence.ObservedAt.AddMinutes(3);
            var permit=new LegacyTransitionPermit(id,Guid.NewGuid().ToString("N"),station.ServiceVersion!,diagnostic.UpdaterVersion!,ReleaseVersion.Current,kit.Manifest.Sha256,evidence.Context,evidence.History,until);
            bool Allowed()=>permit.Valid(DateTimeOffset.UtcNow)&&Identity()&&persistence.LegacyAllowed(id,evidence.Context,evidence.History);
            if(!permits.Begin(permit,Allowed)){Wait("Допуск изменился до начала перехода.");return;}
            try{
                if(!ledger.Begin(id,permit.Attempt,DateTimeOffset.UtcNow))return;
                var result="unknown";
                try{result=await SshDeployment.DeliverLegacyMigration(dataDir,row,permit,kit,key,Allowed,ct);}
                finally{
                    var latest=store.Views().FirstOrDefault(x=>x.Id==id);
                    if(Current(latest)&&latest!.LastSeen>now&&latest.ServiceLastSeen>now)result="completed";
                    else if(!permits.Committed(id,permit.Attempt))result=result=="unknown"?"waiting":"unknown";
                    ledger.Finish(id,permit.Attempt,result,DateTimeOffset.UtcNow);
                }
            }finally{permits.Revoke(id,permit.Attempt);}
        }catch(Exception e)when(e is InvalidDataException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException){
            ledger.Review(id,DateTimeOffset.UtcNow,"Целостность подписанного перехода не подтверждена; требуется проверка.");
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){
            Wait("Подписанный комплект или проверка станции недоступны; требуется диагностика.");
        }
    }
}
