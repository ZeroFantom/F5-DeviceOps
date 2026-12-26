using F5.Shared;

/// <summary>Последние наблюдения Service. Не хранилище полномочий, не источник истины о гостевом сеансе.</summary>
internal sealed class ClubCompatibilityMonitor(Database? database=null) {
    readonly object gate=new();
    readonly Dictionary<string,StationCompatibilityObservation> latest=new(StringComparer.Ordinal);
    readonly Dictionary<string,string> stateEvidence=new(StringComparer.Ordinal);
    internal sealed record MarkerAnomaly(string Kind,DateTimeOffset At);
    internal sealed record View(string Id,string Name,bool ServiceOnline,string Protection,string GuestSession,StationCompatibilityObservation? Observation,string StationState="unknown",MarkerAnomaly? FirstMarkerAnomaly=null);
    static string AnomalyKey(string id)=>"station-state-first-anomaly:v1:"+id;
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
    internal void Forget(string id){
        lock(gate){latest.Remove(id);stateEvidence.Remove(id);}
        if(database!=null){using var c=database.Open();using var t=c.BeginTransaction();Database.Execute(c,t,"DELETE FROM settings WHERE id=$id OR id=$anomaly",("$id",Key(id)),("$anomaly",AnomalyKey(id)));t.Commit();}
    }
    void Prune(DateTimeOffset now){
        foreach(var id in latest.Where(x=>!StationCompatibility.Fresh(x.Value,now)).Select(x=>x.Key).ToArray()){latest.Remove(id);stateEvidence.Remove(id);}
    }
    internal void Observe(string id,StationCompatibilityObservation? report,DateTimeOffset now){
        if(!StationCompatibility.Fresh(report,now))return;
        lock(gate){
            Prune(now);
            if(latest.TryGetValue(id,out var old)&&old.ObservedAt>=report!.ObservedAt)return;
            if(latest.Count>=10000&&!latest.ContainsKey(id))return;
            stateEvidence[id]=ObserveMarker(database,id,report!.StationState,now);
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
            var anomalies=ReadAnomalies();
            return stations.Select(s=>{
                var observation=s.ServiceOnline?latest.GetValueOrDefault(s.Id):null;
                return new View(s.Id,s.Name,s.ServiceOnline,StationCompatibility.Protection(observation,now),"unknown",observation,observation==null?"unknown":stateEvidence.GetValueOrDefault(s.Id,"unknown"),anomalies.GetValueOrDefault(s.Id));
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
            reopened.Forget("a");
            if(reopened.Read([station],now).Single() is not {StationState:"unknown",FirstMarkerAnomaly:null})throw new Exception("Removed StationState observation retained");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
        Console.WriteLine("PASS: station-bound compatibility evidence, stale and offline observations, durable marker baseline");
    }
}
