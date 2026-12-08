using System.Security.Cryptography;

internal sealed class AdminSessions(string adminKey,StaffAccounts? staff=null){
    const string Cookie="F5.AdminSession";
    internal static readonly TimeSpan Lifetime=TimeSpan.FromMinutes(30);
    readonly object gate=new();
    readonly Dictionary<string,Entry> entries=new(StringComparer.Ordinal);
    internal sealed record Entry(string Marker,DateTimeOffset ExpiresAt,CancellationTokenSource End,StaffAccounts.Account? Staff=null);
    readonly Queue<DateTimeOffset> staffAttempts=new();
    internal static bool StaffRoute(string method,string path,string role){
        if(method=="DELETE"&&path=="/api/v1/admin/session")return true;
        if(method=="GET"&&path=="/api/v1/admin/guest-tickets")return role is "viewer" or "operator";
        var parts=path.Split('/');
        return role=="operator"&&method=="POST"&&parts.Length==7&&parts[0]==""&&parts[1]=="api"&&parts[2]=="v1"&&parts[3]=="admin"&&parts[4]=="guest-tickets"&&Guid.TryParseExact(parts[5],"N",out _)&&parts[6]=="status";
    }
    internal IResult StaffList()=>staff==null?Results.NotFound():Results.Ok(staff.List());
    internal IResult StaffCreate(StaffAccounts.CreateRequest req){lock(gate)return staff==null?Results.NotFound():staff.Create(req);}
    internal IResult StaffUpdate(string id,StaffAccounts.UpdateRequest req){lock(gate)return staff==null?Results.NotFound():staff.Update(id,req,()=>Revoke(id));}
    void Revoke(string id){foreach(var k in entries.Where(x=>x.Value.Staff?.Id==id).Select(x=>x.Key).ToArray()){var s=entries[k];entries.Remove(k);s.End.Cancel();s.End.Dispose();}}
    object View(Entry s)=>new{token=s.Marker,expiresAt=s.ExpiresAt,role=s.Staff?.Role??"owner",name=s.Staff?.Name??"Владелец"};
    internal IResult LoginStaff(HttpContext ctx,StaffAccounts.LoginRequest req){
        if(staff==null||!SameOrigin(ctx))return Results.Unauthorized();
        lock(gate){
            var now=DateTimeOffset.UtcNow;while(staffAttempts.TryPeek(out var at)&&now-at>=TimeSpan.FromMinutes(1))staffAttempts.Dequeue();
            if(staffAttempts.Count>=20)return Results.StatusCode(429);
            staffAttempts.Enqueue(now);
            var account=staff.Authenticate(req);return account==null?Results.Unauthorized():Issue(ctx,account);
        }
    }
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
        lock(gate){if(!entries.TryGetValue(hash,out var s)||s.End.IsCancellationRequested||s.ExpiresAt<=DateTimeOffset.UtcNow||marker!=null&&marker!=s.Marker)return null;return s;}
    }
    internal bool Authorize(HttpContext ctx,string bearer)=>bearer.StartsWith("f5-session:",StringComparison.Ordinal)?Find(ctx,bearer)!=null:KeyValid(bearer);
    internal IResult Restore(HttpContext ctx){
        if(ctx.Request.Headers["X-F5-Session"].ToString()!="restore"||Find(ctx) is not {} s)return Results.Unauthorized();
        return Results.Ok(View(s));
    }
    internal IResult Login(HttpContext ctx,string bearer){
        if(!SameOrigin(ctx)||!KeyValid(bearer))return Results.Unauthorized();
        return Issue(ctx,null);
    }
    IResult Issue(HttpContext ctx,StaffAccounts.Account? account){
        Entry s;string token;
        lock(gate){
            foreach(var k in entries.Where(x=>x.Value.ExpiresAt<=DateTimeOffset.UtcNow||x.Value.End.IsCancellationRequested).Select(x=>x.Key).ToArray()){entries[k].End.Dispose();entries.Remove(k);}
            var previous=CookieHash(ctx);if(previous!=null&&entries.Remove(previous,out var prior)){prior.End.Cancel();prior.End.Dispose();}
            // Reserve capacity for owner sessions; one staff account cannot exhaust the table.
            if(entries.Count>=128||account!=null&&(entries.Values.Count(x=>x.Staff!=null)>=64||entries.Values.Count(x=>x.Staff?.Id==account.Id)>=4))return Results.StatusCode(429);
            token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));s=new("f5-session:"+Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),DateTimeOffset.UtcNow.Add(Lifetime),new CancellationTokenSource(Lifetime),account);
            entries.Add(Secrets.Hash(token),s);
        }
        ctx.Response.Cookies.Append(Cookie,token,Options(ctx));return Results.Ok(View(s));
    }
    internal IResult Logout(HttpContext ctx,string bearer){
        if(!SameOrigin(ctx))return Results.Unauthorized();
        var hash=CookieHash(ctx);
        lock(gate){if(hash!=null&&entries.TryGetValue(hash,out var s)&&s.Marker==bearer){entries.Remove(hash);s.End.Cancel();s.End.Dispose();}}
        var opts=Options(ctx);opts.MaxAge=null;ctx.Response.Cookies.Delete(Cookie,opts);return Results.NoContent();
    }
}
