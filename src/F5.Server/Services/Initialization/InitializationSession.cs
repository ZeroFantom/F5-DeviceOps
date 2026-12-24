using System.Net;
using System.Security.Cryptography;

/// <summary>Одноразовый локальный допуск к мастеру. Отдельный от обычной авторизации.
/// Код и токен не сохраняются на диске; перезапуск требует нового подтверждения.</summary>
internal sealed class InitializationSession(ServerInitialization initialization,TimeProvider? clock=null){
    readonly object gate=new();
    readonly TimeProvider time=clock??TimeProvider.System;
    byte[]? codeHash,sessionHash;
    DateTimeOffset codeExpires,sessionExpires;
    int attempts;
    static readonly TimeSpan CodeLifetime=TimeSpan.FromMinutes(10),SessionLifetime=TimeSpan.FromMinutes(20);
    static byte[] Hash(string value)=>SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value));
    static bool Match(string? value,byte[]? hash,int length)=>hash!=null&&value is {} s&&s.Length==length&&CryptographicOperations.FixedTimeEquals(Hash(s),hash);
    DateTimeOffset Now=>time.GetUtcNow();
    // Call only from the local operator UI, never an HTTP endpoint. The caller must display
    // the code locally, not write it to the application log or include it in a URL.
    internal string IssueLocalCode(){
        lock(gate){
            if(initialization.Read()!=null)throw new InvalidOperationException("Initialization already complete");
            var code=Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            codeHash=Hash(code);codeExpires=Now+CodeLifetime;attempts=0;
            sessionHash=null;sessionExpires=default;
            return code;
        }
    }
    bool CodeActive=>codeHash!=null&&Now<codeExpires&&attempts<5;
    // Local controls may only copy the currently displayed, unspent code.
    internal bool CanCopy(string code){
        lock(gate)return CodeActive&&Match(code,codeHash,32)&&initialization.Read()==null;
    }
    // Browser requests must target the exact loopback listener. Forwarded headers are not trusted.
    internal static bool LocalRequest(HttpContext ctx,bool write){
        var remote=ctx.Connection.RemoteIpAddress;var local=ctx.Connection.LocalIpAddress;
        if(remote==null||local==null||!IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6?remote.MapToIPv4():remote)||
            !IPAddress.IsLoopback(local.IsIPv4MappedToIPv6?local.MapToIPv4():local))return false;
        var host=ctx.Request.Host;
        if(!string.Equals(host.Host,"localhost",StringComparison.OrdinalIgnoreCase)&&
           !(IPAddress.TryParse(host.Host.Trim('[',']'),out var address)&&IPAddress.IsLoopback(address)))return false;
        if((host.Port??(ctx.Request.IsHttps?443:80))!=ctx.Connection.LocalPort)return false;
        if(ctx.Request.Headers.ContainsKey("Forwarded")||ctx.Request.Headers.ContainsKey("X-Forwarded-For")||
            ctx.Request.Headers.ContainsKey("X-Forwarded-Host")||ctx.Request.Headers.ContainsKey("X-Forwarded-Proto"))return false;
        var origin=ctx.Request.Headers.Origin.ToString();
        if(write||origin.Length!=0)return string.Equals(origin,ctx.Request.Scheme+"://"+host.Value,StringComparison.OrdinalIgnoreCase);
        return true;
    }
    internal record Grant(string Token,DateTimeOffset ExpiresAt);
    internal Grant? Exchange(HttpContext ctx,string? code){
        if(!LocalRequest(ctx,true))return null;
        lock(gate){
            if(initialization.Read()!=null||!CodeActive)return null;
            attempts++;
            if(!Match(code,codeHash,32)){
                if(attempts>=5)codeHash=null;
                return null;
            }
            codeHash=null;
            var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            sessionHash=Hash(token);sessionExpires=Now+SessionLifetime;
            return new(token,sessionExpires);
        }
    }
    internal bool Authorize(HttpContext ctx,string? token,bool write=true){
        if(!LocalRequest(ctx,write))return false;
        lock(gate)return initialization.Read()==null&&Now<sessionExpires&&Match(token,sessionHash,64);
    }
    internal void Revoke(){lock(gate){codeHash=null;sessionHash=null;codeExpires=sessionExpires=default;attempts=5;}}
    sealed class TestClock:TimeProvider{
        internal DateTimeOffset Current=new(2026,1,1,0,0,0,TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow()=>Current;
    }
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-setup-session-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var init=new ServerInitialization(root);var clock=new TestClock();var sessions=new InitializationSession(init,clock);
            static DefaultHttpContext Context(){
                var c=new DefaultHttpContext();c.Connection.RemoteIpAddress=IPAddress.Loopback;c.Connection.LocalIpAddress=IPAddress.Loopback;c.Connection.LocalPort=5275;
                c.Request.Scheme="http";c.Request.Host=new HostString("127.0.0.1",5275);c.Request.Headers.Origin="http://127.0.0.1:5275";return c;
            }
            var local=Context();var previous=sessions.IssueLocalCode();var code=sessions.IssueLocalCode();
            if(sessions.CanCopy(previous)||!sessions.CanCopy(code))throw new Exception("Stale code copy");
            var remote=Context();remote.Connection.RemoteIpAddress=IPAddress.Parse("192.168.1.20");
            var wrongHost=Context();wrongHost.Request.Host=new HostString("evil.example",5275);wrongHost.Request.Headers.Origin="http://evil.example:5275";
            var wrongPort=Context();wrongPort.Request.Host=new HostString("localhost",1234);wrongPort.Request.Headers.Origin="http://localhost:1234";
            var cross=Context();cross.Request.Headers.Origin="http://evil.example";
            var missing=Context();missing.Request.Headers.Remove("Origin");
            var forwarded=Context();forwarded.Request.Headers["X-Forwarded-For"]="127.0.0.1";
            foreach(var bad in new[]{remote,wrongHost,wrongPort,cross,missing,forwarded})
                if(sessions.Exchange(bad,code)!=null)throw new Exception("Non-local setup accepted");
            var grant=sessions.Exchange(local,code)??throw new Exception("Local setup denied");
            if(sessions.CanCopy(code)||sessions.Exchange(local,code)!=null||!sessions.Authorize(local,grant.Token)||sessions.Authorize(remote,grant.Token)||sessions.Authorize(cross,grant.Token))
                throw new Exception("Setup replay or origin isolation failed");
            code=sessions.IssueLocalCode();
            if(sessions.Authorize(local,grant.Token))throw new Exception("Previous setup grant survived");
            for(var i=0;i<5;i++)if(sessions.Exchange(local,new string('0',32))!=null)throw new Exception("Invalid setup code accepted");
            if(sessions.CanCopy(code)||sessions.Exchange(local,code)!=null)throw new Exception("Setup rate limit failed");
            code=sessions.IssueLocalCode();clock.Current+=CodeLifetime;
            if(sessions.CanCopy(code)||sessions.Exchange(local,code)!=null)throw new Exception("Expired setup code accepted");
            grant=sessions.Exchange(local,sessions.IssueLocalCode())!;clock.Current+=SessionLifetime;
            if(sessions.Authorize(local,grant.Token))throw new Exception("Expired setup session accepted");
            grant=sessions.Exchange(local,sessions.IssueLocalCode())!;sessions.Revoke();
            if(sessions.Authorize(local,grant.Token))throw new Exception("Setup grant not revoked");
            Console.WriteLine("PASS: local initialization session, origin/host checks, one-time code, expiry and rate limit");
        }finally{Directory.Delete(root,true);}
    }
}
