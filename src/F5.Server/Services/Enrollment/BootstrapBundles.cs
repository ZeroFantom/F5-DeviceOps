using System.Net;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using F5.Shared;

/// <summary>Zero-touch first installation authorized by an admin-issued, short-lived club bundle.</summary>
internal sealed partial class BootstrapBundles(Store store,Uri? origin,string? tlsPin=null){
    const int Limit=100;
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    readonly object gate=new();
    readonly Dictionary<string,Ticket> tickets=new(StringComparer.Ordinal);
    readonly SemaphoreSlim packaging=new(2,2);
    readonly SemaphoreSlim issue=new(1,1);
    // A rotated invitation must not interrupt an authenticated download already granted.
    readonly Dictionary<string,KitAccess> downloads=new(StringComparer.Ordinal);
    long revocation;
    sealed record KitAccess(DateTimeOffset Expires,string Ip,string? SigningKey);
    sealed record Registration(string Nonce,string Ip,BootstrapAutoGrant Grant);
    sealed record Ticket(string Club,DateTimeOffset Expires,Dictionary<string,Registration> Stations,string? SigningKey=null);
    static string? KeyId(string? key)=>key==null?null:Hash(key);
    static IResult Denied(HttpContext? ctx,string reason){
        if(ctx!=null)ctx.Response.Headers["X-F5-Bootstrap-Reason"]=reason;
        return Results.StatusCode(403);
    }
    static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(value)));
    static bool Secret(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    void Prune(){
        var now=DateTimeOffset.UtcNow;
        foreach(var id in tickets.Where(t=>t.Value.Expires<=now).Select(t=>t.Key).ToArray())tickets.Remove(id);
        foreach(var id in downloads.Where(t=>t.Value.Expires<=now).Select(t=>t.Key).ToArray())downloads.Remove(id);
    }
    void Activate(string hash,string club,DateTimeOffset expires,string? signingKey=null,long generation=0){
        lock(gate){
            // Do not re-enable a download that was explicitly revoked while it was transferring.
            if(generation!=revocation||expires<=DateTimeOffset.UtcNow||Club()!=club)return;
            Prune();
            var ticket=new Ticket(club,expires,new(StringComparer.OrdinalIgnoreCase),KeyId(signingKey));
            SaveSession(hash,ticket);
            tickets.Clear();
            tickets.Add(hash,ticket);
        }
    }
    string? Club(){try{return store.RequireClub();}catch(InvalidDataException){return null;}}
    internal bool Ready=>origin!=null&&RemoteDeployment.ClientKitReady()&&Club()!=null;
    static IPAddress? IPv4(IPAddress? address)=>address?.IsIPv4MappedToIPv6==true?address.MapToIPv4():
        address?.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork?address:null;
    internal static bool SameHost(HttpContext ctx)=>IPv4(ctx.Connection.RemoteIpAddress) is {} source&&
        source.Equals(IPv4(ctx.Connection.LocalIpAddress))&&SshManagement.PrivateIp(source.ToString());
    internal static bool AllowLanHttps(HttpContext ctx)=>ctx.Request.IsHttps&&
        IPv4(ctx.Connection.RemoteIpAddress) is {} source&&(SameHost(ctx)||SshManagement.OnLink(source.ToString()));
    static string? Local(HttpContext ctx)=>AllowLanHttps(ctx)?IPv4(ctx.Connection.RemoteIpAddress)?.ToString():null;
    static FileStream Temp(){
        var directory=ServerDataSafety.DataDirectory();
        return new FileStream(Path.Combine(directory,"bootstrap-"+Guid.NewGuid().ToString("N")+".zip"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.DeleteOnClose|FileOptions.SequentialScan);
    }
    static void AddUpdater(ZipArchive zip){long size=0;int count=0;RemoteDeployment.AddTree(zip,Path.Combine(RemoteDeployment.Kit,"updater"),"updater",ref size,ref count);}
    // Hold the issue slot until the server has flushed the ZIP. A cancelled or failed
    // transfer must not invalidate the last working invitation.
    sealed class IssuedBundle(FileStream stream,SemaphoreSlim issue,Action activate):IResult {
        public async Task ExecuteAsync(HttpContext ctx){
            try{
                await using var file=stream;
                var ct=ctx.RequestAborted;
                ct.ThrowIfCancellationRequested();
                ctx.Response.ContentType="application/zip";
                // Let ASP.NET finish the response only after durable activation. In
                // particular, a persistence failure aborts the incomplete HTTP transfer.
                ctx.Response.Headers.ContentDisposition="attachment; filename=F5-Club-Updater.zip";
                await file.CopyToAsync(ctx.Response.Body,ct);
                await ctx.Response.Body.FlushAsync(ct);
                ct.ThrowIfCancellationRequested();
                activate();
            }finally{issue.Release();}
        }
    }
    internal async Task<IResult> Download(HttpContext ctx,bool sshWaiting=false,string? signingKey=null){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        if(!ctx.Request.IsHttps&&(ctx.Connection.RemoteIpAddress==null||!System.Net.IPAddress.IsLoopback(ctx.Connection.RemoteIpAddress)))return Results.StatusCode(403);
        var club=Club();if(origin==null||club==null||!RemoteDeployment.ClientKitReady())return Results.Conflict(new{error="Для подготовки Updater нужны сетевой HTTPS и настроенный клуб, а также клиентский комплект на сервере."});
        if(sshWaiting)return Results.Conflict(new{error="Проверьте OpenSSH Client и соответствие ключа сохранённой политике SSH. После подготовки повторите загрузку."});
        long generation;lock(gate)generation=revocation;
        if(!await issue.WaitAsync(0,ctx.RequestAborted))return Results.StatusCode(429);
        FileStream? stream=null;
        try{
            var secret=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var expires=DateTimeOffset.UtcNow.AddHours(24);
            stream=Temp();
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Create,true)){
                var name=$"F5-DeviceOps-{ReleaseVersion.Current}-win-x64-Updater.exe";
                var installer=Path.Combine(LinuxServerPackage.Kit??AppContext.BaseDirectory,"station-installer",name);
                if(File.Exists(installer)){
                    // Deliver the embedded station installer with the short-lived ticket next to it.
                    // The installer selects first enrollment or registered-station maintenance locally.
                    zip.CreateEntryFromFile(installer,"updater/"+name,CompressionLevel.NoCompression);
                }else AddUpdater(zip);
                using var config=zip.CreateEntry("updater/F5-enrollment.json").Open();
                JsonSerializer.Serialize(config,new BootstrapBundle(origin.AbsoluteUri,secret,expires,ReleaseVersion.Current,tlsPin),Json);
            }
            stream.Position=0;
            ctx.RequestAborted.ThrowIfCancellationRequested();
            var hash=Hash(secret);
            return new IssuedBundle(stream,issue,()=>Activate(hash,club,expires,signingKey,generation));
        }catch{issue.Release();stream?.Dispose();throw;}
    }
    internal IResult Revoke(HttpContext ctx){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        lock(gate){revocation++;sessionFile?.Clear();tickets.Clear();downloads.Clear();}return Results.NoContent();
    }
    internal IResult Register(HttpContext ctx,BootstrapAutoRequest r,string? signingKey,BootstrapDefaults? policy=null,bool sshWaiting=false){
        var ip=Local(ctx);if(ip==null)return Denied(ctx,"network");
        if(r==null||!Secret(r.Ticket)||!Secret(r.Nonce)||!BootstrapPairing.StationName(r.Machine)||!ManagedInstallChannel.LocalAccountName(r.AgentUser)||(r.InstalledId!=null&&!Guid.TryParseExact(r.InstalledId,"N",out _))||r.Version!=ReleaseVersion.Current)return Results.BadRequest();
        if(origin==null||!RemoteDeployment.ClientKitReady())return Results.Conflict(new{error="Сервер ещё не готов к развёртыванию."});
        var serverHost=SameHost(ctx);
        if(serverHost&&!string.Equals(r.Machine,BootstrapPairing.LocalStationName,StringComparison.OrdinalIgnoreCase))return Denied(ctx,"host-name");
        return RegisterCore(ip,r,signingKey,serverHost?null:policy,!serverHost&&sshWaiting,serverHost,ctx);
    }
    IResult RegisterCore(string ip,BootstrapAutoRequest r,string? signingKey,BootstrapDefaults? policy=null,bool sshWaiting=false,bool serverHost=false,HttpContext? ctx=null){
        if(origin==null)return Results.Conflict();
        lock(gate){
            Prune();
            var hash=Hash(r.Ticket);
            if(!tickets.TryGetValue(hash,out var t)||t.SigningKey!=KeyId(signingKey))return Denied(ctx,"invitation");
            if(!string.Equals(Club(),t.Club,StringComparison.Ordinal))return Results.Conflict(new{error="Клуб изменён."});
            // The hint never authorizes credentials or changes a registration. Repair uses local settings.
            if(r.InstalledId is {} id&&store.ClubOf(id)==t.Club){
                if(!store.StationMachine(id,r.Machine))return Results.Conflict();
                // For an interrupted setup require an actual agent report. Otherwise
                // only the original ticket, machine, address and nonce can resume it.
                if(!r.ResumeSetup||store.HasSnapshot(id))return Results.NoContent();
                if(!t.Stations.TryGetValue(r.Machine,out var issued)||issued.Grant.Id!=id)return Results.Conflict();
            }
            if(sshWaiting)return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            if(t.Stations.TryGetValue(r.Machine,out var old)){
                if(policy!=null&&old.Grant.Ssh!=policy.Ssh)return Results.Conflict(new{error="Политика SSH изменилась после регистрации."});
                if(old.Ip!=ip||old.Nonce!=r.Nonce||old.Grant.AgentUser!=r.AgentUser||!store.Auth(old.Grant.Id,old.Grant.ServiceToken,true)||!store.Auth(old.Grant.Id,old.Grant.AgentToken))return Results.Conflict(new{error="ПК уже зарегистрирован; существующая регистрация не заменяется."});
                return Results.Ok(old.Grant);
            }
            if(t.Stations.Count>=Limit||downloads.Count>=MaxDownloads)return Results.StatusCode(429);
            // Bound the credential grant to this nonce, machine and source. No existing agent is overwritten.
            if(t.Stations.Values.Any(x=>x.Ip==ip))return Results.Conflict(new{error="Этот IP уже использован для регистрации из комплекта."});
            SshProfile? ssh=null;
            if(policy!=null){
                if(!string.Equals(policy.Club,t.Club,StringComparison.OrdinalIgnoreCase))return Results.Conflict(new{error="Политика SSH другого клуба."});
                try{ssh=SshManagement.Validate(policy.Ssh);}catch(Exception e) when(e is InvalidDataException or FormatException){return Results.Conflict(new{error="Недействительная политика SSH."});}
                if(string.Equals(ssh.AdminUser,r.AgentUser,StringComparison.OrdinalIgnoreCase))return Results.Conflict(new{error="Учётная запись агента не должна быть администратором SSH."});
            }
            try{
                var pc=store.CreateBatch([new(r.Machine,r.Machine,t.Club)],serverHost:serverHost)[0];
                var grant=new BootstrapAutoGrant(origin.AbsoluteUri,r.Machine,pc.Id,pc.ServiceToken,pc.Token,r.AgentUser,signingKey,ssh);
                t.Stations.Add(r.Machine,new(r.Nonce,ip,grant));
                downloads[grant.Id]=new(t.Expires,ip,t.SigningKey);
                SaveSession(hash,t);
                return Results.Ok(grant);
            }catch(InvalidDataException e){return Results.Conflict(new{error=e.Message});}
        }
    }
    internal async Task<IResult> Kit(HttpContext ctx,string id,string? signingKey=null){
        var ip=Local(ctx);if(ip==null)return Denied(ctx,"network");
        var header=ctx.Request.Headers.Authorization.ToString();
        if(!header.StartsWith("Bearer ",StringComparison.Ordinal)||!Guid.TryParseExact(id,"N",out _)||!Secret(header[7..])||!store.Auth(id,header[7..],true))return Results.Unauthorized();
        lock(gate){
            Prune();
            if(!downloads.TryGetValue(id,out var grant)||grant.SigningKey!=KeyId(signingKey))return Denied(ctx,"download");
            if(grant.Ip!=ip)return Denied(ctx,"address-changed");
        }
        if(!RemoteDeployment.ClientKitReady())return Results.Conflict();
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
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-bootstrap-test-"+Guid.NewGuid().ToString("N"));
        try{
            SessionSelfTest(Path.Combine(root,"session")).GetAwaiter().GetResult();
            var store=new Store(new Database(root));store.ConfigureClub("TEST");
            var bundles=new BootstrapBundles(store,new Uri("https://f5.test:5275/"));
            var ticket=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var request=new BootstrapAutoRequest(ticket,Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),"PC-01",ReleaseVersion.Current,"USER");
            static int Status(IResult r)=>(r as IStatusCodeHttpResult)?.StatusCode??200;
            static void Assert(bool valid){if(!valid)throw new Exception("Bootstrap bundle authorization test failed");}
            Assert(Status(bundles.RegisterCore("192.168.10.11",request,null))==403);
            bundles.tickets.Add(Hash(ticket),new("TEST",DateTimeOffset.UtcNow.AddMinutes(5),new(StringComparer.OrdinalIgnoreCase)));
            Assert(Status(bundles.RegisterCore("192.168.10.11",request,null,sshWaiting:true))==503);
            Assert(bundles.tickets[Hash(ticket)].Stations.Count==0);
            var first=bundles.RegisterCore("192.168.10.11",request,null);
            Assert(Status(first)==200&&first is IValueHttpResult {Value:BootstrapAutoGrant});
            var g=(BootstrapAutoGrant)((IValueHttpResult)first).Value!;
            Assert(Status(bundles.RegisterCore("192.168.10.11",request with{InstalledId=g.Id},null))==204);
            Assert(Status(bundles.RegisterCore("192.168.10.11",request with{InstalledId=g.Id,Machine="PC-02"},null))==409);
            var context=new DefaultHttpContext();context.Request.Scheme="https";
            context.Connection.LocalIpAddress=IPAddress.Parse("192.168.10.12");
            context.Connection.RemoteIpAddress=context.Connection.LocalIpAddress.MapToIPv6();
            Assert(AllowLanHttps(context));context.Request.Scheme="http";Assert(!AllowLanHttps(context));
            context.Request.Scheme="https";
            foreach(var bad in new[]{"127.0.0.1","1.1.1.1","::1","2001:db8::c0a8:0a0c"}){
                context.Connection.RemoteIpAddress=context.Connection.LocalIpAddress=IPAddress.Parse(bad);
                Assert(!AllowLanHttps(context));
            }
            Assert(store.Auth(g.Id,g.ServiceToken,true)&&store.Auth(g.Id,g.AgentToken)&&!store.Auth(g.Id,g.ServiceToken));
            Assert(((IValueHttpResult)bundles.RegisterCore("192.168.10.11",request,null)).Value is BootstrapAutoGrant again&&again==g);
            Assert(Status(bundles.RegisterCore("192.168.10.12",request,null))==409);
            Assert(Status(bundles.RegisterCore("192.168.10.11",request with{Nonce=new string('A',64)},null))==409);
            Assert(Status(bundles.RegisterCore("192.168.10.11",request with{Machine="PC-02"},null))==409);
            var keyBytes=new byte[51];System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(keyBytes,11);Encoding.ASCII.GetBytes("ssh-ed25519").CopyTo(keyBytes,4);System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(keyBytes.AsSpan(15),32);RandomNumberGenerator.Fill(keyBytes.AsSpan(19));
            var ssh=new SshProfile("admin","ssh-ed25519 "+Convert.ToBase64String(keyBytes));
            var policy=new BootstrapDefaults("TEST","USER","",ssh);
            Assert(Status(bundles.RegisterCore("192.168.10.12",request with{Machine="PC-02"},null,policy with{Club="OTHER"}))==409);
            Assert(Status(bundles.RegisterCore("192.168.10.12",request with{Machine="PC-02",AgentUser="admin"},null,policy))==409);
            var second=bundles.RegisterCore("192.168.10.12",request with{Machine="PC-02"},null,policy);
            Assert(Status(second)==200&&((IValueHttpResult)second).Value is BootstrapAutoGrant sshGrant&&sshGrant.Ssh==ssh);
            Assert(((IValueHttpResult)bundles.RegisterCore("192.168.10.12",request with{Machine="PC-02"},null)).Value is BootstrapAutoGrant retry&&retry.Ssh==ssh);
            Assert(g.Ssh==null);
            Assert(Status(bundles.RegisterCore("192.168.10.11",request,null,policy))==409);
            var replacement=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            bundles.Activate(Hash(replacement),"TEST",DateTimeOffset.UtcNow.AddMinutes(5));
            Assert(Status(bundles.RegisterCore("192.168.10.13",request with{Machine="PC-03"},null))==403);
            Assert(bundles.downloads[g.Id].Ip=="192.168.10.11");
            request=request with{Ticket=replacement};
            var resume=request with{InstalledId=g.Id,ResumeSetup=true,Nonce=new string('E',64)};
            Assert(Status(bundles.RegisterCore("192.168.10.11",resume,null))==409);
            store.Poll(g.Id,new Snapshot("PC-01","Windows",[],null,"1.1.24"),false);
            Assert(Status(bundles.RegisterCore("192.168.10.11",resume,null))==204);
            Assert(Status(bundles.RegisterCore("192.168.10.11",resume with{Machine="PC-02"},null))==409);
            Assert(store.Auth(g.Id,g.AgentToken)&&store.Auth(g.Id,g.ServiceToken,true));
            Console.WriteLine("PASS: pending updater task repair preserves existing station after ticket rotation");
            Assert(Status(bundles.RegisterCore("192.168.10.13",request with{Machine="PC-03"},null))==200);
            bundles.tickets[Hash(replacement)]=bundles.tickets[Hash(replacement)] with{Expires=DateTimeOffset.UtcNow.AddSeconds(-1)};
            Assert(Status(bundles.RegisterCore("192.168.10.13",request with{Machine="PC-03"},null))==403);
            Assert(store.Auth(g.Id,g.ServiceToken,true));
            Console.WriteLine("PASS: zero-touch ticket, idempotent retry, separate credentials, expiry and machine binding");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();try{Directory.Delete(root,true);}catch{}}
    }
}
