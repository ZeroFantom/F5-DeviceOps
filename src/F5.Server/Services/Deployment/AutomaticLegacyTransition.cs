using F5.Shared;

internal sealed class DeploymentOperationGate { internal readonly SemaphoreSlim Value=new(1,1); }

/// <summary>Один контролируемый переход за раз, только уже доверенная старая станция в настроенном клубе.</summary>
internal sealed class AutomaticLegacyTransition(Database db,Store store,BootstrapEnrollment bootstrap,Releases releases,
    ReleasePersistenceGate persistence,LegacyTransitionAuthorizations permits,LegacyTransitionLedger ledger,DeploymentOperationGate deployment,
    InitializationGate initialization,BundledStationRelease stationRelease,HardwareStore hardware,string dataDir,string? pilot,ILogger<AutomaticLegacyTransition> log):BackgroundService {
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
    /// <summary>Читает состояние без подтверждения обновления. Снятие карантина по свежим отчётам выполняет фоновая проверка.</summary>
    internal Status View(string id,bool owner){
        var row=ledger.View(id);var pc=store.Views().FirstOrDefault(x=>x.Id==id);var policy=bootstrap.RemoteDefaults();
        var releasePolicy=bootstrap.ReleaseDefaults();var automatic=releasePolicy?.AutoLegacyMigration==true;
        var state=row.State;var detail=row.Detail;
        // Waiting() preserves a confirmed rollback. Re-evaluate the current blocker without resetting its counter.
        if(state is "waiting" or "failed"){
            if(Current(pc)){state="not-required";detail="Компоненты уже обновлены.";}
            else if(bootstrap.LegacyAutoChoice()==false){state="disabled";detail="Автоматический переход и подтверждённые повторы отключены политикой.";}
            else if(pc?.ServiceOnline!=true)detail="Ожидается подключение Service и свежая телеметрия станции.";
            else if(!Old(pc.ServiceVersion)){
                if(pc.ServiceVersion==ReleaseVersion.Current){state="not-required";detail="Service уже актуален. Сверьте остальные компоненты на вкладке «Версии на ПК».";}
                else detail="Не подтверждена совместимая старая версия Service.";
            }
            else if(pc.Snapshot?.AgentVersion is {} agent&&agent!=pc.ServiceVersion)detail="Версии Agent и Service различаются; совместимый переход ожидает проверки компонентов.";
            else{
                var report=persistence.LegacyReadiness(id);
                if(report.NotRequired){state="not-required";detail=report.Detail;}
                else if(!report.Candidate)detail=report.Detail;
                else if(releasePolicy==null)detail="Не настроена политика клуба или доверенный ключ выпуска.";
                else if(policy==null)detail="Ожидается готовая политика SSH клуба и соответствующий ключ сервера.";
                else if(!pc.Club.Equals(policy.Club,StringComparison.OrdinalIgnoreCase))detail="Станция не относится к настроенному клубу.";
                else if(!Releases.Allowed(pilot,id))detail="Совместимый переход ограничен пилотной станцией.";
                else if(pc.Jobs.Any(j=>j.Kind==MaintenanceJobs.PreparationRecheck&&j.State is "queued" or "delivered"))detail="Ожидается результат перепроверки SSH на самой станции. Это не установка обновления.";
                else if(store.PcBusy(id))detail="Ожидается завершение активного задания станции.";
                else if(releases.Target(id)?.State is "downloading" or "applying")detail="Станция уже получает или применяет обычное обновление.";
                else if(Trusted(id,policy.Ssh) is not {} trusted){
                    var now=DateTimeOffset.UtcNow;
                    if(LegacyTransitionDiagnostics.SshIssue(db,id,policy.Ssh,now) is {} issue)detail=issue;
                    else if(!policy.AutoRefreshSshLogin)detail="Автоматическая проверка SSH-входа отключена. Проверьте вход в «Оборудование → Подготовка».";
                    else if(StationSshTrust.LegacyPreparationDue(db,id,policy.Ssh,now,LegacyPreparationRefresh.Interval(id))){
                        var sample=hardware.ReadRecommendationInput(pc,now).Latest;
                        detail=sample?.Sample.PreparationSupported!=true||sample.At>now.AddMinutes(1)||now-sample.At>TimeSpan.FromMinutes(3)
                            ?"Ожидается свежая телеметрия подготовки с поддержкой перепроверки SSH."
                            :LegacyPreparationRefresh.Cooldown(pc.Jobs,id,now)?"Ожидается автоматическая локальная перепроверка SSH-отчёта старой службы. Передача ещё не началась."
                            :"Перепроверка SSH-отчёта уже запрашивалась. Ожидается свежий отчёт или следующая проверка после паузы.";
                    }else detail="Ожидается свежий доверенный SSH-вход и свежий отчёт станции.";
                }
                else if(!LegacyTransitionDiagnostics.RecentWait(row.UpdatedAt,trusted.LastProbe,DateTimeOffset.UtcNow)){
                    if(row.UpdatedAt==null&&Candidate(pc,policy))state="eligible";
                    detail="Ожидается независимая проверка технического режима и подписанного комплекта. Передача ещё не началась.";
                }
            }
        }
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
                    if(await deployment.Value.WaitAsync(0,stoppingToken)){
                        try{
                            // One local read-only preparation job per pass; no SSH on an expired report.
                            // It uses the old client's authenticated Service and existing receipt path.
                            // This is separate from all migration/download admission predicates.
                            var queued=false;
                            if(policy.AutoRefreshSshLogin){
                                foreach(var pc in stations.Where(pc=>Candidate(pc,policy)&&ledger.View(pc.Id).State is "waiting" or "failed")
                                    .OrderBy(pc=>LegacyPreparationRefresh.LastJob(pc.Jobs)?.Updated??LegacyPreparationRefresh.LastJob(pc.Jobs)?.Created??DateTimeOffset.MinValue).ThenBy(pc=>pc.Id,StringComparer.Ordinal)){
                                    if(!LegacyPreparationRefresh.Cooldown(pc.Jobs,pc.Id,now)||
                                       !StationSshTrust.LegacyPreparationDue(db,pc.Id,policy.Ssh,now,LegacyPreparationRefresh.Interval(pc.Id)))continue;
                                    var latest=hardware.ReadRecommendationInput(pc,now).Latest;
                                    var supported=latest?.Sample.PreparationSupported==true&&latest.At<=now.AddMinutes(1)&&now-latest.At<=TimeSpan.FromMinutes(3);
                                    var current=bootstrap.RemoteDefaults();
                                    if(current is {AutoLegacyMigration:true,AutoRefreshSshLogin:true}&&current.ReleasePublicKey==key&&
                                       LegacyPreparationRefresh.TryQueue(db,store,pc,current,now,supported,Candidate(pc,current))){queued=true;break;}
                                }
                            }
                            if(!queued){
                                var next=stations.Where(pc=>Candidate(pc,policy)&&ledger.Eligible(pc.Id,now))
                                    .OrderBy(pc=>ledger.View(pc.Id).UpdatedAt??DateTimeOffset.MinValue).ThenBy(pc=>pc.Id,StringComparer.Ordinal).FirstOrDefault();
                                if(next!=null)await StationSshTrust.WithLegacyProbe(()=>Attempt(next,policy,key,stoppingToken),stoppingToken);
                            }
                        }finally{deployment.Value.Release();}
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
               !Old(diagnostic.UpdaterVersion)){Wait(LegacyTransitionDiagnostics.ComponentIssue(diagnostic));return;}
            if(!Identity()){Wait("Станция или политика изменилась во время диагностики компонентов.");return;}
            var evidence=await SshDeployment.ProbeLegacyMigration(dataDir,row,ct);
            if(evidence==null){Wait(LegacyTransitionDiagnostics.PreflightIssue(diagnostic));return;}
            if(!evidence.Valid(DateTimeOffset.UtcNow)){Wait("Подтверждение технического режима утратило актуальность. Нужна повторная проверка.");return;}
            if(!Identity()){Wait("Станция или политика изменилась во время проверки технического режима.");return;}
            if(!persistence.LegacyAllowed(id,evidence.Context,evidence.History)){
                Wait("Сервер не подтвердил допуск записи. Сверьте сведения о загрузке Windows, томах и UWF в разделе совместимости.");return;
            }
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
