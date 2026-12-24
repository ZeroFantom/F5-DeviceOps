using F5.Shared;
internal sealed record AiPerformanceHistory(AiInference[] Items);
internal sealed record AiPerformanceSummary(string Profile,int Samples,double MedianMs,double P90Ms,double? MedianRate);
internal sealed class AiPerformance(Database database){
    internal static string Key(string id)=>"ai-performance:"+id;
    static AiInference[] Retained(IEnumerable<AiInference> items,DateTimeOffset now)=>items.Where(x=>x.At>=now.AddDays(-7)&&x.At<=now).OrderBy(x=>x.At).TakeLast(300).ToArray();
    internal AiInference[] Read(string id,DateTimeOffset now){using var c=database.Open();return Retained(EquipmentHistory.Read<AiPerformanceHistory>(c,null,Key(id))?.Items??[],now);}
    internal void Observe(string id,AiRuntime? runtime,DateTimeOffset now){
        if(runtime==null||!AiRuntimePolicy.Fresh(runtime,now))return;
        var items=(runtime.Recent??[]).Concat(runtime.Last is {} last?new[]{last}:Array.Empty<AiInference>()).Where(x=>AiRuntimePolicy.Collectible(x,now)).DistinctBy(x=>x.At).ToArray();
        if(items.Length==0)return;
        using var c=database.Open();using var t=c.BeginTransaction();
        var previous=EquipmentHistory.Read<AiPerformanceHistory>(c,t,Key(id))?.Items??[];
        var known=previous.Select(x=>x.At).ToHashSet();
        if(items.All(x=>known.Contains(x.At)))return;
        var next=Retained(previous.Concat(items.Where(x=>!known.Contains(x.At))),now);
        if(next.SequenceEqual(previous))return;
        Database.Put(c,t,"settings",Key(id),Database.Json(new AiPerformanceHistory(next)));t.Commit();
    }
    static double Median(double[] sorted)=>sorted.Length%2==1?sorted[sorted.Length/2]:(sorted[sorted.Length/2-1]+sorted[sorted.Length/2])/2;
    internal static AiPerformanceSummary[] Summarize(AiInference[] items)=>items.GroupBy(x=>x.Profile).OrderBy(g=>g.Key).Select(g=>{
        var times=g.Select(x=>(double)x.DurationMs).Order().ToArray();var rates=g.Where(x=>x.CompletionTokens is >0).Select(AiRuntimePolicy.Rate).Order().ToArray();
        return new AiPerformanceSummary(g.Key,times.Length,Median(times),times[(int)Math.Ceiling(times.Length*.9)-1],rates.Length==0?null:Median(rates));
    }).ToArray();
    internal static void PersistenceTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-ai-performance-"+Guid.NewGuid().ToString("N"));
        try{
            var now=DateTimeOffset.UtcNow;var a=new AiInference(now.AddSeconds(-2),"standard",100,50,2000);var b=a with{At=now.AddSeconds(-1),DurationMs=4000};
            var r=new AiRuntime(now,"loaded","standard",b,[a,b]);var db=new Database(dir);var store=new AiPerformance(db);
            store.Observe("pc",r,now);store.Observe("pc",r,now);store=new AiPerformance(new Database(dir));store.Observe("pc",r,now);
            var data=store.Read("pc",now);if(data.Length!=2||Summarize(data)[0].MedianMs!=3000||store.Read("other",now).Length!=0||store.Read("pc",now.AddDays(8)).Length!=0)throw new Exception("AI performance persistence or retention failed");
            if(Retained(Enumerable.Range(0,400).Select(i=>a with{At=now.AddSeconds(-i)}),now).Length!=300)throw new Exception("AI performance cap failed");
            Console.WriteLine("PASS: AI inference history, duplicate protection, retention and median");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
