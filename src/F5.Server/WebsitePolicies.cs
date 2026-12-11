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
    static WebsitePolicyReport Clean(WebsitePolicyReport report,DateTimeOffset now)=>report with{
        Reason=report.Reason is "verified" or "invalid-policy" or "unsupported" or "ownership-invalid" or "external-policy" or "access-denied" or "rollback-unverified" or "ownership-write" or "registry-write" or "unexpected"?report.Reason:null,
        Browser=report.Browser is "chrome" or "edge"?report.Browser:null,
        CheckedAt=report.CheckedAt is {} checkedAt&&checkedAt<=now.AddMinutes(2)?checkedAt:null
    };
    static string PendingReason(bool serviceOnline,long desired,DateTimeOffset now,DateTimeOffset? received,WebsitePolicyReport? report){
        if(!serviceOnline)return "service-offline";
        if(received==null||report==null)return "no-report";
        if(now-received.Value>=TimeSpan.FromSeconds(45))return "report-stale";
        if(report.Revision!=desired)return "revision-mismatch";
        // Older services report without the optional timestamp. Preserve compatibility, but never invent it.
        if(report.CheckedAt is {} checkedAt&&now-checkedAt>=TimeSpan.FromMinutes(3))return "check-stale";
        return "";
    }
    internal void Report(string id,WebsitePolicyReport? report){
        if(report==null||report.Revision<0||report.State is not ("applied" or "conflict" or "failed"))return;
        var now=DateTimeOffset.UtcNow;lock(gate)reports[id]=(now,Clean(report,now));
    }
    internal object Status(AgentView[] agents){
        using var c=db.Open();var s=Load(c,null);var now=DateTimeOffset.UtcNow;
        lock(gate)return agents.Select(a=>{
            var has=reports.TryGetValue(a.Id,out var v);
            var report=has?v.Report:null;DateTimeOffset? received=has?v.At:null;
            var pending=PendingReason(a.ServiceOnline,s.Revision,now,received,report);
            var categories=s.Categories.Where(g=>g.Enabled&&g.AgentIds.Contains(a.Id)).ToArray();
            var domains=categories.SelectMany(g=>g.Domains).Distinct().Order(StringComparer.Ordinal).ToArray();
            return new{id=a.Id,name=a.Name,state=pending.Length==0?report!.State:"pending",revision=s.Revision,
                reportedRevision=report?.Revision,receivedAt=received,checkedAt=report?.CheckedAt,serviceOnline=a.ServiceOnline,
                reason=pending.Length>0?pending:report?.Reason,browser=pending.Length==0?report?.Browser:null,
                categoryCount=categories.Length,domainCount=domains.Length,domains};
        }).ToArray();
    }
    internal void Remove(string id){lock(gate)reports.Remove(id);}
    internal static void SelfTest(){var ids=new HashSet<string>{"a","b"};var d=Default();if(!WebsiteDomains.Covers("example.com","example.com")||!WebsiteDomains.Covers("example.com","a.b.example.com")||WebsiteDomains.Covers("example.com","notexample.com")||WebsiteDomains.Covers("example.com","example.com.other.net")||WebsiteDomains.BrowserFilter("example.com")!="example.com"||!Valid(d.Categories,ids)||Valid([d.Categories[0] with{Domains=["https://example.com"]}],ids)||Valid([d.Categories[0] with{AgentIds=["x"]}],ids)||WebsiteDomains.Valid("*")||!WebsiteDomains.Valid("example.com"))throw new InvalidOperationException("Website policies");
        var now=DateTimeOffset.UtcNow;var report=new WebsitePolicyReport(3,"applied","verified",CheckedAt:now);
        if(PendingReason(false,3,now,now,report)!="service-offline"||
            PendingReason(true,3,now,null,null)!="no-report"||
            PendingReason(true,3,now,now.AddSeconds(-46),report)!="report-stale"||
            PendingReason(true,4,now,now,report)!="revision-mismatch"||
            PendingReason(true,3,now,now,report with{CheckedAt=now.AddMinutes(-4)})!="check-stale"||
            PendingReason(true,3,now,now,report)!=""||
            PendingReason(true,3,now,now,new(3,"applied"))!=""||
            Clean(report with{Reason="raw registry value",Browser="unknown"},now).Reason!=null||
            Clean(report with{Reason="raw registry value",Browser="unknown"},now).Browser!=null)
            throw new InvalidOperationException("Website policy diagnostics");
        Console.WriteLine("PASS: website policy reporting, freshness, revisions and bounded diagnostic codes");
    }
}
