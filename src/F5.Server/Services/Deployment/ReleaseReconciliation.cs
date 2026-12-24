using F5.Shared;

record RolloutIdleCheck(string Installed,string Updater,DateTimeOffset ApplyingSince,string RunId);
record RolloutStation(string Installed,string Updater);

sealed partial class Store {
    // Only used to offer a newer signed Updater. Unlike RolloutEvidence this
    // cannot authorize a state transition or unblock a station assignment.
    internal RolloutStation? WaitingUpdater(string id,DateTimeOffset now){
        lock(gate){
            var a=records.Find(x=>x.Id==id);
            if(a==null||!ServiceOnline(a)||a.LastSeen is not {} seen||now-seen<TimeSpan.FromMinutes(2)||
               a.AutomationStatus is not ("missing" or "stale")||a.ServiceVersion is not {} version||
               a.Snapshot?.AgentVersion!=version||!ReleaseVersion.StableV1(version)||
               a.Updater is not {State:"idle" or "completed",Version:{} updater}||!UpdaterObservation.Valid(a.Updater)||
               a.Jobs.Any(j=>j.State is "queued" or "delivered"))return null;
            return new(version,updater);
        }
    }
    // This is corroboration, never proof that the updater is idle. The updater
    // observation describes its separate self-update, not the station rollout.
    internal RolloutStation? RolloutEvidence(string id){
        lock(gate){
            var a=records.Find(x=>x.Id==id);
            var now=DateTimeOffset.UtcNow;
            bool Fresh(DateTimeOffset? at)=>at is {} seen&&seen<=now&&now-seen<TimeSpan.FromSeconds(45);
            if(a==null||!Fresh(a.LastSeen)||!Fresh(a.ServiceLastSeen)||
               a.AutomationStatus is "recording" or "paused"||a.ServiceVersion is not {} version||
               a.Snapshot?.AgentVersion!=version||!ReleaseVersion.StableV1(version)||
               a.Updater is not {State:"idle" or "completed",Version:{} updater}||!UpdaterObservation.Valid(a.Updater)||
               a.Jobs.Any(j=>j.State=="delivered"))return null;
            return new(version,updater);
        }
    }
}

sealed partial class Releases {
    // Deliberately volatile. Restarting the server must require two fresh observations again.
    sealed record Observation(ReleaseTarget Assignment,RolloutIdleCheck Check,DateTimeOffset At);
    readonly Dictionary<string,Observation> idleObservations=new();
    readonly Dictionary<string,DateTimeOffset> waitingOffers=new();

    // Some legacy clients only look for a signed self-update on a 204. A stale
    // Agent can keep them alternating between download and a failed pause.
    // Give them one such poll, preserving the target and the ordinary retry path.
    internal bool OfferWaitingUpdate(ReleaseTarget target,RolloutStation? pc,DateTimeOffset now){
        if(target is not {State:"waiting",RepairId:null,RepairExpires:null,
           Detail:"Agent is active, a game or local maintenance is running"}||
           !ReleaseVersion.StableV1(target.Version)||!Previous(target,pc)||
           !ReleaseVersion.UpdateCompatible(pc!.Updater)||Version.Parse(pc.Updater)>=Version.Parse(ReleaseVersion.Current))
            return false;
        lock(gate){
            if(targets.Find(t=>t.Id==target.Id)!=target||
               waitingOffers.TryGetValue(target.Id,out var next)&&now<next)return false;
            waitingOffers[target.Id]=now.AddMinutes(15);
            return true;
        }
    }

    internal static bool Interrupted(ReleaseTarget t,DateTimeOffset now)=>
        t is {State:"applying",RepairId:null,RepairExpires:null,Detail:"Replacing binaries"}&&
        t.Updated>DateTimeOffset.UnixEpoch&&now-t.Updated>=TimeSpan.FromHours(1)&&
        ReleaseVersion.StableV1(t.Version);

    static bool Previous(ReleaseTarget t,RolloutStation? pc)=>pc!=null&&
        ReleaseVersion.StableV1(pc.Installed)&&Version.Parse(pc.Installed)<Version.Parse(t.Version);

    // Returning 204 lets the old updater check its separately signed self-release.
    // It does not cancel/reassign the rollout or release the maintenance pause.
    internal static bool OfferSelfUpdate(ReleaseTarget t,RolloutStation? pc,DateTimeOffset now)=>
        Interrupted(t,now)&&Previous(t,pc)&&ReleaseVersion.UpdateCompatible(pc!.Updater)&&
        Version.Parse(pc.Updater)<Version.Parse(ReleaseVersion.Current);

