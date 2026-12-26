using F5.Shared;

/// <summary>Последние наблюдения Service. Не хранилище полномочий, не источник истины о гостевом сеансе.</summary>
internal sealed class ClubCompatibilityMonitor(Database? database=null) {
    readonly object gate=new();
    readonly Dictionary<string,StationCompatibilityObservation> latest=new(StringComparer.Ordinal);
    readonly Dictionary<string,string> stateEvidence=new(StringComparer.Ordinal);
    // Negative only: never persist an authorization, a positive event or an update attempt.
    // 32 boot IDs per station; on saturation deny rather than evict a blocked boot.
    const int BootLatchLimit=32;
    sealed record BootLatch(string[] Boots,bool Saturated=false);
    readonly Dictionary<string,BootLatch> volatileBootLatches=new(StringComparer.Ordinal);
    bool volatileBootOverflow;
    static string BootLatchKey(string id)=>"station-uwf-blocked-boots:v1:"+id;
    static bool BootId(string? boot)=>Guid.TryParseExact(boot,"N",out var value)&&value!=Guid.Empty&&value.ToString("N")==boot;
    static BootLatch EmptyLatch()=>new([]);
    static BootLatch AddBoot(BootLatch value,string boot){
        if(value.Saturated||value.Boots.Contains(boot,StringComparer.Ordinal))return value;
        return value.Boots.Length>=BootLatchLimit?value with{Saturated=true}:value with{Boots=[..value.Boots,boot]};
    }
    static BootLatch ValidateLatch(BootLatch? value){
        if(value==null)return EmptyLatch();
        if(value.Boots==null||value.Boots.Length>BootLatchLimit||value.Boots.Any(b=>!BootId(b))||
           value.Boots.Distinct(StringComparer.Ordinal).Count()!=value.Boots.Length)
            throw new InvalidDataException("Invalid blocked boot ledger");
        return value;
    }
    static bool Blocked(BootLatch value,UpdatePersistenceContext? context)=>value.Saturated||
        (context is {} c&&c.Valid()?value.Boots.Contains(c.BootId,StringComparer.Ordinal):value.Boots.Length!=0);
    static bool LedgerFailure(Exception e)=>e is Microsoft.Data.Sqlite.SqliteException or IOException or
        InvalidOperationException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException;
    internal bool BootBlocked(string id,UpdatePersistenceContext? context){
        lock(gate){
            if(volatileBootOverflow||Blocked(volatileBootLatches.GetValueOrDefault(id,EmptyLatch()),context))return true;
            if(database==null)return false;
            try{
                using var c=database.Open();
                return Blocked(ValidateLatch(EquipmentHistory.Read<BootLatch>(c,null,BootLatchKey(id))),context);
            }catch(Exception e) when(LedgerFailure(e)){return true;}
        }
    }
    internal void BlockBoot(string id,UpdatePersistenceContext? context){
        if(context is not {} boot||!boot.Valid()||!BootId(boot.BootId))return;
        lock(gate){
            var pending=volatileBootLatches.GetValueOrDefault(id,EmptyLatch());
            if(database!=null){
                try{
                    using var c=database.Open();using var t=c.BeginTransaction();
                    using(var station=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",id)))if(station.ExecuteScalar()==null)return;
                    var old=ValidateLatch(EquipmentHistory.Read<BootLatch>(c,t,BootLatchKey(id)));
                    var next=old;
                    foreach(var b in pending.Boots)next=AddBoot(next,b);
                    if(pending.Saturated)next=next with{Saturated=true};
                    next=AddBoot(next,boot.BootId);
                    if(next!=old)Database.Put(c,t,"settings",BootLatchKey(id),Database.Json(next));
                    t.Commit();volatileBootLatches.Remove(id);return;
                }catch(Exception e) when(LedgerFailure(e)){/* keep negative evidence in memory and deny on failed reads */}
            }
            if(volatileBootLatches.Count>=10000&&!volatileBootLatches.ContainsKey(id)){volatileBootOverflow=true;return;}
            volatileBootLatches[id]=AddBoot(pending,boot.BootId);
        }
    }
    internal sealed record MarkerAnomaly(string Kind,DateTimeOffset At);
    internal sealed record View(string Id,string Name,bool ServiceOnline,string Protection,string GuestSession,StationCompatibilityObservation? Observation,string StationState="unknown",MarkerAnomaly? FirstMarkerAnomaly=null,UwfHistoryEvidence? LastUwfHistory=null);
    static string AnomalyKey(string id)=>"station-state-first-anomaly:v1:"+id;
    const string UwfPrefix="station-uwf-history:v1:";
    static string UwfKey(string id)=>UwfPrefix+id;
    static string Key(string id)=>"station-state-baseline:v1:"+id;
    internal static string Compare(string? baseline,string marker)=>baseline==null?"baseline-created":baseline==marker?"same-marker":"changed-marker";
    static string ObserveMarker(Database? db,string id,StationStateObservation? observation,DateTimeOffset now){
        if(observation==null)return "unknown";
        if(db==null)return observation.State=="marker-present"?"unknown":observation.State;
        if(observation.State is not ("marker-present" or "foreign-marker"))return observation.State;
        try{
            using var c=db.Open();using var t=c.BeginTransaction();
            using(var station=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",id)))if(station.ExecuteScalar()==null)return "unknown";
            string state;
            if(observation.State=="foreign-marker")state="foreign-marker";
            else{
                var baseline=EquipmentHistory.Read<string>(c,t,Key(id));
                if(baseline==null)Database.Put(c,t,"settings",Key(id),Database.Json(observation.Marker!));
                state=Compare(baseline,observation.Marker!);
            }
            if((state is "changed-marker" or "foreign-marker")&&EquipmentHistory.Read<MarkerAnomaly>(c,t,AnomalyKey(id))==null)
                Database.Put(c,t,"settings",AnomalyKey(id),Database.Json(new MarkerAnomaly(state,now)));
            t.Commit();return state;
        }catch(Exception e) when(e is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException or System.Text.Json.JsonException){return "unknown";}
    }
    // Historical UI only. Admission always uses the fresh in-memory Latest report,
    // never this database snapshot. Write once on transition/boot or at most every 15 min.
    static void SaveUwfHistory(Database? db,string id,UwfHistoryEvidence? evidence){
        if(db==null||evidence==null)return;
        try{
            using var c=db.Open();using var t=c.BeginTransaction();
            using(var station=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",id)))if(station.ExecuteScalar()==null)return;
            var old=EquipmentHistory.Read<UwfHistoryEvidence>(c,t,UwfKey(id));
            if(old==null||old.BootId!=evidence.BootId||old.State!=evidence.State||old.BootAt!=evidence.BootAt||
               old.TransitionAt!=evidence.TransitionAt||evidence.ObservedAt-old.ObservedAt>=TimeSpan.FromMinutes(15))
                Database.Put(c,t,"settings",UwfKey(id),Database.Json(evidence));
            t.Commit();
        }catch(Exception e) when(e is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException or System.Text.Json.JsonException){}
    }
    Dictionary<string,UwfHistoryEvidence> LastUwfHistory(){
        var result=new Dictionary<string,UwfHistoryEvidence>(StringComparer.Ordinal);
        if(database==null)return result;
        try{
            using var c=database.Open();
            using var cmd=Database.Command(c,null,"SELECT id,payload FROM settings WHERE id LIKE 'station-uwf-history:v1:%'");
            using var reader=cmd.ExecuteReader();
            while(reader.Read()){
                var row=Database.Decode<UwfHistoryEvidence>(reader.GetString(1));
                if(row.Valid(new(row.BootId,["C:"]),row.ObservedAt))result[reader.GetString(0)[UwfPrefix.Length..]]=row;
            }
        }catch(Exception e) when(e is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException or System.Text.Json.JsonException){result.Clear();}
        return result;
    }
    internal void Forget(string id){
        lock(gate){
            latest.Remove(id);stateEvidence.Remove(id);
            if(database!=null){using var c=database.Open();using var t=c.BeginTransaction();Database.Execute(c,t,"DELETE FROM settings WHERE id=$id OR id=$anomaly OR id=$uwf OR id=$boot",("$id",Key(id)),("$anomaly",AnomalyKey(id)),("$uwf",UwfKey(id)),("$boot",BootLatchKey(id)));t.Commit();}
            volatileBootLatches.Remove(id);
        }
    }
    void Prune(DateTimeOffset now){
        foreach(var id in latest.Where(x=>!StationCompatibility.Fresh(x.Value,now)).Select(x=>x.Key).ToArray()){latest.Remove(id);stateEvidence.Remove(id);}
    }
    internal void Observe(string id,StationCompatibilityObservation? report,DateTimeOffset now){
        if(!StationCompatibility.Fresh(report,now))return;
        lock(gate){
            // A fresh negative report remains relevant for its boot even when an out-of-order
            // positive report was received first; a later positive cannot erase the denial.
            if(report!.UwfHistory?.Blocks()==true||report.UwfCurrent==true||report.UwfNext==true)
                BlockBoot(id,report.UpdateContext);
            Prune(now);
            if(latest.TryGetValue(id,out var old)&&old.ObservedAt>=report!.ObservedAt)return;
            if(latest.Count>=10000&&!latest.ContainsKey(id))return;
            stateEvidence[id]=ObserveMarker(database,id,report!.StationState,now);
            SaveUwfHistory(database,id,report!.UwfHistory);
            latest[id]=report!;
        }
    }
    Dictionary<string,MarkerAnomaly> ReadAnomalies(){
        var result=new Dictionary<string,MarkerAnomaly>(StringComparer.Ordinal);
        if(database==null)return result;
        try{
            using var c=database.Open();
            using var cmd=Database.Command(c,null,"SELECT id,payload FROM settings WHERE id LIKE 'station-state-first-anomaly:v1:%'");
            using var reader=cmd.ExecuteReader();
            while(reader.Read()){
                var row=Database.Decode<MarkerAnomaly>(reader.GetString(1));
                if(row.Kind is "changed-marker" or "foreign-marker")result[reader.GetString(0)["station-state-first-anomaly:v1:".Length..]]=row;
            }
        }catch(Exception e) when(e is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException or System.Text.Json.JsonException){result.Clear();}
        return result;
    }
    internal StationCompatibilityObservation? Latest(string id,DateTimeOffset now){
        lock(gate){Prune(now);return latest.GetValueOrDefault(id);}
    }
    internal View[] Read(AgentView[] stations,DateTimeOffset now){
        lock(gate){
            Prune(now);
            var anomalies=ReadAnomalies();var history=LastUwfHistory();
            return stations.Select(s=>{
                var observation=s.ServiceOnline?latest.GetValueOrDefault(s.Id):null;
                return new View(s.Id,s.Name,s.ServiceOnline,StationCompatibility.Protection(observation,now),"unknown",observation,observation==null?"unknown":stateEvidence.GetValueOrDefault(s.Id,"unknown"),anomalies.GetValueOrDefault(s.Id),history.GetValueOrDefault(s.Id));
            }).ToArray();
        }
    }
    internal static void SelfTest(){
        var monitor=new ClubCompatibilityMonitor();var now=DateTimeOffset.UtcNow;
        var station=new AgentView("a","PC-A","LAB",now,null,[],true,ServiceOnline:true);
        var sample=new StationCompatibilityObservation(now,true,[new("langame",true)],true,false);
        monitor.Observe("a",sample,now);
        monitor.Observe("a",sample with{ObservedAt=now.AddSeconds(-1),UwfCurrent=false},now);
        var row=monitor.Read([station],now).Single();
        if(row.Protection!="uwf-enabled"||row.GuestSession!="unknown"||row.Observation!=sample||
           monitor.Read([station with{ServiceOnline=false}],now).Single().Observation!=null||
           monitor.Read([station],now.AddMinutes(4)).Single().Protection!="unknown"||
           monitor.Read([station with{Id="b"}],now).Single().Observation!=null)
            throw new InvalidOperationException("Compatibility monitoring contract");
        var marker=Guid.NewGuid().ToString("N");var other=Guid.NewGuid().ToString("N");
        if(Compare(null,marker)!="baseline-created"||Compare(marker,marker)!="same-marker"||Compare(marker,other)!="changed-marker")
            throw new InvalidOperationException("StationState marker comparison");
        var root=Path.Combine(Path.GetTempPath(),"f5-state-baseline-"+Guid.NewGuid().ToString("N"));
        try{
            var db=new Database(root);
            using(var c=db.Open())using(var t=c.BeginTransaction()){Database.Put(c,t,"agents","a","{}");t.Commit();}
            var persisted=new ClubCompatibilityMonitor(db);
            var context=new UpdatePersistenceContext(Guid.NewGuid().ToString("N"),["C:"]);
            var historical=new UwfHistoryEvidence("likely-unprotected",context.BootId,now,now.AddSeconds(-30),now.AddSeconds(-60));
            persisted.Observe("a",sample with{UpdateContext=context,UwfHistorySupported=true,UwfHistory=historical},now);
            var archival=new ClubCompatibilityMonitor(new Database(root));
            if(archival.Latest("a",now)!=null||archival.Read([station with{ServiceOnline=false}],now).Single().LastUwfHistory!=historical)
                throw new Exception("UWF history must persist only for UI");
            persisted=new ClubCompatibilityMonitor(db);

            persisted.Observe("a",sample with{StationState=new("marker-present",marker)},now);
            if(persisted.Read([station],now).Single().StationState!="baseline-created")throw new Exception("Missing StationState baseline");
            var reopened=new ClubCompatibilityMonitor(new Database(root));
            reopened.Observe("a",sample with{StationState=new("marker-present",other)},now);
            if(reopened.Read([station],now).Single().StationState!="changed-marker")throw new Exception("StationState baseline did not persist");
            reopened.Observe("a",sample with{ObservedAt=now.AddSeconds(1),StationState=new("marker-present",marker)},now.AddSeconds(1));
            if(reopened.Read([station],now.AddSeconds(1)).Single().StationState!="same-marker")throw new Exception("Changed marker replaced original baseline");
            var first=new MarkerAnomaly("changed-marker",now);
            if(reopened.Read([station],now.AddSeconds(1)).Single().FirstMarkerAnomaly!=first||
                new ClubCompatibilityMonitor(new Database(root)).Read([station with{ServiceOnline=false}],now.AddMinutes(5)).Single().FirstMarkerAnomaly!=first)
                throw new Exception("StationState anomaly lost after recovery or restart");
            reopened.Observe("a",sample with{ObservedAt=now.AddSeconds(2),StationState=new("foreign-marker")},now.AddSeconds(2));
            if(reopened.Read([station],now.AddSeconds(2)).Single().FirstMarkerAnomaly!=first)throw new Exception("First marker anomaly overwritten");
            var negativeBoot=new UpdatePersistenceContext(Guid.NewGuid().ToString("N"),["C:"]);
            reopened.Observe("a",sample with{ObservedAt=now.AddSeconds(3),UpdateContext=negativeBoot},now.AddSeconds(3));
            reopened.Observe("a",sample with{ObservedAt=now.AddSeconds(4),UpdateContext=negativeBoot,UwfCurrent=false,UwfNext=false},now.AddSeconds(4));
            var bootReopened=new ClubCompatibilityMonitor(new Database(root));
            if(!bootReopened.BootBlocked("a",negativeBoot)||bootReopened.Latest("a",now.AddSeconds(4))!=null||
                bootReopened.BootBlocked("a",negativeBoot with{BootId=Guid.NewGuid().ToString("N")})||
                bootReopened.BootBlocked("b",negativeBoot))throw new Exception("Only negative boot denial must persist, station scoped");
            var outOfOrder=negativeBoot with{BootId=Guid.NewGuid().ToString("N")};
            bootReopened.Observe("a",sample with{ObservedAt=now.AddSeconds(6),UpdateContext=outOfOrder,UwfCurrent=false,UwfNext=false},now.AddSeconds(6));
            bootReopened.Observe("a",sample with{ObservedAt=now.AddSeconds(5),UpdateContext=outOfOrder},now.AddSeconds(6));
            if(!new ClubCompatibilityMonitor(new Database(root)).BootBlocked("a",outOfOrder))throw new Exception("Out-of-order negative boot lost");
            for(int i=0;i<32;i++)bootReopened.BlockBoot("a",negativeBoot with{BootId=Guid.NewGuid().ToString("N")});
            using(var c=db.Open()){
                var ledger=EquipmentHistory.Read<BootLatch>(c,null,BootLatchKey("a"));
                if(ledger is not {Saturated:true}||ledger.Boots.Length!=BootLatchLimit)throw new Exception("Negative boot ledger not bounded");
            }
            if(!new ClubCompatibilityMonitor(new Database(root)).BootBlocked("a",negativeBoot with{BootId=Guid.NewGuid().ToString("N")}))
                throw new Exception("Saturated ledger did not fail closed");
            reopened.Forget("a");
            if(reopened.Read([station],now).Single() is not {StationState:"unknown",FirstMarkerAnomaly:null}||
               new ClubCompatibilityMonitor(new Database(root)).BootBlocked("a",negativeBoot))throw new Exception("Removed station observation or negative boot retained");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
        Console.WriteLine("PASS: station-bound compatibility evidence, stale and offline observations, durable marker baseline");
    }
}
