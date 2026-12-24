using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
internal static class HealthAssessment {
    internal static StationHealth Evaluate(HardwareReading? reading,StationInventory? inv,DateTimeOffset now,IEnumerable<Job>? jobs=null){
        var f=new List<HealthFactor>();
        void Add(string key,string label,int weight,IEnumerable<int?> values,string detail){
            var v=values.ToArray();var known=v.Where(x=>x.HasValue).Select(x=>x!.Value).ToArray();
            f.Add(new(key,label,weight,known.Length==0?null:known.Min(),v.Length==0?0:(int)Math.Round(100.0*known.Length/v.Length),detail));
        }
        static int? Thermal(double? v,int warn,int bad)=>v==null?null:v>=bad?25:v>=warn?65:100;
        static int? Disk(string? s)=>s?.ToLowerInvariant() switch{"healthy"=>100,"warning"=>50,"unhealthy"=>0,_=>null};
        static int? Wear(double? w)=>w==null?null:w>=95?20:w>=80?60:100;
        static int? Free(long? total,long? free)=>total is >0&&free is >=0&&free<=total?free<5L*1024*1024*1024||free/(double)total<.03?20:free<10L*1024*1024*1024||free/(double)total<.1?65:100:null;
        static int? Ram(long? total,long? free)=>total is >0&&free is >=0&&free<=total?free/(double)total<.03?40:free/(double)total<.1?75:100:null;
        var fresh=reading!=null&&reading.At<=now.AddMinutes(1)&&now-reading.At<=TimeSpan.FromMinutes(3);
        var s=fresh?reading!.Sample:null;
        var detail=s?.DetailedAt is {} at&&at<=now.AddMinutes(1)&&now-at<=TimeSpan.FromMinutes(15);
        Add("cpu-temp","Температура CPU",13,[detail?Thermal(s!.CpuTemperature,85,95):null],"Ориентировочные пороги 85/95 °C; не паспортный предел конкретного CPU.");
        Add("gpu-temp","Температура GPU",13,s?.Gpus.Select(g=>Thermal(g.Temperature,85,95))??[],"Ориентировочные пороги 85/95 °C.");
        Add("disk","Состояние накопителей",13,detail?s!.Disks.Select(d=>Disk(d.Health)):[],"Статус провайдера Windows; не гарантирует отсутствие ошибок.");
        Add("wear","Износ накопителей",10,detail?s!.Disks.Select(d=>Wear(d.Wear)):[],"Износ 80% и 95% — предупреждение и высокий риск по эвристике.");
        Add("space","Свободное место",8,s?.Volumes.Select(v=>Free(v.Total,v.Free))??[],"Минимальный результат по локальным томам.");
        Add("ram","Свободная память",5,[Ram(s?.RamTotal,s?.RamFree)],"Текущая нехватка памяти, не дефект RAM.");
        var peripherals=inv is {Online:true,Error:null,At:{ } stamp}&&stamp<=now.AddMinutes(1)&&now-stamp<=TimeSpan.FromMinutes(15)?inv.Devices.Where(d=>d.Class is "Keyboard" or "Mouse" or "Monitor" or "Display" or "AudioEndpoint").Select(d=>d.Status.ToUpperInvariant() switch{"OK"=>(int?)100,"ERROR" or "DEGRADED"=>25,_=>null}):[];
        Add("peripheral","Состояние устройств Windows",5,peripherals,"PnP-статус; не проверяет физические кнопки, пиксели или звук.");
        // Only the latest terminal job for each diagnostic key may contribute.
        // Old clients, failures, and ambiguous output must not turn into a passing test.
        (int? Score,string Detail) Evidence(string key){
            var j=(jobs??[]).Where(j=>DiagnosticFindings.Keys(j.Kind).Contains(key)&&j.State is "completed" or "failed" or "declined" or "expired").OrderByDescending(j=>j.Created).FirstOrDefault();
            if(j?.Updated is not {} stamp||stamp>now.AddMinutes(1)||now-stamp>TimeSpan.FromDays(7))return (null,"Нет результата за последние 7 дней");
            var finding=j.Findings?.FirstOrDefault(x=>x.Key==key);
            int? score=j.State=="completed"?finding?.State switch{"ok"=>100,"attention"=>35,_=>null}:null;
            return (score,(finding?.State??"unknown")+" · "+stamp.ToString("yyyy-MM-dd HH:mm")+" UTC");
        }
        void Diagnostic(string key,string label,int weight,string[] keys){
            var evidence=keys.Select(k=>(Key:k,Value:Evidence(k))).ToArray();
            Add(key,label,weight,evidence.Select(e=>e.Value.Score),string.Join("; ",evidence.Select(e=>e.Key+": "+e.Value.Detail)));
        }
        Diagnostic("windows","Состояние Windows",8,["filesystem","update-services","profile-markers"]);
        Diagnostic("integrity","Целостность Windows",10,["component-store","system-files"]);
        Diagnostic("chkdsk","Проверка файловой системы",5,["chkdsk"]);
        // Boot readiness is advisory: Legacy BIOS and deliberately disabled WinRE must not distort the fleet index.
        Diagnostic("boot","Загрузка и восстановление (вне индекса)",0,["boot-bcd","boot-efi","boot-winre"]);
        var eventHealth=s?.EventHealth;
        var groupScores=EventHealthPolicy.Keys.Select(k=>eventHealth?.Groups.FirstOrDefault(g=>g.Key==k) is {} g?EventHealthPolicy.Score(eventHealth,g,now):null);
        Add("events","Системные события Windows",10,groupScores,"WHEA, Display 4101, дисковые события, сбросы контроллера и Kernel-Power 41. Повторяемость и давность; причины требуют отдельного анализа.");
        double knownWeight=f.Sum(x=>x.Weight*x.Coverage/100.0);
        int coverage=(int)Math.Round(knownWeight);
        int? score=knownWeight>=40&&fresh?(int)Math.Round(f.Sum(x=>x.Weight*x.Coverage/100.0*(x.Score??0))/knownWeight):null;
        // A known failing disk must not disappear in a good aggregate score.
        if(score!=null&&f.Any(x=>x.Key=="disk"&&x.Score==0))score=Math.Min(score.Value,39);
        return new(score,coverage,score==null?"insufficient":score>=85?"good":score>=60?"attention":"poor",f.ToArray());
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        var sample=new HardwareSample("CPU",100,70,100,50,null,null,null,[new("GPU","",null,70,100,null,null)],[new("Disk","Healthy",40,10)],[new("C:",100L*1073741824,50L*1073741824)],[],DetailedAt:now);
        var a=Evaluate(new(now,sample),null,now);
        if(a.Score!=100||a.Coverage!=62)throw new Exception("Health score / normal gaming load failed");
        var b=Evaluate(new(now,sample with{Disks=[new("Disk","Unhealthy",40,10)]}),null,now);
        if(b.Score>39||b.State!="poor")throw new Exception("Disk failure masked");
        if(Evaluate(new(now.AddMinutes(-4),sample),null,now).Score!=null||Evaluate(null,null,now).Coverage!=0)throw new Exception("Stale data accepted");
        var job=new Job("test",CommandId.FixWindowsDismCheck,now.AddMinutes(-2),"completed","test",now.AddMinutes(-1),Findings:[new("component-store","attention")]);
        var assessed=Evaluate(new(now,sample),null,now,[job]);if(assessed.Factors.Single(f=>f.Key=="integrity").Score!=35||assessed.Coverage!=67)throw new Exception("Diagnostic evidence ignored");
        var later=job with{Created=now,Updated=now,State="failed",Findings=null};
        if(Evaluate(new(now,sample),null,now,[job,later]).Factors.Single(f=>f.Key=="integrity").Score!=null)throw new Exception("Older evidence survived newer failure");
        var boot=new Job("test",CommandId.FixBootDiagnose,now.AddMinutes(-2),"completed","test",now.AddMinutes(-1),Findings:[new("boot-bcd","ok"),new("boot-efi","unknown"),new("boot-winre","attention")]);
        var bootHealth=Evaluate(new(now,sample),null,now,[boot]);
        var bootFactor=bootHealth.Factors.Single(f=>f.Key=="boot");
        if(bootFactor.Weight!=0||bootFactor.Score!=35||bootFactor.Coverage!=67||bootHealth.Score!=a.Score||bootHealth.Coverage!=a.Coverage)throw new Exception("Boot advisory affected weighted health");
        var bootFailure=boot with{Created=now,Updated=now,State="failed",Findings=null};
        if(Evaluate(new(now,sample),null,now,[boot,bootFailure]).Factors.Single(f=>f.Key=="boot").Score!=null)throw new Exception("Stale boot advisory survived failure");
        var oldBoot=boot with{Created=now.AddDays(-8),Updated=now.AddDays(-8)};
        if(Evaluate(new(now,sample),null,now,[oldBoot]).Factors.Single(f=>f.Key=="boot").Score!=null)throw new Exception("Expired boot advisory accepted");
        EventHealthPolicy.SelfTest();
        Console.WriteLine("PASS: weighted health score, coverage, stale data, disk failure and diagnostic evidence");
    }
}
