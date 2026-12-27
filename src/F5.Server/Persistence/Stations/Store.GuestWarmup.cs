using F5.Shared;
sealed partial class Store {
    // Volatile by design; a restart requires a fresh normal heartbeat, never revives old attempts.
    sealed record WarmupContact(DateTimeOffset Observed,string? Attempt=null,DateTimeOffset? Started=null,bool Advanced=false,string? SessionId=null);
    readonly Dictionary<string,WarmupContact> guestWarmups=new(StringComparer.Ordinal);
    void GuestWarmupNormalContact(string id,DateTimeOffset now){
        if(guestWarmups.Count>records.Count+32){foreach(var key in guestWarmups.Keys.Where(key=>FindStation(key)==null).ToArray())guestWarmups.Remove(key);}
        guestWarmups[id]=new(now);
    }
    internal string GuestWarmupHeartbeat(string id,string attempt,DateTimeOffset now,bool externalConflict=false,bool advanced=false,string? sessionId=null){
        lock(gate){
            var index=records.FindIndex(pc=>pc.Id==id);
            if(index<0||!Guid.TryParseExact(attempt,"N",out _)||!guestWarmups.TryGetValue(id,out var previous)||
                !GuestWarmupPolicy.Fresh(previous.Observed,now))return "unavailable";
            var pc=records[index];
            if(pc.ServiceLastSeen is not {} seen||seen>now||now-seen>=TimeSpan.FromSeconds(45)||!GuestWarmupPolicy.Fresh(pc.LastSeen??default,now))return "unavailable";
            var started=previous.Started??now;
            if(!GuestWarmupPolicy.WithinBudget(started,now)||previous.Attempt!=null&&(previous.Attempt!=attempt||previous.Advanced!=advanced||
                previous.SessionId!=null&&previous.SessionId!=sessionId||previous.SessionId==null&&sessionId!=null&&!advanced))return "unavailable";
            // No dispatch or lease acquisition. Ordinary inventory may stay queued until the next regular heartbeat.
            if(externalConflict||pc.Jobs.Any(j=>j.State=="delivered"||j.State=="queued"&&!j.WaitForDesktop&&j.Kind!="inventory"))return "conflict";
            var updated=pc with{LastSeen=now};
            SaveMany([updated]);records[index]=updated;guestWarmups[id]=new(now,attempt,started,advanced,sessionId);
            return "ok";
        }
    }
    internal static void GuestWarmupSelfTest(){
        var root=Directory.CreateTempSubdirectory("f5-warmup-");
        try{
            var store=new Store(new Database(root.FullName));store.ConfigureClub("LAB");
            var pc=store.CreateBatch([new EnrollmentRow("LAB-01","LAB-01","LAB")]).Single();
            var at=DateTimeOffset.UtcNow;var attempt=Guid.NewGuid().ToString("N");
            if(store.GuestWarmupHeartbeat(pc.Id,attempt,at)!="unavailable")throw new Exception("Warmup made unobserved station online");
            store.Poll(pc.Id,null,true,new ServiceHeartbeat(ReleaseVersion.Current));store.Poll(pc.Id,null,false,remoteCommands:true);
            var record=store.FindStation(pc.Id)!;at=record.LastSeen!.Value;
            var boundSession=Guid.NewGuid().ToString("N");
            if(store.GuestWarmupHeartbeat(pc.Id,attempt,at,sessionId:boundSession)!="ok")throw new Exception("Warmup did not start after normal heartbeat");
            var inventory=store.Queue(pc.Id,"inventory",origin:DeviceOpsDefaults.Server.AdminJobOrigin);
            if(inventory?.State!="queued")throw new Exception("Fixture inventory not queued");
            for(int seconds=5;seconds<=40;seconds+=5){
                var now=at.AddSeconds(seconds);var index=store.records.FindIndex(x=>x.Id==pc.Id);
                store.records[index]=store.records[index] with{ServiceLastSeen=now};
                if(store.GuestWarmupHeartbeat(pc.Id,attempt,now,sessionId:boundSession)!="ok"||store.FindStation(pc.Id)!.Jobs.Single().State!="queued")throw new Exception("Warmup claimed queue or lost healthy policy");
            }
            var latest=at.AddSeconds(40);
            if(store.GuestWarmupHeartbeat(pc.Id,Guid.NewGuid().ToString("N"),latest,sessionId:boundSession)!="unavailable"||store.GuestWarmupHeartbeat(pc.Id,attempt,latest,sessionId:Guid.NewGuid().ToString("N"))!="unavailable"||store.GuestWarmupHeartbeat(pc.Id,attempt,latest)!="unavailable"||store.GuestWarmupHeartbeat(pc.Id,attempt,latest.AddSeconds(30),sessionId:boundSession)!="unavailable")throw new Exception("Warmup replay or expired policy accepted");
            store.Poll(pc.Id,null,true,new ServiceHeartbeat(ReleaseVersion.Current));
            if(store.Poll(pc.Id,null,false,remoteCommands:true)?.Id!=inventory.Id)throw new Exception("Normal heartbeat no longer delivers pending inventory");
            if(store.GuestWarmupHeartbeat(pc.Id,Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow)!="conflict")throw new Exception("Delivered job conflict ignored");
            var anonymous=store.CreateBatch([new EnrollmentRow("LAB-02","LAB-02","LAB")]).Single();
            store.Poll(anonymous.Id,null,true,new ServiceHeartbeat(ReleaseVersion.Current));store.Poll(anonymous.Id,null,false,remoteCommands:true);
            var basicAttempt=Guid.NewGuid().ToString("N");var now2=DateTimeOffset.UtcNow;
            if(store.GuestWarmupHeartbeat(anonymous.Id,basicAttempt,now2)!="ok"||store.GuestWarmupHeartbeat(anonymous.Id,basicAttempt,now2,sessionId:boundSession)!="unavailable")throw new Exception("Anonymous ordinary launch changed ownership");
            store.Poll(anonymous.Id,null,false,remoteCommands:true);var plusAttempt=Guid.NewGuid().ToString("N");now2=DateTimeOffset.UtcNow;
            if(store.GuestWarmupHeartbeat(anonymous.Id,plusAttempt,now2,advanced:true)!="ok"||store.GuestWarmupHeartbeat(anonymous.Id,plusAttempt,now2,advanced:true,sessionId:boundSession)!="ok"||
                store.GuestWarmupHeartbeat(anonymous.Id,plusAttempt,now2,advanced:true)!="unavailable"||store.GuestWarmupHeartbeat(anonymous.Id,plusAttempt,now2,advanced:true,sessionId:Guid.NewGuid().ToString("N"))!="unavailable")throw new Exception("Explicit advanced sign-in cannot rebind or fall back anonymous");
            if(GuestWarmupPolicy.WithinBudget(at,at.AddMinutes(60))||GuestWarmupPolicy.Fresh(at,at.AddSeconds(30))||!GuestWarmupPolicy.Fresh(at,at.AddSeconds(29))||GuestWarmupPolicy.CanRenew(at,at.AddSeconds(29),at.AddSeconds(30))||!GuestWarmupPolicy.CanRenew(at,at.AddSeconds(4),at.AddSeconds(5)))throw new Exception("Warmup budget or original TTL changed");
            Console.WriteLine("PASS: local game warmup liveness, strict original lease, no queue delivery, attempt fence and conflict");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();root.Delete(true);}
    }
}
