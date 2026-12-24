using F5.Shared;

// Aggregate observed models, never assert physical identity from a Windows PnP record.
internal static class FleetInventory {
    internal static readonly string[] Categories=["cpu","gpu","ram","board","disk","monitor","network","peripheral"];
    internal sealed record StationItem(string Id,string Name,int Quantity,bool Fresh,DateTimeOffset? At);
    internal sealed record Row(string Category,string Model,string? Manufacturer,long? CapacityBytes,string Unit,int FreshCount,int LastKnownCount,int Stations,StationItem[] Distribution);
    internal sealed record Page(DateTimeOffset At,int StationCount,int FreshHardwareStations,int FreshPeripheralStations,int TotalModels,int PageIndex,int PageSize,Row[] Rows);
    sealed record Observation(string Category,string Model,string? Manufacturer,long? CapacityBytes,string Unit,string Id,string Name,bool Fresh,DateTimeOffset? At);
    internal static bool FilterValid(string? category,string? query,string? manufacturer)=>
        (category==null||Categories.Contains(category,StringComparer.Ordinal))&&
        (query==null||query.Length<=128&&!query.Any(char.IsControl))&&
        (manufacturer==null||manufacturer.Length<=256&&!manufacturer.Any(char.IsControl));
    static bool Fresh(DateTimeOffset? at,DateTimeOffset now,int minutes)=>at is {} v&&v<=now.AddMinutes(1)&&now-v<=TimeSpan.FromMinutes(minutes);
    static string? Clean(string? value)=>string.IsNullOrWhiteSpace(value)?null:value.Trim();
    static bool Failed(HardwareSample s,string prefix)=>s.Warnings.Any(x=>x?.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)==true);
    internal static Page Build(AgentView[] stations,IReadOnlyDictionary<string,HardwareReading> readings,string? category,string? query,string? manufacturer,bool freshOnly,int page,int size,DateTimeOffset now,string? stationId=null){
        var all=new List<Observation>();int freshHardware=0,freshPeripheral=0;
        foreach(var a in stations){
            readings.TryGetValue(a.Id,out var reading);
            var s=reading?.Sample;var inv=HardwareStore.Inventory(a);
            var detail=s?.DetailedAt;var hf=a.ServiceOnline&&Fresh(reading?.At,now,3)&&Fresh(detail,now,15)&&s!=null&&!Failed(s,"Detailed inventory refresh pending");
            var pf=inv is {Online:true,Error:null}&&Fresh(inv.At,now,15)&&inv.Devices.Length<500;
            if(hf)freshHardware++;if(pf)freshPeripheral++;
            void Add(string kind,string? model,string? vendor=null,long? capacity=null,string unit="record",bool? fresh=null,DateTimeOffset? at=null){
                if(Clean(model) is not {} name)return;
                all.Add(new(kind,name,Clean(vendor),capacity,unit,a.Id,a.Name,fresh??hf,at??detail));
            }
            if(s!=null){
                if(s.Parts?.Processors is {Length:>0} cpus){foreach(var x in cpus)Add("cpu",x.Model,unit:"component");}
                else Add("cpu",s.Cpu,unit:"station",fresh:hf&&!Failed(s,"CPU: CIM"));
                foreach(var x in s.Gpus)Add("gpu",x.Name,fresh:hf&&!Failed(s,"GPU: CIM")&&!Failed(s,"NVIDIA SMI: unavailable")&&!Failed(s,"NVIDIA SMI: no readings"));
                if(s.Parts?.Memory is {Length:>0} memory){foreach(var x in memory)Add("ram",Clean(x.PartNumber)??"Модель не определена",x.Manufacturer,x.Capacity,"component");}
                else if(s.RamTotal>0)Add("ram","Общий объём RAM (модули неизвестны)",capacity:s.RamTotal,unit:"station",fresh:a.ServiceOnline&&Fresh(reading?.At,now,3),at:reading?.At);
                Add("board",s.Board,unit:"station",fresh:hf&&!Failed(s,"Board/BIOS: CIM"));
                if(s.Parts?.Storage is {Length:>0} storage){foreach(var x in storage)Add("disk",x.Model,capacity:x.Capacity,unit:"component");}
                else foreach(var x in s.Disks)Add("disk",x.Name,fresh:hf&&!Failed(s,"Physical disks:"));
                foreach(var x in s.Monitors??[])Add("monitor",x.Model,fresh:hf&&!Failed(s,"Monitor EDID:"));
                foreach(var x in s.Parts?.Network??[])Add("network",x.Model);
            }
            if(inv!=null){
                // PnP names are deduplicated per station; an endpoint is not a physical headset count.
                foreach(var x in inv.Devices.Where(d=>d.Class is {} k&&(k.Equals("Keyboard",StringComparison.OrdinalIgnoreCase)||k.Equals("Mouse",StringComparison.OrdinalIgnoreCase)||k.Equals("AudioEndpoint",StringComparison.OrdinalIgnoreCase)||k.Equals("HIDClass",StringComparison.OrdinalIgnoreCase)))
                    .Where(d=>Clean(d.Name)!=null).DistinctBy(d=>d.Class.ToUpperInvariant()+"|"+d.Name.Trim().ToUpperInvariant()))
                    Add("peripheral",x.Class+" · "+x.Name,unit:"station",fresh:pf,at:inv.At);
            }
        }
        string Canon(string? v)=>v?.ToUpperInvariant()??"";
        var rows=all.Where(x=>(stationId==null||x.Id==stationId)&&(!freshOnly||x.Fresh)&&(category==null||x.Category==category)&&
            (manufacturer==null||string.Equals(x.Manufacturer,manufacturer,StringComparison.OrdinalIgnoreCase))&&
            (string.IsNullOrWhiteSpace(query)||x.Model.Contains(query,StringComparison.OrdinalIgnoreCase)||(x.Manufacturer?.Contains(query,StringComparison.OrdinalIgnoreCase)??false)||x.Name.Contains(query,StringComparison.OrdinalIgnoreCase)))
            .GroupBy(x=>(x.Category,Model:Canon(x.Model),Manufacturer:Canon(x.Manufacturer),x.CapacityBytes,x.Unit))
            .Select(g=>{
                var first=g.First();var distribution=g.GroupBy(x=>x.Id,StringComparer.Ordinal).Select(pc=>{
                    var a=pc.First();return new StationItem(a.Id,a.Name,pc.Count(),pc.All(x=>x.Fresh),pc.Max(x=>x.At));
                }).OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Id,StringComparer.Ordinal).ToArray();
                return new Row(first.Category,first.Model,first.Manufacturer,first.CapacityBytes,first.Unit,g.Count(x=>x.Fresh),g.Count(x=>!x.Fresh),distribution.Length,distribution);
            }).OrderBy(x=>x.Category,StringComparer.Ordinal).ThenByDescending(x=>x.FreshCount).ThenByDescending(x=>x.LastKnownCount).ThenBy(x=>x.Model,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Manufacturer,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.CapacityBytes).ThenBy(x=>x.Unit,StringComparer.Ordinal).ToArray();
        size=Math.Clamp(size,1,100);page=Math.Clamp(page,0,Math.Max(0,(rows.Length-1)/size));
        return new(now,stations.Length,freshHardware,freshPeripheral,rows.Length,page,size,rows.Skip(page*size).Take(size).ToArray());
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        var a=new AgentView("a","PC-A","club",now,null,[],true,true);
        var b=new AgentView("b","PC-B","club",now,null,[],false,false);
        var c=new AgentView("c","PC-C","club",now,null,[],false,false);
        var sample=new HardwareSample("CPU",1,null,32000000000,10000000000,"Board",null,null,[],[],[],[],DetailedAt:now,Parts:new(null,[new("A","Vendor","RAM-X",16000000000,3200),new("B","Vendor","RAM-X",16000000000,3200)],null,null));
        var readings=new Dictionary<string,HardwareReading>{{"a",new(now,sample)},{"b",new(now.AddHours(-1),sample with{DetailedAt=now.AddHours(-1)})}};
        Page Read(bool fresh=false,string? query=null)=>Build([a,b,c],readings,"ram",query,"Vendor",fresh,0,25,now);
        var p=Read();var row=p.Rows.Single();
        if(p.StationCount!=3||p.FreshHardwareStations!=1||row.FreshCount!=2||row.LastKnownCount!=2||row.Stations!=2||row.Distribution.Single(x=>x.Id=="b").Fresh||
            Read(true).Rows.Single().LastKnownCount!=0||Read(false,"PC-A").Rows.Single().Stations!=1||Read(false,"missing").Rows.Length!=0)
            throw new Exception("Fleet inventory quantities, freshness and filter");
        if(!FilterValid("ram","abc",null)||FilterValid("invalid",null,null))throw new Exception("Fleet inventory filters");
        Console.WriteLine("PASS: fleet inventory counts, stale observations and station search");
    }
}
