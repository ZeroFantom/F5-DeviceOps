using F5.Shared;
using Microsoft.Data.Sqlite;
using System.Globalization;

internal static class AutomaticPassport {
    internal static string Key(string id)=>"automatic-passport:"+id;
    sealed record Category(DateTimeOffset At,string[] Current,string[]? Candidate);
    sealed record State(Dictionary<string,Category> Categories);
    static bool Text(string? x)=>x==null||x.Length<=256&&!x.Any(char.IsControl);
    static bool Label(string? x)=>Text(x)&&!string.IsNullOrWhiteSpace(x);
    static bool Capacity(long? x)=>x==null||x>0&&x<=16L*1024*1024*1024*1024*1024;
    static bool Positive(int? x)=>x==null||x>0&&x<=100000;
    internal static bool Valid(HardwareParts? p)=>p==null||
        (p.Processors==null||p.Processors.Length<=16&&p.Processors.All(x=>x!=null&&Text(x.Model)&&Positive(x.Cores)&&Positive(x.Threads)))&&
        (p.Memory==null||p.Memory.Length<=64&&p.Memory.All(x=>x!=null&&Text(x.Slot)&&Text(x.Manufacturer)&&Text(x.PartNumber)&&Capacity(x.Capacity)&&Positive(x.ConfiguredSpeed)))&&
        (p.Storage==null||p.Storage.Length<=32&&p.Storage.All(x=>x!=null&&Text(x.Model)&&Text(x.Bus)&&Text(x.Media)&&Capacity(x.Capacity)))&&
        (p.Network==null||p.Network.Length<=32&&p.Network.All(x=>x!=null&&Text(x.Model)));
    static string N(long? x)=>x?.ToString(CultureInfo.InvariantCulture)??"";
    static IEnumerable<(string Scope,string[] Values)> Known(HardwareParts p){
        if(p.Processors is {Length:>0}&&p.Processors.All(x=>Label(x.Model)&&x.Cores>0&&x.Threads>0))
            yield return ("passport:cpu",p.Processors.Select(x=>x.Model.Trim()+" · "+N(x.Cores)+"C/"+N(x.Threads)+"T").ToArray());
        // Speed can change with BIOS configuration, not physical replacement; don't fingerprint it.
        if(p.Memory is {Length:>0}&&p.Memory.All(x=>Label(x.Slot)&&Label(x.PartNumber)&&x.Capacity>0))
            yield return ("passport:ram",p.Memory.Select(x=>x.Slot!.Trim()+" · "+x.PartNumber!.Trim()+" · "+N(x.Capacity)+" B").ToArray());
        if(p.Storage is {Length:>0}&&p.Storage.All(x=>Label(x.Model)&&x.Capacity>0))
            yield return ("passport:disk",p.Storage.Select(x=>x.Model.Trim()+" · "+N(x.Capacity)+" B").ToArray());
        if(p.Network is {Length:>0}&&p.Network.All(x=>Label(x.Model)))
            yield return ("passport:network",p.Network.Select(x=>x.Model.Trim()).ToArray());
    }
    static bool Equal(string[] a,string[]? b)=>b!=null&&a.SequenceEqual(b,StringComparer.OrdinalIgnoreCase);
    internal static void Observe(SqliteConnection c,SqliteTransaction t,string id,HardwareSample sample,DateTimeOffset now){
        if(sample.Parts is not {} p||!Valid(p)||sample.FreshDetail!=true||sample.DetailedAt is not {} at||at>now.AddMinutes(1)||now-at>TimeSpan.FromMinutes(15))return;
        var state=EquipmentHistory.Read<State>(c,t,Key(id))??new(new(StringComparer.Ordinal));bool dirty=false;
        var known=Known(p).ToDictionary(x=>x.Scope,x=>x.Values.OrderBy(v=>v,StringComparer.OrdinalIgnoreCase).ToArray(),StringComparer.Ordinal);
        // Unknown category interrupts confirmation; cannot turn absent data into a replacement.
        foreach(var (scope,old) in state.Categories.ToArray()){
            if(at<=old.At||known.ContainsKey(scope)||old.Candidate==null)continue;
            state.Categories[scope]=old with{At=at,Candidate=null};dirty=true;
        }
        foreach(var (scope,values) in known){
            state.Categories.TryGetValue(scope,out var old);
            if(old!=null&&at<=old.At)continue;
            if(old==null){
                state.Categories[scope]=new(at,values,null);
                EquipmentHistory.PassportEvent(c,t,id,scope,"auto-discovered",values,now);
            }else if(Equal(values,old.Current))state.Categories[scope]=new(at,old.Current,null);
            else if(Equal(values,old.Candidate)){
                state.Categories[scope]=new(at,values,null);
                EquipmentHistory.PassportEvent(c,t,id,scope,"auto-change",old.Current.Select(x=>"− "+x).Concat(values.Select(x=>"+ "+x)).ToArray(),now);
            }else state.Categories[scope]=new(at,old.Current,values);
            dirty=true;
        }
        if(dirty)Database.Put(c,t,"settings",Key(id),Database.Json(state));
    }
    internal static void SelfTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-passport-"+Guid.NewGuid().ToString("N"));
        try{
            var db=new Database(dir);var now=DateTimeOffset.UtcNow;var id=Guid.NewGuid().ToString("N");
            HardwareSample Sample(string part,DateTimeOffset at,bool fresh=true)=>new("CPU",1,null,16000000000,8000000000,"Board",null,null,[],[],[],[],DetailedAt:at,FreshDetail:fresh,Parts:new(null,[new("DIMM A","Vendor",part,8000000000,3200)],null,null));
            void Write(HardwareSample sample,DateTimeOffset at){using var c=db.Open();using var t=c.BeginTransaction();Observe(c,t,id,sample,at);t.Commit();}
            EquipmentHistoryEvent[] Events(){using var c=db.Open();return EquipmentHistory.Read<EquipmentHistoryState>(c,null,EquipmentHistory.Key(id))!.Events;}
            Write(Sample("A",now),now);Write(Sample("B",now.AddMinutes(1)),now.AddMinutes(1));
            Write(Sample("B",now.AddMinutes(1)),now.AddMinutes(2));if(Events().Length!=1)throw new Exception("Repeated sample confirmed replacement");
            Write(Sample("B",now.AddMinutes(3),false),now.AddMinutes(3));if(Events().Length!=1)throw new Exception("Cached sample confirmed replacement");
            Write(Sample("B",now.AddMinutes(4)),now.AddMinutes(4));var events=Events();
            if(events.Length!=2||events[0].Kind!="auto-discovered"||events[1].Kind!="auto-change"||!events[1].Details.Any(x=>x.Contains("DIMM A · B")))throw new Exception("Automatic passport history");
            if(Valid(new(null,[new("A",null,"B",-1,3200)],null,null)))throw new Exception("Invalid capacity accepted");
            Console.WriteLine("PASS: automatic passport, distinct observations, unknown and cached data");
        }finally{SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
