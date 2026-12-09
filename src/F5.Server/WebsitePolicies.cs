using Microsoft.Data.Sqlite;
using F5.Shared;
sealed record WebsiteCategory(string Id,string Name,string[] Domains,bool Enabled,string[] AgentIds);
sealed record WebsiteState(long Revision,WebsiteCategory[] Categories);
sealed record WebsiteUpdate(bool Confirm,long Revision,WebsiteCategory[] Categories);
sealed class WebsitePolicies(Database db){
    const string Key="website-rules:v1";
    readonly object gate=new();
    readonly Dictionary<string,(DateTimeOffset At,WebsitePolicyReport Report)> reports=new();
    static WebsiteState Default()=>new(0,[
        new("casino","Казино и азартные игры",["1xbet.com","bet365.com","stake.com","pokerstars.com","pin-up.com"],false,[]),
        new("adult","Сайты 18+",["pornhub.com","xvideos.com","xnxx.com","redtube.com","youporn.com"],false,[])
    ]);
    static WebsiteState Load(SqliteConnection c,SqliteTransaction? t)=>EquipmentHistory.Read<WebsiteState>(c,t,Key)??Default();
    internal WebsiteState Read(HashSet<string> ids){using var c=db.Open();var state=Load(c,null);return state with{Categories=state.Categories.Select(g=>g with{AgentIds=g.AgentIds.Where(ids.Contains).ToArray()}).ToArray()};}
    internal static bool Valid(WebsiteCategory[]? categories,HashSet<string> ids){
        if(categories is not {Length:<=50})return false;
        var keys=new HashSet<string>();var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var c in categories){
            if(c==null||c.Id==null||!(c.Id is "casino" or "adult"||Guid.TryParseExact(c.Id,"N",out _))||!keys.Add(c.Id)||c.Name is not {Length:>=1 and <=60}||c.Name!=c.Name.Trim()||c.Name.Any(char.IsControl)||!names.Add(c.Name)||c.Domains is not {Length:<=200}||!c.Domains.All(WebsiteDomains.Valid)||c.Domains.Distinct().Count()!=c.Domains.Length||c.AgentIds is not {Length:<=1000}||c.AgentIds.Any(id=>id==null||!ids.Contains(id))||c.AgentIds.Distinct().Count()!=c.AgentIds.Length)return false;
        }
        // Keep within supported browser policy length, including overlapping enabled categories.
        return categories.Where(c=>c.Enabled).SelectMany(c=>c.AgentIds).Distinct().All(id=>categories.Where(c=>c.Enabled&&c.AgentIds.Contains(id)).SelectMany(c=>c.Domains).Distinct().Take(201).Count()<=200);
    }
    internal WebsiteState? Replace(WebsiteUpdate req,HashSet<string> ids){
        if(!req.Confirm||req.Revision<0||req.Revision==long.MaxValue||!Valid(req.Categories,ids))return null;
        using var c=db.Open();using var t=c.BeginTransaction();var old=Load(c,t);if(old.Revision!=req.Revision)return null;
        var state=new WebsiteState(old.Revision+1,req.Categories);Database.Put(c,t,"settings",Key,Database.Json(state));t.Commit();return state;
    }
    internal WebsitePolicy ForStation(string id){using var c=db.Open();var s=Load(c,null);return new(s.Revision,s.Categories.Where(g=>g.Enabled&&g.AgentIds.Contains(id)).SelectMany(g=>g.Domains).Distinct().Order(StringComparer.Ordinal).ToArray());}
    internal void Report(string id,WebsitePolicyReport? report){if(report==null||report.Revision<0||report.State is not ("applied" or "conflict" or "failed"))return;lock(gate)reports[id]=(DateTimeOffset.UtcNow,report);}
    internal object Status(AgentView[] agents){using var c=db.Open();var s=Load(c,null);lock(gate)return agents.Select(a=>{var has=reports.TryGetValue(a.Id,out var v);return new{id=a.Id,name=a.Name,state=has&&DateTimeOffset.UtcNow-v.At<TimeSpan.FromSeconds(45)&&v.Report.Revision==s.Revision?v.Report.State:"pending",revision=s.Revision};}).ToArray();}
    internal void Remove(string id){lock(gate)reports.Remove(id);}
    internal static void SelfTest(){var ids=new HashSet<string>{"a","b"};var d=Default();if(!WebsiteDomains.Covers("example.com","example.com")||!WebsiteDomains.Covers("example.com","a.b.example.com")||WebsiteDomains.Covers("example.com","notexample.com")||WebsiteDomains.Covers("example.com","example.com.other.net")||WebsiteDomains.BrowserFilter("example.com")!="example.com"||!Valid(d.Categories,ids)||Valid([d.Categories[0] with{Domains=["https://example.com"]}],ids)||Valid([d.Categories[0] with{AgentIds=["x"]}],ids)||WebsiteDomains.Valid("*")||!WebsiteDomains.Valid("example.com"))throw new InvalidOperationException("Website policies");}
}
