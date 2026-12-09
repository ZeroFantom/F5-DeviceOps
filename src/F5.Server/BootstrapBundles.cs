using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using F5.Shared;

/// <summary>Zero-touch first installation authorized by an admin-issued, short-lived club bundle.</summary>
internal sealed class BootstrapBundles(Store store,Uri? origin){
    const int Limit=100;
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    readonly object gate=new();
    readonly Dictionary<string,Ticket> tickets=new(StringComparer.Ordinal);
    readonly SemaphoreSlim packaging=new(2,2);
    sealed record Registration(string Nonce,string Ip,BootstrapAutoGrant Grant);
    sealed record Ticket(string Club,DateTimeOffset Expires,Dictionary<string,Registration> Stations);
    static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(value)));
    static bool Secret(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    static bool Name(string? value,int max)=>value!=null&&value.Length<=max&&System.Text.RegularExpressions.Regex.IsMatch(value,@"\A[A-Za-z0-9][A-Za-z0-9_.-]*\z");
    void Prune(){foreach(var id in tickets.Where(t=>t.Value.Expires<=DateTimeOffset.UtcNow).Select(t=>t.Key).ToArray())tickets.Remove(id);}
    string? Club(){try{return store.RequireClub();}catch(InvalidDataException){return null;}}
    internal bool Ready=>origin!=null&&RemoteDeployment.Ready()&&Club()!=null;
    static string? Local(HttpContext ctx)=>ctx.Request.IsHttps&&ctx.Connection.RemoteIpAddress is {} ip&&SshManagement.OnLink(ip.MapToIPv4().ToString())?ip.MapToIPv4().ToString():null;
    static FileStream Temp(){
        var directory=ServerDataSafety.DataDirectory();
        return new FileStream(Path.Combine(directory,"bootstrap-"+Guid.NewGuid().ToString("N")+".zip"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.DeleteOnClose|FileOptions.SequentialScan);
    }
    static void AddUpdater(ZipArchive zip){long size=0;int count=0;RemoteDeployment.AddTree(zip,Path.Combine(RemoteDeployment.Kit,"updater"),"updater",ref size,ref count);}
    internal async Task<IResult> Download(HttpContext ctx){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        if(!ctx.Request.IsHttps&&(ctx.Connection.RemoteIpAddress==null||!System.Net.IPAddress.IsLoopback(ctx.Connection.RemoteIpAddress)))return Results.StatusCode(403);
        var club=Club();if(origin==null||club==null||!RemoteDeployment.Ready())return Results.Conflict(new{error="Для подготовки Updater нужны сетевой HTTPS и настроенный клуб, а также клиентский комплект на сервере."});
        if(!await packaging.WaitAsync(0,ctx.RequestAborted))return Results.StatusCode(429);
        FileStream? stream=null;string? hash=null;
        try{
            var secret=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));hash=Hash(secret);
            var expires=DateTimeOffset.UtcNow.AddHours(24);
            lock(gate){Prune();if(tickets.Count>=10)return Results.Conflict(new{error="Слишком много действующих комплектов. Отзовите старые комплекты."});tickets.Add(hash,new(club,expires,new(StringComparer.OrdinalIgnoreCase)));}
            stream=Temp();
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Create,true)){
                AddUpdater(zip);
                using var config=zip.CreateEntry("updater/F5-enrollment.json").Open();
                JsonSerializer.Serialize(config,new BootstrapBundle(origin.AbsoluteUri,secret,expires,ReleaseVersion.Current),Json);
            }
            stream.Position=0;var result=Results.File(stream,"application/zip","F5-Club-Updater.zip");stream=null;return result;
        }catch{if(hash!=null)lock(gate)tickets.Remove(hash);throw;}
        finally{stream?.Dispose();packaging.Release();}
    }
    internal IResult Revoke(HttpContext ctx){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        lock(gate)tickets.Clear();return Results.NoContent();
    }
    internal IResult Register(HttpContext ctx,BootstrapAutoRequest r,string? signingKey){
        var ip=Local(ctx);if(ip==null)return Results.StatusCode(403);
        if(r==null||!Secret(r.Ticket)||!Secret(r.Nonce)||!Name(r.Machine,15)||r.Machine.Contains('.')||r.Machine.Contains('_')||!Name(r.AgentUser,20)||r.Version!=ReleaseVersion.Current)return Results.BadRequest();
        if(origin==null||!RemoteDeployment.Ready())return Results.Conflict(new{error="Сервер ещё не готов к развёртыванию."});
        lock(gate){
            Prune();if(!tickets.TryGetValue(Hash(r.Ticket),out var t))return Results.StatusCode(403);
            if(!string.Equals(Club(),t.Club,StringComparison.Ordinal))return Results.Conflict(new{error="Клуб изменён."});
            if(t.Stations.TryGetValue(r.Machine,out var old)){
                if(old.Ip!=ip||old.Nonce!=r.Nonce||old.Grant.AgentUser!=r.AgentUser||!store.Auth(old.Grant.Id,old.Grant.ServiceToken,true))return Results.Conflict(new{error="ПК уже зарегистрирован; существующая регистрация не заменяется."});
                return Results.Ok(old.Grant);
            }
            if(t.Stations.Count>=Limit)return Results.StatusCode(429);
            // Bound the credential grant to this nonce, machine and source. No existing agent is overwritten.
            if(t.Stations.Values.Any(x=>x.Ip==ip))return Results.Conflict(new{error="Этот IP уже использован для регистрации из комплекта."});
            try{
                var pc=store.CreateBatch([new(r.Machine,r.Machine,t.Club)])[0];
                var grant=new BootstrapAutoGrant(origin.AbsoluteUri,r.Machine,pc.Id,pc.ServiceToken,pc.Token,r.AgentUser,signingKey);
                t.Stations.Add(r.Machine,new(r.Nonce,ip,grant));return Results.Ok(grant);
            }catch(InvalidDataException e){return Results.Conflict(new{error=e.Message});}
        }
    }
    internal async Task<IResult> Kit(HttpContext ctx,string id){
        var ip=Local(ctx);if(ip==null)return Results.StatusCode(403);
        var header=ctx.Request.Headers.Authorization.ToString();
        if(!header.StartsWith("Bearer ",StringComparison.Ordinal)||!Guid.TryParseExact(id,"N",out _)||!Secret(header[7..])||!store.Auth(id,header[7..],true))return Results.Unauthorized();
        lock(gate){Prune();if(!tickets.Values.Any(t=>t.Stations.Values.Any(s=>s.Ip==ip&&s.Grant.Id==id)))return Results.StatusCode(403);}
        if(!RemoteDeployment.Ready())return Results.Conflict();
        if(!await packaging.WaitAsync(0,ctx.RequestAborted))return Results.StatusCode(429);
        FileStream? stream=null;
        try{
            stream=Temp();
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Create,true)){
                long size=0;int count=0;
                foreach(var part in new[]{"agent","service","updater"})RemoteDeployment.AddTree(zip,Path.Combine(RemoteDeployment.Kit,part),part,ref size,ref count);
            }
            if(stream.Length>1073741824)throw new IOException("Bootstrap package too large");
            stream.Position=0;ctx.Response.Headers["X-F5-SHA256"]=Convert.ToHexString(await SHA256.HashDataAsync(stream,ctx.RequestAborted));stream.Position=0;
            var result=Results.File(stream,"application/zip","F5-client-kit.zip");stream=null;return result;
        }finally{stream?.Dispose();packaging.Release();}
    }
}
