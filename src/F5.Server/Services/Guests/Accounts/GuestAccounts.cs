using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using F5.Shared;

// Club-local guest accounts; independent of station/admin credentials. Presence is a short renewable lease.
sealed class GuestAccounts(Database db){
    const string Prefix="guest-account:v1:";
    const int MaxAccounts=5000;
    sealed record Account(string Id,string Nick,string Salt,string Hash,DateTimeOffset? Created=null,DateTimeOffset? LastLogin=null);
    sealed record AdminSessionView(string Id,string StationId,string Station,DateTimeOffset Started,DateTimeOffset Expires,bool StationOnline);
    sealed record AdminProfileView(string Id,string Nick,DateTimeOffset? Created,DateTimeOffset? LastLogin,AdminSessionView? Session);
    sealed record EndSession(string ProfileId,string SessionId,bool Confirmed);
    sealed record StationSessionView(string ProfileId,string Nick,string SessionId,DateTimeOffset Started,DateTimeOffset Expires);
    sealed record Session(string Station,GuestAccountView Profile,string Hash,DateTimeOffset Expires,DateTimeOffset Until,string Id,DateTimeOffset Started);
    sealed record RequestScope(string Station,string Token);
    readonly AsyncLocal<RequestScope?> requestScope=new();
    readonly object gate=new();
    readonly Dictionary<string,long> profileGenerations=new(StringComparer.Ordinal);

    /// <summary>Сериализует проверку отсутствия профиля и выдачу локального разрешения с новым входом гостя.</summary>
    internal T ObserveConsole<T>(string station,Func<bool,long,T> observe){
        lock(gate){
            Prune(DateTimeOffset.UtcNow);
            return observe(!active.ContainsKey(station),profileGenerations.GetValueOrDefault(station));
        }
    }

