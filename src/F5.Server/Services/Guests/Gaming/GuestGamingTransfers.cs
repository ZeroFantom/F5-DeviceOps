using System.Security.Cryptography;
using System.Text;
using F5.Shared;

/// <summary>Короткоживущий перенос разрешённых предпочтений между станциями одного клуба. Без базы данных и аккаунтов.</summary>
internal sealed class GuestGamingTransfers {
    sealed record Entry(string Station,string Club,GuestGamingProfile Profile,DateTimeOffset Expires);
    readonly object gate=new();
    readonly Dictionary<string,Entry> codes=new(StringComparer.Ordinal);
    readonly Dictionary<string,(DateTimeOffset Since,int Count)> attempts=new(StringComparer.Ordinal);
    static string? Normalize(string? code){
        if(code is not {Length:24 or 29})return null;
        if(code.Length==29&&(code[4]!='-'||code[9]!='-'||code[14]!='-'||code[19]!='-'||code[24]!='-'))return null;
        var raw=code.Replace("-","");
        return raw.Length==24&&raw.All(Uri.IsHexDigit)?raw.ToUpperInvariant():null;
    }
    static string Hash(string code)=>Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(code)));
    void Prune(DateTimeOffset now){
        foreach(var k in codes.Where(x=>x.Value.Expires<=now).Select(x=>x.Key).ToArray())codes.Remove(k);
        foreach(var k in attempts.Where(x=>now-x.Value.Since>=TimeSpan.FromMinutes(1)).Select(x=>x.Key).ToArray())attempts.Remove(k);
    }
    bool Rate(string station,DateTimeOffset now){
        if(attempts.TryGetValue(station,out var r)){
            if(r.Count>=10)return false;attempts[station]=(r.Since,r.Count+1);return true;
        }
        if(attempts.Count>=4096)return false;attempts[station]=(now,1);return true;
    }
    (string State,GuestGamingCode? Code) Issue(string station,string club,GuestGamingProfile profile,DateTimeOffset now){
        lock(gate){
            Prune(now);if(!Rate(station,now))return ("limit",null);
            if(!GuestGameHubCatalog.Valid(profile))return ("invalid",null);
            foreach(var k in codes.Where(x=>x.Value.Station==station).Select(x=>x.Key).ToArray())codes.Remove(k);
            if(codes.Count>=2000)return ("limit",null);
            string raw,key;do{raw=Convert.ToHexString(RandomNumberGenerator.GetBytes(12));key=Hash(raw);}while(codes.ContainsKey(key));
            var expires=now.AddMinutes(5);codes[key]=new(station,club,profile,expires);
            var formatted=string.Join("-",Enumerable.Range(0,6).Select(i=>raw.Substring(i*4,4)));
            return ("ok",new(formatted,expires));
        }
    }
    (string State,GuestGamingProfile? Profile) Redeem(string station,string club,string? code,DateTimeOffset now,Func<string,bool> sourceAllowed){
        lock(gate){
            Prune(now);if(!Rate(station,now))return ("limit",null);
            if(Normalize(code) is not {} raw)return ("missing",null);
            var key=Hash(raw);
            if(!codes.TryGetValue(key,out var entry)||station==entry.Station||!string.Equals(club,entry.Club,StringComparison.OrdinalIgnoreCase)||!sourceAllowed(entry.Station))return ("missing",null);
            codes.Remove(key);return ("ok",entry.Profile);
        }
    }
    internal void Map(RouteGroupBuilder agent,Store store,GuestSupport support,Func<HttpContext,string> bearer){
        bool Auth(HttpContext c,string id)=>store.Auth(id,bearer(c))&&support.AccountsEnabled(id);
        agent.MapPost("/gaming-profile/issue",(HttpContext c,string id,GuestGamingIssue req)=>{
            if(!Auth(c,id)||store.ClubOf(id) is not {} club)return Results.Unauthorized();
            c.Response.Headers.CacheControl="no-store";
            if(!req.Confirmed||!GuestGameHubCatalog.Valid(req.Profile))return Results.BadRequest();
            var result=Issue(id,club,req.Profile,DateTimeOffset.UtcNow);
            return result.State=="ok"?Results.Ok(result.Code):result.State=="limit"?Results.StatusCode(429):Results.BadRequest();
        });
        agent.MapPost("/gaming-profile/redeem",(HttpContext c,string id,GuestGamingRedeem req)=>{
            if(!Auth(c,id)||store.ClubOf(id) is not {} club)return Results.Unauthorized();
            c.Response.Headers.CacheControl="no-store";
            if(!req.Confirmed)return Results.BadRequest();
            var result=Redeem(id,club,req.Code,DateTimeOffset.UtcNow,source=>string.Equals(store.ClubOf(source),club,StringComparison.OrdinalIgnoreCase)&&support.AccountsEnabled(source));
            return result.State=="ok"?Results.Ok(result.Profile):result.State=="limit"?Results.StatusCode(429):Results.NotFound();
        });
    }
    internal static void SelfTest(){
        var x=new GuestGamingTransfers();var p=GuestGameHubCatalog.Default("cs2");var now=DateTimeOffset.UtcNow;
        var first=x.Issue("a","club",p,now).Code!;var second=x.Issue("a","club",p,now).Code!;
        if(x.Redeem("b","club",first.Code,now,_=>true).State!="missing"||
            x.Redeem("a","club",second.Code,now,_=>true).State!="missing"||
            x.Redeem("b","other",second.Code,now,_=>true).State!="missing"||
            x.Redeem("b","club",second.Code,now,_=>false).State!="missing"||
            x.Redeem("b","club",second.Code,now,_=>true).Profile!=p||
            x.Redeem("b","club",second.Code,now,_=>true).State!="missing")throw new Exception("Gaming profile transfer scope or replay");
        var third=x.Issue("a","club",p,now).Code!;
        if(x.Redeem("b","club",third.Code,now.AddMinutes(5),_=>true).State!="missing")throw new Exception("Expired profile code accepted");
        for(int i=0;i<10;i++)x.Redeem("c","club","000000000000000000000000",now,_=>true);
        if(x.Redeem("c","club","000000000000000000000000",now,_=>true).State!="limit")throw new Exception("Profile attempt limit");
        Console.WriteLine("PASS: gaming transfer expiry, one-time redemption, club scope and attempt limit");
    }
}
