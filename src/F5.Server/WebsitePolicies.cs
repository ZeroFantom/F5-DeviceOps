using Microsoft.Data.Sqlite;
using F5.Shared;
sealed record WebsiteCategory(string Id,string Name,string[] Domains,bool Enabled,string[] AgentIds,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? UseGitHub=null){
    internal bool Subscribed=>Id is "casino" or "adult"&&UseGitHub!=false;
}
sealed record WebsiteState(long Revision,WebsiteCategory[] Categories,WebsiteFeed[]? Feeds=null);
sealed record WebsiteUpdate(bool Confirm,long Revision,WebsiteCategory[] Categories);
sealed class WebsitePolicies(Database db){
    const string Key="website-rules:v1";
    readonly object gate=new();
    readonly HashSet<string> extended=new();
    readonly SemaphoreSlim updating=new(1,1);
    DateTimeOffset retryAfter;
    internal async Task Run(ILogger log,CancellationToken token){
        while(!token.IsCancellationRequested){
            await Refresh(log,false,token);
            await Task.Delay(TimeSpan.FromMinutes(1),token);
        }
    }
    internal async Task<bool> Refresh(ILogger log,bool force,CancellationToken token){
        if(!await updating.WaitAsync(0,token))return false;
        try{
            if(DateTimeOffset.UtcNow<retryAfter)return false;
            WebsiteState old;
            using(var connection=db.Open())old=Load(connection,null);
            var prior=old.Feeds??[];
            if(!force&&(!old.Categories.Any(g=>g.Subscribed&&g.Enabled&&g.AgentIds.Length>0)||
                prior.Length==2&&prior.All(x=>!x.Failed&&x.Updated>DateTimeOffset.UtcNow.AddDays(-1))))return false;
            var feeds=await WebsiteFeeds.Load(prior,log,token);
            var changed=feeds.Any(f=>!f.Domains.SequenceEqual(prior.FirstOrDefault(x=>x.Id==f.Id)?.Domains??[]));
            // Re-read inside the write transaction so a concurrent edit or removal is never lost.
            using var c=db.Open();using var t=c.BeginTransaction();var current=Load(c,t);
            var next=current with{Revision=changed?checked(current.Revision+1):current.Revision,Feeds=feeds};
            Database.Put(c,t,"settings",Key,Database.Json(next));t.Commit();
            retryAfter=DateTimeOffset.UtcNow.AddMinutes(feeds.Any(x=>x.Failed)?30:5);
            return true;
        }finally{updating.Release();}
    }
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
            if(c==null||c.Id==null||c.UseGitHub==true&&!c.Subscribed||!(c.Id is "casino" or "adult"||Guid.TryParseExact(c.Id,"N",out _))||!keys.Add(c.Id)||c.Name is not {Length:>=1 and <=60}||c.Name!=c.Name.Trim()||c.Name.Any(char.IsControl)||!names.Add(c.Name)||c.Domains is not {Length:<=200}||!c.Domains.All(WebsiteDomains.Valid)||c.Domains.Distinct().Count()!=c.Domains.Length||c.AgentIds is not {Length:<=1000}||c.AgentIds.Any(id=>id==null||!ids.Contains(id))||c.AgentIds.Distinct().Count()!=c.AgentIds.Length)return false;
        }
        // Keep within supported browser policy length, including overlapping enabled categories.
        return categories.Where(c=>c.Enabled).SelectMany(c=>c.AgentIds).Distinct().All(id=>categories.Where(c=>c.Enabled&&c.AgentIds.Contains(id)).SelectMany(c=>c.Domains).Distinct().Take(201).Count()<=200);
    }
    internal WebsiteState? Replace(WebsiteUpdate req,HashSet<string> ids){
        if(!req.Confirm||req.Revision<0||req.Revision==long.MaxValue||!Valid(req.Categories,ids))return null;
        using var c=db.Open();using var t=c.BeginTransaction();var old=Load(c,t);if(old.Revision!=req.Revision)return null;
        var state=new WebsiteState(old.Revision+1,req.Categories,old.Feeds);Database.Put(c,t,"settings",Key,Database.Json(state));t.Commit();return state;
    }
    static string[] Effective(WebsiteCategory[] groups,WebsiteFeed[]? feeds,int limit){
        var domains=groups.SelectMany(g=>g.Domains).ToHashSet(StringComparer.Ordinal);
        var sources=(feeds??[]).Where(f=>groups.Any(g=>g.Subscribed&&g.Id==f.Id)).ToArray();
        // Alternate categories so neither consumes the whole budget. Always preserve manual rules.
        for(int i=0;domains.Count<limit&&sources.Any(f=>i<f.Domains.Length);i++)
            foreach(var source in sources)
                if(i<source.Domains.Length&&domains.Count<limit)domains.Add(source.Domains[i]);
        return domains.Order(StringComparer.Ordinal).ToArray();
    }
    internal WebsitePolicy ForStation(string id,bool supportsExtended){
        using var c=db.Open();var s=Load(c,null);
        lock(gate){if(supportsExtended)extended.Add(id);else extended.Remove(id);}
        var groups=s.Categories.Where(g=>g.Enabled&&g.AgentIds.Contains(id)).ToArray();
        return new(s.Revision,Effective(groups,s.Feeds,supportsExtended?WebsiteDomains.Limit:200));
    }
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
            var domainLimit=extended.Contains(a.Id)?WebsiteDomains.Limit:200;
            var domains=Effective(categories,s.Feeds,domainLimit);
            return new{id=a.Id,name=a.Name,state=pending.Length==0?report!.State:"pending",revision=s.Revision,
                reportedRevision=report?.Revision,receivedAt=received,checkedAt=report?.CheckedAt,serviceOnline=a.ServiceOnline,
                reason=pending.Length>0?pending:report?.Reason,browser=pending.Length==0?report?.Browser:null,
                categoryCount=categories.Length,domainCount=domains.Length,domainLimit,domains};
        }).ToArray();
    }
    internal void Remove(string id){lock(gate){reports.Remove(id);extended.Remove(id);}}
    internal static void SelfTest(){var ids=new HashSet<string>{"a","b"};var d=Default();if(!WebsiteDomains.Covers("example.com","example.com")||!WebsiteDomains.Covers("example.com","a.b.example.com")||WebsiteDomains.Covers("example.com","notexample.com")||WebsiteDomains.Covers("example.com","example.com.other.net")||WebsiteDomains.BrowserFilter("example.com")!="example.com"||!Valid(d.Categories,ids)||Valid([d.Categories[0] with{Domains=["https://example.com"]}],ids)||Valid([d.Categories[0] with{AgentIds=["x"]}],ids)||WebsiteDomains.Valid("*")||!WebsiteDomains.Valid("example.com"))throw new InvalidOperationException("Website policies");
        WebsiteFeed[] feeds=[new("casino",["manual.test","one.test","two.test"],null,false),new("adult",["three.test","four.test"],null,false)];
        WebsiteCategory[] groups=[d.Categories[0] with{Domains=["manual.test"]},d.Categories[1] with{Domains=[]}];
        if(!Effective(groups,feeds,3).SequenceEqual(["manual.test","one.test","three.test"])||
            !Effective([groups[0] with{UseGitHub=false}],feeds,200).SequenceEqual(["manual.test"])||
            Effective(groups,null,200).Length!=1)throw new Exception("Website list priority, deduplication or fallback");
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
