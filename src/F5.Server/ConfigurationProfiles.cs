using F5.Shared;
using System.Globalization;

internal static class ConfigurationProfiles {
    internal sealed record Field(string Key,string Label,string State,string? Current,string? Reference,int KnownPeers,int Support,int EligiblePeers);
    internal sealed record Row(string Id,string Name,string Status,DateTimeOffset? MeasuredAt,int CohortPeers,Field[] Fields);
    internal sealed record Page(DateTimeOffset EvaluatedAt,int Stations,int Different,int Matches,int Insufficient,int Total,int PageIndex,int PageSize,Row[] Rows);
    sealed record Value(string Key,string Label);
    sealed record Observation(AgentView Station,DateTimeOffset? At,string? Cohort,string? Monitor,Dictionary<string,Value> Values);
    static readonly (string Key,string Label)[] Fields=[("windows","Версия Windows"),("bios","Версия BIOS"),("drivers","Драйверы GPU (CIM)"),("ram-speed","Скорость RAM"),("power","План электропитания"),("resolution","Разрешение монитора"),("refresh","Частота монитора")];
    static bool Text(string? x)=>x==null||x.Length<=256&&!x.Any(char.IsControl);
    static bool Known(string? x)=>Text(x)&&!string.IsNullOrWhiteSpace(x);
    internal static bool Valid(ConfigurationSample? s)=>s==null||
        (s.PowerScheme==null||Guid.TryParseExact(s.PowerScheme,"D",out _))&&Text(s.PowerSchemeName)&&
        (s.DisplayDrivers==null||s.DisplayDrivers.Length<=15&&s.DisplayDrivers.All(x=>x!=null&&Text(x.Model)&&Text(x.Version)));
    internal static bool FilterValid(string? status,string? query)=>(status is null or "different" or "match" or "insufficient")&&(query==null||query.Length<=128&&!query.Any(char.IsControl));
    static bool Fresh(DateTimeOffset? at,DateTimeOffset now,int minutes)=>at is {} v&&v<=now.AddMinutes(1)&&now-v<=TimeSpan.FromMinutes(minutes);
    static bool Failed(HardwareSample s,string prefix)=>s.Warnings.Any(x=>x?.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)==true);
    static string Canon(string x)=>x.Trim().ToUpperInvariant();
    static string N(long x)=>x.ToString(CultureInfo.InvariantCulture);
    static string Key(IEnumerable<string> x)=>Database.Json(x.Select(Canon).OrderBy(v=>v,StringComparer.Ordinal).ToArray());
    static Observation Observe(AgentView station,HardwareReading? r,DateTimeOffset now){
        var values=new Dictionary<string,Value>(StringComparer.Ordinal);string? cohort=null,monitor=null;
        void Add(string field,string? key,string? label=null){if(!string.IsNullOrWhiteSpace(key))values[field]=new(Canon(key),label??key.Trim());}
        var s=r?.Sample;
        if(station.ServiceOnline&&s!=null&&Fresh(r?.At,now,3)&&Fresh(s.DetailedAt,now,15)&&!Failed(s,"Detailed inventory refresh pending")){
            if(!Failed(s,"RAM/OS: CIM")&&Known(s.Windows))Add("windows",s.Windows);
            if(!Failed(s,"Board/BIOS: CIM")&&Known(s.Bios))Add("bios",s.Bios);
            var ram=s.Parts?.Memory;
            if(ram is {Length:>0}&&ram.All(x=>x.ConfiguredSpeed>0&&Known(x.PartNumber)&&x.Capacity>0)){
                var speed=ram.Select(x=>x.PartNumber!.Trim()+" "+N(x.Capacity!.Value)+" B: "+N(x.ConfiguredSpeed!.Value)+" MT/s").OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
                Add("ram-speed",Key(speed),string.Join("; ",speed));
            }
            if(s.Configuration is {} conf&&Valid(conf)){
                if(Guid.TryParseExact(conf.PowerScheme,"D",out var scheme))Add("power",scheme.ToString("D"),(Known(conf.PowerSchemeName)?conf.PowerSchemeName+" · ":"")+scheme.ToString("D"));
                if(conf.DisplayDrivers is {Length:>0} drivers&&drivers.All(x=>Known(x.Model)&&Known(x.Version))){
                    var versions=drivers.Select(x=>x.Model.Trim()+": "+x.Version.Trim()).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
                    Add("drivers",Key(versions),string.Join("; ",versions));
                }
            }
            var gpuModels=s.Configuration?.DisplayDrivers is {Length:>0} dg?dg.Select(x=>x.Model).ToArray():s.Gpus.Select(x=>x.Name).ToArray();
            if(Known(s.Cpu)&&Known(s.Board)&&!Failed(s,"CPU: CIM")&&!Failed(s,"Board/BIOS: CIM")&&!Failed(s,"GPU: CIM")&&
                !Failed(s,"NVIDIA SMI: unavailable")&&!Failed(s,"NVIDIA SMI: no readings")&&gpuModels.Length is >0 and <16&&gpuModels.All(Known)&&
                ram is {Length:>0}&&ram.All(x=>Known(x.PartNumber)&&x.Capacity>0))
                cohort=Database.Json(new[]{Canon(station.Club),Canon(s.Cpu!),Canon(s.Board!),Key(gpuModels),Key(ram.Select(x=>Database.Json(new[]{Canon(x.PartNumber!),N(x.Capacity!.Value)})))});
        }
        var inv=HardwareStore.Inventory(station);
        if(inv is {Online:true,Error:null,Displays:{Length:1}}&&Fresh(inv.At,now,15)){
            var display=inv.Displays[0];
            if(display.Primary&&Known(display.Code)){
                monitor=Canon(display.Code!);
                if(display.Width>0&&display.Height>0)Add("resolution",N(display.Width)+" × "+N(display.Height));
                if(display.Hertz is >1)Add("refresh",N(display.Hertz.Value)+" Гц");
            }
        }
        return new(station,r?.At,cohort,monitor,values);
    }
    static Field Compare(Observation target,(string Key,string Label) field,Observation[] peers){
        target.Values.TryGetValue(field.Key,out var value);
        var eligible=field.Key is "resolution" or "refresh"?(target.Monitor==null?[]:peers.Where(p=>p.Monitor==target.Monitor).ToArray()):peers;
        var known=eligible.Where(p=>p.Values.ContainsKey(field.Key)).Select(p=>p.Values[field.Key]).ToArray();
        var best=known.GroupBy(x=>x.Key,StringComparer.Ordinal).OrderByDescending(g=>g.Count()).ThenBy(g=>g.Key,StringComparer.Ordinal).FirstOrDefault();
        var support=best?.Count()??0;
        var reference=known.Length>=3&&support>known.Length/2?best!.First():null;
        var state=value==null?"unknown":reference==null?"no-consensus":value.Key==reference.Key?"match":"different";
        return new(field.Key,field.Label,state,value?.Label,reference?.Label,known.Length,support,eligible.Length);
    }
    internal static Page Build(AgentView[] stations,IReadOnlyDictionary<string,HardwareReading> readings,string? status,string? query,int page,int size,DateTimeOffset now,string? stationId=null){
        var observations=stations.Select(a=>Observe(a,readings.GetValueOrDefault(a.Id),now)).ToArray();
        var cohorts=observations.Where(o=>o.Cohort!=null).GroupBy(o=>o.Cohort!,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal);
        var all=observations.Select(o=>{
            var peers=o.Cohort==null?[]:cohorts[o.Cohort].Where(p=>p.Station.Id!=o.Station.Id).ToArray();
            var fields=Fields.Select(f=>Compare(o,f,peers)).ToArray();
            var state=fields.Any(f=>f.State=="different")?"different":fields.All(f=>f.State=="match")?"match":"insufficient";
            return new Row(o.Station.Id,o.Station.Name,state,o.At,peers.Length,fields);
        }).ToArray();
        query=query?.Trim();
        var rows=all.Where(r=>(stationId==null||r.Id==stationId)&&(status==null||r.Status==status)&&(string.IsNullOrEmpty(query)||r.Name.Contains(query,StringComparison.OrdinalIgnoreCase))).OrderBy(r=>r.Status=="different"?0:r.Status=="insufficient"?1:2).ThenByDescending(r=>r.Fields.Count(f=>f.State=="different")).ThenBy(r=>r.Name,StringComparer.OrdinalIgnoreCase).ThenBy(r=>r.Id,StringComparer.Ordinal).ToArray();
        size=Math.Clamp(size,1,100);page=Math.Clamp(page,0,Math.Max(0,(rows.Length-1)/size));
        return new(now,all.Length,all.Count(r=>r.Status=="different"),all.Count(r=>r.Status=="match"),all.Count(r=>r.Status=="insufficient"),rows.Length,page,size,rows.Skip(page*size).Take(size).ToArray());
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        AgentView Pc(string id,string code="DEL1234",int hz=240,bool online=true)=>new(id,"PC-"+id,"Club",now,new("PC","Windows",[],null,Displays:[new("Display",code,1920,1080,hz,true)],InventoryAt:now),[],online,online);
        HardwareSample Sample(string driver="1",string cpu="CPU",string power="381b4222-f694-41f0-9685-ff5bb260df2e")=>new(cpu,90,null,16000000000,8000000000,"Board","BIOS","Windows", [new("GPU","untrusted format",null,null,null,null,null)],[],[],[],DetailedAt:now,Parts:new(null,[new("A","Vendor","RAM-X",16000000000,3200)],null,null),Configuration:new(power,"Plan",[new("GPU",driver)]));
        var stations=new[]{Pc("a",hz:60),Pc("b"),Pc("c"),Pc("d"),Pc("e",code:"OTHER"),Pc("f",online:false),Pc("g")};
        var readings=stations.ToDictionary(a=>a.Id,a=>new HardwareReading(now,Sample(a.Id=="a"?"2":"1",a.Id=="g"?"OTHER CPU":"CPU")));
        var report=Build(stations,readings,null,null,0,25,now);var a=report.Rows.Single(r=>r.Id=="a");
        if(a.CohortPeers!=4||a.Status!="different"||a.Fields.Single(f=>f.Key=="drivers").State!="different"||a.Fields.Single(f=>f.Key=="refresh") is not {State:"different",KnownPeers:3,Support:3,EligiblePeers:3}||report.Rows.Single(r=>r.Id=="f").Status!="insufficient"||report.Rows.Single(r=>r.Id=="g").CohortPeers!=0)throw new Exception("Configuration cohort, driver, monitor or stale isolation");
        var small=Build(stations.Take(3).ToArray(),readings,null,null,0,25,now).Rows.Single(r=>r.Id=="a");
        if(small.Status!="insufficient"||small.Fields.Single(f=>f.Key=="drivers").Reference!=null)throw new Exception("Small cohort consensus");
        readings["b"]=new(now,Sample("2"));readings["c"]=new(now,Sample("2"));
        var tie=Build(stations,readings,null,"PC-a",0,25,now).Rows.Single();
        if(tie.Fields.Single(f=>f.Key=="drivers").State!="no-consensus"||tie.Fields.Single(f=>f.Key=="drivers").Support!=2)throw new Exception("Configuration tie");
        if(Valid(new("bad",null,null))||FilterValid("bad",null))throw new Exception("Configuration validation");
        Console.WriteLine("PASS: automatic configuration cohort, independent majority, monitor isolation and missing data");
    }
}
