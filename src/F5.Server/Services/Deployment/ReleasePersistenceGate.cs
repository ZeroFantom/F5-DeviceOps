using F5.Shared;

/// <summary>Отдельный допуск сохранности обновления. Не считает пассивную историю измеренной разморозкой отдельных томов.</summary>
internal sealed class ReleasePersistenceGate(Store store,ClubCompatibilityMonitor monitor,ClubCompatibilityPolicy policies,Releases releases,TimeProvider? clock=null,LegacyTransitionLedger? legacyLedger=null)
{
    readonly TimeProvider time=clock??TimeProvider.System;
    readonly object gate=new();
    readonly Dictionary<string,Observation> observed=new(StringComparer.Ordinal);
    internal sealed record RequestContext(UpdatePersistenceContext Context,bool NoUser,string? Attempt,bool HistoryAware=false,UwfHistoryEvidence? History=null);
    internal sealed record Observation(string Version,string Attempt,UpdatePersistenceContext Context,DateTimeOffset At,bool HistoryAware=false,UwfHistoryEvidence? History=null);
    internal sealed record Approval(string Version,string Attempt,UpdatePersistenceContext Context,long Revision,DateTimeOffset Until,string Actor);
    internal sealed record ConfirmRequest(string Version,string Attempt,UpdatePersistenceContext Context,long Revision,bool Confirm);
    internal sealed record Decision(bool Allowed,string State,string Reason,DateTimeOffset? Until=null,bool Manual=false,bool EventCorroborated=false);
    internal sealed record View(Decision Decision,Observation? Observation,Approval? Approval,long Revision,SshPersistenceEvidence.Observation? Ssh=null);
    const int WindowMinutes=5;
    static bool Active(ReleaseTarget? t)=>t is {State:"queued" or "waiting" or "downloading" or "applying"};
    static string? Attempt(ReleaseTarget? t)=>t?.AttemptId??t?.RepairId;
    static bool Canonical(string? id)=>Guid.TryParseExact(id,"N",out var value)&&value!=Guid.Empty&&value.ToString("N")==id;
    internal static RequestContext? Parse(string? boot,string? volumes,string? session,string? attempt,bool aware=false,string? history=null)
    {
        if(!Canonical(boot)||volumes is not {Length:>0 and <=48}||session is not ("clear" or "unknown")||
           attempt!=null&&!Canonical(attempt))return null;
        var context=new UpdatePersistenceContext(boot!,volumes.Split(','));
        return context.Valid()?new(context,session=="clear",attempt,aware,UwfHistoryEvidence.Parse(history,context,DateTimeOffset.UtcNow)):null;
    }
    static bool Complete(StationCompatibilityObservation? report,DateTimeOffset now)=>StationCompatibility.Fresh(report,now)&&report!.ServiceScanComplete;
    internal static bool Ordinary(string mode,StationCompatibilityObservation? report,DateTimeOffset now)=>mode=="ordinary"&&
        Complete(report,now)&&report!.Products.Length==0&&report.UwfCurrent!=true&&report.UwfNext!=true&&report.UwfHistory?.Blocks()!=true;
    static bool TechnicalPossible(string mode,StationCompatibilityObservation? report,DateTimeOffset now)=>
        mode!="diskless"&&Complete(report,now)&&report!.Products is {Length:1}&&report.Products[0].Product=="langame"&&
        report.UwfCurrent!=true&&report.UwfNext!=true&&report.UwfHistory?.Blocks()!=true&&report.UpdateContext is { } context&&context.Valid();
    static bool Corroborated(StationCompatibilityObservation report,RequestContext request,DateTimeOffset now){
        // Protected or unknown stations never use the legacy manual route.
        var a=report.UwfHistory;var b=request.History;
        return report.UwfHistorySupported&&request.HistoryAware&&a is {State:"likely-unprotected"}&&
            b is {State:"likely-unprotected"}&&a.Valid(request.Context,now)&&b.Valid(request.Context,now)&&
            a.BootAt?.ToUnixTimeMilliseconds()==b.BootAt?.ToUnixTimeMilliseconds()&&
            a.TransitionAt?.ToUnixTimeMilliseconds()==b.TransitionAt?.ToUnixTimeMilliseconds();
    }
    (ClubCompatibilityPolicy.Policy Policy,StationCompatibilityObservation? Report,DateTimeOffset Now) Inputs(string id)
    {
        var now=time.GetUtcNow();
        return (policies.Read(id).Policy,store.PcServiceOnline(id)?monitor.Latest(id,now):null,now);
    }
    bool BootBlocked(string id,UpdatePersistenceContext? context)=>monitor.BootBlocked(id,context);
    void BlockBoot(string id,UpdatePersistenceContext? context)=>monitor.BlockBoot(id,context);
    bool SshBlocked(string id,StationCompatibilityObservation? report,DateTimeOffset now){
        var ssh=SshPersistenceEvidence.Read(id,now);
        if(ssh==null)return false;
        if(report?.UwfHistory is {BootAt: {} b} history&&report.UpdateContext is {} ctx&&history.Valid(ctx,now)){
            if(!SshPersistenceEvidence.Conflicts(ssh,b,history.ObservedAt,now))return false;
            BlockBoot(id,ctx);return true;
        }
        return SshPersistenceEvidence.Protective(ssh);
    }
    /// <summary>Called after a pinned login is accepted; bind a fresh contradiction immediately to the independently observed local boot.</summary>
    internal void ObserveSsh(string id){
        var (_,r,n)=Inputs(id);
        lock(gate){if(SshBlocked(id,r,n))observed.Remove(id);}
    }
    internal bool OrdinaryAllowed(string id){
        var (p,r,n)=Inputs(id);
        lock(gate){return legacyLedger?.Blocked(id)!=true&&!SshBlocked(id,r,n)&&!BootBlocked(id,r?.UpdateContext)&&Ordinary(p.Mode,r,n);}
    }
    // Legacy compatibility lane is isolated from ordinary HTTPS/self-update gates.
    // It may only consider a known old LANGAME service; positive independent
    // SSH/local proof is still required before any station write.
    internal bool LegacyCandidate(string id){
        var (p,r,n)=Inputs(id);
        lock(gate){return p.Mode!="diskless"&&Complete(r,n)&&r!.Products is [{Product:"langame"}]&&
            !r.UwfHistorySupported&&r.UwfCurrent!=true&&r.UwfNext!=true&&r.UwfHistory?.Blocks()!=true;}
    }
    // Presentation only; never used to grant package bytes or a transition permit.
    internal record LegacyReportStatus(bool Candidate,bool NotRequired,string Detail);
    internal LegacyReportStatus LegacyReadiness(string id){
        var (p,r,n)=Inputs(id);
        if(p.Mode=="diskless")return new(false,false,"Бездисковая станция: автоматический совместимый переход недоступен.");
        if(!Complete(r,n))return new(false,false,"Ожидается свежий полный отчёт Service о совместимости (не старше 3 минут).");
        if(r!.UwfCurrent==true||r.UwfNext==true||r.UwfHistory?.Blocks()==true)
            return new(false,false,"Есть признак защиты записи, ожидающего перехода или противоречия. Передача запрещена.");
        if(Ordinary(p.Mode,r,n))return new(false,true,"Подтверждена обычная конфигурация. Отдельный переход LANGAME не требуется; обычное HTTPS-обновление проверяется отдельно.");
        if(r.Products is not [{Product:"langame"}])return new(false,false,"Не подтверждена конфигурация только LANGAME. Проверьте раздел совместимости станции.");
        if(r.UwfHistorySupported)return new(false,true,"Service уже поддерживает историю UWF. Допуск обычного обновления проверяется отдельно.");
        return new(true,false,"Старый Service LANGAME: требуется независимая проверка SSH, загрузки Windows, томов и отсутствия интерактивных сеансов.");
    }
    internal void RecordLegacyNegative(string id,UpdatePersistenceContext context,UwfHistoryEvidence history){
        if(!history.Blocks()||!history.Valid(context,time.GetUtcNow()))return;
        lock(gate){BlockBoot(id,context);observed.Remove(id);}
    }
    internal bool LegacyAllowed(string id,UpdatePersistenceContext context,UwfHistoryEvidence history){
        var (p,r,n)=Inputs(id);
        lock(gate){
            if(p.Mode=="diskless"||!Complete(r,n)||r!.Products is not [{Product:"langame"}]||
               r.UwfHistorySupported||r.UwfCurrent==true||r.UwfNext==true||r.UwfHistory?.Blocks()==true||
               history is not {State:"likely-unprotected"}||!history.Valid(context,n)||BootBlocked(id,context))return false;
            if(r.UpdateContext is {} actual&&!actual.Matches(context))return false;
            if(SshPersistenceEvidence.Conflicts(SshPersistenceEvidence.Read(id,n),history.BootAt,history.ObservedAt,n)){
                BlockBoot(id,context);return false;
            }
            return true;
        }
    }
    static Decision Wait(string state,string reason)=>new(false,state,reason);
    static Decision Unknown()=>Wait("unknown","Не подтверждена сохранность записи. Проверьте конфигурацию диска и свежий отчёт Service.");
    static Decision Tech()=>Wait("waiting-evidence","Ожидается свежая сверка истории UWF, загрузки Windows, томов, попытки и отсутствия интерактивного сеанса.");
    static Decision Frozen()=>Wait("reported-frozen","Есть признак включённой защиты записи; загрузка запрещена. Текущее состояние томов автоматически не определяется.");
    void Prune(DateTimeOffset now)
    {
        foreach(var id in observed.Where(x=>x.Value.At<now.AddMinutes(-3)).Select(x=>x.Key).ToArray())observed.Remove(id);
    }
    static bool Same(Observation value,ReleaseTarget target,RequestContext request)=>
        value.Version==target.Version&&value.Attempt==Attempt(target)&&value.Context.Matches(request.Context)&&value.HistoryAware==request.HistoryAware;
    Decision CheckCore(string id,ClubCompatibilityPolicy.Policy policy,StationCompatibilityObservation? report,DateTimeOffset now,
        ReleaseTarget? target,RequestContext? request,bool record,bool requireAttempt,bool self)
    {
        if(legacyLedger?.Blocked(id)==true)return Wait("legacy-transition-review","Автоматическое обновление приостановлено: требуется проверка результата перехода или подписанный ZIP.");
        // Ordinary is an explicit declaration plus fresh complete absence of known club
        // protection indicators; null UWF fields by themselves never authorize anything.
        if(report?.UwfHistory?.Blocks()==true||request?.History?.Blocks()==true||report?.UwfCurrent==true||report?.UwfNext==true){
            if(report?.UwfHistory?.Blocks()==true||report?.UwfCurrent==true||report?.UwfNext==true)BlockBoot(id,report?.UpdateContext);
            if(request?.History?.Blocks()==true)BlockBoot(id,request.Context);
            observed.Remove(id);
            return Wait("event-protection-warning","Журнал Windows указывает на вероятную защиту, ожидающий переход или противоречие. Допуск отозван.");
        }
        if(SshBlocked(id,report,now)){observed.Remove(id);return Wait("event-protection-warning","Свежая дополнительная SSH-проверка противоречит локальному отчёту. Допуск отозван.");}
        if(BootBlocked(id,report?.UpdateContext??request?.Context)||request!=null&&BootBlocked(id,request.Context)){observed.Remove(id);return Wait("event-protection-warning","Защитное или противоречивое событие уже наблюдалось в этой загрузке Windows. Ожидается новая достоверная загрузка.");}
        if(Ordinary(policy.Mode,report,now)){observed.Remove(id);return new(true,"ordinary-declared","Подтверждена обычная конфигурация без обнаруженных признаков клубной защиты.");}
        if(policy.Mode=="diskless"){observed.Remove(id);return Wait("diskless","Бездисковая станция: автоматическое обновление не допускается.");}
        if(!Complete(report,now)){observed.Remove(id);return Unknown();}
        if(report!.UwfCurrent==true){observed.Remove(id);return Frozen();}
        if(report.Products is [{Product:"langame"}] && !report.UwfHistorySupported){
            observed.Remove(id);
            return Wait("service-history-unsupported","Служба этой станции не передаёт историю UWF. Обычная HTTPS-выдача запрещена. Проверьте состояние отдельного совместимого перехода через доверенный SSH. При отсутствии допуска остаётся локальный подписанный комплект клуба в подтверждённом техническом режиме.");
        }
        if(report.Products.Length==0 && policy.Mode=="unknown"){
            observed.Remove(id);
            return Wait("disk-policy-unknown","Режим диска не задан. Проверьте конфигурацию станции и укажите фактический режим в разделе совместимости.");
        }
        if(!TechnicalPossible(policy.Mode,report,now)){observed.Remove(id);return Unknown();}
        if(self)return Wait("protected-updater","Самообновление Updater на защищённой или неопределённой станции отложено. Используйте проверенный подписанный комплект в подтверждённом техническом режиме LANGAME.");
        if(!Active(target)||!Canonical(Attempt(target))||request==null||!request.NoUser||!report.UpdateContext!.Matches(request.Context)||
           requireAttempt&&request.Attempt!=Attempt(target)||request.Attempt!=null&&request.Attempt!=Attempt(target)){
            observed.Remove(id);
            return Wait("waiting-evidence","Требуется новый Updater, совпадающий идентификатор загрузки Windows и тома, подтверждённое отсутствие интерактивного сеанса и актуальное назначение.");
        }
        if(!Corroborated(report!,request,now)){
            observed.Remove(id);
            return Wait("event-history-unconfirmed","Свежая история UWF не подтверждена на Service и Updater. Для защищённой станции загрузка запрещена.");
        }
        var active=target!;
        // Initial metadata may expose the assignment ID; it cannot grant access to bytes.
        if(!requireAttempt&&request.Attempt==null)return new(true,"event-advisory-metadata","Вероятное отключение по журналу; требуется сверка точной попытки.");
        if(record){
            if(observed.Count>=10000&&!observed.ContainsKey(id))return Unknown();
            observed[id]=new(active.Version,Attempt(active)!,request.Context,now,request.HistoryAware,request.History);
        }
        if(!observed.TryGetValue(id,out var seen)||!Same(seen,active,request)||seen.At<now.AddMinutes(-3))return Tech();
        return new(true,"event-corroborated-window","Вероятное отключение UWF по двум свежим наблюдениям. Сохранность каждого тома не измерена.",seen.At.AddMinutes(WindowMinutes),EventCorroborated:true);
    }

