using Microsoft.AspNetCore.DataProtection;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;
sealed record BootstrapApproval(string Id,string Code);
sealed record SshIdentityPreparation(bool Confirm);
// Missing on older clients preserves an existing explicit choice, otherwise defaults on.
sealed record BootstrapDefaultsChange(string Club,string AgentUser,string? ReleasePublicKey,SshProfile Ssh,bool? AutoRefreshSshLogin=null,bool? AutoLegacyMigration=null){
    internal BootstrapDefaults Resolve(BootstrapDefaults? existing)=>new(Club,AgentUser,ReleasePublicKey,Ssh,AutoRefreshSshLogin??existing?.AutoRefreshSshLogin??true,AutoLegacyMigration??existing?.AutoLegacyMigration??true);
}
sealed class BootstrapEnrollment(Store store,Database database,string? configuredOrigin,string? tlsPin=null,InitializationGate? initializationGate=null):BackgroundService {
    const string Settings="bootstrap-defaults";
    readonly object gate=new();
    readonly Dictionary<string,Entry> pending=new(StringComparer.Ordinal);
    sealed record Entry(BootstrapPending View,BootstrapEnvelope? Envelope=null);
    readonly Uri? origin=BootstrapPairing.Origin(configuredOrigin);
    readonly BootstrapBundles bundles=new(store,BootstrapPairing.Origin(configuredOrigin),tlsPin);
    BootstrapDefaults? defaults=Load(database);
    static bool User(string? s)=>s!=null&&Regex.IsMatch(s,@"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,19}\z");
    static BootstrapDefaults Validate(BootstrapDefaults d){
        if(string.IsNullOrWhiteSpace(d.Club)||d.Club.Length>80||!User(d.AgentUser)||d.Ssh==null||d.AgentUser.Equals(d.Ssh.AdminUser,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Укажите клуб и разные существующие учётные записи гостя и администратора.");
        return d with{Club=d.Club.Trim(),ReleasePublicKey=d.ReleasePublicKey==null?null:ReleaseTrust.PublicKey(d.ReleasePublicKey),Ssh=SshManagement.Validate(d.Ssh)};
    }
    static BootstrapDefaults? Load(Database db){using var c=db.Open();using var cmd=Database.Command(c,null,"SELECT payload FROM settings WHERE id=$id",("$id",Settings));return cmd.ExecuteScalar() is string json?Validate(Database.Decode<BootstrapDefaults>(json)):null;}
    IResult Configure(BootstrapDefaultsChange change){try{lock(gate){var d=change.Resolve(defaults);d=Validate(d with{Club=store.RequireClub(d.Club),ReleasePublicKey=d.ReleasePublicKey??defaults?.ReleasePublicKey});using var c=database.Open();using var t=c.BeginTransaction();Database.Put(c,t,"settings",Settings,Database.Json(d));t.Commit();defaults=d;pending.Clear();}return Results.NoContent();}catch{return Results.BadRequest(new{error="Проверьте клуб, разные имена пользователей, публичный Ed25519 SSH и RSA ключ выпуска, если он указан."});}}
    internal string? NetworkOrigin=>origin?.GetLeftPart(UriPartial.Authority);
    internal string? TlsPin=>tlsPin;
    internal Func<string?> LocalReleaseKey { get; set; } = () => null;
    internal string? ConfiguredReleaseKey(){lock(gate)return defaults?.ReleasePublicKey??RemoteDeployment.TrustedKey();}
    internal string? EffectiveReleaseKey()=>ConfiguredReleaseKey()??LocalReleaseKey();
    bool Ready=>origin!=null&&defaults!=null&&EffectiveReleaseKey()!=null;
    // Release trust is independent of SSH client provisioning: updater authenticates with its existing registration.
    internal bool? LegacyAutoChoice(){lock(gate)return defaults?.AutoLegacyMigration;}
    internal BootstrapDefaults? ReleaseDefaults(){lock(gate)return defaults!=null&&EffectiveReleaseKey() is {} key?defaults with{ReleasePublicKey=key}:null;}
    internal BootstrapDefaults? RemoteDefaults(){
        lock(gate){
            if(origin==null||defaults==null||OpenSshClientSetup.State()!="ready"||
               SshDeployment.SuggestedPublicKey()!=defaults.Ssh.PublicKey)return null;
            return defaults with{ReleasePublicKey=EffectiveReleaseKey()};
        }
    }
    // A configured club must never silently receive a registration without its
    // approved SSH profile when Windows is still provisioning the client.
    (BootstrapDefaults? Policy,bool Waiting) AutomaticPolicy(){
        lock(gate){
            var policy=RemoteDefaults();
            return (policy,defaults!=null&&policy==null);
        }
    }
    string? Remote(HttpContext c){
        if(!c.Request.IsHttps||c.Connection.RemoteIpAddress is not {} a)return null;
        var ip=a.MapToIPv4().ToString();return SshManagement.OnLink(ip)?ip:null;
    }
    void Prune(){foreach(var k in pending.Where(x=>x.Value.View.ExpiresAt<=DateTimeOffset.UtcNow).Select(x=>x.Key).ToArray())pending.Remove(k);}
    IResult Hello(HttpContext c,BootstrapHello req){
        var ip=Remote(c);if(ip==null)return Results.StatusCode(403);
        if(!BootstrapPairing.IdValid(req.Id)||req.Machine==null||!Regex.IsMatch(req.Machine,@"\A[A-Za-z0-9][A-Za-z0-9-]{0,14}\z")||req.Version!=ReleaseVersion.Current)return Results.BadRequest();
        lock(gate){if(!Ready)return Results.Conflict();Prune();if(pending.TryGetValue(req.Id,out var old))return old.View.Ip==ip&&old.View.Machine==req.Machine?Results.Ok(new BootstrapReply(old.View.State,old.Envelope)):Results.Conflict();
            if(pending.Count>=100||pending.Values.Count(e=>e.View.Ip==ip)>=3)return Results.StatusCode(429);
            pending.Add(req.Id,new(new(req.Id,req.Machine,ip,req.Version,DateTimeOffset.UtcNow.AddMinutes(15),"pending")));return Results.Ok(new BootstrapReply("pending"));}
    }
    IResult Approve(BootstrapApproval req){
        if(!BootstrapPairing.CodeValid(req.Code)||!BootstrapPairing.IdValid(req.Id)||!string.Equals(BootstrapPairing.Id(req.Code),req.Id,StringComparison.OrdinalIgnoreCase))return Results.BadRequest(new{error="Код не соответствует запросу."});
        lock(gate){Prune();if(!Ready||!pending.TryGetValue(req.Id,out var e)||e.View.State!="pending")return Results.Conflict();var d=ReleaseDefaults()!;
            try{var pc=store.CreateBatch([new(e.View.Machine,e.View.Machine,d.Club)])[0];var grant=new BootstrapGrant(origin!.AbsoluteUri,e.View.Machine,pc.Id,pc.ServiceToken,pc.Token,d.AgentUser,d.ReleasePublicKey!,d.Ssh);
                pending[req.Id]=e with{View=e.View with{State="approved"},Envelope=BootstrapPairing.Seal(req.Code,grant)};return Results.NoContent();
            }catch(InvalidDataException ex){return Results.Conflict(new{error=ex.Message});}
        }
    }
    /// <summary>Предлагает известные имена и только публичные ключи из локальной конфигурации сервера.</summary>
    object Suggestions(){
        string? releasePublicKey=null;
        try{releasePublicKey=EffectiveReleaseKey();}catch{/* Invalid trust file is not suggested. */}
        var agent=Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.AgentUser);
        var admin=Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.SshAdminUser);
        return new{agentUser=User(agent)?agent:"USER",adminUser=User(admin)?admin:null,releasePublicKey,sshPublicKey=SshDeployment.SuggestedPublicKey()};
    }
    internal void Map(WebApplication app,RouteGroupBuilder admin){
        // The installed hosts provide a protected, persistent key ring.
        if((OperatingSystem.IsWindows()||LinuxServerPackage.Bundled)&&origin!=null)
            bundles.EnablePersistence(ServerDataSafety.DataDirectory(),app.Services.GetRequiredService<IDataProtectionProvider>());
        admin.MapGet("/bootstrap",()=>{lock(gate){Prune();return Results.Ok(new{ready=Ready,automaticReady=bundles.Ready,automaticSshReady=RemoteDefaults()!=null,sshPublicKey=SshDeployment.SuggestedPublicKey(),tlsPin,origin=origin?.AbsoluteUri,defaults,suggestions=defaults==null?Suggestions():null,sshSetup=DeploymentTrust.Status(),pending=pending.Values.Select(e=>e.View).ToArray()});}});
        admin.MapPost("/bootstrap/ssh-identity",(SshIdentityPreparation r,HttpContext ctx)=>DeploymentTrust.Prepare(r.Confirm,ctx.RequestAborted));
        admin.MapPost("/bootstrap/defaults",(BootstrapDefaultsChange d,HttpContext ctx)=>AdminSessions.SameOrigin(ctx)?Configure(d):Results.Unauthorized());
        admin.MapPost("/bootstrap/approve",(BootstrapApproval r)=>Approve(r));
        admin.MapPost("/bootstrap/reject",(BootstrapApproval r)=>{lock(gate){if(r.Id!=null&&pending.TryGetValue(r.Id,out var e)&&e.View.State=="pending"){pending.Remove(r.Id);return Results.NoContent();}return Results.NotFound();}});
        // Bind as a typed route handler: RequestDelegate would discard Task<IResult>.
        admin.MapPost("/bootstrap/bundle",(Func<HttpContext,Task<IResult>>)(ctx=>{
            var signingKey=EffectiveReleaseKey();
            if(signingKey==null&&BundledStationRelease.Installed)
                return Task.FromResult(Results.Conflict(new{error="Сервер готовит ключ выпуска. Повторите загрузку через минуту."}));
            return bundles.Download(ctx,AutomaticPolicy().Waiting,signingKey);
        }));
        admin.MapPost("/bootstrap/bundle/revoke",(HttpContext c)=>bundles.Revoke(c));
        app.MapPost("/api/bootstrap/auto",(HttpContext c,BootstrapAutoRequest r)=>{
            var (policy,waiting)=AutomaticPolicy();var signingKey=EffectiveReleaseKey();
            if(signingKey==null&&BundledStationRelease.Installed)return Results.StatusCode(503);
            return bundles.Register(c,r,signingKey,policy,waiting);
        });
        app.MapGet("/api/bootstrap/kit/{id}",(HttpContext c,string id)=>bundles.Kit(c,id,EffectiveReleaseKey()));
        app.MapPost("/api/bootstrap/hello",(HttpContext c,BootstrapHello r)=>Hello(c,r));
    }
    async Task PrepareTrust(CancellationToken ct){
        if(!OperatingSystem.IsWindows())return;
        while(!ct.IsCancellationRequested){
            try{
                if(OpenSshClientSetup.State()=="ready"&&SshDeployment.SuggestedPublicKey()==null)
                    _=await DeploymentTrust.Prepare(true,ct);
            }catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
            catch(Exception e){Console.Error.WriteLine("F5 managed SSH preparation: "+e.GetType().Name);}
            await Task.Delay(TimeSpan.FromSeconds(30),ct);
        }
    }
    protected override async Task ExecuteAsync(CancellationToken ct){if(initializationGate!=null)await initializationGate.WaitReady(ct);await Task.WhenAll(PrepareTrust(ct),Discover(ct));}
    /// <summary>Объявляет сетевой HTTPS-адрес и восстанавливает UDP-прослушивание после ошибки сокета.</summary>
    async Task Discover(CancellationToken ct){
        if(origin==null)return;
        var answer=Encoding.UTF8.GetBytes(origin.AbsoluteUri);
        while(!ct.IsCancellationRequested){
            try{
                using var udp=new UdpClient(new IPEndPoint(IPAddress.Any,BootstrapPairing.Port));
                while(!ct.IsCancellationRequested){
                    var packet=await udp.ReceiveAsync(ct);
                    bool ready;lock(gate)ready=Ready;
                    if(BootstrapPairing.CanAdvertise(packet.Buffer,ready)&&
                        SshManagement.OnLink(packet.RemoteEndPoint.Address.ToString()))
                        await udp.SendAsync(answer,packet.RemoteEndPoint,ct);
                }
            }catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
            catch(SocketException e){
                Console.Error.WriteLine("F5 discovery socket: "+e.SocketErrorCode+"; retry in 5s.");
                try{await Task.Delay(TimeSpan.FromSeconds(5),ct);}
                catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
            }
        }
    }
}
