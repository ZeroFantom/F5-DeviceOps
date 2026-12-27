using F5.Shared;
internal sealed record AiTuningState(AiResourceProfile Profile,bool Automatic=true,DateTimeOffset? ReviewedAt=null,bool AutoDownload=false);
internal sealed record AiRecommendation(AiResourceProfile? Profile,string Reason,int Samples);
internal sealed record AiTuningView(AiTuningState State,AiRecommendation Recommendation,AiRuntime? Runtime=null,AiPerformanceSummary[]? Performance=null,AiInference[]? History=null);
internal sealed class AiTuning(Database database,HardwareStore hardware){
    readonly AiPerformance performance=new(database);
    internal void Observe(string id,AiRuntime? runtime)=>performance.Observe(id,runtime,DateTimeOffset.UtcNow);
    internal static string Key(string id)=>"ai-tuning:"+id;
    static AiTuningState Default()=>new(AiResourceProfiles.Standard);
    static AiTuningState Commercial(AiTuningState s)=>s.Profile.Key=="balanced"?s with{Profile=AiResourceProfiles.Standard}:s;
    AiTuningState Read(string id){using var c=database.Open();return Commercial(EquipmentHistory.Read<AiTuningState>(c,null,Key(id))??Default());}
    internal sealed record Station(string Id,string Name,string Club,bool Online,bool Enabled,bool Automatic,bool AutoDownload,
        AiResourceProfile Profile,string? Runtime,string? RuntimeProfile,string? SetupStage,AiModelProgress? Progress,DateTimeOffset? RuntimeAt,bool? Prepared,bool? Paused, bool AccountsEnabled, bool? GuestModeSupported);
    internal Station[] Stations(IEnumerable<AgentView> stations,Func<string,bool> enabled,Func<string,bool> accountsEnabled){
        using var c=database.Open();
        var now=DateTimeOffset.UtcNow;
        return stations.Select(pc=>{
            var state=Commercial(EquipmentHistory.Read<AiTuningState>(c,null,Key(pc.Id))??Default());
            var runtime=Runtime(pc,now);
            return new Station(pc.Id,pc.Name,pc.Club,pc.Online,enabled(pc.Id),state.Automatic,state.AutoDownload,
                state.Profile,runtime?.State,runtime?.Profile,runtime?.SetupStage,runtime?.Progress,runtime?.At,runtime?.Prepared,runtime?.Paused,accountsEnabled(pc.Id),GuestModeSupported(pc.Snapshot?.Os));
        }).ToArray();
    }
    // The existing per-station guest mode is Windows-only. Unknown OS is not treated as Windows.
    internal static bool? GuestModeSupported(string? os)=>string.IsNullOrWhiteSpace(os)?null:
        os.StartsWith("Microsoft Windows",StringComparison.OrdinalIgnoreCase)||os.StartsWith("Windows",StringComparison.OrdinalIgnoreCase)?true:
        os.Contains(" · Linux ",StringComparison.Ordinal)?false:null;
    internal AiResourceProfile Current(string id)=>Read(id).Profile;
    internal GuestState Policy(string id,GuestState guest){var state=Read(id);return guest with{AiProfile=state.Profile,AiAutoDownload=guest.Enabled&&state.AutoDownload};}
    static AiRuntime? Runtime(AgentView pc,DateTimeOffset now)=>pc.Online&&pc.Snapshot?.Ai is {} r&&r.At<=now.AddMinutes(1)&&now-r.At<=TimeSpan.FromSeconds(90)&&AiRuntimePolicy.Valid(r,now)?r:null;
    internal AiTuningView View(AgentView pc){
        var now=DateTimeOffset.UtcNow;var history=performance.Read(pc.Id,now);
        return new(Read(pc.Id),Adjust(Recommend(hardware.Read(pc.Id),pc.ServiceOnline,now),history,now),Runtime(pc,now),AiPerformance.Summarize(history),history.TakeLast(30).Reverse().ToArray());
    }
    internal static AiRecommendation Adjust(AiRecommendation recommendation,AiInference[] history,DateTimeOffset now){
        if(recommendation.Profile?.Key is not ("balanced" or "enhanced"))return recommendation;
        // Only compare actual 7B responses with enough tokens, excluding gaming and tiny replies.
        var observed=history.Where(x=>x.Profile==recommendation.Profile.Key&&x.At>=now.AddHours(-72)&&x.At<=now&&AiRuntimePolicy.Comparable(x)).TakeLast(30).ToArray();
        if(observed.Length<5)return recommendation;
        var slow=observed.Count(x=>AiRuntimePolicy.Rate(x)<8&&x.DurationMs>=8000);
        if(slow>=Math.Ceiling(observed.Length*.6))return new(AiResourceProfiles.Standard,"Профиль "+recommendation.Profile.Key+": "+slow+" из "+observed.Length+" ответов медленнее 8 токен/с и не быстрее 8 с; рекомендуется стандартный",recommendation.Samples);
        return recommendation;
    }
    static double Percentile(IEnumerable<double> values){var sorted=values.Order().ToArray();return sorted[(int)Math.Ceiling(sorted.Length*.9)-1];}
    internal static AiRecommendation Recommend(HardwareView data,bool online,DateTimeOffset now){
        var latest=data.Latest;
        if(!online||latest==null||latest.At>now.AddMinutes(1)||now-latest.At>TimeSpan.FromMinutes(3))return new(null,"Нет свежей телеметрии",0);
        var s=latest.Sample;var ram=s.RamFree/1048576d;
        if(ram is null||s.CpuLoad is null||s.Gpus.Length!=1||s.Gpus[0].Load is null)return new(null,"Неполные данные CPU/RAM/GPU",0);
        if(ram<5120||s.CpuLoad>=85||s.Gpus[0].Load>=90)return new(AiResourceProfiles.Economy,"Высокая текущая нагрузка или мало свободной RAM",0);
        var points=data.History.Where(p=>p.At>=now.AddHours(-24)&&p.At<=now.AddMinutes(1)&&p.CpuLoad!=null&&p.GpuLoad!=null&&p.RamLoad!=null).OrderBy(p=>p.At).ToArray();
        if(points.Length<120||points.Select(p=>p.At.UtcDateTime.ToString("yyyyMMddHH")).Distinct().Count()<8)return new(null,"Нужно минимум 120 полных измерений за 8 разных часов",points.Length);
        var cpu=Percentile(points.Select(p=>p.CpuLoad!.Value));var gpu=Percentile(points.Select(p=>p.GpuLoad!.Value));var memory=Percentile(points.Select(p=>p.RamLoad!.Value));
        if(cpu>=80||gpu>=85||memory>=80)return new(AiResourceProfiles.Economy,"P90 нагрузки за сутки высок",points.Length);
        var g=s.Gpus[0];var free=g.TotalMiB-g.UsedMiB;
        if(s.RamTotal>=32L*1024*1024*1024&&ram>=12288&&free>=10240&&cpu<=45&&gpu<=45&&memory<=55&&s.CpuLoad<=45&&g.Load<=45)return new(AiResourceProfiles.Enhanced,"Есть запас RAM/VRAM, P90 нагрузки низок; 7B требуется установить заранее",points.Length);
        // Qwen2.5 3B research license is not approved for commercial club use.
        return new(AiResourceProfiles.Standard,"Умеренная нагрузка; стандартный профиль",points.Length);
    }
    internal AiTuningView Change(AgentView pc,AiTuningRequest req){
        var manual=AiResourceProfiles.Find(req.Profile);
        if(req.Profile!=null&&(manual==null||manual==AiResourceProfiles.Balanced||req.Expected!=null||req.Automatic==true))
            throw new InvalidDataException("Выберите доступную модель или автоподбор.");
        var rec=req.Expected==null?null:View(pc).Recommendation;
        using var c=database.Open();using var t=c.BeginTransaction();
        using(var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",pc.Id)))if(check.ExecuteScalar()==null)throw new InvalidDataException("ПК удалён");
        var old=Commercial(EquipmentHistory.Read<AiTuningState>(c,t,Key(pc.Id))??Default());
        if(manual==null&&req.Automatic==null&&req.Expected==null&&req.AutoDownload==null)throw new InvalidDataException("Нет изменения");
        if(req.Expected!=null&&rec?.Profile?.Key!=req.Expected)throw new InvalidDataException("Рекомендация изменилась или данные устарели");
        var next=old with{
            Automatic=manual!=null?false:req.Automatic??old.Automatic,
            AutoDownload=req.AutoDownload??old.AutoDownload,
            Profile=manual??rec?.Profile??old.Profile,
            ReviewedAt=req.Expected!=null?DateTimeOffset.UtcNow:
                manual!=null||req.Automatic==true&&!old.Automatic?null:old.ReviewedAt
        };
        Database.Put(c,t,"settings",Key(pc.Id),Database.Json(next));t.Commit();return View(pc);
    }
    internal static bool Due(AiTuningState state,DateTimeOffset now)=>state.Automatic&&(state.ReviewedAt==null||now-state.ReviewedAt>=TimeSpan.FromHours(72));
    internal bool Review(AgentView pc){
        var now=DateTimeOffset.UtcNow;var existing=Read(pc.Id);
        if(!Due(existing,now))return false;
        var rec=Adjust(Recommend(hardware.Read(pc.Id),pc.ServiceOnline,now),performance.Read(pc.Id,now),now);if(rec.Profile==null)return false;
        using var c=database.Open();using var t=c.BeginTransaction();
        using(var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",pc.Id)))if(check.ExecuteScalar()==null)return false;
        var state=Commercial(EquipmentHistory.Read<AiTuningState>(c,t,Key(pc.Id))??Default());
        if(!Due(state,now))return false;
        Database.Put(c,t,"settings",Key(pc.Id),Database.Json(state with{Profile=rec.Profile,ReviewedAt=now}));t.Commit();return true;
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;var sample=new HardwareSample("CPU",10,null,32L*1073741824,20L*1073741824,"board",null,null,[new("GPU","driver",null,50,10,1024,16384)],[],[],[]);
        var points=Enumerable.Range(0,480).Select(i=>new HardwarePoint(now.AddMinutes(-i),10,null,30,10,50)).ToArray();
        var view=new HardwareView(new(now,sample),points);
        var state=new AiTuningState(AiResourceProfiles.Standard,true,now);
        if(Recommend(view with{Latest=new(now,sample with{RamTotal=16L*1073741824,RamFree=10L*1073741824})},true,now).Profile!=AiResourceProfiles.Standard||Commercial(state with{Profile=AiResourceProfiles.Balanced}).Profile!=AiResourceProfiles.Standard)throw new Exception("Commercial model policy failed");
        var inference=new AiInference(now,"standard",120,50,2500);
        var slow=Enumerable.Range(1,5).Select(i=>new AiInference(now.AddMinutes(-i),"enhanced",500,64,10000)).ToArray();var candidate=Recommend(view,true,now);
        if(Adjust(candidate,slow,now).Profile!=AiResourceProfiles.Standard||Adjust(candidate,slow.Take(4).ToArray(),now).Profile!=AiResourceProfiles.Enhanced||Adjust(candidate,slow.Select(x=>x with{Profile="gaming"}).ToArray(),now).Profile!=AiResourceProfiles.Enhanced)throw new Exception("AI performance guard failed");var runtime=new AiRuntime(now,"loaded","standard",inference);
        if(!AiRuntimePolicy.Valid(runtime,now)||AiRuntimePolicy.Valid(runtime with{Profile="arbitrary"},now)||AiRuntimePolicy.Valid(runtime with{State="unloaded"},now)||AiRuntimePolicy.Valid(runtime with{Last=inference with{CompletionTokens=-1}},now))throw new Exception("AI runtime validation failed");
        var active=new AiRuntime(now,"busy",Progress:new("runtime-download",now.AddSeconds(-5),20,100));
        if(!AiRuntimePolicy.Valid(active,now)||AiRuntimePolicy.Valid(active with{State="unloaded"},now)||AiRuntimePolicy.Valid(active with{Paused=true},now)||
            AiRuntimePolicy.Valid(active with{Progress=active.Progress! with{BytesReceived=101}},now)||
            AiRuntimePolicy.Valid(active with{Progress=active.Progress! with{Phase="loading"}},now)||
            AiRuntimePolicy.Valid(active with{Progress=active.Progress! with{StartedAt=now.AddSeconds(1)}},now)||
            !AiRuntimePolicy.Valid(active with{Progress=new("loading",now.AddSeconds(-10))},now))throw new Exception("AI active progress bounds");
        if(!AiRuntimePolicy.Valid(runtime with{SetupStage="installing"},now)||
            AiRuntimePolicy.Valid(runtime with{SetupStage="arbitrary"},now))
            throw new Exception("Local model setup stage validation failed");
        if(Due(state,now.AddHours(71))||!Due(state,now.AddHours(72))||Due(state with{Automatic=false},now.AddDays(10)))throw new Exception("Adaptive AI review schedule failed");
        if(Recommend(view,true,now).Profile!=AiResourceProfiles.Enhanced||Recommend(view with{History=[]},true,now).Profile!=null||Recommend(view,false,now).Profile!=null||Recommend(view with{Latest=new(now,sample with{CpuLoad=95})},true,now).Profile!=AiResourceProfiles.Economy)throw new Exception("Adaptive AI profile policy failed");
    }
}
