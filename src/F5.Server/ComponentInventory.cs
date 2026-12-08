using F5.Shared;
using System.Globalization;

internal static class ComponentInventory {
    internal static readonly string[] Keys=["cpu","gpu","ram","board","disk"];
    static bool Fresh(DateTimeOffset at,DateTimeOffset now,int minutes)=>at<=now.AddMinutes(1)&&now-at<=TimeSpan.FromMinutes(minutes);
    internal static ComponentModel[] Models(HardwareReading? reading,bool online,DateTimeOffset now){
        if(!online||reading==null||!Fresh(reading.At,now,3))return [];
        var s=reading.Sample;var list=new List<ComponentModel>();
        void Add(string key,IEnumerable<string?> values){
            var v=values.ToArray();
            if(v.Length==0||v.Any(string.IsNullOrWhiteSpace))return;
            list.Add(new(key,v.Select(x=>x!.Trim()).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray()));
        }
        if(s.RamTotal is >0)Add("ram",[s.RamTotal.Value.ToString(CultureInfo.InvariantCulture)]);
        if(s.DetailedAt is not {} at||!Fresh(at,now,15)||s.Warnings.Contains("Detailed inventory refresh pending"))return list.ToArray();
        bool Failed(string prefix)=>s.Warnings.Any(w=>w?.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)==true);
        if(!Failed("CPU: CIM"))Add("cpu",[s.Cpu]);
        if(!Failed("Board/BIOS: CIM"))Add("board",[s.Board]);
        if(!Failed("GPU: CIM")&&!Failed("NVIDIA SMI: unavailable")&&!Failed("NVIDIA SMI: no readings")&&s.Gpus.Length<16)Add("gpu",s.Gpus.Select(g=>g.Name));
        if(!Failed("Physical disks:")&&s.Disks.Length<16)Add("disk",s.Disks.Select(d=>d.Name));
        return list.ToArray();
    }
    internal static ComponentComparison Compare(ComponentBaseline? baseline,HardwareReading? reading,bool online,DateTimeOffset now){
        if(baseline==null)return new("not-configured",null,reading?.At,[]);
        var current=Models(reading,online,now).ToDictionary(x=>x.Key,x=>x.Values);
        var categories=baseline.Models.Select(m=>{
            if(!current.TryGetValue(m.Key,out var values))return new ComponentDifference(m.Key,"unknown",m.Values,[]);
            return new ComponentDifference(m.Key,m.Values.SequenceEqual(values,StringComparer.OrdinalIgnoreCase)?"match":"changed",m.Values,values);
        }).ToArray();
        return new(categories.Any(x=>x.State=="changed")?"changed":categories.Any(x=>x.State=="unknown")?"unknown":"match",baseline.CapturedAt,reading?.At,categories);
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        var sample=new HardwareSample("CPU",1,70,16000000000,8000000000,"Board",null,null,[new("GPU A","1",null,null,null,null,null),new("GPU B","1",null,null,null,null,null)],[new("Disk","Healthy",null,null)],[],[],DetailedAt:now);
        var baseline=new ComponentBaseline(now,now,Models(new(now,sample),true,now));
        if(baseline.Models.Length!=5)throw new Exception("Incomplete component fixture");
        ComponentComparison C(HardwareSample s,bool online=true)=>Compare(baseline,new(now,s),online,now);
        if(C(sample with{CpuLoad=99,RamFree=1,Gpus=sample.Gpus.Reverse().Select(x=>x with{Driver="2"}).ToArray()}).State!="match")throw new Exception("Unstable component comparison");
        if(C(sample with{Gpus=[sample.Gpus[0]]}).State!="changed"||C(sample with{Cpu="Other"}).State!="changed")throw new Exception("Component change missed");
        if(C(sample with{Disks=[]}).State!="unknown"||C(sample,false).State!="unknown"||Compare(baseline,new(now.AddMinutes(-4),sample),true,now).State!="unknown")throw new Exception("Unavailable components treated as known");
        if(C(sample with{Disks=[],Cpu="Other"}).State!="changed"||C(sample with{DetailedAt=now.AddMinutes(-16)}).State!="unknown")throw new Exception("Partial component comparison failed");
        Console.WriteLine("PASS: component baseline comparison, freshness and partial data");
    }
}
