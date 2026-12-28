using F5.Shared;
using Microsoft.Data.Sqlite;

/// <summary>История наблюдений PnP, отдельно от ручных физических паспортов.</summary>
internal sealed class PeripheralPresenceStore(Database database){
    internal record Saved(DateTimeOffset At,DateTimeOffset Received,PeripheralObservation[] Devices,PeripheralPresenceChange[] Changes,PeripheralFaults.Active[]? ActiveFaults=null,PeripheralFaults.Fault[]? Faults=null,
        PeripheralSignal? Signal=null,PeripheralLinkReport? Links=null,bool RegistrationPending=true,string? Club=null,bool CompleteAtReceipt=false);
    internal static string Key(string station)=>"peripheral-presence:"+station;
    static PeripheralLinkReport? Links(Saved? previous,PeripheralPresenceSample sample,DateTimeOffset now){
        // No connection contract on older services. A missing field is not a disconnection.
        if(sample.Connections is not {} status||sample.At<now.AddSeconds(-45)||sample.At>now.AddSeconds(15))return null;
        PeripheralLink Row(string kind,bool? connected){
            var existing=previous?.Links?.Devices.FirstOrDefault(x=>x.Kind==kind);
            return existing!=null&&existing.Connected==connected&&now>=previous!.Received&&now-previous.Received<=TimeSpan.FromSeconds(45)
                ?existing:new(kind,connected,now);
        }
        // A previously seen headset does not disambiguate a generic output today.
        // Only the current service observation can confirm a disconnection.
        return new(now,[Row("mouse",status.Mouse),Row("keyboard",status.Keyboard),Row("monitor",status.Monitor),Row("headset",status.Headset)]);
    }
    internal static bool Live(PeripheralLinkReport? report,DateTimeOffset now)=>report!=null&&
        report.At>=now.AddSeconds(-45)&&report.At<=now.AddSeconds(5);
    internal static void ReadLinks(SqliteConnection c,SqliteTransaction t,AgentView[] stations,DateTimeOffset now,Dictionary<string,PeripheralLinkReport> result){
        var ids=stations.Where(s=>s.ServiceOnline).ToDictionary(s=>Key(s.Id),s=>s.Id,StringComparer.Ordinal);
        if(ids.Count==0)return;
        var keys=ids.Keys.Select((k,i)=>(Name:"$link"+i,Value:(object?)k)).ToArray();
        // Keep the 30-day observation history out of the fleet response and hot query.
        using var cmd=Database.Command(c,t,"SELECT id,json_extract(payload,'$.Links') FROM settings WHERE id IN ("+string.Join(",",keys.Select(k=>k.Name))+")",keys);
        using var reader=cmd.ExecuteReader();
        while(reader.Read()){
            if(reader.IsDBNull(1))continue;
            var links=Database.Decode<PeripheralLinkReport>(reader.GetString(1));
            if(Live(links,now))result[ids[reader.GetString(0)]]=links;
        }
    }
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
        return new(sample.At,now,sample.Devices.OrderBy(x=>x.Instance,StringComparer.Ordinal).ToArray(),changes.TakeLast(200).ToArray(),faults.Active,faults.History,
            sample.Connections,Links(previous,sample,now));
    }
    internal string Append(string id,PeripheralPresenceSample sample,DateTimeOffset now,string? club=null){
        if(!PeripheralPresencePolicy.Valid(sample,now))return "invalid";
        using var c=database.Open();using var t=c.BeginTransaction();
        using(var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",id)))if(check.ExecuteScalar()==null)return "missing";
        var old=EquipmentHistory.Read<Saved>(c,t,Key(id));
        if(old!=null&&sample.At<=old.At)return sample.At==old.At&&sample.Connections==old.Signal&&old.Devices.SequenceEqual(sample.Devices.OrderBy(x=>x.Instance,StringComparer.Ordinal))?"ok":"conflict";
        // An offline source can still prove a disconnection if its final inventory was complete and timely when received.
        // Preserve the observation and fault log from pre-registration services, which carry no club field.
        var sameClub=old?.Club==null||string.Equals(old.Club,club,StringComparison.OrdinalIgnoreCase);
        var merged=Merge(sameClub?old:null,sample,now) with{Club=club,CompleteAtReceipt=sample.RegistrationReady&&
            sample.At>=now.AddSeconds(-45)&&sample.At<=now.AddSeconds(15)};
        if(sample.RegistrationReady)
            merged=merged with{RegistrationPending=PeripheralAssets.Register(c,t,id,merged,old,now)};
        Database.Put(c,t,"settings",Key(id),Database.Json(merged));t.Commit();return "ok";
    }
    internal PeripheralPresenceView View(string id,DateTimeOffset now){
        using var c=database.Open();var old=EquipmentHistory.Read<Saved>(c,null,Key(id));
        return old==null?new(null,"unknown",[],[]):new(old.Received,now-old.Received<=TimeSpan.FromSeconds(120)&&old.Received<=now.AddSeconds(5)?"observed":"stale",old.Devices.Select(x=>x with{UsbIdentity=null}).ToArray(),old.Changes.Where(x=>x.At>=now.AddDays(-30)).Select(x=>x with{Device=x.Device with{UsbIdentity=null}}).ToArray());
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
        Saved At(Saved? old,int seconds,PeripheralSignal signal)=>Merge(old,new(now.AddSeconds(seconds),[],signal),now.AddSeconds(seconds));
        var ambiguous=At(null,0,new(true,true,true,null,true));
        var plugged=At(ambiguous,5,new(true,true,true,true));
        var gone=At(plugged,10,new(false,true,false,null,true));
        var still=At(gone,25,new(false,false,true,null,true));
        var unplugged=At(still,27,new(false,false,true,false));
        var restored=At(unplugged,29,new(true,true,true,true));
        if(first.Links!=null||ambiguous.Links?.Devices.Single(x=>x.Kind=="headset").Connected!=null||
            gone.Links?.Devices.Count(x=>x.Connected==false)!=2||
            gone.Links?.Devices.Single(x=>x.Kind=="headset").Connected!=null||
            still.Links?.Devices.Single(x=>x.Kind=="headset").Since!=now.AddSeconds(10)||
            unplugged.Links?.Devices.Single(x=>x.Kind=="headset").Connected!=false||
            unplugged.Links?.Devices.Single(x=>x.Kind=="headset").Since!=now.AddSeconds(27)||
            still.Links?.Devices.Single(x=>x.Kind=="mouse").Since!=now.AddSeconds(10)||
            still.Links?.Devices.Single(x=>x.Kind=="keyboard").Since!=now.AddSeconds(25)||
            restored.Links?.Devices.All(x=>x.Connected==true)!=true||Live(restored.Links,now.AddSeconds(75))||
            At(still,100,new(false,false,true,true)).Links?.Devices.First().Since!=now.AddSeconds(100))
            throw new Exception("Peripheral link presence, recovery or freshness");
        Console.WriteLine("PASS: missing mouse, keyboard, monitor and headset, unknown speakers, age, reconnect and gap");
        Console.WriteLine("PASS: peripheral observation changes, duplicate rejection and gap semantics");
    }
}