    internal bool ConfirmIdle(string id,ReleaseReport report,RolloutStation? pc,DateTimeOffset now){
        lock(gate){
            var i=targets.FindIndex(t=>t.Id==id);
            if(i<0)return false;
            var t=targets[i];
            if(!Interrupted(t,now)||!Previous(t,pc)||
               report is not {State:"idle-check",Detail:"",RepairId:null,IdleCheck:{} check}||
               report.Version!=t.Version||check.ApplyingSince!=t.Updated||
               check.Installed!=pc!.Installed||check.Updater!=pc.Updater||
               !ReleaseVersion.UpdateCompatible(check.Updater)||Version.Parse(check.Updater)<new Version(1,1,35)||
               !Guid.TryParseExact(check.RunId,"N",out var run)||run==Guid.Empty){
                idleObservations.Remove(id);
                return false;
            }
            // The normal scheduled poll runs every five minutes. Neither a retry
            // in one run nor an observation from a previous assignment counts.
            if(!idleObservations.TryGetValue(id,out var first)||first.Assignment!=t||
               first.Check.Installed!=check.Installed||first.Check.Updater!=check.Updater||
               now<first.At||now-first.At>TimeSpan.FromMinutes(15)){
                idleObservations[id]=new(t,check,now);
                return true;
            }
            if(now-first.At<TimeSpan.FromMinutes(4)||string.Equals(first.Check.RunId,check.RunId,StringComparison.OrdinalIgnoreCase))
                return true;
            // Never report a successful install or rollback. QueueAutomatic retains
            // the failed target and can only nominate a strictly newer release.
            var next=targets.ToList();
            next[i]=t with{State="failed",Updated=now,
                Detail=$"Установка не подтверждена. Updater дважды подтвердил отсутствие транзакции. Agent и Service остались на версии {pc.Installed}."};
            Commit(next);
            idleObservations.Remove(id);
            return true;
        }
    }

    static void ReconciliationSelfTest(string data,string version){
        var path=Path.Combine(data,"reconciliation");
        var rollout=new Releases(path);
        var id=Guid.NewGuid().ToString("N");
        var now=DateTimeOffset.UtcNow;
        var active=new ReleaseTarget(id,version,"applying","Replacing binaries",now.AddHours(-2));
        var pc=new RolloutStation("1.1.18",version);
        var old=pc with{Updater="1.1.18"};
        var first=new RolloutIdleCheck(pc.Installed,version,active.Updated,Guid.NewGuid().ToString("N"));
        var second=first with{RunId=Guid.NewGuid().ToString("N")};
        ReleaseReport Report(RolloutIdleCheck proof)=>new(version,"idle-check","",IdleCheck:proof);
        var waiting=active with{State="waiting",Detail="Agent is active, a game or local maintenance is running"};
        rollout.Commit([waiting]);
        if(rollout.OfferWaitingUpdate(waiting,null,now)||rollout.OfferWaitingUpdate(waiting,pc,now)||
           rollout.OfferWaitingUpdate(waiting with{RepairId=id},old,now)||
           !rollout.OfferWaitingUpdate(waiting,old,now)||rollout.OfferWaitingUpdate(waiting,old,now.AddMinutes(5))||
           !rollout.OfferWaitingUpdate(waiting,old,now.AddMinutes(16))||rollout.Target(id)!=waiting)
            throw new Exception("Stalled Agent must not change the assignment or starve regular update retries");
        rollout.Commit([active]);
        if(rollout.OfferWaitingUpdate(waiting,old,now.AddMinutes(40)))throw new Exception("Stale update assignment");
        if(!OfferSelfUpdate(active,old,now)||OfferSelfUpdate(active,pc,now)||
           OfferSelfUpdate(active with{RepairId=id},old,now)||OfferSelfUpdate(active with{Updated=now},old,now)||
           OfferSelfUpdate(active,old with{Installed=version},now)||OfferSelfUpdate(active,null,now)||
           rollout.ConfirmIdle(id,Report(first),null,now)||rollout.ConfirmIdle(id,Report(first),old,now)||
           rollout.ConfirmIdle(id,Report(first with{ApplyingSince=now}),pc,now)||
           rollout.ConfirmIdle(id,Report(first with{RunId=""}),pc,now)||
           rollout.ConfirmIdle(id,Report(first) with{RepairId=id},pc,now)||
           rollout.ConfirmIdle(id,Report(first),pc,active.Updated.AddMinutes(59))||
           rollout.Report(id,Report(first))||rollout.Target(id)!=active)
            throw new Exception("Unsafe rollout reconciliation admission");
        bool Check(RolloutIdleCheck check,int minutes)=>rollout.ConfirmIdle(id,Report(check),pc,now.AddMinutes(minutes));
        if(!Check(first,0)||!Check(second,3)||!Check(first,5)||rollout.Target(id)!=active)
            throw new Exception("Repeated or premature idle evidence released the pause");
        rollout=new Releases(path);
        if(!Check(second,6)||!Check(first,22)||rollout.Target(id)!=active||!Check(second,27))
            throw new Exception("Idle evidence expiry or restart handling");
        rollout.QueueAutomatic(id);
        if(rollout.Target(id) is not {State:"failed"}||new Releases(path).Target(id)!=rollout.Target(id)||Check(first,33))
            throw new Exception("Reconciliation failed to persist or replayed an installation");
    }
}