    readonly Dictionary<string,Session> active=new(StringComparer.Ordinal);
    readonly Dictionary<string,(DateTimeOffset At,int Count)> attempts=new(StringComparer.Ordinal);
    readonly Dictionary<string,(DateTimeOffset At,int Count)> loginAttempts=new(StringComparer.Ordinal);
    static string? NickKey(string? nick){
        if(nick==null||nick.Length is <2 or >24||!Regex.IsMatch(nick,@"\A[\p{L}\p{Nd}_.-]+\z",RegexOptions.CultureInvariant))return null;
        return nick.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
    }
    static bool PasswordValid(string? password)=>password is {Length:>=4 and <=128}&&!password.Any(char.IsControl);
    static string Key(string nick)=>Prefix+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(nick)));
    static byte[] Hash(string password,byte[] salt)=>Rfc2898DeriveBytes.Pbkdf2(password,salt,600000,HashAlgorithmName.SHA256,32);
    static string TokenHash(string token)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    static bool TokenValid(string? token)=>token is {Length:64}&&token.All(Uri.IsHexDigit);
    static Account? Find(SqliteConnection c,SqliteTransaction? t,string key){
        using var cmd=Database.Command(c,t,"SELECT payload FROM settings WHERE id=$id",("$id",key));
        return cmd.ExecuteScalar() is string json?Database.Decode<Account>(json):null;
    }
    // Called while the station store may be locked. Never wait for the guest lock here.
    internal bool FreeForMaintenance(string station){
        if(!Monitor.TryEnter(gate))return false;
        try{Prune(DateTimeOffset.UtcNow);return !active.ContainsKey(station);}
        finally{Monitor.Exit(gate);}
    }
    void Prune(DateTimeOffset now){
        foreach(var id in active.Where(x=>x.Value.Expires<=now||x.Value.Until<=now).Select(x=>x.Key).ToArray())active.Remove(id);
        foreach(var id in attempts.Where(x=>now-x.Value.At>=TimeSpan.FromMinutes(1)).Select(x=>x.Key).ToArray())attempts.Remove(id);
        foreach(var key in loginAttempts.Where(x=>now-x.Value.At>=TimeSpan.FromMinutes(1)).Select(x=>x.Key).ToArray())loginAttempts.Remove(key);
    }
    bool Attempt(string station,DateTimeOffset now,string? loginKey=null){
        Prune(now);
        var attempt=attempts.GetValueOrDefault(station,(At:now,Count:0));
        if(attempt.Count>=5)return false;
        attempts[station]=(attempt.At,attempt.Count+1);
        // Apply the same account budget to known and unknown normalized nicknames.
        // Bound memory even if authenticated stations submit arbitrary nicknames.
        if(loginKey==null)return true;
        if(!loginAttempts.TryGetValue(loginKey,out var login)){
            if(loginAttempts.Count>=MaxAccounts*2)return false;
            login=(now,0);
        }
        if(login.Count>=10)return false;
        loginAttempts[loginKey]=(login.At,login.Count+1);return true;
    }
    GuestAccountGrant Activate(string station,Account account,DateTimeOffset now){
        // Moving to another station invalidates the previous guest session.
        foreach(var id in active.Where(x=>x.Value.Profile.Id==account.Id).Select(x=>x.Key).ToArray())active.Remove(id);
        var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var profile=new GuestAccountView(account.Id,account.Nick);var expires=now.AddSeconds(90);
        profileGenerations[station]=profileGenerations.GetValueOrDefault(station)+1;
        active[station]=new(station,profile,TokenHash(token),expires,now.AddHours(12),Guid.NewGuid().ToString("N"),now);return new(profile,token,expires);
    }
    // Serialize policy changes and station removal with issuance and renewal of guest leases.
    // The guest gate is acquired before support/store; neither may call back into GuestAccounts while locked.
    internal void ApplySupportPolicy(string[] stations,bool enabled,Action persist){
        lock(gate){
            persist();
            if(!enabled)foreach(var id in stations)active.Remove(id);
        }
    }
    internal bool RemoveStation(string station,Func<bool> remove){
        lock(gate){
            if(!remove())return false;
            active.Remove(station);attempts.Remove(station);profileGenerations.Remove(station);return true;
        }
    }
    IResult Authorized(Func<bool> authorized,Func<IResult> operation){
        lock(gate)return authorized()?operation():Results.Unauthorized();
    }
    IResult SignIn(string station,GuestAccountCredentials req,bool register){
        var nick=req.Nick;var normalized=NickKey(nick);
        if(normalized==null||!PasswordValid(req.Password))return Results.BadRequest(new{error="Ник: 2–24 буквы, цифры, точка, дефис или подчёркивание. Пароль: 4–128 символов."});
        lock(gate){
            var now=DateTimeOffset.UtcNow;if(!Attempt(station,now,register?null:normalized))return Results.StatusCode(429);
            using var c=db.Open();
            var key=Key(normalized);
            if(register){
                using var t=c.BeginTransaction();
                if(Find(c,t,key)!=null)return Results.Conflict(new{error="Этот ник уже занят."});
                using var count=Database.Command(c,t,"SELECT COUNT(*) FROM settings WHERE id LIKE $prefix",("$prefix",Prefix+"%"));
                if(Convert.ToInt32(count.ExecuteScalar())>=MaxAccounts)return Results.StatusCode(429);
                var salt=RandomNumberGenerator.GetBytes(32);
                var account=new Account(Guid.NewGuid().ToString("N"),nick,Convert.ToHexString(salt),Convert.ToHexString(Hash(req.Password,salt)),now,now);
                Database.Put(c,t,"settings",key,Database.Json(account));t.Commit();return Results.Ok(Activate(station,account,now));
            }
            var found=Find(c,null,key);
            var expected=found==null?new byte[32]:Convert.FromHexString(found.Hash);
            var actual=Hash(req.Password,found==null?new byte[32]:Convert.FromHexString(found.Salt));
            bool matches=CryptographicOperations.FixedTimeEquals(actual,expected);CryptographicOperations.ZeroMemory(actual);
            if(found==null||!matches)return Results.Unauthorized();
            using(var t=c.BeginTransaction()){
                found=found with{LastLogin=now};Database.Put(c,t,"settings",key,Database.Json(found));t.Commit();
            }
            return Results.Ok(Activate(station,found,now));
        }
    }
    bool ValidSession(string station,string? token,DateTimeOffset now,out Session session){
        Prune(now);session=null!;
        if(!TokenValid(token)||!active.TryGetValue(station,out var current)||
            !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(current.Hash),Convert.FromHexString(TokenHash(token!))))return false;
        session=current;return true;
    }
    // Status-only verification of the same active lease. Never extends Expires or exposes the session ID to the caller.
    internal string? WarmupSessionId(string station,string? token){lock(gate)return ValidSession(station,token,DateTimeOffset.UtcNow,out var session)?session.Id:null;}
    // Lock order matches account issuance/revocation: guest -> support -> store.
    internal IResult ObserveWarmupSession(string station,string? token,bool supplied,Func<string?,IResult> observe){
        lock(gate){
            string? id=null;
            if(supplied){if(!ValidSession(station,token,DateTimeOffset.UtcNow,out var session))return Results.StatusCode(403);id=session.Id;}
            return observe(id);
        }
    }
    IResult Renew(string station,GuestAccountSession req){
        lock(gate){var now=DateTimeOffset.UtcNow;if(!ValidSession(station,req.Token,now,out var s))return Results.Unauthorized();
            var expires=now.AddSeconds(90)<s.Until?now.AddSeconds(90):s.Until;
            active[station]=s with{Expires=expires};return Results.Ok(new{expires});}
    }
    IResult Logout(string station,GuestAccountSession req){
        lock(gate){if(ValidSession(station,req.Token,DateTimeOffset.UtcNow,out _))active.Remove(station);return Results.NoContent();}
    }
    internal async ValueTask<object?> WithGuestSession(string station,string? token,Func<ValueTask<object?>> next){
        lock(gate)if(!ValidSession(station,token,DateTimeOffset.UtcNow,out _))
            return Results.Json(new{error="Войдите в профиль гостя заново."},statusCode:403);
        var previous=requestScope.Value;requestScope.Value=new(station,token!);
        try{return await next();}finally{requestScope.Value=previous;}
    }
    // Called with the room gate already held. Keep both generation checks and
    // synchronous admission under the guest gate; callbacks may only use the
    // existing guest -> support/store lock order, and must not await or do I/O.
    internal IResult WithOpenLanAdmission(string host,string hostGeneration,string target,string targetGeneration,Func<IResult> admit){
        lock(gate){var now=DateTimeOffset.UtcNow;
            if(host==target||requestScope.Value is not {} scope||scope.Station!=target||
               !ValidSession(target,scope.Token,now,out var recipient)||recipient.Id!=targetGeneration||
               !active.TryGetValue(host,out var source)||source.Id!=hostGeneration)return Results.NotFound();
            return admit();
        }
    }
    bool ScopeAllows(string station,DateTimeOffset now)=>requestScope.Value is not {} scope||scope.Station!=station||ValidSession(station,scope.Token,now,out _);
    internal GuestAccountView? RequestProfile(string station)=>requestScope.Value?.Station==station?Current(station):null;
    internal GuestAccountView? Current(string station){
        lock(gate){var now=DateTimeOffset.UtcNow;Prune(now);return ScopeAllows(station,now)?active.GetValueOrDefault(station)?.Profile:null;}
    }
    internal string? BrowserRequestSession(string station){lock(gate){var now=DateTimeOffset.UtcNow;Prune(now);return ScopeAllows(station,now)?active.GetValueOrDefault(station)?.Id:null;}}
    // A login has its own generation, even when the same person logs in again.
    internal Dictionary<string,string> Presence(){
        lock(gate){var now=DateTimeOffset.UtcNow;Prune(now);return active.Where(x=>ScopeAllows(x.Key,now)).ToDictionary(x=>x.Key,x=>x.Value.Hash,StringComparer.Ordinal);}
    }
    internal static bool RequiresProfile(string? path){
        if(path==null)return false;
        var parts=path.Split('/',StringSplitOptions.RemoveEmptyEntries);
        if(parts.Length<5||!parts[0].Equals("api",StringComparison.OrdinalIgnoreCase)||!parts[1].Equals("v1",StringComparison.OrdinalIgnoreCase)||!parts[2].Equals("agent",StringComparison.OrdinalIgnoreCase))return false;
        return LocalTransport.RequiresGuestSession(parts[4]);
    }
    internal GuestAccountView? FindNick(string? nick){
        var normalized=NickKey(nick);if(normalized==null)return null;
        lock(gate){using var c=db.Open();var account=Find(c,null,Key(normalized));return account==null?null:new(account.Id,account.Nick);}
    }
    internal Dictionary<string,GuestAccountView> ActiveProfiles(){
        lock(gate){var now=DateTimeOffset.UtcNow;Prune(now);return active.Where(x=>ScopeAllows(x.Key,now)).ToDictionary(x=>x.Key,x=>x.Value.Profile,StringComparer.Ordinal);}
    }
    internal string Display(string station,string name){var p=Current(station);return p==null?name:p.Nick+" · "+name;}
    AdminProfileView[] List(Func<string,(string Name,bool Online)> station){
        lock(gate){
            Prune(DateTimeOffset.UtcNow);
            var sessions=active.Values.ToDictionary(x=>x.Profile.Id,StringComparer.Ordinal);
            using var c=db.Open();using var cmd=Database.Command(c,null,"SELECT payload FROM settings WHERE id LIKE $prefix LIMIT 5001",("$prefix",Prefix+"%"));
            using var reader=cmd.ExecuteReader();var rows=new List<AdminProfileView>();
            while(reader.Read()){
                var account=Database.Decode<Account>(reader.GetString(0));
                AdminSessionView? view=null;
                if(sessions.TryGetValue(account.Id,out var session)){
                    var pc=station(session.Station);
                    view=new(session.Id,session.Station,pc.Name,session.Started,session.Expires,pc.Online);
                }
                rows.Add(new(account.Id,account.Nick,account.Created,account.LastLogin,view));
            }
            return rows.OrderBy(x=>x.Nick,StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }
    // Only the F5 profile lease is known here. Never infer a paid club session.
    StationSessionView? StationSession(string station){
        lock(gate){
            Prune(DateTimeOffset.UtcNow);
            if(!active.TryGetValue(station,out var session))return null;
            return new(session.Profile.Id,session.Profile.Nick,session.Id,session.Started,session.Expires);
        }
    }
    IResult End(EndSession req){
        if(!req.Confirmed||!Guid.TryParseExact(req.ProfileId,"N",out _)||!Guid.TryParseExact(req.SessionId,"N",out _))return Results.BadRequest();
        lock(gate){
            Prune(DateTimeOffset.UtcNow);
            var session=active.Values.FirstOrDefault(x=>x.Profile.Id==req.ProfileId&&x.Id==req.SessionId);
            if(session==null)return Results.Conflict(new{error="Сеанс уже завершён или изменился. Обновите список."});
            active.Remove(session.Station);return Results.NoContent();
        }
    }
    internal void Map(RouteGroupBuilder admin,RouteGroupBuilder agent,Store store,GuestSupport support,Func<HttpContext,string> bearer){
        admin.MapGet("/guest-accounts",()=>{
            var stations=store.Views().ToDictionary(x=>x.Id,x=>(x.Name,x.Online),StringComparer.Ordinal);
            return Results.Ok(List(id=>stations.GetValueOrDefault(id,("ПК недоступен",false))));
        });
        admin.MapGet("/guest-accounts/stations/{id}/session",(string id)=>{
            if(!store.Exists(id))return Results.NotFound();
            return Results.Ok(new{profile=StationSession(id),clubSession="unknown"});
        });
        admin.MapPost("/guest-accounts/end-session",(HttpContext c,EndSession req)=>AdminSessions.SameOrigin(c)?End(req):Results.Unauthorized());
        bool Auth(HttpContext c,string id)=>store.Auth(id,bearer(c))&&support.AccountsEnabled(id);
        agent.MapPost("/guest-account/register",(HttpContext c,string id,GuestAccountCredentials req)=>Authorized(()=>Auth(c,id),()=>SignIn(id,req,true)));
        agent.MapPost("/guest-account/login",(HttpContext c,string id,GuestAccountCredentials req)=>Authorized(()=>Auth(c,id),()=>SignIn(id,req,false)));
        agent.MapPost("/guest-account/renew",(HttpContext c,string id,GuestAccountSession req)=>Authorized(()=>Auth(c,id),()=>Renew(id,req)));
        agent.MapPost("/guest-account/logout",(HttpContext c,string id,GuestAccountSession req)=>store.Auth(id,bearer(c))?Logout(id,req):Results.Unauthorized());
    }
    internal static void SelfTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-guest-accounts-"+Guid.NewGuid().ToString("N"));
        try{
            var db=new Database(dir);var a=new GuestAccounts(db);
            GuestAccountGrant Grant(IResult result)=>result is IValueHttpResult{Value:GuestAccountGrant grant}?grant:throw new InvalidOperationException("Guest sign in");
            var req=new GuestAccountCredentials("Player_01","test-password");var first=Grant(a.SignIn("station-a",req,true));
            if(a.Current("station-a")?.Nick!=req.Nick||a.SignIn("station-b",req with{Nick="player_01"},true) is not IStatusCodeHttpResult{StatusCode:409}||
                a.SignIn("station-b",req with{Password="wrong"},false) is not IStatusCodeHttpResult{StatusCode:401})throw new InvalidOperationException("Guest account duplicate/password");
            var second=Grant(a.SignIn("station-b",req,false));
            if(second.Profile.Id!=first.Profile.Id||a.Current("station-a")!=null||a.Renew("station-b",new(first.Token)) is not IStatusCodeHttpResult{StatusCode:401})throw new InvalidOperationException("Guest account migration");
            var listed=a.List(id=>(id,true)).Single();
            if(listed.Id!=first.Profile.Id||listed.Session?.StationId!="station-b"||listed.LastLogin==null||
                Database.Json(listed).Contains(second.Token,StringComparison.Ordinal)||Database.Json(listed).Contains(req.Password,StringComparison.Ordinal))
                throw new InvalidOperationException("Guest admin directory");
            if(a.End(new(listed.Id,Guid.NewGuid().ToString("N"),true)) is not IStatusCodeHttpResult{StatusCode:409}||
                a.End(new(listed.Id,listed.Session!.Id,false)) is not IStatusCodeHttpResult{StatusCode:400}||
                a.End(new(listed.Id,listed.Session.Id,true)) is not IStatusCodeHttpResult{StatusCode:204}||
                a.Renew("station-b",new(second.Token)) is not IStatusCodeHttpResult{StatusCode:401}||a.Current("station-b")!=null)
                throw new InvalidOperationException("Guest admin session revoke");
            if(a.StationSession("station-b")!=null)throw new InvalidOperationException("Ended station profile retained");
            var replacement=Grant(a.SignIn("station-b",req,false));
            var current=a.StationSession("station-b")??throw new InvalidOperationException("Missing replacement");
            if(current.ProfileId!=listed.Id||current.SessionId==listed.Session!.Id||
                a.End(new(listed.Id,listed.Session.Id,true)) is not IStatusCodeHttpResult{StatusCode:409}||
                a.Renew("station-b",new(replacement.Token)) is not IValueHttpResult)
                throw new InvalidOperationException("Stale station turnover revoked new guest");
            var accepted=a.WithGuestSession("station-b",replacement.Token,()=>ValueTask.FromResult<object?>(a.Current("station-b"))).AsTask().GetAwaiter().GetResult();
            var rejected=a.WithGuestSession("station-b",second.Token,()=>throw new Exception("Stale guest scope executed")).AsTask().GetAwaiter().GetResult();
            if(accepted is not GuestAccountView profile||profile.Id!=listed.Id||rejected is not IStatusCodeHttpResult{StatusCode:403})
                throw new InvalidOperationException("Guest request token scope");
            var during=a.WithGuestSession("station-b",replacement.Token,()=>{
                a.Logout("station-b",new(replacement.Token));
                return ValueTask.FromResult<object?>(a.Current("station-b"));
            }).AsTask().GetAwaiter().GetResult();
            if(during!=null)throw new InvalidOperationException("Revoked request scope retained profile");
            bool supportEnabled=true;
            a.ApplySupportPolicy(["station-b"],false,()=>supportEnabled=false);
            a.ApplySupportPolicy(["station-b"],true,()=>supportEnabled=true);
            if(a.Current("station-b")!=null||a.Authorized(()=>supportEnabled,()=>a.Renew("station-b",new(replacement.Token))) is not IStatusCodeHttpResult{StatusCode:401})
                throw new InvalidOperationException("Guest lease survived disabling and re-enabling support");
            var afterEnable=Grant(a.SignIn("station-c",req,false));
            if(a.RemoveStation("station-c",()=>false)||a.Current("station-c")==null||
               !a.RemoveStation("station-c",()=>true)||a.Current("station-c")!=null||
               a.Renew("station-c",new(afterEnable.Token)) is not IStatusCodeHttpResult{StatusCode:401})
                throw new InvalidOperationException("Guest station removal lease revocation");
            a.Logout("station-b",new(replacement.Token));
            a.Logout("station-b",new(second.Token));
            var restarted=new GuestAccounts(new Database(dir));var third=Grant(restarted.SignIn("station-c",req,false));
            if(third.Profile.Id!=first.Profile.Id||restarted.Current("station-b")!=null)throw new InvalidOperationException("Guest account persistence");
            using var c=db.Open();var row=Find(c,null,Key(NickKey(req.Nick)!))!;
            if(Database.Json(row).Contains(req.Password,StringComparison.Ordinal)||row.Hash.Length!=64||row.Salt.Length!=64)throw new InvalidOperationException("Guest password storage");
            if(!RequiresProfile("/api/v1/agent/a/game-rooms/lobby")||!RequiresProfile("/api/v1/agent/a/guest-ideas")||!RequiresProfile("/api/v1/agent/a/gaming-profile/issue")||
                RequiresProfile("/api/v1/agent/a/admin-pin/verify")||RequiresProfile("/api/v1/agent/a/heartbeat")||
                RequiresProfile("/api/v1/agent/a/guest-account/login")||RequiresProfile("/api/v1/agent/a/guest-notice/ack"))
                throw new InvalidOperationException("Guest profile route separation");
            var limiter=new GuestAccounts(db);var now=DateTimeOffset.UtcNow;var loginKey=NickKey("Player_01")!;
            for(var i=0;i<10;i++)if(!limiter.Attempt("rate-"+i,now,loginKey))throw new InvalidOperationException("Guest account budget exhausted early");
            if(limiter.Attempt("rate-extra",now,NickKey("player_01"))||
                !limiter.Attempt("rate-other",now,NickKey("Other"))||
                !limiter.Attempt("rate-reset",now.AddMinutes(1),loginKey))
                throw new InvalidOperationException("Guest account rate limit or reset failed");
            for(var i=0;i<5;i++)if(!limiter.Attempt("rate-station",now.AddMinutes(1)))throw new InvalidOperationException("Guest station budget exhausted early");
            if(limiter.Attempt("rate-station",now.AddMinutes(1)))throw new InvalidOperationException("Guest station limit failed");
            GuestLanRooms.GtaSelfTest(db,dir,a,(station,nick)=>Grant(a.SignIn(station,new(nick,"test-password"),true)));
            Console.WriteLine("PASS: guest profile registration, login, station migration, logout, persistence, route separation and login rate limits");
        }finally{SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
    }
}
