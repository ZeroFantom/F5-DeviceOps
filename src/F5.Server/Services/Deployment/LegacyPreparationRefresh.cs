using F5.Shared;
using System.Globalization;

/// <summary>Compatibility bridge for old Service that only reported SSH on changed IP. Local read-only telemetry only.</summary>
internal static class LegacyPreparationRefresh {
    internal const string Origin="automatic-legacy-preparation";
    internal static TimeSpan Interval(string id)=>TimeSpan.FromSeconds(300+(id.Length>=2&&byte.TryParse(id.AsSpan(0,2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var seed)?seed%121:120));
    internal static Job? LastJob(IEnumerable<Job> jobs)=>jobs.Where(j=>j.Kind==MaintenanceJobs.PreparationRecheck).OrderByDescending(j=>j.Created).FirstOrDefault();
    internal static bool Cooldown(IEnumerable<Job> jobs,string id,DateTimeOffset now){
        var job=LastJob(jobs);if(job==null)return true;
        if(job.State is "queued" or "delivered")return false;
        var at=job.Updated??job.Created;return at<=now&&now-at>=(job.State=="completed"?Interval(id):TimeSpan.FromMinutes(15));
    }
    internal static bool TryQueue(Database db,Store store,AgentView pc,BootstrapDefaults policy,DateTimeOffset now,bool supported,bool eligible){
        if(!supported||!eligible||!policy.AutoLegacyMigration||!policy.AutoRefreshSshLogin||!pc.ServiceOnline||
            !pc.Club.Equals(policy.Club,StringComparison.OrdinalIgnoreCase)||!ReleaseVersion.UpdateCompatible(pc.ServiceVersion)||
            Version.Parse(pc.ServiceVersion!)>=Version.Parse(ReleaseVersion.Current)||
            pc.Snapshot?.AgentVersion is {} agent&&agent!=pc.ServiceVersion||store.PcBusy(pc.Id)||
            !Cooldown(pc.Jobs,pc.Id,now)||!StationSshTrust.LegacyPreparationDue(db,pc.Id,policy.Ssh,now,Interval(pc.Id)))return false;
        return store.QueueLegacyPreparation(pc.Id,pc.ServiceVersion!,policy.Club,now)?.Status=="queued";
    }
    // Synthetic: a previously verified 1.2.2 station with unchanged IP has aged out of both SSH gates.
    internal static void SelfTest(){
        var root=Directory.CreateTempSubdirectory("f5-legacy-refresh-");
        try{
            var now=DateTimeOffset.UtcNow;var db=new Database(root.FullName);var store=new Store(db);store.ConfigureClub("LAB");
            var id=store.CreateBatch([new("PC-01","PC-01","LAB")])[0].Id;
            string KeyMaterial(byte tail){var b=new byte[51];System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b,11);System.Text.Encoding.ASCII.GetBytes("ssh-ed25519").CopyTo(b,4);System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(15),32);b[50]=tail;return "ssh-ed25519 "+Convert.ToBase64String(b);}
            var profile=new SshProfile("admin",KeyMaterial(1));var policy=new BootstrapDefaults("LAB","guest",null,profile);
            var heartbeat=new ServiceHeartbeat("1.2.2");store.Poll(id,null,true,heartbeat);
            AgentView Pc()=>store.Views().Single();
            var stale=new StationSshTrust.Candidate(id,"192.168.10.2","PC-01",KeyMaterial(2),profile.PublicKey,profile.AdminUser,now.AddMinutes(-12),"candidate","verified",now.AddMinutes(-8));
            void Save(StationSshTrust.Candidate row){using var c=db.Open();using var t=c.BeginTransaction();Database.Put(c,t,"settings",StationSshTrust.Key(id),Database.Json(row));t.Commit();}
            void Check(bool good,string label){if(!good)throw new InvalidOperationException("Legacy preparation: "+label);}
            bool Queue(BootstrapDefaults? p=null,bool supported=true,bool eligible=true,AgentView? pc=null)=>TryQueue(db,store,pc??Pc(),p??policy,now,supported,eligible);
            string? Issue()=>LegacyTransitionDiagnostics.SshIssue(db,id,profile,now);
            var absent=Issue();
            Check(absent!=null&&!Queue(),"missing SSH evidence has a next step but cannot queue");
            Save(stale with{Id="other",State="conflict"});
            Check(Issue()==absent,"another station's conflict must not be shown");
            Save(stale with{State="conflict"});
            Check(Issue()?.Contains("Конфликт")==true,"conflict requires fingerprint review");
            Save(stale with{ProbeState="denied"});
            Check(Issue() is {} denied&&denied.Contains("Подготовка")&&!denied.Contains(stale.Ip)&&
                !denied.Contains(stale.HostPublicKey)&&!denied.Contains(stale.AdminUser),"failed probe action without credentials");
            Save(stale with{ProbeState="checking",LastProbe=now.AddSeconds(-5)});
            Check(Issue()?.Contains("Ожидается результат")==true,"probe in progress");
            Save(stale with{ProbeState="checking",LastProbe=now.AddMinutes(-2)});
            Check(Issue()?.Contains("Подготовка")==true,"interrupted probe cannot keep promising a result");
            Save(stale);
            Check(Issue()==null,"verified old report still uses the automatic refresh explanation");
            var component=new SshDeployment.ComponentDiagnostic("running","present","present",UpdaterVersion:"1.2.2");
            Check(LegacyTransitionDiagnostics.ComponentIssue(component with{UpdaterVersion=null}).Contains("Updater")&&
                LegacyTransitionDiagnostics.ComponentIssue(component with{AgentFiles="unsafe"}).Contains("Agent"),
                "unknown updater and unsafe agent have distinct actions");
            Check(!LegacyTransitionDiagnostics.PreflightIssue(component).Contains("признаки входа")&&
                LegacyTransitionDiagnostics.PreflightIssue(component with{InteractiveLogons="present"}).Contains("RDP"),
                "an inconclusive preflight must not invent a logged-in user");
            Check(LegacyTransitionDiagnostics.RecentWait(now,stale.LastProbe,now)&&
                !LegacyTransitionDiagnostics.RecentWait(now,now.AddSeconds(1),now.AddSeconds(2))&&
                !LegacyTransitionDiagnostics.RecentWait(now,stale.LastProbe,now.AddMinutes(4)),
                "a fresh login or an expired preflight invalidates an old explanation");
            using(var c=db.Open())Check(EquipmentHistory.Read<StationSshTrust.Candidate>(c,null,StationSshTrust.Key(id))==stale,
                "diagnostic read leaves the existing SSH evidence unchanged");
            Console.WriteLine("PASS: safe legacy SSH diagnostics, station isolation, expiry and read-only evidence");
            Save(stale with{Id="wrong-station"});Check(!Queue(),"mismatched stored station identity");Save(stale with{State="conflict"});Check(!Queue(),"conflicted pin");
            Save(stale with{ProbeState="unconfirmed"});Check(!Queue(),"unconfirmed identity");Save(stale with{ProbeState="denied"});Check(!Queue(),"failed login requires review");
            Save(stale with{ObservedAt=now.AddMinutes(-1)});Check(!Queue(),"fresh report");Save(stale);
            using(var c=db.Open())Check(StationSshTrust.MaintenanceTarget(c,null,id,profile,now)==null&&
                !StationSshTrust.RefreshEligible(stale,profile,now),"old report really blocks direct SSH and automatic login");
            Check(!Queue(policy with{AutoLegacyMigration=false})&&!Queue(policy with{AutoRefreshSshLogin=false})&&
                !Queue(policy with{Club="OTHER"})&&!Queue(supported:false)&&!Queue(eligible:false)&&!Queue(pc:Pc() with{ServiceOnline=false}),"disabled, wrong club, unsupported, unsafe or offline");
            var busy=store.Batch(new BatchJob([id],MaintenanceJobs.PreparationRecheck)).Single();Check(busy.Status=="queued"&&!Queue(),"busy station, no duplicate");
            var issued=store.Poll(id,null,true,heartbeat);Check(issued?.Id==busy.JobId&&store.Complete(id,issued!.Id,new("completed","fixture"),true),"old service job/result contract");
            Check(!Queue(),"manual recent report job suppresses automatic duplicate");
            // A second old station has not been rechecked; request exactly one new job. No pin changes.
            var second=store.CreateBatch([new("PC-02","PC-02","LAB")])[0].Id;store.Poll(second,null,true,heartbeat);
            var candidate=stale with{Id=second,Ip="192.168.10.3",Machine="PC-02",HostPublicKey=KeyMaterial(3)};
            using(var c=db.Open())using(var t=c.BeginTransaction()){Database.Put(c,t,"settings",StationSshTrust.Key(second),Database.Json(candidate));t.Commit();}
            Save(stale with {HostPublicKey=candidate.HostPublicKey});
            Check(Issue()?.Contains("Конфликт")==true,"key collision also blocks the first verified station");
            Save(stale with {Ip=candidate.Ip});
            Check(Issue()?.Contains("Конфликт")==true,"address collision also blocks the first verified station");
            Save(stale);
            Check(Issue()==null,"cleared collision does not leave a stale diagnostic");
            var pc2=store.Views().Single(x=>x.Id==second);
            Check(TryQueue(db,store,pc2,policy,now,true,true)&&!TryQueue(db,store,pc2,policy,now,true,true),"one automatic job only");
            var job=store.Poll(second,null,true,heartbeat);Check(job is {Kind:MaintenanceJobs.PreparationRecheck,Origin:Origin}&&store.Complete(second,job.Id,new("completed","fixture"),true),"old Service receives the existing local read-only job");
            using(var c=db.Open())Check(EquipmentHistory.Read<StationSshTrust.Candidate>(c,null,StationSshTrust.Key(second))==candidate&&
                StationSshTrust.MaintenanceTarget(c,null,second,profile,now)==null,"queue/result cannot refresh trust without authenticated station report");
            // The old Service sends its actual matching observation after the read-only job;
            // only that report (never the job result) refreshes the candidate, preserving the pin and login timestamp.
            var refreshedAt=now.AddSeconds(1);
            var report=new StationPreparationReport(1,second,refreshedAt,"unknown","running",null,null,"unknown","unknown",SshHost:new(candidate.Machine,candidate.HostPublicKey,profile.PublicKey,profile.AdminUser));
            using(var c=db.Open())using(var t=c.BeginTransaction()){
                StationSshTrust.Observe(c,t,second,candidate.Ip,report,profile,refreshedAt,autoReconfirm:true);t.Commit();
            }
            using(var c=db.Open()){
                var refreshed=EquipmentHistory.Read<StationSshTrust.Candidate>(c,null,StationSshTrust.Key(second));
                Check(refreshed?.ObservedAt==refreshedAt&&refreshed.HostPublicKey==candidate.HostPublicKey&&refreshed.LastProbe==candidate.LastProbe&&
                    StationSshTrust.RefreshEligible(refreshed,profile,refreshedAt),"matching fresh report restores eligibility, without replacing identity or manufacturing login");
            }
            var reopened=new Store(new Database(root.FullName));reopened.Poll(second,null,true,heartbeat);
            Check(!TryQueue(db,reopened,reopened.Views().Single(x=>x.Id==second),policy,now,true,true),"restart retains cadence and dedup");
            Check(Cooldown([job! with{State="completed",Created=now.AddMinutes(-20),Updated=now.AddMinutes(-8)}],second,now)&&
                !Cooldown([job! with{State="failed",Created=now.AddMinutes(-20),Updated=now.AddMinutes(-8)}],second,now),"success cadence and failure backoff");
            Console.WriteLine("PASS: old unchanged-IP station refresh via authenticated Service preparation job, durable dedup/backoff, unchanged pin, no SSH admission bypass");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();root.Delete(true);}
    }
}

sealed partial class Store {
    // Under the existing Store lock, recheck current service/club and persisted job history before queueing.
    internal MaintenanceReceipt? QueueLegacyPreparation(string id,string expectedVersion,string club,DateTimeOffset now){
        lock(gate){
            var a=FindStation(id);if(a==null||!ServiceOnline(a)||a.ServiceVersion!=expectedVersion||!ReleaseVersion.UpdateCompatible(expectedVersion)||Version.Parse(expectedVersion)>=Version.Parse(ReleaseVersion.Current)||!a.Club.Equals(club,StringComparison.OrdinalIgnoreCase)||
                a.Snapshot?.AgentVersion is {} agent&&agent!=expectedVersion)return null;
            a=ExpiredCopy(a);
            if(!LegacyPreparationRefresh.Cooldown(a.Jobs,id,now)||a.Jobs.Any(j=>j.State is "queued" or "delivered"))return null;
            return BatchOne(id,new BatchJob([id],MaintenanceJobs.PreparationRecheck),LegacyPreparationRefresh.Origin,null);
        }
    }
}
