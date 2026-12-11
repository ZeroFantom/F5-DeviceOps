using F5.Shared;
using Microsoft.Data.Sqlite;

/// <summary>История наблюдений PnP, отдельно от ручных физических паспортов.</summary>
internal sealed class PeripheralPresenceStore(Database database){
    internal record Saved(DateTimeOffset At,DateTimeOffset Received,PeripheralObservation[] Devices,PeripheralPresenceChange[] Changes,PeripheralFaults.Active[]? ActiveFaults=null,PeripheralFaults.Fault[]? Faults=null);
    internal static string Key(string station)=>"peripheral-presence:"+station;
    internal static Saved Merge(Saved? previous,PeripheralPresenceSample sample,DateTimeOffset now){
        var changes=(previous?.Changes??[]).Where(x=>x.At>=now.AddDays(-30)).ToList();
        if(previous!=null){
            var old=previous.Devices.ToDictionary(x=>x.Instance,StringComparer.Ordinal);
            var current=sample.Devices.ToDictionary(x=>x.Instance,StringComparer.Ordinal);
            bool gap=now-previous.Received>TimeSpan.FromSeconds(120);
            foreach(var x in old.Values.Where(x=>!current.ContainsKey(x.Instance)))
                changes.Add(new(now,gap?"absent-after-gap":"no-longer-observed",x));
            foreach(var x in current.Values){
                if(!old.TryGetValue(x.Instance,out var prior))changes.Add(new(now,gap?"present-after-gap":"newly-observed",x));
                else if(x!=prior)changes.Add(new(now,"metadata-changed",x));
            }
        }
        var faults=PeripheralFaults.Observe(previous,sample,now);
        return new(sample.At,now,sample.Devices.OrderBy(x=>x.Instance,StringComparer.Ordinal).ToArray(),changes.TakeLast(200).ToArray(),faults.Active,faults.History);
    }
    internal string Append(string id,PeripheralPresenceSample sample,DateTimeOffset now){
        if(!PeripheralPresencePolicy.Valid(sample,now))return "invalid";
        using var c=database.Open();using var t=c.BeginTransaction();
        using(var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",id)))if(check.ExecuteScalar()==null)return "missing";
        var old=EquipmentHistory.Read<Saved>(c,t,Key(id));
        if(old!=null&&sample.At<=old.At)return sample.At==old.At&&old.Devices.SequenceEqual(sample.Devices.OrderBy(x=>x.Instance,StringComparer.Ordinal))?"ok":"conflict";
        Database.Put(c,t,"settings",Key(id),Database.Json(Merge(old,sample,now)));t.Commit();return "ok";
    }
    internal PeripheralPresenceView View(string id,DateTimeOffset now){
        using var c=database.Open();var old=EquipmentHistory.Read<Saved>(c,null,Key(id));
        return old==null?new(null,"unknown",[],[]):new(old.Received,now-old.Received<=TimeSpan.FromSeconds(120)&&old.Received<=now.AddSeconds(5)?"observed":"stale",old.Devices,old.Changes.Where(x=>x.At>=now.AddDays(-30)).ToArray());
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;var a=new PeripheralObservation(new string('a',64),"mouse","Mouse",0);var b=a with{Instance=new string('b',64)};
        var start=new PeripheralPresenceSample(now,[a]);
        if(!PeripheralPresencePolicy.Valid(start,now)||PeripheralPresencePolicy.Valid(start with{Devices=[a,a]},now)||PeripheralPresencePolicy.Valid(start with{At=now.AddMinutes(-6)},now))throw new Exception("Peripheral sample validation");
        var first=Merge(null,start,now);var next=Merge(first,new(now.AddSeconds(30),[b]),now.AddSeconds(30));
        if(first.Changes.Length!=0||next.Changes.Length!=2||next.Changes[0].Kind!="no-longer-observed"||next.Changes[1].Device!=b)throw new Exception("Peripheral observation change");
        var returned=Merge(next,new(now.AddMinutes(4),[a]),now.AddMinutes(4));
        if(returned.Changes.Length!=4||returned.Changes[2].Kind!="absent-after-gap"||returned.Changes[3].Kind!="present-after-gap")throw new Exception("Peripheral observation gap");
        PeripheralFaults.SelfTest();
        Console.WriteLine("PASS: peripheral observation changes, duplicate rejection and gap semantics");
    }
}
