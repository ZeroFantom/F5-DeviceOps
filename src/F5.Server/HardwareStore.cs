using System.Text.Json;
using F5.Shared;
sealed class HardwareStore(Database database) {
    static bool Text(string? s)=>s==null||s.Length<=256;
    static bool Range(double? v,double min,double max)=>v==null||(double.IsFinite(v.Value)&&v>=min&&v<=max);
    public static bool Valid(HardwareSample s)=>Text(s.Cpu)&&Text(s.Board)&&Text(s.Bios)&&Text(s.Windows)&&Range(s.CpuLoad,0,100)&&Range(s.CpuTemperature,-20,150)
        &&(s.RamTotal==null||s.RamTotal>0)&&(s.RamFree==null||(s.RamFree>=0&&(s.RamTotal==null||s.RamFree<=s.RamTotal)))
        &&s.Gpus is {Length:<=16}&&s.Gpus.All(g=>g!=null&&Text(g.Name)&&Text(g.Driver)&&Text(g.Bus)&&Range(g.Temperature,-20,150)&&Range(g.Load,0,100)&&Range(g.UsedMiB,0,1048576)&&Range(g.TotalMiB,0,1048576))
        &&s.Disks is {Length:<=16}&&s.Disks.All(d=>d!=null&&Text(d.Name)&&Text(d.Health)&&Range(d.Temperature,-20,150)&&Range(d.Wear,0,100))
        &&s.Volumes is {Length:<=32}&&s.Volumes.All(v=>v!=null&&Text(v.Name)&&v.Total>0&&v.Free>=0&&v.Free<=v.Total)
        &&(s.Monitors==null||s.Monitors.Length<=16&&s.Monitors.All(m=>m!=null&&Text(m.Model)&&Text(m.Code)&&!string.IsNullOrWhiteSpace(m.Model)&&!string.IsNullOrWhiteSpace(m.Code)))
        &&s.Warnings is {Length:<=32}&&s.Warnings.All(Text)
        &&(s.Software==null||(s.Software.Length<=32&&s.Software.All(x=>x!=null&&Text(x.Name)&&Text(x.Version))))
        &&(s.Processes==null||(s.Processes.Length<=256&&s.Processes.All(x=>x!=null&&Text(x.Name)&&x.Count is >0 and <=10000)));
    static void CheckId(string id){if(!Guid.TryParseExact(id,"N",out _))throw new InvalidDataException("Invalid ID");}
    public HardwareView ReadStation(AgentView a){var data=Read(a.Id);var s=a.Snapshot;var inv=s==null?null:new StationInventory(s.InventoryAt,s.Devices,s.Displays??[],a.Online,s.InventoryError);return data with{Inventory=inv,Health=HealthAssessment.Evaluate(data.Latest,inv,DateTimeOffset.UtcNow,a.Jobs)};}
    public HardwareView Read(string id){CheckId(id);using var c=database.Open();using var t=c.BeginTransaction(deferred:true);HardwareReading? latest=null;
        using(var cmd=Database.Command(c,t,"SELECT payload FROM hardware_latest WHERE id=$id",("$id",id)))if(cmd.ExecuteScalar() is string text)latest=Database.Decode<HardwareReading>(text);
        var history=new List<HardwarePoint>();using(var cmd=Database.Command(c,t,"SELECT payload FROM hardware_points WHERE id=$id AND at>=$cut ORDER BY at DESC LIMIT 1440",("$id",id),("$cut",Database.Time(DateTimeOffset.UtcNow.AddHours(-24)))))using(var r=cmd.ExecuteReader())while(r.Read())history.Add(Database.Decode<HardwarePoint>(r.GetString(0)));t.Commit();history.Reverse();return new(latest,history.ToArray());}
    public bool Append(string id,HardwareSample s){CheckId(id);using var c=database.Open();using var t=c.BeginTransaction();var now=DateTimeOffset.UtcNow;
        using(var cmd=Database.Command(c,t,"SELECT at FROM hardware_latest WHERE id=$id",("$id",id)))if(cmd.ExecuteScalar() is long last&&Database.Time(now)-last<45000)return false;
        double? ram=s.RamTotal is >0&&s.RamFree is {} free?100.0*(s.RamTotal.Value-free)/s.RamTotal.Value:null;
        var point=new HardwarePoint(now,s.CpuLoad,s.FreshDetail==false?null:s.CpuTemperature,ram,s.Gpus.Select(g=>g.Load).DefaultIfEmpty().Max(),s.Gpus.Select(g=>g.Temperature).DefaultIfEmpty().Max());
        Database.PutLatest(c,t,id,new(now,s));Database.InsertPoint(c,t,id,point);Database.TrimPoints(c,t,id,Database.Time(now.AddHours(-24)));t.Commit();return true;
    }
}
