using Microsoft.Data.Sqlite;
using F5.Shared;

// Observed game/launcher sessions, not exact OS process lifetimes or player identities.
sealed partial class ClubAnalytics {
    sealed record Metric(long Count=0,double Sum=0,double Maximum=0){
        internal Metric Add(double? value)=>value is double v?new(Count+1,Sum+v,Count==0?v:Math.Max(Maximum,v)):this;
        internal SessionMetric View()=>new(Count>0?Sum/Count:null,Count>0?Maximum:null,Count);
    }
    sealed record SessionData(string Session,string App,DateTimeOffset Started,DateTimeOffset Seen,string State,
        long Running,long Active,Metric Cpu,Metric Ram,Metric Gpu,Metric Dedicated,Metric Shared,string? LastMap,string? LastMode);
    public sealed record SessionMetric(double? Average,double? Peak,long Samples);
    public sealed record SessionRow(string Session,string StationId,string Station,string Name,bool Game,DateTimeOffset Started,DateTimeOffset LastSeen,
        string State,long RunningSeconds,long ActiveSeconds,SessionMetric Cpu,SessionMetric Ram,SessionMetric Gpu,SessionMetric Dedicated,SessionMetric Shared,string? LastMap,string? LastMode);
    public sealed record SessionPage(SessionRow[] Rows,bool HasMore,int Page);
    static void SaveSession(SqliteConnection c,SqliteTransaction t,string id,SessionData value)=>Database.Execute(c,t,"""
        INSERT INTO analytics_sessions(session,id,app,started,seen,open,payload) VALUES($s,$id,$app,$start,$seen,$open,$p)
        ON CONFLICT(session) DO UPDATE SET seen=excluded.seen,open=excluded.open,payload=excluded.payload
        """,("$s",value.Session),("$id",id),("$app",value.App),("$start",Database.Time(value.Started)),("$seen",Database.Time(value.Seen)),
        ("$open",value.State=="observed"?1:0),("$p",Database.Json(value)));
    static void ObserveSessions(SqliteConnection c,SqliteTransaction t,string id,UsageSample sample,DateTimeOffset now,
        string[] names,string? foreground,bool continuous,long seconds,string? oldForeground,Cs2MapSample? map){
        var present=names.Where(Detailed).ToHashSet(StringComparer.Ordinal);
        var open=new Dictionary<string,SessionData>(StringComparer.Ordinal);
        using(var cmd=Database.Command(c,t,"SELECT payload FROM analytics_sessions WHERE id=$id AND open=1",("$id",id)))using(var r=cmd.ExecuteReader())
            while(r.Read()){var value=Database.Decode<SessionData>(r.GetString(0));open.Add(value.App,value);}
        foreach(var value in open.Values.ToArray()){
            if(continuous&&present.Contains(value.App))continue;
            SaveSession(c,t,id,value with{State=continuous?"not-observed":"gap"});open.Remove(value.App);
        }
        var resources=sample.Resources!=null&&UsageCatalog.ValidResources(sample)?
            sample.Resources.GroupBy(x=>UsageCatalog.Key(x.Name)).ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal):
            new Dictionary<string,UsageResource[]>(StringComparer.Ordinal);
        foreach(var app in present){
            var existing=open.GetValueOrDefault(app);
            var value=existing??new SessionData(Guid.NewGuid().ToString("N"),app,now,now,"observed",0,0,new(),new(),new(),new(),new(),null,null);
            // No interval before the first observation of this session, even on a server upgrade.
            value=value with{Seen=now,Running=value.Running+(existing!=null?seconds:0),
                Active=value.Active+(existing!=null&&foreground==app&&oldForeground==app?seconds:0)};
            if(resources.TryGetValue(app,out var group)){
                double? cpu=group.All(x=>x.CpuPercent.HasValue)?Math.Clamp(group.Sum(x=>x.CpuPercent!.Value),0,100):null;
                double? ram=group.All(x=>x.RamBytes.HasValue)?group.Sum(x=>x.RamBytes!.Value):null;
                double? gpu=group.All(x=>x.GpuPercent.HasValue)?group.Max(x=>x.GpuPercent):null;
                double? dedicated=group.All(x=>x.DedicatedGpuBytes.HasValue)?group.Sum(x=>x.DedicatedGpuBytes!.Value):null;
                double? shared=group.All(x=>x.SharedGpuBytes.HasValue)?group.Sum(x=>x.SharedGpuBytes!.Value):null;
                value=value with{Cpu=value.Cpu.Add(cpu),Ram=value.Ram.Add(ram),Gpu=value.Gpu.Add(gpu),
                    Dedicated=value.Dedicated.Add(dedicated),Shared=value.Shared.Add(shared)};
            }
            if(app=="game:Counter-Strike 2"&&map!=null)value=value with{LastMap=map.Map,LastMode=map.Mode};
            SaveSession(c,t,id,value);
        }
    }
    internal SessionPage ReadSessions(AgentView[] stations,string name,bool game,int days,int page,DateTimeOffset now){
        page=Math.Clamp(page,0,99);days=Math.Clamp(days,1,Retention);const int pageSize=50;
        var ids=stations.ToDictionary(a=>a.Id,a=>a.Name,StringComparer.Ordinal);
        var key=game?"game:"+name:"app:"+name.ToLowerInvariant();
        if(!Detailed(key)||ids.Count==0)return new([],false,page);
        var from=DateTimeOffset.FromUnixTimeSeconds((Day(now)-days+1)*86400);
        var result=new List<SessionRow>();
        using var c=db.Open();
        using var cmd=Database.Command(c,null,"""
            SELECT id,payload FROM analytics_sessions WHERE app=$app AND seen >= $from AND started <= $now
                AND id IN (SELECT value FROM json_each($ids))
            ORDER BY started DESC,session DESC LIMIT $limit OFFSET $offset
            """,("$app",key),("$from",Database.Time(from)),("$now",Database.Time(now)),("$ids",Database.Json(ids.Keys.ToArray())),
            ("$limit",pageSize+1),("$offset",page*pageSize));
        using var r=cmd.ExecuteReader();
        while(r.Read()){
            var id=r.GetString(0);var x=Database.Decode<SessionData>(r.GetString(1));
            var state=x.State=="observed"&&now-x.Seen>TimeSpan.FromSeconds(25)?"gap":x.State;
            result.Add(new(x.Session,id,ids[id],x.App[(x.App.IndexOf(':')+1)..],game,x.Started,x.Seen,state,x.Running,x.Active,
                x.Cpu.View(),x.Ram.View(),x.Gpu.View(),x.Dedicated.View(),x.Shared.View(),x.LastMap,x.LastMode));
        }
        return new(result.Take(pageSize).ToArray(),result.Count>pageSize&&page<99,page);
    }
}
