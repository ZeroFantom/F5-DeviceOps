using F5.Shared;
using Microsoft.Data.Sqlite;

// Station-level observation totals; never infer uninterrupted lifetime or physical component identity.
internal static class EquipmentRuntime {
    internal sealed record State(EquipmentUsage Usage,double? Cpu,double? Gpu);
    internal static string Key(string id)=>"equipment-runtime:"+id;
    static double? Peak(double? a,double? b)=>a==null?b:b==null?a:Math.Max(a.Value,b.Value);
    static double? Max(IEnumerable<double?> values)=>values.DefaultIfEmpty().Max();
    static State Advance(State? prior,HardwareSample s,DateTimeOffset now){
        var gpu=Max(s.Gpus.Select(g=>g.Load));
        var gpuTemp=Max(s.Gpus.Select(g=>g.Temperature));
        var cpuTemp=s.FreshDetail==false?null:s.CpuTemperature;
        if(prior==null)return new(new(now,now,0,0,0,0,0,cpuTemp,gpuTemp,s.UptimeSeconds,1),s.CpuLoad,gpu);
        var old=prior.Usage;if(now<=old.LastAt)return prior;
        long seconds=0;
        var elapsed=(now-old.LastAt).TotalSeconds;
        if(elapsed is >=45 and <=180&&old.LastUptimeSeconds is {} before&&s.UptimeSeconds is {} after&&after>before){
            var delta=after-before;
            if(Math.Abs(delta-elapsed)<=15)seconds=(long)Math.Min(elapsed,delta);
        }
        bool cpu=prior.Cpu.HasValue&&s.CpuLoad.HasValue,g=prior.Gpu.HasValue&&gpu.HasValue;
        var next=old with{LastAt=now,ObservedSeconds=old.ObservedSeconds+seconds,
            CpuMeasuredSeconds=old.CpuMeasuredSeconds+(cpu?seconds:0),
            CpuHighSeconds=old.CpuHighSeconds+(cpu&&prior.Cpu>=80&&s.CpuLoad>=80?seconds:0),
            GpuMeasuredSeconds=old.GpuMeasuredSeconds+(g?seconds:0),
            GpuHighSeconds=old.GpuHighSeconds+(g&&prior.Gpu>=80&&gpu>=80?seconds:0),
            CpuPeakTemperature=Peak(old.CpuPeakTemperature,cpuTemp),GpuPeakTemperature=Peak(old.GpuPeakTemperature,gpuTemp),
            LastUptimeSeconds=s.UptimeSeconds,Observations=old.Observations+1};
        return new(next,s.CpuLoad,gpu);
    }
    internal static void Observe(SqliteConnection c,SqliteTransaction t,string id,HardwareSample s,DateTimeOffset now){
        var old=EquipmentHistory.Read<State>(c,t,Key(id));var next=Advance(old,s,now);
        if(next!=old)Database.Put(c,t,"settings",Key(id),Database.Json(next));
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        HardwareSample Sample(long? uptime,double? cpu=90,double? gpu=90)=>new("CPU",cpu,75,16000000000,8000000000,"Board",null,null,[new("GPU","1",null,70,gpu,null,null)],[],[],[],FreshDetail:true,UptimeSeconds:uptime);
        var a=Advance(null,Sample(1000),now);
        var b=Advance(a,Sample(1060),now.AddSeconds(60));
        if(b.Usage.ObservedSeconds!=60||b.Usage.CpuHighSeconds!=60||b.Usage.GpuHighSeconds!=60)throw new Exception("Runtime measured interval");
        var c=Advance(b,Sample(1120,null,10),now.AddSeconds(120));
        if(c.Usage.CpuMeasuredSeconds!=60||c.Usage.GpuMeasuredSeconds!=120||c.Usage.GpuHighSeconds!=60)throw new Exception("Runtime coverage");
        var d=Advance(c,Sample(10),now.AddSeconds(180));
        var e=Advance(d,Sample(3600),now.AddHours(1));
        var f=Advance(e,Sample(null),now.AddHours(1).AddMinutes(1));
        if(f.Usage.ObservedSeconds!=120||f.Usage.Observations!=6||f.Usage.LastUptimeSeconds!=null||Advance(f,Sample(10),f.Usage.LastAt)!=f)throw new Exception("Runtime gap, reboot or duplicate");
        var dir=Path.Combine(Path.GetTempPath(),"f5-runtime-"+Guid.NewGuid().ToString("N"));
        try{
            var db=new Database(dir);
            void Write(HardwareSample sample,DateTimeOffset at){using var c=db.Open();using var t=c.BeginTransaction();Observe(c,t,"fixture",sample,at);t.Commit();}
            Write(Sample(1000),now);db=new Database(dir);Write(Sample(1060),now.AddSeconds(60));
            using var conn=db.Open();if(EquipmentHistory.Read<State>(conn,null,Key("fixture"))?.Usage.ObservedSeconds!=60)throw new Exception("Runtime persistence");
        }finally{SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
        Console.WriteLine("PASS: equipment runtime coverage, gaps, reboot and persistence");
    }
}
