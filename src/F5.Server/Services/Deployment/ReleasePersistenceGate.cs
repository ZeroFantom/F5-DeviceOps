using F5.Shared;

/// <summary>Отдельный допуск сохранности обновления. Не считает активность, отсутствие службы или заявление администратора измеренной разморозкой.</summary>
internal sealed class ReleasePersistenceGate(Store store,ClubCompatibilityMonitor monitor,ClubCompatibilityPolicy policies,Releases releases,TimeProvider? clock=null)
{
    readonly TimeProvider time=clock??TimeProvider.System;
    readonly object gate=new();
    readonly Dictionary<string,Observation> observed=new(StringComparer.Ordinal);
    readonly Dictionary<string,Approval> approvals=new(StringComparer.Ordinal);
    internal sealed record RequestContext(UpdatePersistenceContext Context,bool NoUser,string? Attempt);
    internal sealed record Observation(string Version,string Attempt,UpdatePersistenceContext Context,DateTimeOffset At);
    internal sealed record Approval(string Version,string Attempt,UpdatePersistenceContext Context,long Revision,DateTimeOffset Until,string Actor);
    internal sealed record ConfirmRequest(string Version,string Attempt,UpdatePersistenceContext Context,long Revision,bool Confirm);
    internal sealed record Decision(bool Allowed,string State,string Reason,DateTimeOffset? Until=null,bool Manual=false);
    internal sealed record View(Decision Decision,Observation? Observation,Approval? Approval,long Revision);
    const int ApprovalMinutes=5;
    static bool Active(ReleaseTarget? t)=>t is {State:"queued" or "waiting" or "downloading" or "applying"};
    static string? Attempt(ReleaseTarget? t)=>t?.AttemptId??t?.RepairId;
    static bool Canonical(string? id)=>Guid.TryParseExact(id,"N",out var value)&&value!=Guid.Empty&&value.ToString("N")==id;
    internal static RequestContext? Parse(string? boot,string? volumes,string? session,string? attempt)
    {
        if(!Canonical(boot)||volumes is not {Length:>0 and <=48}||session is not ("clear" or "unknown")||
           attempt!=null&&!Canonical(attempt))return null;
        var context=new UpdatePersistenceContext(boot!,volumes.Split(','));
        return context.Valid()?new(context,session=="clear",attempt):null;
    }
    static bool Complete(StationCompatibilityObservation? report,DateTimeOffset now)=>StationCompatibility.Fresh(report,now)&&report!.ServiceScanComplete;
    internal static bool Ordinary(string mode,StationCompatibilityObservation? report,DateTimeOffset now)=>mode=="ordinary"&&
        Complete(report,now)&&report!.Products.Length==0&&report.UwfCurrent!=true&&report.UwfNext!=true;
    static bool TechnicalPossible(string mode,StationCompatibilityObservation? report,DateTimeOffset now)=>
        mode!="diskless"&&Complete(report,now)&&report!.Products is {Length:1}&&report.Products[0].Product=="langame"&&
        report.UwfCurrent!=true&&report.UpdateContext is { } context&&context.Valid();
    (ClubCompatibilityPolicy.Policy Policy,StationCompatibilityObservation? Report,DateTimeOffset Now) Inputs(string id)
    {
        var now=time.GetUtcNow();
        return (policies.Read(id).Policy,store.PcServiceOnline(id)?monitor.Latest(id,now):null,now);
    }
    internal bool OrdinaryAllowed(string id){var (p,r,n)=Inputs(id);return Ordinary(p.Mode,r,n);}
    static Decision Wait(string state,string reason)=>new(false,state,reason);
    static Decision Unknown()=>Wait("unknown","Не подтверждена сохранность записи. Проверьте конфигурацию диска и свежий отчёт Service.");
    static Decision Tech()=>Wait("waiting-tech-mode","LANGAME: подтвердите технический режим и сохранность указанных томов в панели LANGAME. Обычная разблокировка не снимает заморозку.");
    static Decision Frozen()=>Wait("reported-frozen","Есть признак включённой защиты записи; загрузка запрещена. Текущее состояние томов автоматически не определяется.");
    void Prune(DateTimeOffset now)
    {
        foreach(var id in approvals.Where(x=>x.Value.Until<=now).Select(x=>x.Key).ToArray())approvals.Remove(id);
        foreach(var id in observed.Where(x=>x.Value.At<now.AddMinutes(-3)).Select(x=>x.Key).ToArray())observed.Remove(id);
    }
    static bool Same(Observation value,ReleaseTarget target,RequestContext request)=>
        value.Version==target.Version&&value.Attempt==Attempt(target)&&value.Context.Matches(request.Context);
    Decision CheckCore(string id,ClubCompatibilityPolicy.Policy policy,StationCompatibilityObservation? report,DateTimeOffset now,
        ReleaseTarget? target,RequestContext? request,bool record,bool requireAttempt,bool self)
    {
        // Ordinary is an explicit declaration plus fresh complete absence of known club
        // protection indicators; null UWF fields by themselves never authorize anything.
        if(Ordinary(policy.Mode,report,now)){approvals.Remove(id);observed.Remove(id);return new(true,"ordinary-declared","Подтверждена обычная конфигурация без обнаруженных признаков клубной защиты.");}
        if(policy.Mode=="diskless"){approvals.Remove(id);observed.Remove(id);return Wait("diskless","Бездисковая станция: автоматическое обновление не допускается.");}
        if(!Complete(report,now)){approvals.Remove(id);observed.Remove(id);return Unknown();}
        if(report!.UwfCurrent==true){approvals.Remove(id);observed.Remove(id);return Frozen();}
        if(!TechnicalPossible(policy.Mode,report,now)){approvals.Remove(id);observed.Remove(id);return Unknown();}
        if(self)return Wait("protected-updater","Самообновление Updater на защищённой или неопределённой станции отложено. Используйте проверенный подписанный комплект в подтверждённом техническом режиме LANGAME.");
        if(!Active(target)||!Canonical(Attempt(target))||request==null||!request.NoUser||!report.UpdateContext!.Matches(request.Context)||
           requireAttempt&&request.Attempt!=Attempt(target)||request.Attempt!=null&&request.Attempt!=Attempt(target)){
            approvals.Remove(id);observed.Remove(id);
            return Wait("waiting-evidence","Требуется новый Updater, совпадающий идентификатор загрузки Windows и тома, подтверждённое отсутствие интерактивного сеанса и актуальное назначение.");
        }
        var active=target!;
        if(record){
            if(observed.TryGetValue(id,out var old)&&!Same(old,active,request))approvals.Remove(id);
            if(observed.Count>=10000&&!observed.ContainsKey(id))return Unknown();
            observed[id]=new(active.Version,Attempt(active)!,request.Context,now);
        }
        if(!observed.TryGetValue(id,out var seen)||!Same(seen,active,request)||seen.At<now.AddMinutes(-3))return Tech();
        if(!approvals.TryGetValue(id,out var approval))return Tech();
        if(approval.Until<=now||approval.Revision!=policy.Revision||approval.Version!=active.Version||
           approval.Attempt!=Attempt(active)||!approval.Context.Matches(request.Context)){
            approvals.Remove(id);return Tech();
        }
        return new(true,"manual-technical-window","Администратор подтвердил технический режим; текущее состояние заморозки не измерено.",approval.Until,true);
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
            var request=seen==null?null:new RequestContext(seen.Context,true,seen.Attempt);
            var decision=CheckCore(id,p,r,n,target,request,false,true,false);
            return new(decision,observed.GetValueOrDefault(id),approvals.GetValueOrDefault(id),p.Revision);
        }
    }
    internal Approval? Confirm(string id,ConfirmRequest request,string actor)
    {
        if(!request.Confirm||string.IsNullOrWhiteSpace(actor)||request.Context==null||!request.Context.Valid()||!Canonical(request.Attempt))return null;
        var target=releases.ObservedTarget(id);var (p,r,n)=Inputs(id);
        lock(gate){
            Prune(n);
            if(!TechnicalPossible(p.Mode,r,n)||!Active(target)||target!.State=="applying"||request.Revision!=p.Revision||
               request.Version!=target.Version||request.Attempt!=Attempt(target)||!r!.UpdateContext!.Matches(request.Context)||
               !observed.TryGetValue(id,out var seen)||seen.At<n.AddMinutes(-3)||!Same(seen,target,new(request.Context,true,request.Attempt))||
               approvals.Count>=10000&&!approvals.ContainsKey(id))return null;
            var approval=new Approval(target.Version,request.Attempt,request.Context,p.Revision,n.AddMinutes(ApprovalMinutes),actor);
            approvals[id]=approval;return approval;
        }
    }
    internal void Revoke(string id){lock(gate){approvals.Remove(id);observed.Remove(id);}}
    sealed class TestClock(DateTimeOffset now):TimeProvider { internal DateTimeOffset Now=now;public override DateTimeOffset GetUtcNow()=>Now; }
    // Policy tests are synthetic. No station is thawed, probed or rebooted.
    internal static void SelfTest()
    {
        UpdatePersistenceContext.SelfTest();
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
            Report(plain);
            Require(!service.Check(id,target,request,true,true).Allowed,"unconfirmed ordinary blocked");
            Require(policies.Set(id,new(0,"ordinary",true))!=null,"ordinary declaration");
            Require(service.Check(id,target,null).Allowed&&service.OrdinaryAllowed(id),"legacy ordinary allowed");
            Report(langame);
            Require(!service.Check(id,target,null).Allowed&&!service.OrdinaryAllowed(id),"LANGAME overrides ordinary declaration");
            Require(!service.Check(id,target,request,true,true,self:true).Allowed,"self update protected");
            Require(!service.Check(id,target,request,true,true).Allowed,"no technical confirmation");
            var confirm=new ConfirmRequest(target.Version,target.AttemptId!,boot,1,true);
            Require(service.Confirm(id,confirm with{Context=boot with{Volumes=["C:"]}},"fixture")==null,"volume mismatch");
            Require(service.Confirm(id,confirm,"fixture")!=null,"manual confirmation");
            Require(service.Check(id,target,request,true,true) is {Allowed:true,Manual:true},"manual admission");
            Require(!service.Check(id,target,request with{NoUser=false},true,true).Allowed,"session appeared");
            Require(!service.Check(id,target,request,true,true).Allowed,"session invalidates");
            Require(service.Confirm(id,confirm,"fixture")!=null,"new confirmation");
            service.Revoke(id);
            Require(!service.Check(id,target,request,true,true).Allowed,"manual revoke");
            Require(service.Confirm(id,confirm,"fixture")!=null,"reconfirm");
            Report(langame with{UpdateContext=boot with{BootId=Guid.NewGuid().ToString("N")}});
            Require(!service.Check(id,target,request,true,true).Allowed,"reboot invalidates");
            Report(langame);
            Require(!service.Check(id,target,request,true,true).Allowed,"no old approval after reboot");
            Require(service.Confirm(id,confirm,"fixture")!=null,"reconfirm boot");
            releases.Assign(ReleaseVersion.Current,[id]);
            var next=releases.Target(id)!;
            Require(next.AttemptId!=target.AttemptId&&!service.Check(id,next,request,true,true).Allowed,"retry invalidates");
            var nextRequest=request with{Attempt=next.AttemptId};
            Require(!service.Check(id,next,nextRequest,true,true).Allowed,"retry requires confirmation");
            Require(service.Confirm(id,confirm with{Attempt=next.AttemptId!},"fixture")!=null,"new attempt confirmation");
            Report(langame with{UwfCurrent=true,UwfNext=true});
            Require(!service.Check(id,next,nextRequest,true,true).Allowed,"reported refreeze invalidates");
            Report(langame);
            Require(!service.Check(id,next,nextRequest,true,true).Allowed,"new approval mandatory");
            Require(service.Confirm(id,confirm with{Attempt=next.AttemptId!},"fixture")!=null,"fresh manual window");
            fake.Now=fake.Now.AddMinutes(6);
            Require(!service.Check(id,next,nextRequest,true,true).Allowed,"stale expired");
        }finally{try{Directory.Delete(root,true);}catch{}}
        Console.WriteLine("PASS: release persistence policy, boot/volume context, ordinary/unknown/protected admission");
    }
}
