using System.Security.Cryptography;

internal sealed class AdminSessions(string adminKey,AdminAccounts? accounts=null){
    const string Cookie="F5.AdminSession";
    readonly object gate=new();
    readonly Dictionary<string,Entry> entries=new(StringComparer.Ordinal);
    internal sealed record Entry(string Marker,CancellationTokenSource End,string? AccountId=null){internal long LastUsed=Environment.TickCount64;}
    internal bool KeyValid(string token)=>Secrets.Match(token,Secrets.Hash(adminKey));
    internal static bool SameOrigin(HttpContext ctx){
        var origin=ctx.Request.Headers.Origin.ToString();
        return origin.Length==0||string.Equals(origin,ctx.Request.Scheme+"://"+ctx.Request.Host,StringComparison.OrdinalIgnoreCase);
    }
    static string? CookieHash(HttpContext ctx)=>ctx.Request.Cookies.TryGetValue(Cookie,out var t)&&t.Length==64&&t.All(Uri.IsHexDigit)?Secrets.Hash(t):null;
    CookieOptions Options(HttpContext ctx)=>new(){HttpOnly=true,Secure=ctx.Request.IsHttps,SameSite=SameSiteMode.Strict,Path="/",IsEssential=true};
    internal Entry? Find(HttpContext ctx,string? marker=null){
        if(!SameOrigin(ctx))return null;
        var hash=CookieHash(ctx);if(hash==null)return null;
        lock(gate){if(!entries.TryGetValue(hash,out var s)||s.End.IsCancellationRequested||s.AccountId!=null&&accounts?.IsActive(s.AccountId)!=true||marker!=null&&marker!=s.Marker)return null;s.LastUsed=Environment.TickCount64;return s;}
    }
    internal bool Authorize(HttpContext ctx,string bearer)=>bearer.StartsWith(F5.Shared.DeviceOpsDefaults.Protocol.SessionMarker,StringComparison.Ordinal)?Find(ctx,bearer)!=null:KeyValid(bearer);
    IResult Describe(Entry s){
        var account=s.AccountId==null?null:accounts?.FindActive(s.AccountId);
        return Results.Ok(new{token=s.Marker,expiresAt=(DateTimeOffset?)null,accountId=s.AccountId,role="admin",
            name=s.AccountId==null?"Аварийный вход":account?.Name??"Администратор",workspace=account?.Workspace});
    }
    internal IResult Restore(HttpContext ctx){
        if(ctx.Request.Headers["X-F5-Session"].ToString()!="restore"||!SameOrigin(ctx))return Results.Unauthorized();
        if(Find(ctx) is not {} s)return Results.NoContent();
        return Describe(s);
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
            foreach(var k in entries.Where(x=>x.Value.End.IsCancellationRequested).Select(x=>x.Key).ToArray()){entries[k].End.Dispose();entries.Remove(k);}
            var previous=CookieHash(ctx);if(previous!=null&&entries.Remove(previous,out var prior)){prior.End.Cancel();prior.End.Dispose();}
            // A closed browser cannot notify us reliably. Reclaim stale slots only on a new login.
            void RetireOldest(IEnumerable<KeyValuePair<string,Entry>> candidates){
                var old=candidates.MinBy(x=>x.Value.LastUsed);
                entries.Remove(old.Key);old.Value.End.Cancel();old.Value.End.Dispose();
            }
            if(accountId!=null&&entries.Values.Count(x=>x.AccountId==accountId)>=8)
                RetireOldest(entries.Where(x=>x.Value.AccountId==accountId));
            if(accountId!=null&&entries.Values.Count(x=>x.AccountId!=null)>=96)
                RetireOldest(entries.Where(x=>x.Value.AccountId!=null));
            if(entries.Count>=128)RetireOldest(entries);
            token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));s=new(F5.Shared.DeviceOpsDefaults.Protocol.SessionMarker+Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),new CancellationTokenSource(),accountId);
            entries.Add(Secrets.Hash(token),s);
        }
        ctx.Response.Cookies.Append(Cookie,token,Options(ctx));return Describe(s);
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
