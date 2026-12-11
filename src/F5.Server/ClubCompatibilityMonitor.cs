using F5.Shared;

/// <summary>Последние наблюдения Service. Не хранилище полномочий, не источник истины о гостевом сеансе.</summary>
internal sealed class ClubCompatibilityMonitor {
    readonly object gate=new();
    readonly Dictionary<string,StationCompatibilityObservation> latest=new(StringComparer.Ordinal);
    internal sealed record View(string Id,string Name,bool ServiceOnline,string Protection,string GuestSession,StationCompatibilityObservation? Observation);
    void Prune(DateTimeOffset now){
        foreach(var id in latest.Where(x=>!StationCompatibility.Fresh(x.Value,now)).Select(x=>x.Key).ToArray())latest.Remove(id);
    }
    internal void Observe(string id,StationCompatibilityObservation? report,DateTimeOffset now){
        if(!StationCompatibility.Fresh(report,now))return;
        lock(gate){
            Prune(now);
            if(latest.TryGetValue(id,out var old)&&old.ObservedAt>=report!.ObservedAt)return;
            if(latest.Count>=10000&&!latest.ContainsKey(id))return;
            latest[id]=report!;
        }
    }
    internal View[] Read(AgentView[] stations,DateTimeOffset now){
        lock(gate){
            Prune(now);
            return stations.Select(s=>{
                var observation=s.ServiceOnline?latest.GetValueOrDefault(s.Id):null;
                return new View(s.Id,s.Name,s.ServiceOnline,StationCompatibility.Protection(observation,now),"unknown",observation);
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
        Console.WriteLine("PASS: station-bound compatibility evidence, stale and offline observations");
    }
}