    internal Decision Check(string id,ReleaseTarget? target,RequestContext? request,bool record=false,bool requireAttempt=false,bool self=false)
    {
        var (p,r,n)=Inputs(id);
        lock(gate){Prune(n);return CheckCore(id,p,r,n,target,request,record,requireAttempt,self);}
    }
    internal View Read(string id)
    {
        var target=releases.ObservedTarget(id);var (p,r,n)=Inputs(id);
        lock(gate){
            Prune(n);
            // Show the currently stored observation, not an invented live session assertion.
            var seen=observed.GetValueOrDefault(id);
            var request=seen==null?null:new RequestContext(seen.Context,true,seen.Attempt,seen.HistoryAware,seen.History);
            var decision=CheckCore(id,p,r,n,target,request,false,true,false);
            return new(decision,observed.GetValueOrDefault(id),null,p.Revision,SshPersistenceEvidence.Read(id,n));
        }
    }
    // Legacy endpoint remains documented but cannot override missing or contradictory history.
    internal Approval? Confirm(string id,ConfirmRequest request,string actor)=>null;
    internal void Revoke(string id){lock(gate){observed.Remove(id);}}
    sealed class TestClock(DateTimeOffset now):TimeProvider { internal DateTimeOffset Now=now;public override DateTimeOffset GetUtcNow()=>Now; }
    // Policy tests are synthetic. No station is thawed, probed or rebooted.
    internal static void SelfTest()
    {
        UpdatePersistenceContext.SelfTest();
        UwfHistoryRules.SelfTest();
        var now=DateTimeOffset.UtcNow;var boot=new UpdatePersistenceContext(Guid.NewGuid().ToString("N"),["C:","E:"]);
        var plain=new StationCompatibilityObservation(now,true,[],null,null,UpdateContext:boot);
        var langame=plain with{Products=[new("langame",true)]};
        if(!Ordinary("ordinary",plain,now)||Ordinary("unknown",plain,now)||Ordinary("ordinary",langame,now)||
           Ordinary("ordinary",plain with{ObservedAt=now.AddMinutes(-4)},now)||Ordinary("ordinary",plain with{UwfCurrent=true,UwfNext=true},now)||
           TechnicalPossible("diskless",langame,now)||!TechnicalPossible("frozen",langame,now)||
           TechnicalPossible("ordinary",langame with{UpdateContext=null},now)||
           TechnicalPossible("ordinary",langame with{ServiceScanComplete=false},now)||
           Parse(boot.BootId,"C:,E:","clear",null)==null||Parse(boot.BootId,"C:,C:","clear",null)!=null||
           Parse(boot.BootId,"C:\\Games","clear",null)!=null)
            throw new InvalidOperationException("Release persistence admission");
        var root=Path.Combine(Path.GetTempPath(),"f5-persistence-"+Guid.NewGuid().ToString("N"));
        try{
            var fake=new TestClock(now);var db=new Database(root);var store=new Store(db);
            store.ConfigureClub("LAB");var id=store.CreateBatch([new("SYNTHETIC","SYNTHETIC","LAB")])[0].Id;
            store.Poll(id,null,true,new(ReleaseVersion.Current));
            var monitor=new ClubCompatibilityMonitor(db);var policies=new ClubCompatibilityPolicy(db,fake);var releases=new Releases(root);
            var folder=Path.Combine(root,"releases",ReleaseVersion.Current);Directory.CreateDirectory(folder);
            foreach(var name in new[]{"manifest.json","manifest.sig","bundle.zip"})File.WriteAllText(Path.Combine(folder,name),"fixture");
            releases.Assign(ReleaseVersion.Current,[id]);
            var target=releases.Target(id)!;var request=new RequestContext(boot,true,target.AttemptId);
            var service=new ReleasePersistenceGate(store,monitor,policies,releases,fake);
            void Require(bool good,string step){if(!good)throw new InvalidOperationException("Persistence "+step);}
            void Report(StationCompatibilityObservation sample){
                fake.Now=fake.Now.AddSeconds(1);monitor.Observe(id,sample with{ObservedAt=fake.Now},fake.Now);
            }
            Require(!service.Check(id,target,request,true,true).Allowed,"default blocked");
            Require(service.LegacyReadiness(id) is {Candidate:false,NotRequired:false},"missing old report visible as wait");
            Report(plain);
            Require(service.Check(id,target,request,true,true) is {Allowed:false,State:"disk-policy-unknown"},"unconfirmed disk policy explained");
            Require(policies.Set(id,new(0,"ordinary",true))!=null,"ordinary declaration");
            Require(service.Check(id,target,null).Allowed&&service.OrdinaryAllowed(id),"legacy ordinary allowed");
            Require(service.LegacyReadiness(id) is {Candidate:false,NotRequired:true},"confirmed ordinary not required");
            Report(langame);
            Require(service.Check(id,target,null).State=="service-history-unsupported"&&!service.OrdinaryAllowed(id),"LANGAME legacy Service identified");
            Require(service.LegacyReadiness(id) is {Candidate:true,NotRequired:false},"known old LANGAME needs separate proof");
            fake.Now=fake.Now.AddMinutes(4);
            Require(!service.LegacyCandidate(id)&&service.LegacyReadiness(id) is {Candidate:false,NotRequired:false},"expired report is waiting, not not-required");
            Report(langame with{UpdateContext=null});
            Require(service.Read(id).Decision is {Allowed:false,State:"service-history-unsupported"},"legacy Service without boot context visible in panel");
            Require(!service.Check(id,target,request,true,true,self:true).Allowed,"self update protected");
            Require(!service.Check(id,target,request,true,true).Allowed,"legacy protected denied");
            var confirm=new ConfirmRequest(target.Version,target.AttemptId!,boot,1,true);
            Require(service.Confirm(id,confirm,"fixture")==null,"manual override removed");
            var eventAt=fake.Now.AddSeconds(-120);
            UwfHistoryEvidence History(UpdatePersistenceContext ctx,string state="likely-unprotected")=>
                state=="unknown"?new(state,ctx.BootId,fake.Now):new(state,ctx.BootId,fake.Now,eventAt.AddSeconds(47),state=="transition-pending"?fake.Now:eventAt);
            var history=History(boot);
            Report(langame with{UwfHistorySupported=true,UwfHistory=history});
            Require(!service.Check(id,target,request,true,true).Allowed,"event-aware Service rejects legacy Updater");
            var aware=request with{HistoryAware=true,History=history};
            Require(!service.Check(id,target,aware with{History=null},true,true).Allowed,"missing Updater history");
            Require(!service.Check(id,target,aware with{Context=boot with{Volumes=["C:"]}},true,true).Allowed,"volume mismatch");
            Require(!service.Check(id,target,aware with{Attempt=null},false,true).Allowed,"exact attempt mandatory");
            Require(service.Check(id,target,aware with{Attempt=null},true,false).State=="event-advisory-metadata","metadata only");
            Require(!service.Check(id,target,aware,false,true).Allowed,"metadata cannot grant bytes");
            Require(service.Check(id,target,aware,true,true) is {Allowed:true,EventCorroborated:true,Manual:false},"automatic exact fresh corroboration");
            Require(service.Check(id,target,aware,false,true).Allowed,"associated artifact");
            Require(!service.Check(id,target,aware with{NoUser=false},true,true).Allowed,"session appeared");
            Require(!service.Check(id,target,aware,false,true).Allowed,"session invalidates");
            Require(service.Check(id,target,aware,true,true).Allowed,"fresh independent recheck");
            releases.Assign(ReleaseVersion.Current,[id]);
            var next=releases.Target(id)!;
            Require(next.AttemptId!=target.AttemptId&&!service.Check(id,next,aware,true,true).Allowed,"retry invalidates");
            var nextRequest=aware with{Attempt=next.AttemptId};
            Require(!service.Check(id,next,nextRequest,false,true).Allowed,"retry requires independent request");
            Require(service.Check(id,next,nextRequest,true,true).Allowed,"fresh retry evidence");
            var protective=History(boot,"transition-pending");
            Require(!service.Check(id,next,nextRequest with{History=protective},true,true).Allowed,"pending protection revokes");
            Require(!service.Check(id,next,nextRequest,true,true).Allowed,"same-boot stale positive cannot regrant");
            monitor=new ClubCompatibilityMonitor(new Database(root));
            service=new ReleasePersistenceGate(store,monitor,policies,releases,fake);
            Report(langame with{UpdateContext=boot,UwfHistorySupported=true,UwfHistory=History(boot)});
            Require(!service.Check(id,next,nextRequest,true,true).Allowed,"negative request latch survives monitor and gate restart");
            var differentBoot=boot with{BootId=Guid.NewGuid().ToString("N")};
            Report(langame with{UpdateContext=differentBoot,UwfHistorySupported=true,UwfHistory=History(differentBoot,"unknown")});
            Require(!service.Check(id,next,nextRequest,true,true).Allowed,"reboot invalidates old request");
            var newRequest=nextRequest with{Context=differentBoot,History=History(differentBoot)};
            Require(!service.Check(id,next,newRequest,true,true).Allowed,"new boot has no positive authority");
            Report(langame with{UpdateContext=differentBoot,UwfHistorySupported=true,UwfHistory=newRequest.History});
            Require(service.Check(id,next,newRequest,true,true).Allowed,"fresh corroborated new boot");
            fake.Now=fake.Now.AddMinutes(6);
            Require(!service.Check(id,next,newRequest,true,true).Allowed,"stale expired");
            Report(plain with{UpdateContext=differentBoot,UwfHistorySupported=true,UwfHistory=History(differentBoot,"unknown")});
            Require(service.Check(id,next,newRequest with{History=null},true,true).Allowed,"ordinary absent UWF channel allowed");
            Report(plain with{UpdateContext=differentBoot,UwfHistorySupported=true,UwfHistory=History(differentBoot,"transition-pending")});
            Require(!service.Check(id,next,newRequest,true,true).Allowed,"ordinary positive protective warning overrides declaration");
            var sshBoot=boot with{BootId=Guid.NewGuid().ToString("N")};
            var sshHistory=new UwfHistoryEvidence("likely-unprotected",sshBoot.BootId,fake.Now,fake.Now.AddSeconds(-30),fake.Now.AddSeconds(-60));
            Report(langame with{UpdateContext=sshBoot,UwfHistorySupported=true,UwfHistory=sshHistory});
            var sshRequest=nextRequest with{Context=sshBoot,History=sshHistory};
            var optional=new SshPersistenceEvidence.Observation("likely-unprotected",fake.Now,sshHistory.BootAt,sshHistory.TransitionAt);
            SshPersistenceEvidence.Record(id,optional,fake.Now);
            Require(!service.Check(id,next,sshRequest with{History=null},true,true).Allowed,"positive SSH cannot replace Updater evidence");
            Require(service.Check(id,next,sshRequest,true,true).Allowed,"matching optional SSH not required to grant");
            fake.Now=fake.Now.AddSeconds(1);
            SshPersistenceEvidence.Record(id,optional with{State="conflict",ObservedAt=fake.Now},fake.Now);
            service.ObserveSsh(id);
            Require(service.Check(id,next,sshRequest,true,true) is {Allowed:false,State:"event-protection-warning"},"fresh SSH contradiction revokes");
            fake.Now=fake.Now.AddMinutes(4);
            var freshAgain=sshHistory with{ObservedAt=fake.Now};
            Report(langame with{UpdateContext=sshBoot,UwfHistorySupported=true,UwfHistory=freshAgain});
            Require(!service.Check(id,next,sshRequest with{History=freshAgain},true,true).Allowed,"expired SSH conflict cannot regrant same boot");
            monitor=new ClubCompatibilityMonitor(new Database(root));
            service=new ReleasePersistenceGate(store,monitor,policies,releases,fake);
            Report(langame with{UpdateContext=sshBoot,UwfHistorySupported=true,UwfHistory=freshAgain});
            Require(!service.Check(id,next,sshRequest with{History=freshAgain},true,true).Allowed,"SSH conflict durable after monitor and gate restart");
            var newerBoot=sshBoot with{BootId=Guid.NewGuid().ToString("N")};
            var newerHistory=new UwfHistoryEvidence("likely-unprotected",newerBoot.BootId,fake.Now,fake.Now.AddSeconds(-20),fake.Now.AddSeconds(-50));
            var newerRequest=sshRequest with{Context=newerBoot,History=newerHistory};
            Report(langame with{UpdateContext=newerBoot,UwfHistorySupported=true,UwfHistory=newerHistory});
            Require(service.Check(id,next,newerRequest,true,true).Allowed,"new independent boot not blocked by previous SSH contradiction");

        }finally{try{Directory.Delete(root,true);}catch{}}
        Console.WriteLine("PASS: release persistence policy, boot/volume context, ordinary/unknown/protected admission");
    }
}
