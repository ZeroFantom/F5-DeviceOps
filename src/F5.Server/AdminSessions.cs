using System.Security.Cryptography;

internal sealed class AdminSessions(string adminKey,AdminAccounts? accounts=null){
    const string Cookie="F5.AdminSession";
    internal static readonly TimeSpan Lifetime=TimeSpan.FromMinutes(30);
    readonly object gate=new();
    readonly Dictionary<string,Entry> entries=new(StringComparer.Ordinal);
    internal sealed record Entry(string Marker,DateTimeOffset ExpiresAt,CancellationTokenSource End,string? AccountId=null);
    internal bool KeyValid(string token)=>Secrets.Match(token,Secrets.Hash(adminKey));
    internal static bool SameOrigin(HttpContext ctx){
        var origin=ctx.Request.Headers.Origin.ToString();
        return origin.Length==0||string.Equals(origin,ctx.Request.Scheme+"://"+ctx.Request.Host,StringComparison.OrdinalIgnoreCase);
    }
    static string? CookieHash(HttpContext ctx)=>ctx.Request.Cookies.TryGetValue(Cookie,out var t)&&t.Length==64&&t.All(Uri.IsHexDigit)?Secrets.Hash(t):null;
    CookieOptions Options(HttpContext ctx)=>new(){HttpOnly=true,Secure=ctx.Request.IsHttps,SameSite=SameSiteMode.Strict,Path="/",MaxAge=Lifetime,IsEssential=true};
    internal Entry? Find(HttpContext ctx,string? marker=null){
        if(!SameOrigin(ctx))return null;
        var hash=CookieHash(ctx);if(hash==null)return null;
        lock(gate){if(!entries.TryGetValue(hash,out var s)||s.End.IsCancellationRequested||s.ExpiresAt<=DateTimeOffset.UtcNow||s.AccountId!=null&&accounts?.IsActive(s.AccountId)!=true||marker!=null&&marker!=s.Marker)return null;return s;}
    }
    internal bool Authorize(HttpContext ctx,string bearer)=>bearer.StartsWith("f5-session:",StringComparison.Ordinal)?Find(ctx,bearer)!=null:KeyValid(bearer);
    internal IResult Restore(HttpContext ctx){
        if(ctx.Request.Headers["X-F5-Session"].ToString()!="restore"||!SameOrigin(ctx))return Results.Unauthorized();
        if(Find(ctx) is not {} s)return Results.NoContent();
        return Results.Ok(new{token=s.Marker,expiresAt=s.ExpiresAt,accountId=s.AccountId,role="admin",name=s.AccountId==null?"Аварийный вход":accounts?.FindActive(s.AccountId)?.Name??"Администратор"});
    }
    internal IResult Login(HttpContext ctx,string bearer){
        if(!SameOrigin(ctx)||!KeyValid(bearer))return Results.Unauthorized();
        return Issue(ctx,null);
    }
    internal IResult LoginAccount(HttpContext ctx,AdminAccounts.Account account)=>SameOrigin(ctx)?Issue(ctx,account):Results.Unauthorized();
    IResult Issue(HttpContext ctx,AdminAccounts.Account? account){
        var accountId=account?.Id;
        Entry s;string token;
        lock(gate){
            if(account!=null&&accounts?.IsCurrent(account)!=true)return Results.Unauthorized();
            foreach(var k in entries.Where(x=>x.Value.ExpiresAt<=DateTimeOffset.UtcNow||x.Value.End.IsCancellationRequested).Select(x=>x.Key).ToArray()){entries[k].End.Dispose();entries.Remove(k);}
            var previous=CookieHash(ctx);if(previous!=null&&entries.Remove(previous,out var prior)){prior.End.Cancel();prior.End.Dispose();}
            if(entries.Count>=128||accountId!=null&&(entries.Values.Count(x=>x.AccountId!=null)>=96||entries.Values.Count(x=>x.AccountId==accountId)>=8))return Results.StatusCode(429);
            token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));s=new("f5-session:"+Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),DateTimeOffset.UtcNow.Add(Lifetime),new CancellationTokenSource(Lifetime),accountId);
            entries.Add(Secrets.Hash(token),s);
        }
        ctx.Response.Cookies.Append(Cookie,token,Options(ctx));return Results.Ok(new{token=s.Marker,expiresAt=s.ExpiresAt,accountId=s.AccountId,role="admin",name=s.AccountId==null?"Аварийный вход":accounts?.FindActive(s.AccountId)?.Name??"Администратор"});
    }
    internal void RevokeAccount(string id){
        lock(gate){
            foreach(var key in entries.Where(x=>x.Value.AccountId==id).Select(x=>x.Key).ToArray()){
                if(entries.Remove(key,out var session)){session.End.Cancel();session.End.Dispose();}
            }
        }
    }
    internal IResult Logout(HttpContext ctx,string bearer){
        if(!SameOrigin(ctx))return Results.Unauthorized();
        var hash=CookieHash(ctx);
        lock(gate){if(hash!=null&&entries.TryGetValue(hash,out var s)&&s.Marker==bearer){entries.Remove(hash);s.End.Cancel();s.End.Dispose();}}
        var opts=Options(ctx);opts.MaxAge=null;ctx.Response.Cookies.Delete(Cookie,opts);return Results.NoContent();
    }
}
