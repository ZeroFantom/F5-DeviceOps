using System.Security.Cryptography;
using System.Text.Json;
using F5.Shared;
using Microsoft.Data.Sqlite;

// Authenticated, local HTTPS enrollment evidence only. Not a deployment pin and not a
// successful SSH login. Never mutate external known_hosts. Replacement requires explicit recovery.
internal static class StationSshTrust {
    internal record ConflictObservation(string Ip,string Machine,string HostPublicKey,string ServerPublicKey,string AdminUser,DateTimeOffset ObservedAt);
    internal record Candidate(string Id,string Ip,string Machine,string HostPublicKey,string ServerPublicKey,string AdminUser,DateTimeOffset ObservedAt,string State,string? ProbeState=null,DateTimeOffset? LastProbe=null,bool AutoPending=false,string? ProbeOrigin=null,ConflictObservation? Conflict=null,DateTimeOffset? RecoveryAttempt=null,string? RecoveryOutcome=null,DateTimeOffset? LastEvidenceAt=null,string? EvidenceIssue=null,DateTimeOffset? AutoExpires=null,bool AutoRequiresPolicy=false,bool Reconfirmable=false,bool AutoReconfirm=false);
    internal record RecoveryHistory(DateTimeOffset At,string Actor,string PreviousFingerprint,string NewFingerprint,string PreviousIp,string NewIp);
    internal record RecoveryRequest(bool Confirm,string? PreviousFingerprint,string? NewFingerprint,DateTimeOffset ObservedAt);
    static readonly SemaphoreSlim Probes=new(1,1);
    internal static readonly TimeSpan RefreshInterval=TimeSpan.FromMinutes(5);
    internal static string Key(string id)=>"station-ssh-candidate:"+id;
    static string Fingerprint(string key)=>"SHA256:"+Convert.ToBase64String(SHA256.HashData(Convert.FromBase64String(key.Split(' ')[1]))).TrimEnd('=');
    internal static void Observe(SqliteConnection c,SqliteTransaction t,string id,string ip,StationPreparationReport? report,SshProfile? policy,DateTimeOffset now,bool initial=false,bool managedProvisioned=false,bool autoReconfirm=false){
        if(report==null||report.StationId!=id||report.At>now.AddMinutes(2)||now-report.At>TimeSpan.FromMinutes(10)||!StationPreparation.Valid(report))return;
        var old=EquipmentHistory.Read<Candidate>(c,t,Key(id));
        if(old!=null&&(report.At<=old.ObservedAt||old.Conflict is {} prior&&report.At<=prior.ObservedAt||
           old.LastEvidenceAt is {} latest&&report.At<=latest))return;
        if(report.SshHost is not {} h||policy==null||!SshManagement.PrivateIp(ip)||h.ServerPublicKey!=policy.PublicKey||h.AdminUser!=policy.AdminUser){
            // A newer authenticated report without usable SSH evidence revokes the old
            // verification, but never replaces the pin or clears an existing conflict.
            if(old!=null)Database.Put(c,t,"settings",Key(id),Database.Json(old with{
                ProbeState="unconfirmed",AutoPending=false,AutoReconfirm=false,LastEvidenceAt=report.At,
                Reconfirmable=autoReconfirm&&report.SshHost==null&&old.State=="candidate"&&old.Conflict==null&&
                    (old.ProbeState=="verified"||old.Reconfirmable)&&policy!=null&&old.Ip==ip&&
                    old.ServerPublicKey==policy.PublicKey&&old.AdminUser==policy.AdminUser,
                EvidenceIssue=report.SshHost==null?"host-unavailable":policy==null?"policy-unavailable":!SshManagement.PrivateIp(ip)?"address-unavailable":
                    report.SshHost.ServerPublicKey!=policy.PublicKey?"server-key":"admin"}));
            return;
        }
        if(old!=null){
            var matches=old.Ip==ip&&old.Machine.Equals(h.Machine,StringComparison.OrdinalIgnoreCase)&&
                old.HostPublicKey==h.HostPublicKey&&old.ServerPublicKey==h.ServerPublicKey&&old.AdminUser==h.AdminUser;
            var collisionNow=Collision(c,t,id,ip,h.HostPublicKey);
            Candidate next;
            if(!matches||collisionNow){
                var observation=new ConflictObservation(ip,h.Machine,h.HostPublicKey,h.ServerPublicKey,h.AdminUser,report.At);
                next=old with{State="conflict",AutoPending=false,AutoReconfirm=false,Reconfirmable=false,Conflict=observation,LastEvidenceAt=report.At,EvidenceIssue=null};
            }else if(old.State=="conflict"||old.Conflict!=null){
                // The latest authenticated observation matches the saved identity again.
                // Keep its pin. Never reuse login evidence from before a conflict.
                next=new(id,old.Ip,old.Machine,old.HostPublicKey,old.ServerPublicKey,old.AdminUser,
                    report.At,"candidate",LastEvidenceAt:report.At);
            }else{
                var reconfirm=autoReconfirm&&old.Reconfirmable&&old.LastProbe!=null&&old.ProbeState=="unconfirmed";
                var provision=managedProvisioned&&old.LastProbe==null&&old.ProbeState==null&&old.EvidenceIssue==null;
                var pending=old.AutoPending&&PendingWindow(old,now);
                next=old with{ObservedAt=report.At,LastEvidenceAt=report.At,EvidenceIssue=null,
                    ProbeState=old.ProbeState=="unconfirmed"?null:old.ProbeState,
                    Reconfirmable=false,AutoReconfirm=reconfirm||pending&&old.AutoReconfirm,
                    AutoPending=pending||provision||reconfirm,
                    AutoRequiresPolicy=reconfirm||provision||old.AutoRequiresPolicy,
                    AutoExpires=reconfirm||provision?now.AddMinutes(10):pending?old.AutoExpires??old.ObservedAt.AddMinutes(10):old.AutoExpires};
            }
            Database.Put(c,t,"settings",Key(id),Database.Json(next));
            return;
        }
        // Reject reuse of an address or key from a different registered station.
        bool collision=Collision(c,t,id,ip,h.HostPublicKey);
        var candidate=new Candidate(id,ip,h.Machine,h.HostPublicKey,h.ServerPublicKey,h.AdminUser,report.At,collision?"conflict":"candidate",AutoPending:!collision&&(initial&&report.SshPolicy=="configured"||managedProvisioned),AutoExpires:!collision&&(initial&&report.SshPolicy=="configured"||managedProvisioned)?now.AddMinutes(10):null,AutoRequiresPolicy:managedProvisioned);
        Database.Put(c,t,"settings",Key(id),Database.Json(candidate));
    }
    internal record ConflictDetail(string Reason,string? OtherMachine=null,bool Blocked=false);
    internal static bool Collision(SqliteConnection c,SqliteTransaction? t,string id,string ip,string hostKey)=>
        Duplicate(c,t,id,ip,hostKey)!=null;
    static ConflictDetail? Duplicate(SqliteConnection c,SqliteTransaction? t,string id,string ip,string hostKey){
        using var cmd=Database.Command(c,t,"SELECT payload FROM settings WHERE id LIKE 'station-ssh-candidate:%'");
        using var reader=cmd.ExecuteReader();
        ConflictDetail? address=null;
        while(reader.Read()){
            var other=Database.Decode<Candidate>(reader.GetString(0));
            if(other.Id==id)continue;
            if(other.HostPublicKey==hostKey||other.Conflict?.HostPublicKey==hostKey)
                return new("duplicate-key",other.Machine,true);
            if(other.Ip==ip||other.Conflict?.Ip==ip)address=new("duplicate-ip",other.Machine,true);
        }
        return address;
    }
    static ConflictDetail? Explain(SqliteConnection c,SqliteTransaction t,Candidate row){
        var seen=row.Conflict;
        var duplicate=Duplicate(c,t,row.Id,seen?.Ip??row.Ip,seen?.HostPublicKey??row.HostPublicKey);
        if(duplicate!=null)return duplicate;
        if(seen==null)return row.State=="conflict"?new("refresh",Blocked:true):null;
        if(row.HostPublicKey!=seen.HostPublicKey)return new("host-key");
        if(!row.Machine.Equals(seen.Machine,StringComparison.OrdinalIgnoreCase))return new("machine");
        if(row.ServerPublicKey!=seen.ServerPublicKey)return new("server-key");
        if(row.AdminUser!=seen.AdminUser)return new("admin");
        if(row.Ip!=seen.Ip)return new("ip");
        return new("refresh",Blocked:true);
    }
    // The existing deployment bridge is first-install only. Never reuse its enrollment
    // workflow for a station already represented by authenticated SSH evidence.
    internal static bool BlocksFreshInstall(SqliteConnection c,SqliteTransaction? t,string ip,string? machine){
        using var cmd=Database.Command(c,t,"SELECT payload FROM settings WHERE id LIKE 'station-ssh-candidate:%'");
        using var reader=cmd.ExecuteReader();
        while(reader.Read()){
            var row=Database.Decode<Candidate>(reader.GetString(0));
            if(row.Ip==ip||row.Conflict?.Ip==ip||
               (!string.IsNullOrEmpty(machine)&&(string.Equals(row.Machine,machine,StringComparison.OrdinalIgnoreCase)||
                string.Equals(row.Conflict?.Machine,machine,StringComparison.OrdinalIgnoreCase))))return true;
        }
        return false;
    }
    internal static bool BlocksFreshInstall(Database db,string ip,string? machine){
        using var c=db.Open();return BlocksFreshInstall(c,null,ip,machine);
    }
    // A verified observation is necessary but never sufficient for a maintenance action.
    // Callers must also confirm current club membership and run a fresh pinned identity probe.
    internal static Candidate? MaintenanceTarget(SqliteConnection c,SqliteTransaction? t,string id,SshProfile? policy,DateTimeOffset now){
        var row=EquipmentHistory.Read<Candidate>(c,t,Key(id));
        if(row is not {State:"candidate",Conflict:null,ProbeState:"verified",LastProbe:{} checkedAt}||
           policy==null||row.ServerPublicKey!=policy.PublicKey||row.AdminUser!=policy.AdminUser||
           checkedAt>now||now-checkedAt>TimeSpan.FromMinutes(10)||
           row.ObservedAt>now.AddMinutes(2)||now-row.ObservedAt>TimeSpan.FromMinutes(10)||
           !SshManagement.PrivateIp(row.Ip)||Collision(c,t,id,row.Ip,row.HostPublicKey))return null;
        return row;
    }
    // A stale candidate is never admitted to SSH. It can only request a local read-only
    // report from its already authenticated Service, retaining the existing pin.
    internal static bool LegacyPreparationDue(Database db,string id,SshProfile? policy,DateTimeOffset now,TimeSpan interval){
        using var c=db.Open();using var t=c.BeginTransaction(deferred:true);
        var row=EquipmentHistory.Read<Candidate>(c,t,Key(id));
        return row is {State:"candidate",Conflict:null,EvidenceIssue:null,ProbeState:"verified",LastProbe:{} login}&&
            row.Id==id&&policy!=null&&row.ServerPublicKey==policy.PublicKey&&row.AdminUser==policy.AdminUser&&
            login<=now&&row.ObservedAt<=now&&now-row.ObservedAt>=interval&&SshManagement.PrivateIp(row.Ip)&&
            !Collision(c,t,id,row.Ip,row.HostPublicKey);
    }
    internal static bool Eligible(Candidate? row,SshProfile? policy,DateTimeOffset now)=>row is {State:"candidate"}&&row.ProbeState!="unconfirmed"&&policy!=null&&
        row.ServerPublicKey==policy.PublicKey&&row.AdminUser==policy.AdminUser&&row.ObservedAt<=now.AddMinutes(2)&&now-row.ObservedAt<=TimeSpan.FromMinutes(10)&&
        (row.LastProbe==null||now-row.LastProbe>=TimeSpan.FromSeconds(30));
    static bool PendingWindow(Candidate row,DateTimeOffset now)=>now<=(row.AutoExpires??row.ObservedAt.AddMinutes(10));
    internal static bool AutoEligible(Candidate? row,SshProfile? policy,DateTimeOffset now)=>Eligible(row,policy,now)&&row is {AutoPending:true}&&(row.LastProbe==null||row.AutoReconfirm)&&PendingWindow(row,now);
    /// <summary>Только прежний успешный вход и свежая совпадающая привязка; любая неудача требует ручной проверки.</summary>
    internal static bool RefreshEligible(Candidate? row,SshProfile? policy,DateTimeOffset now)=>
        Eligible(row,policy,now)&&row is {State:"candidate",Conflict:null,EvidenceIssue:null,ProbeState:"verified",LastProbe:{} login}&&
        login<=now&&now-login>=RefreshInterval&&SshManagement.PrivateIp(row.Ip);
    internal static Candidate[] Pending(Database db,DateTimeOffset now,SshProfile? refreshPolicy=null){
        using var c=db.Open();
        using var cmd=Database.Command(c,null,"SELECT payload FROM settings WHERE id LIKE 'station-ssh-candidate:%'");
        using var reader=cmd.ExecuteReader();var rows=new List<Candidate>();
        while(reader.Read())rows.Add(Database.Decode<Candidate>(reader.GetString(0)));
        var ips=rows.GroupBy(x=>x.Ip,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.Count(),StringComparer.Ordinal);
        var keys=rows.GroupBy(x=>x.HostPublicKey,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.Count(),StringComparer.Ordinal);
        return rows.Where(row=>((row is {State:"candidate",AutoPending:true}&&(row.LastProbe==null||row.AutoReconfirm)&&row.ProbeState!="unconfirmed"&&row.ObservedAt<=now.AddMinutes(2)&&now-row.ObservedAt<=TimeSpan.FromMinutes(10)&&PendingWindow(row,now)&&(!row.AutoRequiresPolicy||refreshPolicy!=null))||RefreshEligible(row,refreshPolicy,now))&&ips[row.Ip]==1&&keys[row.HostPublicKey]==1)
            .OrderBy(x=>x.LastProbe.HasValue).ThenBy(x=>x.LastProbe??x.ObservedAt).ToArray();
    }
    static bool SameIdentity(Candidate a,Candidate b)=>a.Id==b.Id&&a.Ip==b.Ip&&
        a.Machine.Equals(b.Machine,StringComparison.OrdinalIgnoreCase)&&a.HostPublicKey==b.HostPublicKey&&
        a.ServerPublicKey==b.ServerPublicKey&&a.AdminUser==b.AdminUser;
    /// <summary>Проверяет неизменность выбранной привязки, пока выполняется автоматическая проверка.</summary>
    internal static bool StillCurrent(Database db,Candidate expected,DateTimeOffset now){
        using var c=db.Open();using var t=c.BeginTransaction(deferred:true);
        var row=EquipmentHistory.Read<Candidate>(c,t,Key(expected.Id));
        return row is {State:"candidate",Conflict:null,EvidenceIssue:null}&&SameIdentity(row,expected)&&
            row.ObservedAt<=now.AddMinutes(2)&&now-row.ObservedAt<=TimeSpan.FromMinutes(10)&&
            !Collision(c,t,row.Id,row.Ip,row.HostPublicKey);
    }
    // Persist the attempt before opening a network connection. Manual checks consume an
    // outstanding automatic attempt too; a crash, error or cancellation never re-arms it.
    internal static Candidate? Claim(SqliteConnection c,SqliteTransaction t,string id,SshProfile? policy,DateTimeOffset now,bool automatic,bool refresh=false,Candidate? expected=null){
        var candidate=EquipmentHistory.Read<Candidate>(c,t,Key(id));
        if(candidate==null||expected!=null&&(!SameIdentity(candidate,expected)||candidate.LastProbe!=expected.LastProbe)||!(refresh?automatic&&RefreshEligible(candidate,policy,now):automatic?AutoEligible(candidate,policy,now):Eligible(candidate,policy,now))||
           Collision(c,t,id,candidate.Ip,candidate.HostPublicKey))return null;
        var row=candidate with{ProbeState="checking",LastProbe=now,AutoPending=false,AutoReconfirm=false,Reconfirmable=false,ProbeOrigin=refresh||automatic&&candidate.AutoReconfirm?"refresh":automatic?"initial":"manual"};
        Database.Put(c,t,"settings",Key(id),Database.Json(row));return row;
    }
    // A completed probe is not evidence for a changed policy or an expired/conflicting observation.
    internal static bool FinishProbe(SqliteConnection c,SqliteTransaction t,Candidate row,SshProfile? policy,DateTimeOffset now,string outcome){
        var current=EquipmentHistory.Read<Candidate>(c,t,Key(row.Id));
        if(current==null||current.LastProbe!=row.LastProbe||current.ProbeState!="checking")return false;
        bool valid=current.State=="candidate"&&current.Conflict==null&&current.Ip==row.Ip&&
            current.Machine==row.Machine&&current.HostPublicKey==row.HostPublicKey&&current.ServerPublicKey==row.ServerPublicKey&&current.AdminUser==row.AdminUser&&
            policy!=null&&policy.PublicKey==row.ServerPublicKey&&policy.AdminUser==row.AdminUser&&
            current.ObservedAt<=now.AddMinutes(2)&&now-current.ObservedAt<=TimeSpan.FromMinutes(10)&&
            row.LastProbe is {} started&&started<=now&&now-started<=TimeSpan.FromMinutes(10)&&
            !Collision(c,t,row.Id,row.Ip,row.HostPublicKey);
        Database.Put(c,t,"settings",Key(row.Id),Database.Json(current with{ProbeState=valid?outcome:"invalidated",AutoPending=false}));
        return valid;
    }
    internal static async Task<IResult> Check(Database db,string dataDir,string id,Func<SshProfile?> currentPolicy,CancellationToken ct,bool automatic=false,bool refresh=false,Candidate? expected=null,Action<string>? corroborate=null){
        if(!await Probes.WaitAsync(0,ct))return Results.Conflict(new{error="Другая проверка SSH выполняется."});
        try{
            Candidate row;var now=DateTimeOffset.UtcNow;var policy=currentPolicy();
            using(var c=db.Open())using(var t=c.BeginTransaction()){
                var claimed=Claim(c,t,id,policy,now,automatic,refresh,expected);
                if(claimed==null)return Results.Conflict(new{error="Нет свежей однозначной привязки и действующей политики SSH. Перепроверьте конфигурацию станции."});
                row=claimed;t.Commit();
            }
            SshPersistenceEvidence.Observation? evidence=null;
            var outcome=await SshDeployment.ProbeCandidate(dataDir,row,ct,row.ProbeOrigin=="refresh"||!automatic?x=>evidence=x:null);
            if(ct.IsCancellationRequested){
                // A cancelled or interrupted claimed refresh is terminal, never silently re-armed.
                using var c=db.Open();using var t=c.BeginTransaction();
                FinishProbe(c,t,row,null,DateTimeOffset.UtcNow,"invalidated");t.Commit();
                ct.ThrowIfCancellationRequested();
            }
            // Resolve the live policy outside the database transaction to avoid lock inversion with Store.
            var latestPolicy=currentPolicy();bool accepted;
            using(var c=db.Open())using(var t=c.BeginTransaction()){
                accepted=FinishProbe(c,t,row,latestPolicy,DateTimeOffset.UtcNow,outcome);t.Commit();
            }
            if(!accepted)return Results.Conflict(new{error="Привязка, политика или актуальность наблюдения изменилась; результат не принят."});
            if(outcome=="verified"&&evidence!=null){SshPersistenceEvidence.Record(id,evidence,DateTimeOffset.UtcNow);corroborate?.Invoke(id);}
            return Results.Ok(View(db,id));
        }finally{Probes.Release();}
    }
    static Candidate? RecoveryTarget(Candidate? row,RecoveryRequest req,SshProfile? policy,DateTimeOffset now){
        if(row is not {State:"conflict",Conflict:{} observed}||!req.Confirm||policy==null||
           row.LastEvidenceAt is {} latest&&latest>observed.ObservedAt||
           req.PreviousFingerprint!=Fingerprint(row.HostPublicKey)||req.NewFingerprint!=Fingerprint(observed.HostPublicKey)||req.ObservedAt!=observed.ObservedAt||
           observed.ServerPublicKey!=policy.PublicKey||observed.AdminUser!=policy.AdminUser||observed.ObservedAt>now.AddMinutes(2)||
           now-observed.ObservedAt>TimeSpan.FromMinutes(10)||!SshManagement.PrivateIp(observed.Ip))return null;
        return new Candidate(row.Id,observed.Ip,observed.Machine,observed.HostPublicKey,observed.ServerPublicKey,observed.AdminUser,observed.ObservedAt,"candidate");
    }
    internal static Candidate? ClaimRecovery(SqliteConnection c,SqliteTransaction t,string id,RecoveryRequest req,SshProfile? policy,DateTimeOffset now){
        var old=EquipmentHistory.Read<Candidate>(c,t,Key(id));
        var target=RecoveryTarget(old,req,policy,now);
        if(old==null||target==null||(old.RecoveryAttempt is {} attempt&&now-attempt<TimeSpan.FromSeconds(30))||
           Collision(c,t,id,target.Ip,target.HostPublicKey))return null;
        Database.Put(c,t,"settings",Key(id),Database.Json(old with{RecoveryAttempt=now,RecoveryOutcome="checking",AutoPending=false}));
        return target;
    }
    internal static bool FinishRecovery(SqliteConnection c,SqliteTransaction t,Candidate target,RecoveryRequest req,SshProfile? policy,DateTimeOffset started,DateTimeOffset now,string actor,string outcome){
        var old=EquipmentHistory.Read<Candidate>(c,t,Key(target.Id));
        if(old==null||old.RecoveryAttempt!=started||old.RecoveryOutcome!="checking"||
           RecoveryTarget(old,req,policy,now)!=target||Collision(c,t,target.Id,target.Ip,target.HostPublicKey))return false;
        if(outcome!="verified"){
            Database.Put(c,t,"settings",Key(target.Id),Database.Json(old with{RecoveryOutcome=outcome}));return true;
        }
        var historyKey="station-ssh-recovery-history:"+target.Id;
        var history=EquipmentHistory.Read<RecoveryHistory[]>(c,t,historyKey)??Array.Empty<RecoveryHistory>();
        var entry=new RecoveryHistory(now,actor,Fingerprint(old.HostPublicKey),Fingerprint(target.HostPublicKey),old.Ip,target.Ip);
        Database.Put(c,t,"settings",historyKey,Database.Json(history.Prepend(entry).Take(100).ToArray()));
        Database.Put(c,t,"settings",Key(target.Id),Database.Json(target with{ProbeState="verified",LastProbe=started,ProbeOrigin="manual",RecoveryAttempt=started,RecoveryOutcome="verified"}));
        return true;
    }
    internal static async Task<IResult> Recover(Database db,string dataDir,string id,RecoveryRequest req,Func<SshProfile?> currentPolicy,string actor,CancellationToken ct){
        if(!await Probes.WaitAsync(0,ct))return Results.Conflict(new{error="Другая проверка SSH выполняется."});
        try{
            var started=DateTimeOffset.UtcNow;Candidate target;
            // Resolve Store/club policy before entering the SQLite transaction.
            var policy=currentPolicy();
            using(var c=db.Open())using(var t=c.BeginTransaction()){
                var claimed=ClaimRecovery(c,t,id,req,policy,started);
                if(claimed==null)return Results.Conflict(new{error="Конфликт изменился, отчёт устарел или ключ/адрес занят. Перепроверьте станцию."});
                target=claimed;t.Commit();
            }
            var outcome=await SshDeployment.ProbeCandidate(dataDir,target,ct);
            ct.ThrowIfCancellationRequested();
            var latestPolicy=currentPolicy();
            using(var c=db.Open())using(var t=c.BeginTransaction()){
                if(!FinishRecovery(c,t,target,req,latestPolicy,started,DateTimeOffset.UtcNow,actor,outcome))
                    return Results.Conflict(new{error="Наблюдение или политика изменились во время проверки; замена отклонена."});
                t.Commit();
            }
            return Results.Ok(View(db,id));
        }finally{Probes.Release();}
    }
    // Shares the same single-flight lock as fixed SSH login and deployment transitions.
    internal static async Task WithLegacyProbe(Func<Task> action,CancellationToken ct){
        if(!await Probes.WaitAsync(0,ct))return;
        try{await action();}finally{Probes.Release();}
    }
    internal record UpdaterTransitionRequest(bool Confirm,string? Fingerprint,string? Previous,string? ReleaseFingerprint);
    internal static async Task<IResult> TransitionUpdater(Database db,string dataDir,string id,UpdaterTransitionRequest req,
        Func<SshProfile?> currentPolicy,Func<string?> currentKey,CancellationToken ct){
        if(req is not {Confirm:true,Fingerprint:{Length:>0 and <=128},Previous:{},ReleaseFingerprint:{Length:64}}||
            !ReleaseVersion.UpdateCompatible(req.Previous)||Version.Parse(req.Previous)>=Version.Parse(ReleaseVersion.Current))
            return Results.BadRequest(new{error="Подтвердите станцию, версию Updater и ключ выпуска."});
        if(!await Probes.WaitAsync(0,ct))return Results.Conflict(new{error="Другая операция SSH выполняется."});
        try{
            Candidate? Target(){using var c=db.Open();return MaintenanceTarget(c,null,id,currentPolicy(),DateTimeOffset.UtcNow);}
            var row=Target();var key=currentKey();
            if(row==null||key==null||Fingerprint(row.HostPublicKey)!=req.Fingerprint||
                !ReleaseTrust.Fingerprint(key).Equals(req.ReleaseFingerprint,StringComparison.OrdinalIgnoreCase))
                return Results.Conflict(new{error="Нет свежей SSH-привязки, свободной станции или совпадающего ключа выпуска."});
            bool Allowed()=>Target() is {} current&&current.Id==row.Id&&current.Ip==row.Ip&&current.Machine==row.Machine&&current.HostPublicKey==row.HostPublicKey&&current.AdminUser==row.AdminUser&&current.ServerPublicKey==row.ServerPublicKey&&currentKey()==key;
            var evidence=await SshDeployment.DiagnoseCandidate(dataDir,row,ct);
            if(evidence is not {Service:"running",AgentFiles:"present",ServiceFiles:"present",InteractiveLogons:"not-observed"}||evidence.UpdaterVersion!=req.Previous||!Allowed())
                return Results.Conflict(new{error="Исходная установка или отсутствие интерактивных сеансов не подтверждены."});
            try{
                if(await SshDeployment.ReplaceUpdater(dataDir,row,req.Previous,key,Allowed,ct))
                    return Results.Ok(new{state="replaced",version=ReleaseVersion.Current});
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException or JsonException or OperationCanceledException){ }
            return Results.Conflict(new{error="Замена не подтверждена. Проверьте станцию и журнал перед повторной попыткой.",state="unconfirmed"});
        }finally{Probes.Release();}
    }
    internal record DiagnosticRequest(bool Confirm,string? Fingerprint);
    internal record ReleaseContext(string? AgentVersion,string? ServiceVersion,string PublicKey);
    internal static async Task<IResult> Diagnose(Database db,string dataDir,string id,DiagnosticRequest req,Func<SshProfile?> currentPolicy,Releases releases,Func<ReleaseContext?> referenceContext,CancellationToken ct){
        if(!req.Confirm||string.IsNullOrEmpty(req.Fingerprint))return Results.BadRequest(new{error="Подтвердите отпечаток станции."});
        if(!await Probes.WaitAsync(0,ct))return Results.Conflict(new{error="Другая проверка SSH выполняется."});
        try{
            Candidate? Target(){var policy=currentPolicy();using var c=db.Open();return MaintenanceTarget(c,null,id,policy,DateTimeOffset.UtcNow);}
            var row=Target();
            if(row==null||Fingerprint(row.HostPublicKey)!=req.Fingerprint)return Results.Conflict(new{error="Нужна свежая проверенная SSH-привязка."});
            var context=referenceContext();
            var result=await SshDeployment.DiagnoseCandidate(dataDir,row,ct);
            ct.ThrowIfCancellationRequested();
            if(result==null||Target()!=row)return Results.Conflict(new{error="Диагностика не подтверждена или привязка изменилась."});
            var checkedAt=DateTimeOffset.UtcNow;
            Releases.ExecutableReference? agent=null,service=null;
            Releases.UpdaterReference? updater=null;
            if(context!=null&&referenceContext()==context){
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(30));
                try{
                    (agent,service,updater)=await Task.Run(()=>{
                        var a=releases.ReadExecutableReference(context.AgentVersion,context.PublicKey,timeout.Token);
                        var b=context.ServiceVersion==context.AgentVersion?a:releases.ReadExecutableReference(context.ServiceVersion,context.PublicKey,timeout.Token);
                        return (a,b,releases.ReadUpdaterReference(result.UpdaterVersion,context.PublicKey));
                    },timeout.Token);
                }catch(OperationCanceledException) when(!ct.IsCancellationRequested){agent=null;service=null;updater=null;}
            }
            ct.ThrowIfCancellationRequested();
            if(Target()!=row)return Results.Conflict(new{error="Привязка изменилась во время сверки."});
            if(referenceContext()!=context){agent=null;service=null;updater=null;context=null;}
            return Results.Ok(new{checkedAt,result.InteractiveLogons,result.Service,result.AgentFiles,result.ServiceFiles,result.AgentSha256,result.ServiceSha256,result.UpdaterSha256,
                agentReferenceVersion=agent?.Version,serviceReferenceVersion=service?.Version,updaterReferenceVersion=updater?.Version,updaterObservedVersion=result.UpdaterVersion,
                agentIntegrity=Releases.CompareExecutable(result.AgentSha256,agent?.AgentSha256),
                serviceIntegrity=Releases.CompareExecutable(result.ServiceSha256,service?.ServiceSha256),
                updaterIntegrity=Releases.CompareExecutable(result.UpdaterSha256,updater?.Sha256)});
        }finally{Probes.Release();}
    }
    internal record ConsoleTarget(string AdminUser,string Ip,string Machine,DateTimeOffset ExpiresAt);
    // Display connection coordinates only. The client must use its own authorized
    // identity and host trust. Never expose the server's credentials or file paths.
    static ConsoleTarget? ConsoleFor(SqliteConnection c,SqliteTransaction? t,string id,SshProfile? policy,DateTimeOffset now){
        if(policy==null||MaintenanceTarget(c,t,id,policy,now) is not {LastProbe:{} login} row)return null;
        var expiresAt=(row.ObservedAt<login?row.ObservedAt:login).AddMinutes(10);
        return expiresAt>now?new(row.AdminUser,row.Ip,row.Machine,expiresAt):null;
    }
    internal static object View(Database db,string id,SshProfile? policy=null,bool refreshEnabled=false){
        using var c=db.Open();using var t=c.BeginTransaction(deferred:true);
        var row=EquipmentHistory.Read<Candidate>(c,t,Key(id));
        var conflict=row==null?null:Explain(c,t,row);
        var state=row==null?"not-observed":conflict!=null?"conflict":row.State;
        var console=ConsoleFor(c,t,id,policy,DateTimeOffset.UtcNow);
        var maintenance=SshMaintenance.Read(c,t,id);
        var nextAutoProbeAt=refreshEnabled&&policy!=null&&state=="candidate"&&row is {Conflict:null,EvidenceIssue:null,ProbeState:"verified",LastProbe:{} previous}&&
            row.ServerPublicKey==policy.PublicKey&&row.AdminUser==policy.AdminUser?previous.Add(RefreshInterval):(DateTimeOffset?)null;
        return new{state,console,conflict,maintenance,evidenceIssue=row?.EvidenceIssue,ip=row?.Ip,machine=row?.Machine,fingerprint=row==null?null:Fingerprint(row.HostPublicKey),at=row?.ObservedAt,probeState=row?.ProbeState,lastProbe=row?.LastProbe,autoPending=state=="candidate"&&row is {AutoPending:true}&&(row.LastProbe==null||row.AutoReconfirm)&&PendingWindow(row,DateTimeOffset.UtcNow)&&(!row.AutoRequiresPolicy||refreshEnabled)&&DateTimeOffset.UtcNow-row.ObservedAt<=TimeSpan.FromMinutes(10),probeOrigin=row?.ProbeOrigin,autoRefreshEnabled=refreshEnabled&&policy!=null,nextAutoProbeAt,lastEvidenceAt=row?.LastEvidenceAt,recoveryAttempt=row?.RecoveryAttempt,recoveryOutcome=row?.RecoveryOutcome,conflictObservation=row?.Conflict is {} observed?new{ip=observed.Ip,machine=observed.Machine,fingerprint=Fingerprint(observed.HostPublicKey),at=observed.ObservedAt}:null};
    }
    internal static void SelfTest(){
        // Persisted pre-option profiles use the new default; explicit false survives
        // reload and older clients saving unrelated policy fields without the option.
        const string oldProfile="""{"Club":"LAB","AgentUser":"USER","ReleasePublicKey":null,"Ssh":{"AdminUser":"operator","PublicKey":"fixture","AllowPreviewMsi":false}}""";
        var legacy=Database.Decode<BootstrapDefaults>(oldProfile);
        var optedOut=Database.Decode<BootstrapDefaults>(oldProfile[..^1]+",\"AutoRefreshSshLogin\":false}");
        var omitted=new BootstrapDefaultsChange(legacy.Club,legacy.AgentUser,legacy.ReleasePublicKey,legacy.Ssh);
        if(!legacy.AutoRefreshSshLogin||optedOut.AutoRefreshSshLogin||!omitted.Resolve(null).AutoRefreshSshLogin||
           omitted.Resolve(optedOut).AutoRefreshSshLogin||!(omitted with{AutoRefreshSshLogin=true}).Resolve(optedOut).AutoRefreshSshLogin||
           (omitted with{AutoRefreshSshLogin=false}).Resolve(legacy).AutoRefreshSshLogin||
           Database.Decode<BootstrapDefaults>(Database.Json(optedOut)).AutoRefreshSshLogin)
            throw new Exception("SSH refresh default/persisted opt-out migration");
        Console.WriteLine("PASS: missing SSH refresh defaults on; explicit false preserved after reload and omitted update");
        var root=Path.Combine(Path.GetTempPath(),"f5-ssh-candidate-"+Guid.NewGuid().ToString("N"));
        try{
            var db=new Database(root);var now=DateTimeOffset.UtcNow;var id=new string('a',32);var other=new string('b',32);
            string KeyMaterial(byte tail){var b=new byte[51];System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b,11);System.Text.Encoding.ASCII.GetBytes("ssh-ed25519").CopyTo(b,4);System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(15),32);b[50]=tail;return "ssh-ed25519 "+Convert.ToBase64String(b);}
            var policy=new SshProfile("admin",KeyMaterial(1));var host=new SshHostObservation("PC-01",KeyMaterial(2),policy.PublicKey,policy.AdminUser);
            var report=new StationPreparationReport(1,id,now,"configured","running",null,null,"unknown","unknown",SshHost:host);
            using var c=db.Open();using var t=c.BeginTransaction();
            SshMaintenance.SelfTest(c,t,report,policy);
            void Put(string station,string ip,StationPreparationReport r,SshProfile? p)=>Observe(c,t,station,ip,r,p,now);
            Candidate? Read(string station)=>EquipmentHistory.Read<Candidate>(c,t,Key(station));
            Put(id,"192.168.10.2",report,null);Put(id,"8.8.8.8",report,policy);Put(id,"192.168.10.2",report with{At=now.AddHours(-1)},policy);
            if(Read(id)!=null)throw new Exception("Untrusted SSH evidence accepted");
            Put(id,"192.168.10.2",report,policy);if(Read(id)?.State!="candidate")throw new Exception("SSH candidate missing");
            Put(id,"192.168.10.3",report,policy);if(Read(id)?.State!="candidate")throw new Exception("Repeated snapshot changed binding");
            if(!Eligible(Read(id),policy,now)||Eligible(Read(id),null,now)||Eligible(Read(id),policy,now.AddMinutes(11))||
               Eligible(Read(id)! with{LastProbe=now},policy,now))throw new Exception("SSH probe eligibility");
            Put(id,"192.168.10.2",report with{At=now.AddSeconds(1)},policy);
            if(Read(id)?.ObservedAt!=now.AddSeconds(1))throw new Exception("SSH recheck freshness");
            Put(other,"192.168.10.4",report with{StationId=other},policy);if(Read(other)?.State!="conflict")throw new Exception("Duplicate host key accepted");
            Put(id,"192.168.10.3",report with{At=now.AddSeconds(2)},policy);
            Put(id,"192.168.10.2",report with{At=now.AddSeconds(3)},policy);
            if(Read(id) is not {State:"conflict",Ip:"192.168.10.2"}||Read(id)?.HostPublicKey!=host.HostPublicKey)throw new Exception("SSH conflict replaced original");
            if(Explain(c,t,Read(id)!) is not {Reason:"duplicate-key",Blocked:true})throw new Exception("Missing duplicate SSH key detail");
            var changed=report with{At=now.AddSeconds(4),SshHost=host with{HostPublicKey=KeyMaterial(7)}};
            Put(id,"192.168.10.3",changed,policy);
            Put(id,"192.168.10.9",changed with{At=now.AddSeconds(3)},policy);
            if(Read(id) is not {State:"conflict",Ip:"192.168.10.2",AutoPending:false,Conflict:{Ip:"192.168.10.3"} latest}||
               latest.HostPublicKey!=changed.SshHost!.HostPublicKey||latest.ObservedAt!=changed.At||Eligible(Read(id),policy,now))
                throw new Exception("SSH conflict evidence lost or stale report accepted");
            if(!BlocksFreshInstall(c,t,"192.168.10.2",null)||
               !BlocksFreshInstall(c,t,"192.168.10.3",null)||
               !BlocksFreshInstall(c,t,"192.168.10.99","pc-01")||
               BlocksFreshInstall(c,t,"192.168.10.99","PC-99"))
                throw new Exception("Fresh SSH deployment must exclude existing and conflicting stations");
            if(Explain(c,t,Read(id)!) is not {Reason:"host-key",Blocked:false})throw new Exception("Missing host key change");
            var request=new RecoveryRequest(true,Fingerprint(host.HostPublicKey),Fingerprint(changed.SshHost!.HostPublicKey),changed.At);
            if(ClaimRecovery(c,t,id,request with{Confirm=false},policy,now)!=null||
               ClaimRecovery(c,t,id,request with{ObservedAt=now},policy,now)!=null)throw new Exception("Unconfirmed or stale recovery");
            var recovery=ClaimRecovery(c,t,id,request,policy,now)??throw new Exception("Recovery not claimed");
            if(ClaimRecovery(c,t,id,request,policy,now)!=null||
               !FinishRecovery(c,t,recovery,request,policy,now,now,"test","denied")||Read(id)?.State!="conflict")
                throw new Exception("Failed recovery replaced original");
            var retry=now.AddSeconds(31);
            recovery=ClaimRecovery(c,t,id,request,policy,retry)??throw new Exception("Recovery retry not claimed");
            if(!FinishRecovery(c,t,recovery,request,policy,retry,retry,"test","verified")||
               Read(id) is not {State:"candidate",Conflict:null,ProbeState:"verified",AutoPending:false}||
               Read(id)?.HostPublicKey!=changed.SshHost!.HostPublicKey||
               EquipmentHistory.Read<RecoveryHistory[]>(c,t,"station-ssh-recovery-history:"+id)?.Length!=1)
                throw new Exception("Verified recovery not persisted");
            if(MaintenanceTarget(c,t,id,policy,retry)==null||
               MaintenanceTarget(c,t,id,null,retry)!=null||
               MaintenanceTarget(c,t,id,policy,retry.AddMinutes(11))!=null||
               MaintenanceTarget(c,t,other,policy,retry)!=null)
                throw new Exception("Maintenance requires fresh verified unambiguous station binding");
            if(ConsoleFor(c,t,id,policy,retry) is not {AdminUser:"admin",Machine:"PC-01",Ip:"192.168.10.3"} address||
               address.ExpiresAt>retry.AddMinutes(10)||ConsoleFor(c,t,id,policy,address.ExpiresAt)!=null||
               ConsoleFor(c,t,id,policy with{PublicKey=KeyMaterial(9)},retry)!=null||ConsoleFor(c,t,id,null,retry)!=null)
                throw new Exception("Console details require fresh, verified identity and policy");
            var fresh=new string('c',32);var manual=new string('d',32);var recheck=new string('e',32);
            StationPreparationReport New(string station,byte key)=>report with{StationId=station,SshHost=host with{HostPublicKey=KeyMaterial(key)}};
            Observe(c,t,fresh,"192.168.10.5",New(fresh,3),policy,now,true);
            Observe(c,t,manual,"192.168.10.6",New(manual,4),policy,now,true);
            Observe(c,t,recheck,"192.168.10.7",New(recheck,5),policy,now,false);
            if(!AutoEligible(Read(fresh),policy,now)||AutoEligible(Read(recheck),policy,now)||
               AutoEligible(Read(fresh),policy,now.AddMinutes(11)))throw new Exception("Initial-only SSH eligibility");
            if(Claim(c,t,fresh,policy,now,true) is not {AutoPending:false,ProbeOrigin:"initial",ProbeState:"checking"}||
               Claim(c,t,fresh,policy,now.AddMinutes(1),true)!=null||
               Claim(c,t,manual,policy,now,false) is not {AutoPending:false,ProbeOrigin:"manual"}||
               Claim(c,t,manual,policy,now.AddMinutes(1),true)!=null||
               Claim(c,t,recheck,policy,now,true)!=null)throw new Exception("SSH durable attempt claim");
            Observe(c,t,fresh,"192.168.10.5",New(fresh,3) with{At=now.AddSeconds(1)},policy,now,true);
            if(Read(fresh)?.AutoPending!=false)throw new Exception("SSH telemetry re-armed attempt");
            var claimedFresh=Read(fresh)!;var claimedManual=Read(manual)!;
            if(FinishProbe(c,t,claimedFresh,null,now.AddSeconds(2),"verified")||
               Read(fresh) is not {ProbeState:"invalidated",AutoPending:false}||
               MaintenanceTarget(c,t,fresh,policy,now.AddSeconds(2))!=null||
               FinishProbe(c,t,claimedFresh,policy,now.AddSeconds(2),"verified"))
                throw new Exception("Stale SSH policy result accepted or replayed");
            if(!FinishProbe(c,t,claimedManual,policy,now.AddSeconds(2),"verified")||
               Read(manual)?.ProbeState!="verified"||MaintenanceTarget(c,t,manual,policy,now.AddSeconds(2))==null)
                throw new Exception("Current SSH probe result not persisted");
            var stale=Claim(c,t,recheck,policy,now,false)??throw new Exception("Manual recheck not claimed");
            if(FinishProbe(c,t,stale,policy,now.AddMinutes(11),"verified")||Read(recheck)?.ProbeState!="invalidated")
                throw new Exception("Expired SSH observation accepted");
            // New evidence without a host key revokes a previously verified channel.
            // Older/replayed evidence cannot re-enable it; a fresh matching report permits only a new manual probe.
            var lost=New(manual,4) with{At=now.AddSeconds(3),SshService="stopped",SshHost=null};
            Observe(c,t,manual,"192.168.10.6",lost,policy,now.AddSeconds(3),false);
            if(Read(manual) is not {ProbeState:"unconfirmed",AutoPending:false}||
               MaintenanceTarget(c,t,manual,policy,now.AddSeconds(3))!=null||Eligible(Read(manual),policy,now.AddSeconds(40)))
                throw new Exception("Lost SSH evidence must revoke verification");
            Observe(c,t,manual,"192.168.10.6",New(manual,4) with{At=now.AddSeconds(2)},policy,now.AddSeconds(4),false);
            if(Read(manual)?.ProbeState!="unconfirmed")throw new Exception("Replayed SSH evidence restored verification");
            Observe(c,t,manual,"192.168.10.6",New(manual,4) with{At=now.AddSeconds(5)},policy,now.AddSeconds(5),true);
            if(Read(manual) is not {ProbeState:null,AutoPending:false}||
               MaintenanceTarget(c,t,manual,policy,now.AddSeconds(5))!=null||!Eligible(Read(manual),policy,now.AddSeconds(40)))
                throw new Exception("Fresh SSH evidence must require explicit new probe");
            var shifted=New(manual,4) with{At=now.AddSeconds(6)};
            Observe(c,t,manual,"192.168.10.21",shifted,policy,now.AddSeconds(6));
            if(Explain(c,t,Read(manual)!) is not {Reason:"ip"}||Read(manual)?.Ip!="192.168.10.6")
                throw new Exception("SSH address move must keep the original binding until verified");
            Observe(c,t,manual,"192.168.10.6",shifted with{At=now.AddSeconds(7)},policy,now.AddSeconds(7));
            if(Read(manual) is not {State:"candidate",Conflict:null,ProbeState:null,LastProbe:null}||
               MaintenanceTarget(c,t,manual,policy,now.AddSeconds(7))!=null||!Eligible(Read(manual),policy,now.AddSeconds(7)))
                throw new Exception("Returned SSH identity requires a new probe, not a new pin");
            Observe(c,t,manual,"192.168.10.5",shifted with{At=now.AddSeconds(8)},policy,now.AddSeconds(8));
            if(Explain(c,t,Read(manual)!) is not {Reason:"duplicate-ip",Blocked:true})throw new Exception("Missing duplicate IP detail");
            Observe(c,t,manual,"192.168.10.6",shifted with{At=now.AddSeconds(9),SshHost=StationPreparation.NormalizeHost(shifted.SshHost! with{Machine="pc-01"})},policy,now.AddSeconds(9));
            if(Read(manual)?.State!="candidate")throw new Exception("Windows machine names are case insensitive");
            Console.WriteLine("PASS: SSH address changes, duplicate hosts and fresh matching evidence after conflict");
            var abandoned=new string('f',32);
            Observe(c,t,abandoned,"192.168.10.8",New(abandoned,6),policy,now,true);
            Observe(c,t,abandoned,"192.168.10.8",New(abandoned,6) with{At=now.AddSeconds(1)},policy,now,false);
            if(Read(abandoned) is not {AutoPending:true} armed||!AutoEligible(armed,policy,now)||AutoEligible(armed with{ObservedAt=now.AddMinutes(11)},policy,now.AddMinutes(11)))throw new Exception("Matching recheck must preserve but not extend pending initial attempt");
            Claim(c,t,abandoned,policy,now,true);
            // Only a previously verified unchanged binding may re-confirm after evidence disappears.
            var transient=new string('9',32);var known=New(transient,14);
            Observe(c,t,transient,"192.168.10.39",known,policy,now,false);
            var prior=Claim(c,t,transient,policy,now,false)??throw new Exception("Prior verified probe");
            if(!FinishProbe(c,t,prior,policy,now,"verified"))throw new Exception("Prior verification");
            var gone=now.AddMinutes(1);var back=gone.AddSeconds(1);
            Observe(c,t,transient,"192.168.10.39",known with{At=gone,SshHost=null,SshService="stopped"},policy,gone,autoReconfirm:true);
            Observe(c,t,transient,"192.168.10.39",known with{At=back},policy,back,autoReconfirm:true);
            if(Read(transient) is not {AutoPending:true,AutoReconfirm:true,AutoRequiresPolicy:true}||!AutoEligible(Read(transient),policy,back))
                throw new Exception("Unchanged verified binding not armed");
            var again=Claim(c,t,transient,policy,back,true)??throw new Exception("Reconfirmation not claimed");
            if(again.ProbeOrigin!="refresh"||!FinishProbe(c,t,again,policy,back,"denied"))throw new Exception("Reconfirmation failure");
            Observe(c,t,transient,"192.168.10.39",known with{At=back.AddSeconds(1),SshHost=null,SshService="stopped"},policy,back.AddSeconds(1),autoReconfirm:true);
            Observe(c,t,transient,"192.168.10.39",known with{At=back.AddSeconds(2)},policy,back.AddSeconds(2),autoReconfirm:true);
            if(Read(transient)?.AutoPending!=false)throw new Exception("Denied login re-armed");
            // Refreshes are explicitly opted in by the caller and can only follow a successful pinned login.
            var recurring=new string('1',32);var good=New(recurring,11);
            Observe(c,t,recurring,"192.168.10.31",good,policy,now,false);
            var initialManual=Claim(c,t,recurring,policy,now,false)??throw new Exception("Initial manual claim");
            if(!FinishProbe(c,t,initialManual,policy,now,"verified")||RefreshEligible(Read(recurring),policy,now.AddMinutes(4)))throw new Exception("Refresh too early");
            var due=now.AddMinutes(5);
            Observe(c,t,recurring,"192.168.10.31",good with{At=due.AddSeconds(-20)},policy,due,false);
            if(!RefreshEligible(Read(recurring),policy,due)||RefreshEligible(Read(recurring),null,due)||
               Claim(c,t,recurring,policy,due,true)!=null||RefreshEligible(Read(recurring)! with{ObservedAt=now.AddMinutes(-11)},policy,due))
                throw new Exception("Refresh requires opt-in and current matching report");
            var refresh=Claim(c,t,recurring,policy,due,true,refresh:true)??throw new Exception("Refresh claim missing");
            if(refresh.ProbeOrigin!="refresh"||Claim(c,t,recurring,policy,due,true,refresh:true)!=null||
               Claim(c,t,recurring,policy,due,true,refresh:true,expected:initialManual)!=null||
               !FinishProbe(c,t,refresh,policy,due.AddSeconds(1),"denied"))throw new Exception("Refresh claim or failure invalid");
            var later=due.AddMinutes(5);
            Observe(c,t,recurring,"192.168.10.31",good with{At=later},policy,later,false);
            if(RefreshEligible(Read(recurring),policy,later)||Claim(c,t,recurring,policy,later,true,refresh:true)!=null)
                throw new Exception("Failed refresh retried automatically");
            var retryManual=Claim(c,t,recurring,policy,later,false)??throw new Exception("Manual recovery unavailable");
            if(!FinishProbe(c,t,retryManual,policy,later,"verified"))throw new Exception("Manual login not accepted");
            var nextDue=later.AddMinutes(5);
            Observe(c,t,recurring,"192.168.10.31",good with{At=nextDue},policy,nextDue,false);
            var cancelled=Claim(c,t,recurring,policy,nextDue,true,refresh:true)??throw new Exception("Refresh after successful manual login missing");
            if(FinishProbe(c,t,cancelled,null,nextDue,"verified")||Read(recurring)?.ProbeState!="invalidated"||RefreshEligible(Read(recurring),policy,nextDue.AddMinutes(5)))
                throw new Exception("Revoked policy or cancellation must invalidate refresh");
            Console.WriteLine("PASS: opt-in refresh cadence, durable claim, no automatic retry after failure, manual recovery and revocation (no network)");
            // A ready station after a hundred earlier pending records must reach the online-club filter.
            var lastId="";
            for(int i=0;i<101;i++){
                lastId=Guid.NewGuid().ToString("N");
                var queued=New(lastId,(byte)(100+i)) with{At=now.AddMilliseconds(i)};
                Observe(c,t,lastId,"192.168.11."+(i+1),queued,policy,now.AddSeconds(1),true);
            }
            t.Commit();
            if(!Pending(db,now.AddSeconds(1)).Any(x=>x.Id==lastId))
                throw new Exception("Eligible station hidden by truncated queue");
            if(Pending(db,now).Any(x=>x.Id==fresh||x.Id==manual||x.Id==recheck||x.Id==abandoned))throw new Exception("Claim replay after database reopen");
            Console.WriteLine("PASS: SSH candidate identity, freshness, collision and durable one-time attempt (no network)");
        }finally{SqliteConnection.ClearAllPools();try{Directory.Delete(root,true);}catch{}}
    }
}
