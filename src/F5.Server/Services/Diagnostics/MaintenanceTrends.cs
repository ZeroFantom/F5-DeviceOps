using F5.Shared;
using Microsoft.Data.Sqlite;
using System.Globalization;

internal static class MaintenanceTrends {
    internal static string Key(string id)=>"maintenance-trends:"+id;
    internal sealed record Thermal(string Model,int Count,double Sum,bool Mixed=false);
    internal sealed record Wear(string Model,double Percent);
    internal sealed record Day(long Date,Thermal? Cpu,Thermal? Gpu,Wear[] Disks,DateTimeOffset? DetailAt);
    internal sealed record State(Day[] Days);
    static long Date(DateTimeOffset at)=>at.ToUnixTimeSeconds()/86400;
    static DateTimeOffset Stamp(long day)=>DateTimeOffset.FromUnixTimeSeconds(day*86400);
    static bool Fresh(DateTimeOffset? at,DateTimeOffset now,int minutes)=>at is {} t&&t<=now.AddMinutes(1)&&now-t<=TimeSpan.FromMinutes(minutes);
    static bool Failed(HardwareSample s,string prefix)=>s.Warnings.Any(x=>x?.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)==true);
    static Thermal? Add(Thermal? old,string? model,double? load,double? temperature){
        if(string.IsNullOrWhiteSpace(model))return old;
        model=model.Trim();
        if(old!=null&&!string.Equals(old.Model,model,StringComparison.OrdinalIgnoreCase))return old with{Mixed=true};
        if(load is not >=80||temperature==null)return old;
        return old==null?new(model,1,temperature.Value):old with{Count=old.Count+1,Sum=old.Sum+temperature.Value};
    }
    static Wear[] Disks(HardwareSample s)=>s.Disks.Where(x=>!string.IsNullOrWhiteSpace(x.Name))
        .GroupBy(x=>x.Name.Trim(),StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1&&g.First().Wear.HasValue)
        .Select(g=>new Wear(g.Key,g.First().Wear!.Value)).OrderBy(x=>x.Model,StringComparer.OrdinalIgnoreCase).ToArray();
    static State Advance(State? prior,HardwareSample s,DateTimeOffset now){
        var date=Date(now);var days=(prior?.Days??[]).Where(x=>x.Date>=date-29&&x.Date<=date).ToDictionary(x=>x.Date);
        var day=days.GetValueOrDefault(date)??new Day(date,null,null,[],null);
        bool newDetail=s.FreshDetail==true&&Fresh(s.DetailedAt,now,15)&&s.DetailedAt>day.DetailAt.GetValueOrDefault()&&!Failed(s,"Detailed inventory refresh pending");
        var cpu=day.Cpu;var gpu=day.Gpu;var wear=day.Disks;
        if(newDetail){
            if(!Failed(s,"CPU: CIM"))cpu=Add(cpu,s.Cpu,s.CpuLoad,s.CpuTemperature);
            if(!Failed(s,"Physical disks:"))wear=Disks(s);else wear=[];
        }
        // Only one GPU permits an unambiguous load/temperature pair without physical IDs.
        if(s.Gpus.Length==1&&!Failed(s,"NVIDIA SMI: unavailable")&&!Failed(s,"NVIDIA SMI: no readings")&&!Failed(s,"GPU: CIM")){
            var g=s.Gpus[0];gpu=Add(gpu,g.Name,g.Load,g.Temperature);
        }else if(gpu!=null)gpu=gpu with{Mixed=true};
        days[date]=new(date,cpu,gpu,wear,newDetail?s.DetailedAt:day.DetailAt);
        return new(days.Values.OrderBy(x=>x.Date).ToArray());
    }
    internal static void Observe(SqliteConnection c,SqliteTransaction t,string id,HardwareSample s,DateTimeOffset now){
        var old=EquipmentHistory.Read<State>(c,t,Key(id));Database.Put(c,t,"settings",Key(id),Database.Json(Advance(old,s,now)));
    }
    static double? Mean(Thermal? t)=>t is {Mixed:false,Count:>0}?t.Sum/t.Count:null;
    static string F(double value)=>value.ToString("0.#",CultureInfo.InvariantCulture);
    internal static MaintenanceReport Evaluate(State? state,AgentView station,HardwareReading? latest,DateTimeOffset now){
        var date=Date(now);var history=(state?.Days??[]).Where(x=>x.Date>=date-29&&x.Date<=date).ToArray();
        var days=history.Select(d=>new MaintenanceDay(Stamp(d.Date),Mean(d.Cpu),d.Cpu is {Mixed:false}?d.Cpu.Count:0,Mean(d.Gpu),d.Gpu is {Mixed:false}?d.Gpu.Count:0)).ToArray();
        var signals=new List<MaintenanceSignal>();
        void AddSignal(string code,string severity,string evidence,string action,DateTimeOffset at)=>signals.Add(new(code,severity,evidence,action,at));
        if(!station.ServiceOnline||!Fresh(latest?.At,now,3)){
            AddSignal("maintenance-stale","info","Нет свежей телеметрии Service","Дождитесь нового измерения. Не считайте отсутствие предупреждений исправностью.",latest?.At??now);
            return new(now,days,signals.ToArray());
        }
        var s=latest!.Sample;
        void ThermalSignal(string name,string code,string? currentModel,Func<Day,Thermal?> select,int min){
            var recent=history.FirstOrDefault(d=>d.Date==date-1);var t=recent==null?null:select(recent);
            bool Comparable(Thermal? x)=>x is {Mixed:false}&&x.Count>=min&&string.Equals(x.Model,currentModel,StringComparison.OrdinalIgnoreCase);
            var baseline=history.Where(d=>d.Date>=date-8&&d.Date<date-1).Select(select).Where(Comparable).Select(x=>x!.Sum/x.Count).OrderBy(x=>x).ToArray();
            if(!Comparable(t)||baseline.Length<3){
                AddSignal(code+"-coverage","info",name+": недостаточно сопоставимых дней для оценки температурного тренда","Продолжайте сбор телеметрии; не выводите неисправность из единичной температуры.",now);return;
            }
            var median=(baseline[(baseline.Length-1)/2]+baseline[baseline.Length/2])/2;var mean=t!.Sum/t.Count;
            if(mean-median>=8)AddSignal(code,"warning",name+": средняя температура при нагрузке >=80% выросла с "+F(median)+" до "+F(mean)+" °C (+"+F(mean-median)+" °C, "+t.Count+" замеров; база "+baseline.Length+" дн.)",
                "На свободном ПК проверьте охлаждение, вентиляцию, настройки мощности и условия нагрузки. Сверьте пределы производителя.",Stamp(date-1));
        }
        ThermalSignal("CPU","maintenance-cpu-heat",s.Cpu,d=>d.Cpu,5);
        ThermalSignal("GPU","maintenance-gpu-heat",s.Gpus.Length==1?s.Gpus[0].Name:null,d=>d.Gpu,20);
        if(Fresh(s.DetailedAt,now,15)&&!Failed(s,"Detailed inventory refresh pending")&&!Failed(s,"Physical disks:")){
            foreach(var disk in Disks(s)){
                var values=history.Where(d=>d.Date>=date-13).Select(d=>d.Disks.FirstOrDefault(w=>string.Equals(w.Model,disk.Model,StringComparison.OrdinalIgnoreCase))).Where(w=>w!=null).Select(w=>w!.Percent).ToArray();
                if(values.Length<3||values.Zip(values.Skip(1)).Any(x=>x.Second<x.First)||disk.Percent<values[^1]||disk.Percent-values[0]<3)continue;
                AddSignal("maintenance-disk-wear","warning",disk.Model+": зарегистрированный износ вырос с "+F(values[0])+"% до "+F(disk.Percent)+"% за период до 14 дней ("+values.Length+" дн.)",
                    "Проверьте SMART, объём записи и актуальность резервной копии. Учитывайте замену диска на одноимённый.",s.DetailedAt!.Value);
            }
        }
        var events=s.EventHealth;
        if(events!=null&&EventHealthPolicy.Valid(events,now)&&Fresh(events.At,now,20)&&events.Oldest<=events.At.AddDays(-7)){
            foreach(var g in events.Groups.Where(g=>!g.Capped&&g.Count24h is >=3&&g.Count7d.HasValue)){
                var recent=g.Count24h!.Value;var prior=(g.Count7d!.Value-recent)/6.0;
                if(recent<3*Math.Max(1,prior))continue;
                AddSignal("maintenance-events-"+g.Key,"warning",g.Key+": "+recent+" событий за 24 ч против "+F(prior)+" в сутки за предыдущие 6 дней",
                    "Проверьте журнал Windows и сопоставьте события с нагрузкой и недавними изменениями. Причина события не установлена.",events.At);
            }
        }
        return new(now,days,signals.Take(32).ToArray());
    }
    internal static MaintenanceReport Read(SqliteConnection c,AgentView station,HardwareReading? latest,DateTimeOffset now)=>
        Evaluate(EquipmentHistory.Read<State>(c,null,Key(station.Id)),station,latest,now);
    internal static void SelfTest(){
        var now=Stamp(Date(DateTimeOffset.UtcNow)).AddHours(12);var date=Date(now);
        var pc=new AgentView("fixture","PC","Club",now,null,[],true,true);
        var days=Enumerable.Range(1,4).Select(i=>new Day(date-i,new("CPU",5,5*(i==1?80:70)),new("GPU",20,20*(i==1?80:70)),[new("SSD",i==1?13:10)],now)).OrderBy(d=>d.Date).ToArray();
        var ev=new WindowsEventHealth(now,now.AddDays(-8),EventHealthPolicy.Keys.Select(k=>new WindowsEventGroup(k,k=="whea"?6:0,k=="whea"?12:0,k=="whea"?now:null,false)).ToArray());
        var s=new HardwareSample("CPU",90,80,100,50,null,null,null,[new("GPU","1",null,80,90,null,null)],[new("SSD","Healthy",40,13)],[],[],DetailedAt:now,FreshDetail:true,EventHealth:ev);
        var report=Evaluate(new(days),pc,new(now,s),now);
        foreach(var code in new[]{"maintenance-cpu-heat","maintenance-gpu-heat","maintenance-disk-wear","maintenance-events-whea"})if(!report.Signals.Any(x=>x.Code==code))throw new Exception("Missing maintenance signal: "+code);
        if(Evaluate(new(days),pc with{ServiceOnline=false},new(now,s),now).Signals.Single().Code!="maintenance-stale")throw new Exception("Stale maintenance evidence");
        if(Evaluate(new(days),pc,new(now,s with{Cpu="New CPU",Disks=[new("SSD","Healthy",40,5)],EventHealth=null}),now).Signals.Any(x=>x.Code is "maintenance-cpu-heat" or "maintenance-disk-wear"))throw new Exception("Maintenance incomparable models or reset");
        var first=Advance(null,s,now);var repeated=Advance(first,s,now.AddMinutes(1));
        if(repeated.Days.Single().Cpu?.Count!=1||repeated.Days.Single().Gpu?.Count!=2)throw new Exception("Repeated detailed thermal observation");
        if(Advance(new([new(date-30,null,null,[],null)]),s,now).Days.Length!=1)throw new Exception("Maintenance retention");
        Console.WriteLine("PASS: maintenance trends, coverage, incomparable models, resets and retention");
    }
}
