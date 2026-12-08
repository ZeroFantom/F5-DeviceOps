using F5.Shared;
internal sealed record HealthAlertPolicy(bool Enabled=false,int Threshold=60,int MinimumCoverage=60,int CooldownMinutes=360,long[]? Recipients=null);
internal sealed record HealthAlertAttempts(long BotId,Dictionary<long,DateTimeOffset> Last);
internal static class HealthAlerts {
    internal static bool Valid(HealthAlertPolicy p)=>p.Threshold is >=1 and <=85&&p.MinimumCoverage is >=40 and <=100&&p.CooldownMinutes is >=30 and <=1440&&p.Recipients is {Length:<=10}&&p.Recipients.All(id=>id>0&&id<=4503599627370495)&&p.Recipients.Distinct().Count()==p.Recipients.Length&&(!p.Enabled||p.Recipients.Length>0);
    internal static bool Critical(HealthAlertPolicy p,HealthSummary? h,bool serviceOnline,DateTimeOffset now)=>p.Enabled&&serviceOnline&&h?.Score is {} s&&s<p.Threshold&&h.Coverage>=p.MinimumCoverage&&h.MeasuredAt is {} t&&t<=now.AddMinutes(1)&&now-t<=TimeSpan.FromMinutes(3);
    internal static bool Due(HealthAlertPolicy p,DateTimeOffset? last,DateTimeOffset now)=>last==null||now-last>=TimeSpan.FromMinutes(p.CooldownMinutes);
    internal static string Clean(string name)=>new string(name.Where(c=>!char.IsControl(c)).Take(80).ToArray());
    internal static bool Reserve(Database database,string clubId,long botId,long recipient,long[] recipients,HealthAlertPolicy policy,DateTimeOffset now){
        // Persist attempt before network I/O; no duplicate after ambiguous Telegram delivery or restart.
        using var c=database.Open();using var t=c.BeginTransaction();var key="telegram-health-attempts:"+clubId;
        HealthAlertAttempts? old=null;
        using(var cmd=Database.Command(c,t,"SELECT payload FROM settings WHERE id=$id",("$id",key)))if(cmd.ExecuteScalar() is string json)old=Database.Decode<HealthAlertAttempts>(json);
        var last=old?.BotId==botId?old.Last.Where(x=>recipients.Contains(x.Key)).ToDictionary(x=>x.Key,x=>x.Value):new Dictionary<long,DateTimeOffset>();
        if(!Due(policy,last.TryGetValue(recipient,out var previous)?previous:null,now))return false;
        last[recipient]=now;Database.Put(c,t,"settings",key,Database.Json(new HealthAlertAttempts(botId,last)));t.Commit();return true;
    }
    internal static void PersistenceTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-health-alert-test-"+Guid.NewGuid().ToString("N"));
        try{
            var now=DateTimeOffset.UtcNow;var p=new HealthAlertPolicy(true,60,60,360,[123,456]);
            var db=new Database(dir);
            if(!Reserve(db,"club-a",1,123,p.Recipients!,p,now)||Reserve(new Database(dir),"club-a",1,123,p.Recipients!,p,now.AddMinutes(1))||!Reserve(db,"club-a",1,456,p.Recipients!,p,now)||!Reserve(db,"club-b",1,123,p.Recipients!,p,now)||!Reserve(db,"club-a",1,123,p.Recipients!,p,now.AddHours(6)))throw new Exception("Health notification cooldown failed");
            Console.WriteLine("PASS: persisted health alert cooldown, restart, recipient and club isolation");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
    internal static bool SelfTest(){
        var now=DateTimeOffset.UtcNow;var p=new HealthAlertPolicy(true,60,60,360,[123]);
        var h=new HealthSummary(39,70,"poor",now);
        return Valid(p)&&!Valid(p with{Recipients=[123,123]})&&!Valid(p with{CooldownMinutes=1})&&Critical(p,h,true,now)&&!Critical(p,h with{Coverage=59},true,now)&&!Critical(p,h with{MeasuredAt=now.AddMinutes(-4)},true,now)&&!Critical(p,h,false,now)&&!Critical(p,h with{Score=null},true,now)&&!Critical(p,h with{Score=60},true,now)&&Due(p,null,now)&&!Due(p,now.AddMinutes(-359),now)&&Due(p,now.AddMinutes(-360),now)&&Clean("PC\n01")=="PC01";
    }
}
