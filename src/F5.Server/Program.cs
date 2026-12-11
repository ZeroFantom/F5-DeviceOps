using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Hosting;
using F5.Shared;

if(args is ["--prepare-openssh-client"] or ["--prepare-openssh-client","--interactive"]){Environment.ExitCode=await OpenSshClientSetup.Run(args.Length==2);return;}
if(args is ["--admin-key-self-test"]){await ServerAdminKey.SelfTest();return;}
if(args is ["--station-diagnostics-self-test"]){StationDiagnostics.SelfTest();StationRecommendations.SelfTest();return;}
if(args is ["--diagnostic-store-self-test"]){await DiagnosticStore.SelfTestAsync();DependencyDiagnostics.SelfTest();return;}
if(args is ["--worker-diagnostics-self-test"]){await WorkerDiagnostics.SelfTestAsync();return;}
if(args is ["--api-diagnostics-self-test"]){await ApiDiagnostics.SelfTestAsync();return;}
if(args is ["--scenario-mcp"]){await ScenarioMcp.Run(Console.In,Console.Out);return;}
if(args is ["--peripheral-mcp"]){await ScenarioMcp.Run(Console.In,Console.Out,peripheral:true);return;}
if(args.Length>0&&args[0] is "--guest-scenario-public-key" or "--guest-scenario-sign" or "--guest-scenario-verify" or "--guest-graph-sign" or "--guest-graph-verify"){Environment.ExitCode=GuestScenarioTool.Run(args);return;}
if(args is ["--software-status-self-test"]){GameDiagnostics.SelfTest();GameRepairCatalog.SelfTest();GameRecoveryEvidence.SelfTest();Store.GameRecoveryReviewSelfTest();GameUpdatePlanner.SelfTest();GameUpdateReservations.SelfTest();ClubStorage.GameBackupSelfTest();RgbRecommendation.SelfTest();Environment.ExitCode=SoftwareStatus.SelfTest()?0:1;return;}
if(args is ["--ssh-deployment-self-test"]){Releases.SelfTest();LanIdentity.SelfTest();NasLocalDns.SelfTest();ClubStorage.TrashSelfTest();ClubStorage.InitializationProbeSelfTest();SshDeployment.InitializationIdentitySelfTest();await InitializationTls.SelfTest();LanPeripheralIdentity.SelfTest();SshDeployment.SelfTest();StationSshTrust.SelfTest();RemoteDeployment.SelfTest();OpenSshClientSetup.SelfTest();ServerInitialization.SelfTest();InitializationSession.SelfTest();InitializationOwner.SelfTest();await InitializationEndpoints.SelfTest();BootstrapBundles.SelfTest();StationRecoveryLedger.SelfTest();Store.ClubPinSelfTest();LocalTls.SelfTest();HealthAssessment.SelfTest();AdminAiContext.SelfTest();AdminAiTools.SelfTest();AdminAiStation.SelfTest();AdminAiPerformance.SelfTest();AdminAiModel.SelfTest();AdminAiPolicy.SelfTest();LocalAiMemory.SelfTest();ComponentInventory.SelfTest();EquipmentHistory.PersistenceTest();AutomaticPassport.SelfTest();FleetInventory.SelfTest();PeripheralConfirmation.SelfTest();EquipmentRuntime.SelfTest();MaintenanceTrends.SelfTest();FleetMaintenance.SelfTest();ConfigurationProfiles.SelfTest();ClubMap.SelfTest();HardwareStore.EquipmentSummaryTest();AiTuning.SelfTest();AiPerformance.PersistenceTest();AiDownloadSlots.PersistenceTest();ModelCacheCatalog.SelfTest().GetAwaiter().GetResult();ModelCacheJobs.PersistenceTest();ClubRgbProfiles.PersistenceTest();StationGroups.SelfTest();WebsitePolicies.SelfTest();NetworkTrafficStore.SelfTest();RouterTrafficLimits.SelfTest();ClubAnalytics.SelfTest();StationCompatibility.SelfTest();ClubCompatibilityMonitor.SelfTest();ClubCompatibilityPolicy.SelfTest();OperationTracker.SelfTest();GuestTickets.SelfTest();AdminAccounts.SelfTest();SignedGuestScenarios.SelfTest();GuestScenarioGraph.SelfTest();SignedGuestScenarioGraphs.SelfTest();GuestGraphLibrary.SelfTest();GuestScenarioDraftStore.SelfTest();GuestGraphDraftStore.SelfTest();GuestScenarioLibrary.SelfTest();ServerScenarioTrust.SelfTest();GuestFeedback.SelfTest();GuestLanGames.SelfTest();GuestGamePresets.SelfTest();GuestLanRooms.SelfTest();GuestGamingTransfers.SelfTest();PeripheralAssets.SelfTest();PeripheralPresenceStore.SelfTest();AudioStatusStore.SelfTest();PowerControl.SelfTest();GuestAccounts.SelfTest();GuestFriends.SelfTest();return;}
if(args is ["--telegram-self-test"]){TelegramWidgets.SelfTest();TelegramClub.MenuSelfTest();InitializationTelegram.SelfTest();StaffInvitations.SelfTest();HealthAlerts.PersistenceTest();EquipmentAlerts.PersistenceTest();GuestTicketAlerts.PersistenceTest();if(!TelegramClub.SelfTest()){Environment.ExitCode=1;return;}await TelegramClub.AccountsSelfTest();return;}

if(args is ["--configure-guest-scenario-trust"]){Environment.ExitCode=ServerScenarioTrust.Run();return;}
if(args is ["--backup-data"] or ["--backup-data","--interactive"]){try{Console.WriteLine("Резервная копия: "+ServerDataSafety.Backup(ServerDataSafety.DataDirectory()));}catch(Exception e){Console.Error.WriteLine("Резервная копия не создана: "+e.Message);Environment.ExitCode=1;}if(args.Length==2&&!Console.IsInputRedirected){Console.WriteLine("Нажмите Enter, чтобы закрыть окно.");Console.ReadLine();}return;}
if(args is ["--verify-backup"]){try{ServerDataSafety.VerifyBackup(ServerDataSafety.DataDirectory());Console.WriteLine("Целостность резервной копии подтверждена.");}catch(Exception e){Console.Error.WriteLine("Снимок не подтверждён: "+e.GetType().Name);Environment.ExitCode=1;}return;}
if(args is ["--backup-if-due",var hoursText]){
    try{
        if(!int.TryParse(hoursText,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var hours)||hours is <1 or >720)throw new ArgumentException("Интервал: 1–720 часов.");
        var backup=ServerDataSafety.BackupIfDue(ServerDataSafety.DataDirectory(),hours);
        Console.WriteLine(backup==null?"Свежая проверенная резервная копия уже существует.":"Резервная копия: "+backup);
    }catch(Exception e){Console.Error.WriteLine("Плановое копирование не выполнено: "+e.Message);Environment.ExitCode=1;}
    return;
}
if(args.Contains("--managed-service",StringComparer.Ordinal))throw new InvalidOperationException("Сервер F5 больше не запускается как служба. Используйте обычный запуск или --configured-https.");
ServerWindowIcon.Apply();
var serviceMode=args.Contains("--configured-https",StringComparer.Ordinal)||(args.Length==0&&OperatingSystem.IsWindows()&&File.Exists(ManagedServerSettings.SettingsPath));
ManagedServerSettings? hosted=null;
if(serviceMode){
    if(!OperatingSystem.IsWindows()||args.Length>1)throw new InvalidOperationException("Некорректный запуск сервера с настроенным HTTPS.");
    hosted=JsonSerializer.Deserialize<ManagedServerSettings>(File.ReadAllText(ManagedServerSettings.SettingsPath))??throw new InvalidDataException("Нет конфигурации сервера.");
    if(!hosted.Valid())throw new InvalidDataException("Некорректная конфигурация HTTPS.");
}
var builder = serviceMode?WebApplication.CreateBuilder(new WebApplicationOptions{Args=[],ContentRootPath=AppContext.BaseDirectory}):WebApplication.CreateBuilder(new WebApplicationOptions{Args=args,ContentRootPath=Directory.Exists(Path.Combine(AppContext.BaseDirectory,"wwwroot"))?AppContext.BaseDirectory:null});

var dataDir = ServerDataSafety.DataDirectory();
FileStream dataLock;
try{dataLock=ServerDataSafety.Lock(dataDir);}
catch(Exception e) when(e is IOException or UnauthorizedAccessException){
    Console.Error.WriteLine("Не удалось открыть каталог данных F5 Server. Закройте другие экземпляры сервера или резервное копирование и проверьте доступ к каталогу.");
    Environment.ExitCode=1;return;
}
using var ownedDataLock=dataLock;
string key;
try{
    var supplied=Environment.GetEnvironmentVariable("F5_ADMIN_KEY");
    key=string.IsNullOrWhiteSpace(supplied)?ServerAdminKey.LoadOrCreate(dataDir):supplied;
    if(key.Length<32)throw new InvalidDataException("Некорректный ключ администратора (минимум 32 символа).");
}catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException){
    Console.Error.WriteLine("Не удалось прочитать или создать admin.key. Закройте программу, удерживающую файл, и повторите запуск. Проверьте права доступа и целостность ключа. Не удаляйте существующий ключ.");
    Environment.ExitCode=1;return;
}
var database = new Database(dataDir);
var adminAiPolicy=new AdminAiPolicy(database);
var rgbProfiles=new ClubRgbProfiles(database);
builder.Services.AddSingleton(database);
builder.Services.AddSingleton<DiagnosticStore>();
builder.Services.AddSingleton<DependencyDiagnostics>(sp=>new DependencyDiagnostics(sp.GetRequiredService<ILogger<DependencyDiagnostics>>(),(code,component,context)=>sp.GetRequiredService<DiagnosticStore>().Record(code,component,context)));
builder.Services.AddHostedService<DiagnosticStore>(sp=>sp.GetRequiredService<DiagnosticStore>());
builder.Services.AddHostedService<DatabaseMaintenance>();
// Custom data directories are isolated (including automated test fixtures).
var stationRecovery=OperatingSystem.IsWindows()&&string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("F5_DATA_DIR"))
    ?StationRecoveryLedger.Windows(dataDir):null;
var store = new Store(database,stationRecovery);
var compatibilityMonitor=new ClubCompatibilityMonitor();
var compatibilityPolicy=new ClubCompatibilityPolicy(database);
var accounts=new AdminAccounts(dataDir,database);
var adminSessions=new AdminSessions(key!,accounts);
var initialization=new ServerInitialization(dataDir);
var initializationGate=new InitializationGate(initialization);
var initializationSessions=new InitializationSession(initialization);
builder.Services.AddSingleton(initializationGate);
var initializationOwner=new InitializationOwner(database,accounts,initialization);
var initializationTelegram=new InitializationTelegram(initialization,initializationOwner,accounts,database:database);
var staffInvitations=new StaffInvitations(initialization,accounts);
// Owner authority requires a personal cookie plus matching session marker, never the recovery key.
bool CanManageStaff(HttpContext ctx)=>initialization.CanManageStaff(adminSessions.Find(ctx,Bearer(ctx))?.AccountId);
var signals = new RealtimeSignals(store,key!,adminSessions);
store.Changed=signals.Fleet;store.Queued=signals.Wake;
builder.Services.AddSingleton(signals);
builder.Services.AddSignalR(o=>{o.MaximumReceiveMessageSize=4096;o.MaximumParallelInvocationsPerClient=1;});
builder.Services.AddHostedService<RealtimeDispatch>();
var events = new EventStore(database);
var operations = new OperationTracker(database,events);
var guestTickets=new GuestTickets(database,events);
var guestSupport=new GuestSupport(dataDir);
var guestAccounts=new GuestAccounts(database);
var guestFriends=new GuestFriends(database,guestAccounts);
var guestLanRooms=new GuestLanRooms(store,guestSupport,new GamePresetLibrary(database),guestAccounts,guestFriends);
var assets = new AssetStore(dataDir);
var releases = new Releases(dataDir);
var hardware = new HardwareStore(database);
var analytics=new ClubAnalytics(database);
string? GameWindow(string id){
    try{
        if(!store.PcServiceOnline(id))return null;
        var policy=compatibilityPolicy.Read(id);
        if(policy.Policy.Mode!="ordinary"||policy.Maintenance is not {} window||window.Until<=DateTimeOffset.UtcNow)return null;
        return analytics.GameActivity(id,DateTimeOffset.UtcNow)=="no-known-game"?window.Id:null;
    }catch(Exception e) when(e is Microsoft.Data.Sqlite.SqliteException or InvalidDataException or System.Text.Json.JsonException){return null;}
}
store.GameMaintenanceWindow=GameWindow;
var traffic=new NetworkTrafficStore(analytics);
var trafficLimits=new RouterTrafficLimits();
var live = new LiveProcesses(dataDir);
var software = new SoftwareStore(database);
var vendorCatalog = new VendorCatalog(initializationGate);
builder.Services.AddSingleton(vendorCatalog);
if (!string.Equals(Environment.GetEnvironmentVariable("F5_VENDOR_CATALOG"),"false",StringComparison.OrdinalIgnoreCase)) builder.Services.AddHostedService<VendorCatalog>(sp=>sp.GetRequiredService<VendorCatalog>());
AutomaticLocalHttps? automaticHttps=null;
InitializationTls? initializationTls=null;
if(hosted==null&&OperatingSystem.IsWindows()&&args.Length==0&&string.IsNullOrWhiteSpace(builder.Configuration["urls"])&&string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("F5_BOOTSTRAP_ORIGIN"))&& !string.Equals(Environment.GetEnvironmentVariable("F5_AUTO_HTTPS"),"false",StringComparison.OrdinalIgnoreCase)){
    try{automaticHttps=AutomaticLocalHttps.Prepare(dataDir);}
    catch(Exception e){Console.Error.WriteLine("Автоподготовка LAN HTTPS: "+e.GetType().Name);}
}
if(hosted is {} settings){
    using var certificates=new X509Store(StoreName.My,StoreLocation.LocalMachine);certificates.Open(OpenFlags.ReadOnly);
    var matches=certificates.Certificates.Find(X509FindType.FindByThumbprint,settings.Thumbprint,false);
    if(matches.Count!=1||!matches[0].HasPrivateKey||matches[0].NotAfter<=DateTime.Now||matches[0].NotBefore>DateTime.Now)throw new InvalidOperationException("Сертификат HTTPS отсутствует, недействителен или без закрытого ключа.");
    var cert=matches[0];
    initializationTls=new InitializationTls(IPAddress.Loopback,new Uri(settings.Origin.TrimEnd('/')+"/"),cert,false);
    builder.Configuration["AllowedHosts"]=settings.Host+";localhost;127.0.0.1";
    // The local operator can reach the setup wizard without a DNS or certificate-name exception.
    var loopbackPort=settings.Port==AutomaticLocalHttps.Port?AutomaticLocalHttps.Port+1:AutomaticLocalHttps.Port;
    builder.WebHost.ConfigureKestrel(o=>{
        o.ListenAnyIP(settings.Port,listen=>listen.UseHttps(cert));
        o.Listen(IPAddress.Loopback,loopbackPort);
    });
}else if(automaticHttps is {} localHttps){
    initializationTls=new InitializationTls(localHttps.Address,new Uri(localHttps.Origin+"/"),localHttps.Certificate,true);
    builder.Configuration["AllowedHosts"]="localhost;127.0.0.1;"+localHttps.Address;
    builder.WebHost.ConfigureKestrel(o=>{
        o.Listen(IPAddress.Loopback,AutomaticLocalHttps.Port);
        o.Listen(localHttps.Address,AutomaticLocalHttps.Port,listen=>listen.UseHttps(localHttps.Certificate));
    });
    Console.WriteLine("F5 LAN HTTPS: "+localHttps.Origin+" (доверие через комплект Updater)");
}else if (string.IsNullOrWhiteSpace(builder.Configuration["urls"])) builder.WebHost.UseUrls("http://127.0.0.1:5275");
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 512 * 1024);
var discovery = new LanDiscovery(dataDir, !string.Equals(Environment.GetEnvironmentVariable("F5_LAN_DISCOVERY"), "false", StringComparison.OrdinalIgnoreCase),initializationGate);
builder.Services.AddSingleton(discovery);
var advertisedOrigin=hosted?.Origin??automaticHttps?.Origin??Environment.GetEnvironmentVariable("F5_BOOTSTRAP_ORIGIN");
var bootstrap=new BootstrapEnrollment(store,database,advertisedOrigin,automaticHttps?.Pin,initializationGate);
builder.Services.AddHostedService<BootstrapEnrollment>(_=>bootstrap);
builder.Services.AddHostedService<AutomaticStationSshProbe>(sp=>new AutomaticStationSshProbe(database,store,bootstrap,dataDir,sp.GetRequiredService<ILogger<AutomaticStationSshProbe>>(),initializationGate));
builder.Services.AddHostedService<LanDiscovery>(sp => sp.GetRequiredService<LanDiscovery>());
if (OperatingSystem.IsWindows()) builder.Services.AddDataProtection().SetApplicationName("F5.DeviceOps.ClubStorage").PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir,"storage-keys"))).ProtectKeysWithDpapi(protectToLocalMachine:false);
else builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
var app = builder.Build();
var diagnosticStore = app.Services.GetRequiredService<DiagnosticStore>();
var dependencyDiagnostics=app.Services.GetRequiredService<DependencyDiagnostics>();
traffic.Diagnostics=dependencyDiagnostics;
var workerDiagnostics = new WorkerDiagnostics(app.Logger, events.Audit, diagnosticStore);
void RegisterOperational(string name,Func<CancellationToken,Task> work)=>workerDiagnostics.Register(app.Lifetime,name,ct=>initializationGate.AfterReady(work,ct));
app.Use((HttpContext ctx, RequestDelegate next) => ApiDiagnostics.InvokeAsync(ctx, next, app.Logger, diagnosticStore));
app.Use(async (ctx, next) => {
    if (!ctx.Request.IsHttps && (ctx.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip))) { ctx.Response.StatusCode = 403; await ctx.Response.WriteAsync("HTTPS required"); return; }
    if(automaticHttps!=null&&ctx.Request.IsHttps&&ctx.Connection.RemoteIpAddress is {} source&& !IPAddress.IsLoopback(source)&&(!SshManagement.PrivateIp(source.MapToIPv4().ToString())||!SshManagement.OnLink(source.MapToIPv4().ToString()))){ctx.Response.StatusCode=403;return;}
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    // Native Telegram widgets use Bot API polling only; retired Mini App routes are not served.
    if(ctx.Request.Path.StartsWithSegments("/telegram",StringComparison.OrdinalIgnoreCase)||
       ctx.Request.Path.StartsWithSegments("/api/v1/telegram",StringComparison.OrdinalIgnoreCase)){ctx.Response.StatusCode=404;return;}
    ctx.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self'; script-src 'self'; connect-src 'self' ws: wss:; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
    if (ctx.Request.Path.StartsWithSegments("/api")) ctx.Response.Headers.CacheControl = "no-store";
    await next();
});
app.Use((HttpContext ctx,RequestDelegate next)=>initializationGate.Invoke(ctx,next));
app.Use(async (ctx,next)=>{
    if (ctx.Request.Path.StartsWithSegments("/api/v1/admin") && !(ctx.Request.Path=="/api/v1/admin/session"&&HttpMethods.IsGet(ctx.Request.Method)) && !adminSessions.Authorize(ctx,Bearer(ctx))) { ctx.Response.StatusCode = 401; return; }
    var auditActor=ctx.Request.Path.StartsWithSegments("/api/v1/admin")?adminSessions.Find(ctx,Bearer(ctx))?.AccountId:null;
    if(auditActor!=null&&accounts.FindActive(auditActor) is {} member)ctx.Items["f5-admin-account"]=member;
    await next();
    if(ctx.Response.StatusCode is >=200 and <300 && ctx.Request.Method!="GET"){
        var path=ctx.Request.Path.Value??"";
        if(path.StartsWith("/api/v1/admin/",StringComparison.Ordinal) && !path.Contains("/process-view",StringComparison.Ordinal)){signals.Fleet();signals.Events();}
        else if((path.StartsWith("/api/v1/service/",StringComparison.Ordinal)||path.StartsWith("/api/v1/agent/",StringComparison.Ordinal)) && (path.EndsWith("/events",StringComparison.Ordinal)||path.Contains("/component-events/",StringComparison.Ordinal)))signals.Events();
    }
    if(ctx.Request.Path.StartsWithSegments("/api/v1/admin") && ctx.Request.Method!="GET" && ctx.Response.StatusCode!=401){try{var route=(ctx.GetEndpoint() as Microsoft.AspNetCore.Routing.RouteEndpoint)?.RoutePattern.RawText??"admin";events.Audit(ctx.Request.Method+" "+route+" : "+ctx.Response.StatusCode+" actor="+(auditActor??"server-key"));}catch(Exception e){ApiDiagnostics.AuditFailure(ctx,app.Logger,e,diagnosticStore);}}
});
// The root and historical entry URL always serve React; never expose the retired admin scripts.
app.Use(async (ctx,next)=>{
    var path=ctx.Request.Path.Value??"";
    if(path=="/"||path.Equals("/index.html",StringComparison.OrdinalIgnoreCase)){
        ctx.Request.Path="/react/index.html";
    }else if(new[]{"/app.js","/telegram-admin.js","/guest-support.js","/guest-scenarios.js","/scenario-studio.js","/scenario-graph.js","/scenario-studio.css","/visuals.js","/realtime.js"}.Contains(path,StringComparer.OrdinalIgnoreCase)){
        ctx.Response.StatusCode=404;return;
    }
    await next();
});
app.UseDefaultFiles(); app.UseStaticFiles(new StaticFileOptions{OnPrepareResponse=ctx=>{
    var ext=Path.GetExtension(ctx.File.Name);
    if(ext.Equals(".html",StringComparison.OrdinalIgnoreCase)||ext.Equals(".css",StringComparison.OrdinalIgnoreCase)||ext.Equals(".js",StringComparison.OrdinalIgnoreCase))
        ctx.Context.Response.Headers.CacheControl="no-store";
}});
app.MapHub<F5RealtimeHub>("/hubs/f5");
app.MapGet("/api/health", () => new { status = "ok", version = ReleaseVersion.Current });
var admin = app.MapGroup("/api/v1/admin");
admin.MapGet("/station-compatibility",()=>Results.Ok(compatibilityMonitor.Read(store.Views().ToArray(),DateTimeOffset.UtcNow)));
admin.MapGet("/station-compatibility/{id}/policy",(string id)=>!store.Exists(id)?Results.NotFound():Results.Ok(compatibilityPolicy.Read(id)));
admin.MapPost("/station-compatibility/{id}/policy",(HttpContext ctx,string id,ClubCompatibilityPolicy.Change req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!store.Exists(id))return Results.NotFound();
    if(!ClubCompatibilityPolicy.Valid(req))return Results.BadRequest(new{error="Подтвердите режим диска и актуальную ревизию."});
    var result=compatibilityPolicy.Set(id,req);
    return result==null?Results.Conflict(new{error="Политика изменена. Обновите данные."}):Results.Ok(result);
});
admin.MapPost("/station-compatibility/{id}/maintenance",(HttpContext ctx,string id,ClubCompatibilityPolicy.MaintenanceChange req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!store.Exists(id))return Results.NotFound();
    if(!ClubCompatibilityPolicy.Valid(req))return Results.BadRequest(new{error="Подтвердите окно от 5 до 60 минут."});
    if(!store.Views().Any(s=>s.Id==id&&s.ServiceOnline))return Results.Conflict(new{error="Служба станции не в сети."});
    var result=compatibilityPolicy.Begin(id,req,adminSessions.Find(ctx,Bearer(ctx))?.AccountId??"server-key");
    return result==null?Results.Conflict(new{error="Уточните режим, ревизию или завершите прежнее окно."}):Results.Ok(result);
});
admin.MapDelete("/station-compatibility/{id}/maintenance/{windowId}",(HttpContext ctx,string id,string windowId)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!store.Exists(id))return Results.NotFound();
    return compatibilityPolicy.End(id,windowId)?Results.NoContent():Results.NotFound();
});
DiagnosticEndpoints.Map(admin, new StationDiagnostics(database), diagnosticStore, workerDiagnostics, store, hardware, software, vendorCatalog, traffic, analytics, ctx=>AdminSessions.SameOrigin(ctx)&&adminSessions.Authorize(ctx,Bearer(ctx)), ctx=>initialization.IsOwner(adminSessions.Find(ctx,Bearer(ctx))?.AccountId), adminAiPolicy);
admin.MapGet("/session",(HttpContext ctx)=>adminSessions.Restore(ctx));
admin.MapPost("/session",(HttpContext ctx)=>adminSessions.Login(ctx,Bearer(ctx)));
admin.MapDelete("/session",(HttpContext ctx)=>adminSessions.Logout(ctx,Bearer(ctx)));
app.MapPost("/api/v1/auth/session",(HttpContext ctx,AdminAccounts.Credentials req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!accounts.AllowAttempt(ctx))return Results.StatusCode(429);
    var account=accounts.Authenticate(req);
    if(account==null)return Results.Unauthorized();
    events.Audit("admin account login actor="+account.Id);
    return adminSessions.LoginAccount(ctx,account);
});
admin.MapGet("/accounts",()=>accounts.List());
admin.MapGet("/accounts/me",(HttpContext ctx)=>{
    var id=adminSessions.Find(ctx,Bearer(ctx))?.AccountId;
    var a=id==null?null:accounts.FindActive(id);
    return a==null?Results.Ok(new{personal=false,owner=false}):Results.Ok(new{personal=true,owner=initialization.IsOwner(a.Id),a.Id,a.Login,a.Name,a.TelegramId,role="admin"});
});
admin.MapGet("/accounts/me/events",(HttpContext ctx)=>{
    var id=adminSessions.Find(ctx,Bearer(ctx))?.AccountId;
    if(id==null)return Results.Unauthorized();
    return Results.Ok(events.View("server",2000).Where(x=>x.Code.EndsWith("actor="+id,StringComparison.Ordinal)).Take(100).ToArray());
});
admin.MapPost("/accounts/me/password",(HttpContext ctx,AdminAccounts.PasswordChange req)=>{
    var id=adminSessions.Find(ctx,Bearer(ctx))?.AccountId;
    if(id==null||!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!accounts.AllowAttempt(ctx))return Results.StatusCode(429);
    if(!accounts.ChangePassword(id,req))return Results.BadRequest(new{error="Проверьте текущий пароль и новый пароль (12–128 символов)."});
    adminSessions.RevokeAccount(id);
    return Results.NoContent();
});
admin.MapPost("/accounts/{id}/reset-password",(HttpContext ctx,string id,AdminAccounts.PasswordReset req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!CanManageStaff(ctx)||initialization.IsOwner(id))return Results.StatusCode(403);
    if(!accounts.AllowAttempt(ctx))return Results.StatusCode(429);
    if(!accounts.ResetPassword(id,req))return Results.BadRequest(new{error="Проверьте аккаунт, подтверждение и новый пароль (12–128 символов)."});
    var actor=adminSessions.Find(ctx,Bearer(ctx))?.AccountId??"server-key";
    adminSessions.RevokeAccount(id);
    events.Audit("admin password reset target="+id+" actor="+actor);
    return Results.NoContent();
});
admin.MapDelete("/accounts/{id}",(HttpContext ctx,string id)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!CanManageStaff(ctx)||initialization.IsOwner(id))return Results.StatusCode(403);
    if(!accounts.SetEnabled(id,false))return Results.NotFound();
    adminSessions.RevokeAccount(id);
    return Results.NoContent();
});
admin.MapPost("/accounts/{id}/enable",(HttpContext ctx,string id)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!CanManageStaff(ctx)||initialization.IsOwner(id))return Results.StatusCode(403);
    return accounts.SetEnabled(id,true)?Results.NoContent():Results.NotFound();
});
admin.MapPost("/accounts",(HttpContext ctx,AdminAccounts.Credentials req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!CanManageStaff(ctx))return Results.StatusCode(403);
    // The legacy endpoint cannot create an unlinked active account on an initialized server.
    if(initialization.RequiresManagedStaff)return Results.Conflict(new{error="Создание сотрудника требует подтверждённого Telegram-приглашения."});
    if(!accounts.AllowAttempt(ctx))return Results.StatusCode(429);
    var account=accounts.Create(req);
    if(account==null)return Results.BadRequest(new{error="Проверьте имя, уникальный логин (3–48 латинских символов), пароль от 12 символов."});
    return Results.Ok(new{account.Id,account.Login,account.Name,role="admin"});
});
bootstrap.Map(app,admin);
admin.MapGet("/network-setup",(HttpContext ctx,Microsoft.AspNetCore.Hosting.Server.IServer server)=>Results.Ok(SetupNetwork.Read(ctx,server,advertisedOrigin)));
var clubStorage=new ClubStorage(dataDir,app.Services.GetRequiredService<IDataProtectionProvider>(),dependencyDiagnostics);
assets.Nas=clubStorage;assets.Audit=events.Audit;
ClubStorage.Map(admin,clubStorage,operations,store,discovery);
var powerControl=new PowerControl(database,app.Logger);
admin.MapGet("/agents/{id}/power-control",async Task<IResult>(HttpContext ctx,string id)=>{
    var station=store.Views().FirstOrDefault(a=>a.Id==id);return station==null?Results.NotFound():Results.Ok(await powerControl.Read(station,ctx.RequestAborted));
});
admin.MapPost("/agents/{id}/power-control",async Task<IResult>(HttpContext ctx,string id,PowerControl.Request req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!store.Exists(id))return Results.NotFound();
    return await powerControl.Execute(id,req,"admin-api",adminSessions.Find(ctx,Bearer(ctx))?.AccountId??"server-key",ctx.RequestAborted);
});
var telegram=new TelegramClub(dataDir,app.Services.GetRequiredService<IDataProtectionProvider>(),accounts);
var initializationEndpoints=new InitializationEndpoints(initialization,initializationSessions,store,initializationOwner,accounts,initializationTelegram,telegram,clubStorage,initializationTls);
initializationEndpoints.Map(app);
workerDiagnostics.Register(app.Lifetime,"initialization-console",async ct=>{
    if(initializationGate.Damaged){Console.Error.WriteLine("Повреждена квитанция инициализации. Требуется локальное восстановление и перезапуск.");await Task.Delay(Timeout.Infinite,ct);return;}
    if(initializationGate.Ready){await Task.Delay(Timeout.Infinite,ct);return;}
    var addresses=app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()?.Addresses;
    var local=addresses?.Select(a=>Uri.TryCreate(a,UriKind.Absolute,out var u)?u:null).Where(u=>u!=null&&u.IsLoopback&&u.Scheme=="http").FirstOrDefault();
    if(local==null){Console.Error.WriteLine("Нет локального HTTP listener для мастера. Запустите F5 Server с обычной настройкой LAN HTTPS.");await Task.Delay(Timeout.Infinite,ct);return;}
    await InitializationConsole.Run(initializationGate,initializationEndpoints,local,ct);
    await Task.Delay(Timeout.Infinite,ct);
});
TelegramClub.Map(admin,app,telegram,store,software,vendorCatalog,hardware,events,releases,live,traffic,trafficLimits,guestTickets,guestLanRooms,initialization,CanManageStaff);
// Invitations use only a current personal owner session, not a server key or local station PIN.
string? StaffActor(HttpContext ctx)=>adminSessions.Find(ctx,Bearer(ctx))?.AccountId;
bool StaffOwner(HttpContext ctx)=>initialization.IsOwner(StaffActor(ctx));
admin.MapGet("/accounts/invitations",(HttpContext ctx)=>{
    if(!StaffOwner(ctx))return Results.StatusCode(403);
    return Results.Ok(staffInvitations.List(StaffActor(ctx),telegram.StaffBotId())??[]);
});
admin.MapPost("/accounts/invitations",async Task<IResult>(HttpContext ctx,StaffInvitations.Request req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!StaffOwner(ctx))return Results.StatusCode(403);
    if(telegram.StaffBotId()==0)return Results.Conflict(new{error="Сначала подключите Telegram-бота клуба."});
    if(!accounts.AllowAttempt(ctx))return Results.StatusCode(429);
    var result=await telegram.BeginStaffInvitation(staffInvitations,()=>StaffActor(ctx),req,ctx.RequestAborted);
    if(result==null)return Results.Conflict(new{error="Проверьте логин, имя, пароль, Telegram ID или @username, активного бота и существующие приглашения."});
    return Results.Ok(result);
});
admin.MapPost("/accounts/invitations/{id}/confirm",async Task<IResult>(HttpContext ctx,string id,StaffInvitationConfirmation req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!StaffOwner(ctx))return Results.StatusCode(403);
    if(!req.Confirm)return Results.BadRequest();
    var account=await telegram.ConfirmStaffInvitation(staffInvitations,()=>StaffActor(ctx),id,req.UserId,ctx.RequestAborted);
    if(account==null)return Results.Conflict(new{error="Подтверждённое приглашение отсутствует или истекло."});
    return Results.Ok(new{account.Id,account.Login,account.Name,account.TelegramId,role="admin"});
});
admin.MapDelete("/accounts/invitations/{id}",(HttpContext ctx,string id)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!StaffOwner(ctx))return Results.StatusCode(403);
    return staffInvitations.Cancel(StaffActor(ctx),id)?Results.NoContent():Results.NotFound();
});
admin.MapPost("/accounts/{id}/unlink-telegram",async Task<IResult>(HttpContext ctx,string id)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!CanManageStaff(ctx)||initialization.RequiresManagedStaff)return Results.StatusCode(403);
    return await telegram.UnlinkAccount(id,adminSessions,ctx.RequestAborted);
});
RegisterOperational("telegram-health", ct => telegram.DeliverHealthAlerts(store,hardware,database,events,ct));
RegisterOperational("telegram-guest", ct => telegram.DeliverGuestAlerts(store,database,events,ct));
RegisterOperational("telegram-equipment", ct => telegram.DeliverEquipmentAlerts(store,database,events,ct));
RegisterOperational("telegram-notices", ct => telegram.DeliverNotices(store,events,ct));
workerDiagnostics.Register(app.Lifetime, "telegram-local-polling", ct => telegram.PollLocalBot(store,ct,initializationTelegram,()=>initializationGate.Ready,()=>initializationGate.Damaged,staffInvitations,powerControl));
admin.MapGet("/operations",(string? status,int? limit)=>{try{return Results.Ok(operations.List(status,limit??100));}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}});
admin.MapGet("/operations/{id}",(string id)=>operations.Get(id) is {} state?Results.Ok(state):Results.NotFound());
admin.MapGet("/events",(int? limit)=>Results.Ok(events.View("server",limit??200)));
admin.MapGet("/agents/{id}/events",(string id,int? limit)=>store.Exists(id)?Results.Ok(events.View(id,limit??200)):Results.NotFound());
admin.MapGet("/releases", () => new { versions=releases.List(), targets=releases.Views() });
admin.MapPost("/releases/assign", (ReleaseAssignment req) => {
    if(!Releases.ValidVersion(req.Version)||req.AgentIds is null||req.AgentIds.Length is <1 or >100||req.AgentIds.Any(id=>!Guid.TryParseExact(id,"N",out _)))return Results.BadRequest();
    var ids=req.AgentIds.Distinct().ToArray();var known=store.Views();if(ids.Any(id=>!known.Any(a=>a.Id==id)))return Results.BadRequest(new {error="Неизвестный ПК"});
    if(ids.Any(id=>{var current=known.First(a=>a.Id==id).ServiceVersion;return !Version.TryParse(current,out var cv)||((cv>=new Version(0,9,5))!=(Version.Parse(req.Version)>=new Version(0,9,5)));}))return Results.Conflict(new {error="Переход между старым и объединённым комплектом требует отдельной миграции."});
    try{releases.Assign(req.Version,ids);return Results.NoContent();}catch(InvalidDataException e){return Results.Conflict(new {error=e.Message});}
});
admin.MapPost("/releases/repair/{id}",async Task<IResult>(string id,ReleaseRepairRequest req,HttpContext ctx)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!req.Confirm||!req.AcceptOriginalRollback||!Guid.TryParseExact(id,"N",out _)||!Releases.ValidVersion(req.Version))return Results.BadRequest();
    BootstrapDefaults? Eligible(){
        var station=store.Views().FirstOrDefault(a=>a.Id==id);var policy=bootstrap.ReleaseDefaults();
        return station!=null&&policy!=null&&station.Club.Equals(policy.Club,StringComparison.OrdinalIgnoreCase)&&
            Releases.RepairAdmission(req.Version,station.Online,station.ServiceOnline,station.Snapshot?.AgentVersion,station.ServiceVersion,req.AllowOffline)&&
            !store.PcBusy(id)?policy:null;
    }
    var policy=Eligible();
    if(policy==null)return Results.Conflict(new{error="Требуется зарегистрированная станция без активных заданий, известная версия Service, согласованная версия Agent и явное подтверждение офлайн-режима при недоступности компонентов."});
    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);timeout.CancelAfter(TimeSpan.FromSeconds(30));
    try{
        if(await Task.Run(()=>releases.ReadExecutableReference(req.Version,policy.ReleasePublicKey,timeout.Token),timeout.Token)==null||
           Eligible()!=policy)return Results.Conflict(new{error="Подписанный выпуск или состояние станции не подтверждены."});
        ctx.RequestAborted.ThrowIfCancellationRequested();
        return Results.Ok(releases.AssignRepair(id,req.Version));
    }catch(OperationCanceledException) when(!ctx.RequestAborted.IsCancellationRequested){return Results.Conflict(new{error="Истекло время проверки выпуска."});}
    catch(InvalidDataException e){return Results.Conflict(new{error=e.Message});}
});
admin.MapDelete("/releases/targets/{id}", (string id)=>releases.Cancel(id)?Results.NoContent():Results.Conflict());
admin.MapGet("/assets", () => assets.Stats());
admin.MapGet("/scenarios", () => assets.List());
admin.MapGet("/guest-scenarios",()=>Results.Ok(new{revision=GuestScenarioCatalog.Revision,maxSteps=GuestScenarioCatalog.MaxSteps,maxNodes=GuestScenarioCatalog.MaxNodes,maxDepth=GuestScenarioCatalog.MaxDepth,maxCandidates=GuestScenarioCatalog.MaxCandidates,guestConfirmationRequired=true,source="built-in",dialogs=GuestScenarioCatalog.List()}));
admin.MapPost("/scenarios", (RecordedScenario req) => {try{assets.Publish(req);return Results.NoContent();}catch(InvalidDataException e){return Results.BadRequest(new {error=e.Message});}});
admin.MapDelete("/scenarios/{kind}/{sha}", (string kind,string sha) => {try{return assets.Delete(kind,sha)?Results.NoContent():Results.NotFound();}catch(InvalidDataException){return Results.BadRequest();}});
var stationGroups=new StationGroups(database);
var clubMap=new ClubMap(database);
var websitePolicies=new WebsitePolicies(database);
HashSet<string> WebsiteIds()=>store.Views().Select(a=>a.Id).ToHashSet(StringComparer.Ordinal);
admin.MapGet("/website-rules",()=>Results.Ok(websitePolicies.Read(WebsiteIds())));
admin.MapGet("/website-rules/status",()=>Results.Ok(websitePolicies.Status(store.Views())));
admin.MapPost("/website-rules",(WebsiteUpdate req)=>{try{store.RequireClub();}catch(InvalidDataException e){return Results.Conflict(new{error=e.Message});}var ids=WebsiteIds();if(!req.Confirm||!WebsitePolicies.Valid(req.Categories,ids))return Results.BadRequest(new{error="Проверьте домены, названия, назначение и лимит 200 доменов на ПК."});var next=websitePolicies.Replace(req,ids);if(next==null)return Results.Conflict(new{error="Правила изменены другим администратором. Обновите список."});events.Audit("website rules changed");return Results.Ok(next);});
Dictionary<string,string> GroupClubs()=>store.Views().ToDictionary(a=>a.Id,a=>a.Club,StringComparer.Ordinal);
admin.MapGet("/club-map",()=>Results.Ok(clubMap.Read(store.Views())));
admin.MapGet("/club-map/live",()=>Results.Ok(clubMap.Live(hardware.WithHealth(store.Views()),DateTimeOffset.UtcNow)));
admin.MapPost("/club-map",(ClubMap.Update req)=>{
    try{store.RequireClub();}catch(InvalidDataException e){return Results.Conflict(new{error=e.Message});}
    var ids=store.Views().Select(a=>a.Id).ToHashSet(StringComparer.Ordinal);
    if(!req.Confirm||req.Revision<0||!ClubMap.Valid(req.Seats,req.Zones,ids))return Results.BadRequest(new{error="Проверьте границы, уникальность мест, названия зон и зарегистрированные ПК."});
    var result=clubMap.Replace(req,ids);
    if(result==null)return Results.Conflict(new{error="Планировка или состав ПК изменились. Обновите карту."});
    events.Audit("club map changed");return Results.Ok(result);
});
admin.MapGet("/station-groups",()=>Results.Ok(stationGroups.Read(GroupClubs())));
admin.MapPost("/station-groups",(StationGroupUpdate req)=>{
    try{store.RequireClub();}catch(InvalidDataException e){return Results.Conflict(new{error=e.Message});}
    var clubs=GroupClubs();
    if(!req.Confirm||req.Revision<0||!StationGroups.Valid(req.Groups,clubs))return Results.BadRequest(new{error="Проверьте название, клуб, тарифную зону и уникальный состав групп (1–100 ПК)."});
    var next=stationGroups.Replace(req.Revision,req.Groups,clubs);if(next==null)return Results.Conflict(new{error="Группы изменены другим администратором. Обновите список."});
    events.Audit("station groups changed");return Results.Ok(next);
});
admin.MapGet("/server-club",()=>Results.Ok(store.ClubState()));
admin.MapPost("/server-club",(ServerClubRequest req)=>{if(!req.Confirm)return Results.BadRequest(new{error="Подтвердите выбор клуба."});try{var state=store.ConfigureClub(req.Name);events.Audit("server club configured");return Results.Ok(state);}catch(InvalidDataException e){return Results.Conflict(new{error=e.Message});}});
admin.MapGet("/agents", () => hardware.WithHealth(store.Views()));
TelemetryEndpoints.MapNetwork(admin, store, analytics, traffic, trafficLimits, events);
admin.MapGet("/lan", () => discovery.View());
admin.MapPost("/lan/scan",()=>discovery.RequestScan()?Results.Accepted():Results.Conflict(new{error="Обнаружение LAN отключено на сервере."}));
admin.MapPost("/lan/approvals/batch",(ApproveHostBatch req)=>{try{if(req.Hosts==null||req.Hosts.Any(h=>h==null))return Results.BadRequest();return Results.Ok(discovery.ApproveBatch(req with{Hosts=req.Hosts.Select(h=>h with{Club=store.RequireClub(h.Club)}).ToArray()}));}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}});
var deploymentGate=new SemaphoreSlim(1,1);
RemoteDeployment.Map(admin,new RemoteDeployment(dataDir,discovery,store,operations,events,bootstrap,deploymentGate,database));
new DeploymentPreflight(discovery,bootstrap,dataDir,deploymentGate).Map(admin);
new DeploymentAcceptance(store,releases).Map(admin);
admin.MapPost("/lan/approvals", (ApproveHost req) => {try{return Results.Ok(discovery.Approve(req with{Club=store.RequireClub(req.Club)}));}catch(InvalidDataException e){return Results.BadRequest(new {error=e.Message});}});
admin.MapDelete("/lan/approvals/{id}", (string id)=>discovery.Revoke(id)?Results.NoContent():Results.NotFound());
admin.MapPost("/agents/{id}/process-view", (string id,LeaseRequest req)=>{if(!store.Exists(id))return Results.NotFound();try{return Results.Ok(live.Renew(id,req.LeaseId));}catch(InvalidDataException e){return Results.Conflict(new {error=e.Message});}});
admin.MapPost("/agents/{id}/process-view/stop", (string id,LeaseRequest req)=>{live.Stop(id,req.LeaseId);return Results.NoContent();});
admin.MapPost("/agents/{id}/process-view/close", (string id,CloseRequest req)=>{if(!store.Exists(id))return Results.NotFound();try{live.Close(id,req);return Results.NoContent();}catch(InvalidDataException e){return Results.Conflict(new {error=e.Message});}});
TelemetryEndpoints.MapInventory(admin, store, software, vendorCatalog, hardware);
admin.MapGet("/agents/{id}/ssh-candidate",(string id)=>store.Exists(id)?Results.Ok(StationSshTrust.View(database,id)):Results.NotFound());
admin.MapPost("/agents/{id}/ssh-candidate/check",async Task<IResult>(string id,SshCandidateCheckRequest req,HttpContext ctx)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!req.Confirm)return Results.BadRequest(new{error="Подтвердите проверку SSH выбранного ПК."});
    if(store.Views().FirstOrDefault(a=>a.Id==id) is not {} a)return Results.NotFound();
    var policy=bootstrap.RemoteDefaults();
    if(!a.ServiceOnline||policy==null||!a.Club.Equals(policy.Club,StringComparison.OrdinalIgnoreCase))return Results.Conflict(new{error="Нужна онлайн-служба и действующая политика SSH клуба."});
    return await StationSshTrust.Check(database,dataDir,id,policy.Ssh,ctx.RequestAborted);
});
admin.MapPost("/agents/{id}/ssh-candidate/recover",async Task<IResult>(string id,StationSshTrust.RecoveryRequest req,HttpContext ctx)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!req.Confirm||string.IsNullOrEmpty(req.PreviousFingerprint)||string.IsNullOrEmpty(req.NewFingerprint))return Results.BadRequest(new{error="Подтвердите оба отпечатка и дату наблюдения."});
    if(!store.Exists(id))return Results.NotFound();
    SshProfile? CurrentPolicy(){
        var station=store.Views().FirstOrDefault(a=>a.Id==id);var policy=bootstrap.RemoteDefaults();
        return station!=null&&station.ServiceOnline&&policy!=null&&station.Club.Equals(policy.Club,StringComparison.OrdinalIgnoreCase)?policy.Ssh:null;
    }
    var actor=adminSessions.Find(ctx,Bearer(ctx))?.AccountId??"server-key";
    return await StationSshTrust.Recover(database,dataDir,id,req,CurrentPolicy,actor,ctx.RequestAborted);
});
admin.MapPost("/agents/{id}/ssh-candidate/diagnose",async Task<IResult>(string id,StationSshTrust.DiagnosticRequest req,HttpContext ctx)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!store.Exists(id))return Results.NotFound();
    SshProfile? CurrentPolicy(){
        var station=store.Views().FirstOrDefault(a=>a.Id==id);var policy=bootstrap.RemoteDefaults();
        return station!=null&&station.ServiceOnline&&policy!=null&&station.Club.Equals(policy.Club,StringComparison.OrdinalIgnoreCase)?policy.Ssh:null;
    }
    StationSshTrust.ReleaseContext? ReferenceContext(){
        var station=store.Views().FirstOrDefault(a=>a.Id==id);var policy=bootstrap.RemoteDefaults();
        if(station==null||!station.ServiceOnline||policy==null||!station.Club.Equals(policy.Club,StringComparison.OrdinalIgnoreCase))return null;
        return new(station.Online?station.Snapshot?.AgentVersion:null,station.ServiceVersion,policy.ReleasePublicKey);
    }
    return await StationSshTrust.Diagnose(database,dataDir,id,req,CurrentPolicy,releases,ReferenceContext,ctx.RequestAborted);
});
new PeripheralAssets(database).Map(admin,store);
var peripheralPresence=new PeripheralPresenceStore(database);
admin.MapGet("/peripheral-incidents",(string? id,int? days,int? limit,int? offset)=>{
    if(offset<0)return Results.BadRequest();
    var stations=store.Views();
    if(id!=null&&!stations.Any(a=>a.Id==id))return Results.NotFound();
    return Results.Ok(PeripheralFaults.Read(database,id==null?stations:stations.Where(a=>a.Id==id).ToArray(),days??7,limit??50,offset??0,DateTimeOffset.UtcNow));
});
var audioStatus=new AudioStatusStore(database);
admin.MapGet("/agents/{id}/audio-status",(string id)=>store.Exists(id)?Results.Ok(audioStatus.View(id,DateTimeOffset.UtcNow)):Results.NotFound());
admin.MapPost("/agents/{id}/audio-status",(HttpContext ctx,string id,AudioStatusRequest req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!req.Confirmed)return Results.BadRequest();
    return audioStatus.Configure(id,req)?Results.NoContent():Results.NotFound();
});
admin.MapGet("/agents/{id}/peripheral-presence",(string id)=>store.Exists(id)?Results.Ok(peripheralPresence.View(id,DateTimeOffset.UtcNow)):Results.NotFound());
var smartShellIntegration=new SmartShellIntegration();
var smartShellSessions=new SmartShellSessionHistory(database,store,smartShellIntegration,app.Logger);
RegisterOperational("smartshell-sessions",smartShellSessions.Run);
admin.MapGet("/integrations/smartshell",async (HttpContext ctx)=>await smartShellIntegration.Probe(ctx.RequestAborted,smartShellSessions.View));
admin.MapPost("/agents", (RegisterAgent req) => {
    if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Length > 80) return Results.BadRequest(new { error = "Укажите название ПК (до 80 символов)." });
    try{return Results.Ok(store.Create(req));}catch(InvalidDataException e){return Results.Conflict(new{error=e.Message});}
});
admin.MapPost("/deployment/enroll", (EnrollmentRow[] rows) => {
    if(rows is null || rows.Length is <1 or >100 || rows.Any(r=>r is null || r.Machine is null || !System.Text.RegularExpressions.Regex.IsMatch(r.Machine,@"\A[a-zA-Z0-9][a-zA-Z0-9-]{0,14}\z") || string.IsNullOrWhiteSpace(r.Name) || r.Name.Length>80) || rows.Select(r=>r.Machine).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=rows.Length) return Results.BadRequest(new {error="Некорректные или повторяющиеся имена Windows, ПК или клуба (1–100)."});
    try{return Results.Ok(store.CreateBatch(rows));}catch(InvalidDataException e){return Results.Conflict(new {error=e.Message});}
});
admin.MapPost("/agents/{id}/jobs/{kind}", (string id, string kind) => {
    if (kind is not ("inventory" or "device-test" or "agent-fullscreen")) return Results.BadRequest(new { error = "Неизвестный тип задачи" });
    return store.Queue(id, kind) switch { null => Results.NotFound(), { State: "busy" } => Results.Conflict(new { error = "У агента уже есть активная задача" }), { State: "offline" } => Results.Conflict(new { error = "Агент не в сети: запустите приложение в пользовательском сеансе." }), { State: "old-agent" } => Results.Conflict(new { error = "Требуется совместимая версия агента (полноэкранный режим: 0.9.2+)." }), var j => Results.Ok(j) };
});
admin.MapGet("/agents/{id}/rgb-profiles",(string id)=>{
    var club=store.ClubOf(id);return club==null?Results.NotFound():Results.Ok(rgbProfiles.Read(club));
});
admin.MapPost("/agents/{id}/rgb-profiles",(string id,ClubRgbProfileUpdate req)=>{
    if(!req.Confirm||!ClubRgbProfiles.Valid(req.Profiles)||req.Revision<0)return Results.BadRequest();
    var club=store.ClubOf(id);if(club==null)return Results.NotFound();
    var updated=rgbProfiles.Replace(club,req.Revision,req.Profiles);
    return updated==null?Results.Conflict(new{error="Профили изменены другим администратором; обновите список"}):Results.Ok(updated);
});
admin.MapPost("/agents/{id}/open-rgb",(string id,OpenRgbRequest req)=>{
    if(!req.Confirm||!OpenRgbCommand.ValidTarget(req.Target)||!OpenRgbCommand.ValidColor(req.Color))return Results.BadRequest();
    return store.Queue(id,OpenRgbCommand.Kind,req.Target+":"+req.Color) switch {null=>Results.NotFound(),{State:"busy"}=>Results.Conflict(new {error="ПК занят"}),{State:"offline"}=>Results.Conflict(new {error="Агент не в сети"}),{State:"old-agent"}=>Results.Conflict(new {error="Устройство, Direct Mode, PIN или локальное разрешение RGB не подтверждены"}),var j=>Results.Ok(j)};
});
admin.MapPost("/agents/{id}/signal-rgb",(string id,SignalRgbRequest req)=>{
    var kind=req.Mode switch{"on"=>"rgb-signal-on","off"=>"rgb-signal-off","brightness"=>"rgb-signal-brightness",_=>""};
    var value=req.Brightness?.ToString(System.Globalization.CultureInfo.InvariantCulture);
    if(!req.Confirm||!MaintenanceJobs.SignalRgb(kind)||!MaintenanceJobs.Valid(kind,value))return Results.BadRequest();
    return store.Queue(id,kind,value) switch {null=>Results.NotFound(),{State:"busy"}=>Results.Conflict(new {error="ПК занят"}),{State:"offline"}=>Results.Conflict(new {error="Агент не в сети"}),{State:"old-agent"}=>Results.Conflict(new {error="Требуется новый агент, PIN и локальное разрешение RGB"}),var j=>Results.Ok(j)};
});
GameUpdatePlanner.Plan? CalculateGamePlan(GameUpdatePlanner.Request req){
    var all=store.Views();
    var selected=all.Where(a=>req.AgentIds.Contains(a.Id,StringComparer.Ordinal)).ToArray();
    if(selected.Length!=req.AgentIds.Length)return null;
    if(selected.Select(a=>a.Club).Distinct(StringComparer.Ordinal).Count()!=1)return null;
    var now=DateTimeOffset.UtcNow;
    var inputs=selected.Select(a=>{
        var policy=compatibilityPolicy.Read(a.Id);
        return new GameUpdatePlanner.Input(a.Id,a.Name,a.Club,a.Online,a.ServiceOnline,store.PcBusy(a.Id),store.GameReviewPending(a.Id),policy.Policy.Mode,policy.Maintenance?.Until,analytics.GameActivity(a.Id,now),software.ReadSample(a.Id),releases.Target(a.Id)?.State=="applying",hardware.ReadLatest(a.Id));
    }).ToArray();
    var measured=all.Where(a=>a.Club==selected[0].Club).Select(a=>traffic.Read(a,false)).ToArray();
    return GameUpdatePlanner.Build(req,inputs,DateTimeOffset.UtcNow,GameUpdatePlanner.Measure(measured,DateTimeOffset.UtcNow));
}
var gamePlans=new GameUpdateReservations(database);
string GamePlanActor(HttpContext ctx)=>adminSessions.Find(ctx,Bearer(ctx))?.AccountId??"server-key";
admin.MapPost("/game-updates/plan",(HttpContext ctx,GameUpdatePlanner.Request req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!GameUpdatePlanner.Valid(req))return Results.BadRequest(new{error="Выберите поддерживаемую игру, 1–100 уникальных ПК и допустимый бюджет загрузки."});
    var selected=store.Views().Where(a=>req.AgentIds.Contains(a.Id,StringComparer.Ordinal)).ToArray();
    if(selected.Length!=req.AgentIds.Length)return Results.NotFound();
    if(selected.Select(a=>a.Club).Distinct(StringComparer.Ordinal).Count()!=1)return Results.BadRequest(new{error="План может охватывать только один клуб."});
    var plan=CalculateGamePlan(req);return plan==null?Results.Conflict(new{error="Состав станций изменился."}):Results.Ok(plan);
});
async Task<IResult> PlanBackupIntegrity(string id,string action,HttpContext ctx){
    var saved=gamePlans.Find(id,DateTimeOffset.UtcNow);
    if(saved==null)return Results.NotFound();
    var appId=ClubStorage.GameBackupApp(saved.Request.Game);
    var reference=saved.Plan.Stations.SingleOrDefault(x=>x.Id==saved.Request.ReferenceStationId);
    if(appId==null||reference?.ProductId!=appId||!GameManifestIdentity.SteamNumber(saved.Plan.ReferenceBuild)||reference.BuildVersion!=saved.Plan.ReferenceBuild)
        return Results.Conflict(new{error="Для описи требуется эталонная сборка поддерживаемой игры Steam."});
    try{
        var club=store.RequireClub(saved.Club);
        if(action=="capture"){
            var current=store.Views().FirstOrDefault(x=>x.Id==reference.Id);
            var evidence=current==null?null:GameDiagnostics.VersionEvidence(saved.Request.Game,software.ReadSample(reference.Id),DateTimeOffset.UtcNow);
            if(current==null||!current.Online||!current.ServiceOnline||current.Club!=saved.Club||evidence?.ProductId!=appId||evidence.BuildVersion!=saved.Plan.ReferenceBuild)
                return Results.Conflict(new{error="Эталон недоступен или его сборка изменилась."});
        }
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        limit.CancelAfter(action=="status"?TimeSpan.FromSeconds(10):TimeSpan.FromMinutes(15));
        return Results.Ok(await clubStorage.GameBackupIntegrity(club,saved.Request.Game,saved.Plan.ReferenceBuild!,action,limit.Token));
    }catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
    catch(UnauthorizedAccessException){return Results.StatusCode(403);}
    catch(OperationCanceledException){return Results.StatusCode(503);}
    catch(Exception e) when(e is IOException or System.ComponentModel.Win32Exception or System.Security.Cryptography.CryptographicException){
        return Results.Json(new{error="Не удалось прочитать NAS или сохранить опись; проверка не завершена."},statusCode:503);
    }
}
admin.MapGet("/game-updates/plans/{id}/backup/integrity",(string id,HttpContext ctx)=>PlanBackupIntegrity(id,"status",ctx));
admin.MapPost("/game-updates/plans/{id}/backup/integrity/{action}",(string id,string action,GameRecoveryRequest req,HttpContext ctx)=>{
    if(!AdminSessions.SameOrigin(ctx))return Task.FromResult<IResult>(Results.Unauthorized());
    if(!req.Confirm||action is not ("capture" or "verify"))return Task.FromResult<IResult>(Results.BadRequest(new{error="Подтвердите создание описи или проверку."}));
    return PlanBackupIntegrity(id,action,ctx);
});
async Task<IResult> PlanBackup(string id,bool prepare,HttpContext ctx){
    var saved=gamePlans.Find(id,DateTimeOffset.UtcNow);
    if(saved==null)return Results.NotFound();
    var appId=ClubStorage.GameBackupApp(saved.Request.Game);
    var reference=saved.Plan.Stations.SingleOrDefault(x=>x.Id==saved.Request.ReferenceStationId);
    if(appId==null||reference?.ProductId!=appId||!GameManifestIdentity.SteamNumber(saved.Plan.ReferenceBuild)||reference.BuildVersion!=saved.Plan.ReferenceBuild)
        return Results.Conflict(new{error="Для NAS нужна сохранённая эталонная сборка поддерживаемой игры Steam."});
    if(prepare){
        var current=store.Views().FirstOrDefault(x=>x.Id==reference.Id);
        var evidence=current==null?null:GameDiagnostics.VersionEvidence(saved.Request.Game,software.ReadSample(reference.Id),DateTimeOffset.UtcNow);
        if(current==null||!current.Online||!current.ServiceOnline||current.Club!=saved.Club||evidence?.ProductId!=appId||evidence.BuildVersion!=saved.Plan.ReferenceBuild)
            return Results.Conflict(new{error="Эталон недоступен или его сборка изменилась. Пересчитайте план."});
    }
    try{
        var club=store.RequireClub(saved.Club);
        if(clubStorage.Revision(club)==null)return Results.Conflict(new{error="NAS клуба не настроен."});
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        return Results.Ok(await clubStorage.GameBackup(club,saved.Request.Game,saved.Plan.ReferenceBuild!,prepare,limit.Token));
    }catch(InvalidDataException){return Results.BadRequest(new{error="Каталог или настройка SMB не соответствует требованиям."});}
    catch(UnauthorizedAccessException){return Results.StatusCode(403);}
    catch(OperationCanceledException){return Results.StatusCode(503);}
    catch(Exception e) when(e is IOException or System.ComponentModel.Win32Exception or System.Security.Cryptography.CryptographicException){
        return Results.Json(new{error="NAS недоступен; проверьте настройки хранилища и права."},statusCode:503);
    }
}
admin.MapGet("/game-updates/plans/{id}/backup",(string id,HttpContext ctx)=>PlanBackup(id,false,ctx));
admin.MapPost("/game-updates/plans/{id}/backup",(string id,GameRecoveryRequest req,HttpContext ctx)=>{
    if(!AdminSessions.SameOrigin(ctx))return Task.FromResult<IResult>(Results.Unauthorized());
    if(!req.Confirm)return Task.FromResult<IResult>(Results.BadRequest(new{error="Подтвердите создание каталога NAS."}));
    return PlanBackup(id,true,ctx);
});
admin.MapGet("/game-updates/plans",()=>Results.Ok(gamePlans.Read(DateTimeOffset.UtcNow)));
admin.MapPost("/game-updates/plans",(HttpContext ctx,GameUpdateReservations.SaveRequest req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!req.Confirm||!GameUpdatePlanner.Valid(req.Request))return Results.BadRequest(new{error="Подтвердите параметры плана."});
    var plan=CalculateGamePlan(req.Request);
    if(plan==null)return Results.Conflict(new{error="Состав станций изменился или охватывает несколько клубов."});
    var saved=gamePlans.Save(req.Request,plan,GamePlanActor(ctx),DateTimeOffset.UtcNow);
    return saved==null?Results.Conflict(new{error="Нет кандидатов или достигнут предел 50 планов."}):Results.Ok(saved);
});
admin.MapPost("/game-updates/plans/{id}/reserve",(HttpContext ctx,string id,GameUpdateReservations.ClaimRequest req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!req.Confirm||req.Wave<1)return Results.BadRequest();
    var saved=gamePlans.Find(id,DateTimeOffset.UtcNow);if(saved==null)return Results.NotFound();
    var plan=CalculateGamePlan(saved.Request);if(plan==null)return Results.Conflict(new{error="Состав станций изменился."});
    var reserved=gamePlans.Claim(id,req.Wave,plan,GamePlanActor(ctx),DateTimeOffset.UtcNow);
    return reserved==null?Results.Conflict(new{error="Волна изменилась, потеряла допуск или в клубе уже есть резерв."}):Results.Ok(reserved);
});
admin.MapPost("/game-updates/plans/{id}/start",(HttpContext ctx,string id,GameUpdateReservations.StartRequest req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!req.Confirm||!Guid.TryParseExact(req.ReservationId,"N",out _))return Results.BadRequest();
    var saved=gamePlans.Find(id,DateTimeOffset.UtcNow);if(saved==null)return Results.NotFound();
    var plan=CalculateGamePlan(saved.Request);if(plan==null)return Results.Conflict(new{error="Состав станций изменился."});
    var started=gamePlans.Start(id,req,plan,GamePlanActor(ctx),DateTimeOffset.UtcNow);
    return started==null?Results.Conflict(new{error="Требуются действующий резерв, эталон, порог диска, полный учёт нагрузки и повторный допуск."}):Results.Ok(started);
});
admin.MapPost("/game-updates/plans/{id}/scan",(HttpContext ctx,string id,GameUpdateReservations.ScanRequest req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!req.Confirm||!Guid.TryParseExact(req.RunId,"N",out _)||!Guid.TryParseExact(req.StationId,"N",out _))return Results.BadRequest();
    var saved=gamePlans.Find(id,DateTimeOffset.UtcNow);if(saved==null)return Results.NotFound();
    if(!(saved.Runs??[]).Any(r=>r.Id==req.RunId&&r.Closed==null&&r.StationIds.Contains(req.StationId)&&!r.Reviews.Any(v=>v.StationId==req.StationId)))
        return Results.Conflict(new{error="Станция не ожидает сверки активной волны."});
    var station=store.Views().FirstOrDefault(a=>a.Id==req.StationId);
    if(station==null||!station.Online||!station.ServiceOnline||station.Club!=saved.Club||releases.Target(station.Id)?.State=="applying"||GameWindow(station.Id)==null)
        return Results.Conflict(new{error="Требуются связь, действующее окно и отсутствие известной игровой активности."});
    var job=store.QueueSoftwareScan(station.Id);
    return job?.State=="queued"?Results.Ok(job):Results.Conflict(new{error="Станция занята или Service несовместим."});
});
admin.MapPost("/game-updates/plans/{id}/review",(HttpContext ctx,string id,GameUpdateReservations.ReviewRequest req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!GameUpdateReservations.ValidReview(req))return Results.BadRequest();
    var saved=gamePlans.Find(id,DateTimeOffset.UtcNow);if(saved==null)return Results.NotFound();
    if(!(saved.Runs??[]).Any(r=>r.Id==req.RunId&&r.Closed==null&&r.StationIds.Contains(req.StationId)))return Results.Conflict(new{error="Станция не входит в активную волну."});
    var station=store.Views().FirstOrDefault(a=>a.Id==req.StationId);
    var sample=station==null?null:software.ReadSample(req.StationId);
    var scan=sample?.ScanJobId is {} scanId?store.SoftwareScanJob(req.StationId,scanId):null;
    var result=gamePlans.Review(id,req,sample,station?.Club,GamePlanActor(ctx),DateTimeOffset.UtcNow,scan);
    return result==null?Results.Conflict(new{error="Итог уже зафиксирован или нет свежего подтверждения эталонной сборки после старта."}):Results.Ok(result);
});
admin.MapPost("/game-updates/plans/{id}/release",(HttpContext ctx,string id,GameUpdateReservations.ReleaseRequest req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!req.Confirm||!Guid.TryParseExact(req.ReservationId,"N",out _))return Results.BadRequest();
    return gamePlans.Release(id,req.ReservationId,DateTimeOffset.UtcNow)?Results.NoContent():Results.Conflict(new{error="Резерв истёк или изменился."});
});
admin.MapDelete("/game-updates/plans/{id}",(HttpContext ctx,string id)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    return gamePlans.Delete(id,DateTimeOffset.UtcNow)?Results.NoContent():Results.Conflict(new{error="План не найден или зарезервирован."});
});
admin.MapGet("/agents/{id}/game-maintenance",(string id)=>{
    if(!store.Exists(id))return Results.NotFound();
    var policy=compatibilityPolicy.Read(id);
    var activity=analytics.GameActivity(id,DateTimeOffset.UtcNow);
    var reviewPending=store.GameReviewPending(id);
    var ready=!reviewPending&&GameWindow(id)!=null&&!store.PcBusy(id)&&store.PcServiceOnline(id)&&store.Views().Any(a=>a.Id==id&&a.Online&&a.AdminPinReady&&a.Snapshot?.GameRecoveryReady==true);
    return Results.Ok(new{mode=policy.Policy.Mode,windowUntil=policy.Maintenance?.Until,activity,ready,reviewPending,sessionState=policy.SessionState});
});
admin.MapGet("/agents/{id}/game-recovery-jobs",(string id)=>store.GameRecoveryJobs(id) is {} jobs?Results.Ok(jobs):Results.NotFound());
admin.MapPost("/agents/{id}/game-recovery-jobs/{jobId}/review",(HttpContext ctx,string id,string jobId,GameRecoveryReviewRequest req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!store.Exists(id))return Results.NotFound();
    if(!GameRecoveryEvidence.Valid(req))return Results.BadRequest(new{error="Подтвердите проверку результата или остановку операции и укажите примечание (1–500 символов)."});
    var actor=adminSessions.Find(ctx,Bearer(ctx))?.AccountId??"server-key";
    var result=store.ReviewGameRecovery(id,jobId,req,actor);
    return result==null?Results.Conflict(new{error="Задание ещё не завершено, уже проверено или не принадлежит станции."}):Results.Ok(result);
});
admin.MapPost("/agents/{id}/game-recovery/{game}",(string id,string game,GameRecoveryRequest req)=>{
    var kind="game-recovery-"+game;if(!req.Confirm||GameRecovery.Guide(kind)==null)return Results.BadRequest(new {error="Требуется подтверждение и поддерживаемая игра."});
    return store.Queue(id,kind) switch {null=>Results.NotFound(),{State:"busy"}=>Results.Conflict(new {error="ПК занят"}),{State:"offline"}=>Results.Conflict(new {error="Агент не в сети"}),{State:"old-agent"}=>Results.Conflict(new {error="Требуется новый агент и настроенный PIN"}),{State:"review-required"}=>Results.Conflict(new {error="Сначала зафиксируйте фактический итог предыдущего восстановления."}),{State:"maintenance-blocked"}=>Results.Conflict(new {error="Требуется действующее окно обслуживания обычной станции и свежий отчёт без обнаруженных игр. Свободную станцию подтверждает сотрудник."}),var j=>Results.Ok(j)};
});
admin.MapPost("/agents/{id}/launcher-review/{launcher}",(string id,string launcher)=>{
    var kind="launcher-review-"+launcher;if(!LauncherReview.Valid(kind))return Results.BadRequest(new {error="Неизвестный лаунчер"});
    return store.Queue(id,kind) switch {null=>Results.NotFound(),{State:"busy"}=>Results.Conflict(new {error="ПК занят"}),{State:"offline"}=>Results.Conflict(new {error="Агент не в сети"}),{State:"old-agent"}=>Results.Conflict(new {error="Требуется агент 0.7.4+ (серии 0.7–0.8)"}),var j=>Results.Ok(j)};
});
admin.MapPost("/agents/{id}/software-review/{component}",(string id,string component)=>{
    var kind="software-review-"+component;if(!LauncherReview.Valid(kind))return Results.BadRequest(new {error="Неизвестный компонент"});
    return store.Queue(id,kind) switch {null=>Results.NotFound(),{State:"busy"}=>Results.Conflict(new {error="ПК занят"}),{State:"offline"}=>Results.Conflict(new {error="Агент не в сети"}),{State:"old-agent"}=>Results.Conflict(new {error="Требуется агент 0.8.3+"}),var j=>Results.Ok(j)};
});
admin.MapGet("/club-admin-pin",()=>Results.Ok(store.ClubPinState()));
admin.MapPost("/club-admin-pin",(HttpContext ctx,ClubPinChange req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!req.Confirm||!AdminPins.Valid(req.Pin))return Results.BadRequest(new{error="Подтвердите PIN из 6–10 цифр для всех ПК клуба."});
    try{store.SetClubPin(req.Pin);events.Audit("club admin PIN rotated actor="+(adminSessions.Find(ctx,Bearer(ctx))?.AccountId??"server-key"));return Results.NoContent();}
    catch(InvalidDataException e){return Results.Conflict(new{error=e.Message});}
});
admin.MapPost("/agents/admin-pin", (HttpContext ctx,AdminPinSet req) => {
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(store.ClubPinConfigured)return Results.Conflict(new{error="Используйте единый PIN клуба."});
    if(!AdminPins.Valid(req.Pin)||req.AgentIds is not {Length:>=1 and <=100}||req.AgentIds.Any(id=>!Guid.TryParseExact(id,"N",out _)))return Results.BadRequest(new {error="Выберите 1–100 ПК и PIN из 6–10 цифр."});
    return store.SetPins(req.AgentIds,req.Pin)?Results.NoContent():Results.NotFound();
});
admin.MapPost("/agents/{id}/browser-privacy/rollback",(string id,BrowserRollbackRequest req)=>{
    if(!req.Confirm||!Guid.TryParseExact(req.BackupId,"N",out _))return Results.BadRequest();
    if(releases.Target(id)?.State=="applying")return Results.Conflict(new{error="На ПК применяется релиз F5"});
    return store.QueueBrowserRollback(id,req.BackupId) switch{null=>Results.NotFound(),{State:"busy"}=>Results.Conflict(new{error="ПК занят"}),{State:"old-service"}=>Results.Conflict(new{error="Требуется совместимая служба"}),{State:"not-ready"}=>Results.Conflict(new{error="Выберите последнюю успешную операцию приватности без последующих изменений или попыток отката"}),var j=>Results.Ok(j)};
});
admin.MapPost("/jobs/batch", (BatchJob req,HttpContext ctx) => {
    if(req.Kind==MaintenanceJobs.PreparationRecheck)return Results.BadRequest(new{error="Используйте отдельную проверку выбранной станции"});
    if(req.Kind==MaintenanceJobs.BrowserRollback)return Results.BadRequest(new{error="Используйте отдельную операцию отката"});
    if(MaintenanceJobs.SignalRgb(req.Kind))return Results.BadRequest(new {error="Используйте отдельную подтверждаемую операцию SignalRGB."});
    if (!MaintenanceJobs.Valid(req.Kind, req.Color) || req.AgentIds is null || req.AgentIds.Length is < 1 or > 100 || req.AgentIds.Any(id => !Guid.TryParseExact(id,"N",out _))) return Results.BadRequest(new { error="Некорректная команда или список ПК (1–100)." });
    if(MaintenanceJobs.Servicing(req.Kind)&&(!req.ConfirmServicing||req.AgentIds.Length!=1))return Results.BadRequest(new {error="Выберите один ПК и подтвердите окно системного обслуживания."});
    if(MaintenanceJobs.Servicing(req.Kind)&&req.AgentIds.Any(id=>releases.Target(id)?.State=="applying"))return Results.Conflict(new {error="На ПК применяется релиз F5."});
    if(MaintenanceJobs.NetworkFix(req.Kind)&&!req.ConfirmNetwork)return Results.BadRequest(new {error="Требуется явное подтверждение сетевого фикса."});
    if(MaintenanceJobs.NetworkFix(req.Kind)&&req.AgentIds.Any(id=>releases.Target(id)?.State=="applying"))return Results.Conflict(new {error="На выбранном ПК применяется релиз F5."});
    if(MaintenanceJobs.PackageStage(req.Kind)&&!req.ConfirmInstallation)return Results.BadRequest(new {error="Требуется подтверждение подготовки пакета Zapret."});
    if(req.Kind=="update-steam"&&!req.ConfirmInstallation)return Results.BadRequest(new {error="Требуется явное подтверждение обновления Steam."});
    if(req.UrgentRestart&&(!MaintenanceJobs.Restart(req.Kind)||req.AgentIds.Length!=1||string.IsNullOrWhiteSpace(req.RestartReason)||req.RestartReason.Length>200||req.RestartReason.Any(char.IsControl)))return Results.BadRequest(new {error="Срочная перезагрузка: выберите один ПК и укажите причину (1–200 символов)."});
    if(MaintenanceJobs.Restart(req.Kind)&&!req.ConfirmRestart)return Results.BadRequest(new {error="Требуется явное подтверждение перезагрузки."});
    if(MaintenanceJobs.Restart(req.Kind) && req.AgentIds.Any(id=>releases.Target(id)?.State=="applying"))return Results.Conflict(new {error="На выбранном ПК применяется релиз F5."});
    if(req.Kind=="restart-firmware"&&req.AgentIds.Length!=1)return Results.BadRequest(new {error="Для входа в UEFI выберите ровно один ПК."});
    return Results.Ok(store.Batch(req,"admin-api",adminSessions.Find(ctx,Bearer(ctx))?.AccountId??"server-key"));
});
admin.MapDelete("/agents/{id}", (string id) => {if(!store.Remove(id))return Results.NotFound();websitePolicies.Remove(id);traffic.Remove(id);compatibilityPolicy.Forget(id);return Results.NoContent();});
var agent = app.MapGroup("/api/v1/agent/{id}");
// Guest endpoints require a live account on the authenticated station. PIN, heartbeat,
// managed jobs, update traffic and administrative notices are intentionally independent.
agent.AddEndpointFilter(async (context,next)=>{
    var http=context.HttpContext;
    if(GuestAccounts.RequiresProfile(http.Request.Path.Value)&&http.Request.RouteValues["id"] is string id&&
        store.Auth(id,Bearer(http))&&guestSupport.State(id).Enabled&&guestAccounts.Current(id)==null)
        return Results.Json(new{error="Войдите в профиль гостя."},statusCode:403);
    return await next(context);
});
var stationTransfers=new StationTransfers(store,signals);stationTransfers.Map(agent,Bearer);
RegisterOperational("station-transfer-cleanup", ct => stationTransfers.Cleanup(ct));
var desktopLayouts=new DesktopLayouts(store,signals,database);desktopLayouts.Map(admin,agent,Bearer);
agent.MapPost("/admin-pin/verify",(HttpContext ctx,string id,AdminPinAttempt req)=>store.Auth(id,Bearer(ctx))?store.VerifyPin(id,req.Pin):Results.Unauthorized());
guestAccounts.Map(admin,agent,store,guestSupport,Bearer);
guestFriends.Map(agent,store,guestSupport,Bearer);
guestLanRooms.Map(admin,agent,Bearer);
new GuestGamingTransfers().Map(agent,store,guestSupport,Bearer);
var aiTuning=new AiTuning(database,hardware);
var aiDownloads=new AiDownloadSlots(database);
var modelCacheReports=new System.Collections.Concurrent.ConcurrentDictionary<string,ModelCacheReport>(StringComparer.Ordinal);
var modelCacheTransfers=new System.Collections.Concurrent.ConcurrentDictionary<string,byte>(StringComparer.Ordinal);
var modelCacheJobs=new ModelCacheJobs(database,clubStorage,app.Lifetime.ApplicationStopping);
guestSupport.Map(admin,agent,store,signals,Bearer);
var guestScenarioLibrary=new GuestScenarioLibrary(dataDir);
guestScenarioLibrary.Map(admin,agent,store,guestSupport,Bearer);
new GuestGraphLibrary(dataDir).Map(admin,agent,store,guestSupport,Bearer);
new GuestScenarioDraftStore(dataDir).Map(admin);
new GuestGraphDraftStore(dataDir).Map(admin);
new GuestFeedback(database).Map(admin,agent,store,guestSupport,stationGroups,Bearer);
guestTickets.Map(admin,agent,store,guestSupport,Bearer,accounts,hardware);
agent.MapPost("/ai-download/claim",(HttpContext ctx,string id,AiDownloadClaim req)=>{
    if(req.Profile!="enhanced")return Results.BadRequest();
    IResult result=Results.Conflict();
    if(!store.AgentWrite(id,Bearer(ctx),()=>{
        var pc=store.Views().FirstOrDefault(a=>a.Id==id);var policy=aiTuning.Policy(id,guestSupport.State(id));
        if(pc==null||!pc.Online||!pc.ServiceOnline||!policy.Enabled||!policy.AiAutoDownload||policy.AiProfile?.Key!=req.Profile||pc.Jobs.Any(j=>j.State is "queued" or "delivered")){result=Results.StatusCode(403);return;}
        var grant=aiDownloads.Claim(id,pc.Club,req.Profile,DateTimeOffset.UtcNow);
        result=grant==null?Results.Conflict(new{error="Все слоты заняты"}):Results.Ok(grant with{UseCache=clubStorage.Revision(pc.Club)!=null});
    }))return Results.Unauthorized();
    return result;
});
agent.MapPost("/ai-download/finish",(HttpContext ctx,string id,AiDownloadFinish req)=>{
    if(!Guid.TryParseExact(req.Id,"N",out _))return Results.BadRequest();
    bool removed=false;if(!store.AgentWrite(id,Bearer(ctx),()=>removed=aiDownloads.Finish(id,req.Id,DateTimeOffset.UtcNow)))return Results.Unauthorized();
    return removed?Results.NoContent():Results.NotFound();
});
admin.MapGet("/guest-support/{id}/model-cache",(string id)=>{
    var club=store.ClubOf(id);return club==null?Results.NotFound():Results.Ok(new{configured=clubStorage.Revision(club)!=null,parts=ModelCacheCatalog.Parts,report=modelCacheReports.GetValueOrDefault(club.Trim().ToUpperInvariant()),job=modelCacheJobs.View(club)});
});
admin.MapPost("/guest-support/{id}/model-cache/verify",async (HttpContext ctx,string id)=>{
    var club=store.ClubOf(id);if(club==null)return Results.NotFound();try{
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);limit.CancelAfter(TimeSpan.FromMinutes(10));
        var report=await clubStorage.VerifyModels(club,limit.Token);modelCacheReports[club.Trim().ToUpperInvariant()]=report;return Results.Ok(report);
    }catch(OperationCanceledException) when(ctx.RequestAborted.IsCancellationRequested){throw;}
    catch(Exception e){dependencyDiagnostics.Report(DependencyDiagnostics.Failure.NasVerify,e);return Results.Json(new{error="NAS недоступен или проверка не завершена"},statusCode:502);}
});
admin.MapPost("/guest-support/{id}/model-cache/fill",(string id,ModelCacheFillRequest req)=>{
    if(!req.Confirm)return Results.BadRequest();
    var club=store.ClubOf(id);if(club==null)return Results.NotFound();if(clubStorage.Revision(club)==null)return Results.Conflict(new{error="NAS клуба не настроен"});
    var job=modelCacheJobs.Start(club);
    return job==null?Results.Conflict(new{error="Уже заполняется кеш модели"}):Results.Json(job,statusCode:202);
});
admin.MapPost("/guest-support/{id}/model-cache/cancel",(string id,ModelCacheFillRequest req)=>{
    if(!req.Confirm)return Results.BadRequest();var club=store.ClubOf(id);if(club==null)return Results.NotFound();
    return modelCacheJobs.Cancel(club)?Results.Accepted():Results.Conflict(new{error="Нет активной операции этого клуба"});
});
agent.MapGet("/ai-model/{lease}/{part:int}",async (HttpContext ctx,string id,string lease,int part)=>{
    if(!store.Auth(id,Bearer(ctx))){ctx.Response.StatusCode=401;return;}
    if(!Guid.TryParseExact(lease,"N",out _)||part<0||part>AiModelFiles.LicenseIndex){ctx.Response.StatusCode=400;return;}
    var club=store.ClubOf(id);if(club==null){ctx.Response.StatusCode=404;return;}
    bool Authorized(){if(!store.Auth(id,Bearer(ctx))||!string.Equals(store.ClubOf(id),club,StringComparison.OrdinalIgnoreCase))return false;var policy=aiTuning.Policy(id,guestSupport.State(id));return policy.Enabled&&policy.AiAutoDownload&&policy.AiProfile?.Key=="enhanced"&&aiDownloads.Owns(id,club,lease,DateTimeOffset.UtcNow);}
    if(!Authorized()){ctx.Response.StatusCode=403;return;}
    if(!modelCacheTransfers.TryAdd(lease,0)){ctx.Response.StatusCode=409;return;}
    try{using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);timeout.CancelAfter(TimeSpan.FromMinutes(40));
        if(!await clubStorage.SendModel(club,part,ctx,Authorized,timeout.Token))ctx.Response.StatusCode=404;
    }catch(OperationCanceledException) when(ctx.RequestAborted.IsCancellationRequested){throw;}
    catch(Exception e){dependencyDiagnostics.Report(DependencyDiagnostics.Failure.NasStream,e);if(ctx.Response.HasStarted)ctx.Abort();else ctx.Response.StatusCode=502;}
    finally{modelCacheTransfers.TryRemove(lease,out _);}
});
admin.MapGet("/guest-support/{id}/ai-downloads",(string id)=>{
    var pc=store.Views().FirstOrDefault(a=>a.Id==id);return pc==null?Results.NotFound():Results.Ok(aiDownloads.View(pc.Club,DateTimeOffset.UtcNow));
});
admin.MapGet("/guest-support/{id}/ai-profile",(string id)=>{var pc=store.Views().FirstOrDefault(a=>a.Id==id);return pc==null?Results.NotFound():Results.Ok(aiTuning.View(pc));});
admin.MapPost("/guest-support/{id}/ai-profile",(string id,AiTuningRequest req)=>{
    var pc=store.Views().FirstOrDefault(a=>a.Id==id);if(pc==null)return Results.NotFound();if(!req.Confirm)return Results.BadRequest();
    try{var result=aiTuning.Change(pc,req);signals.Wake(id,false);return Results.Ok(result);}catch(InvalidDataException e){return Results.Conflict(new{error=e.Message});}
});
RegisterOperational("ai-profile", async ct =>
{
    using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
    do
    {
        foreach (var pc in store.Views().Where(a => a.ServiceOnline && guestSupport.State(a.Id).Enabled))
        {
            ct.ThrowIfCancellationRequested();
            try { if (aiTuning.Review(pc)) signals.Wake(pc.Id, false); }
            catch (Exception e) { workerDiagnostics.Report("ai-profile", e); }
        }
    } while (await timer.WaitForNextTickAsync(ct));
});
RegisterOperational("guest-knowledge", ct => guestSupport.Run(ct));
agent.MapPost("/events",(HttpContext ctx,string id,EventBatch batch)=>!store.Auth(id,Bearer(ctx))?Results.Unauthorized():events.Append(id,"agent",batch)?Results.NoContent():Results.BadRequest());
agent.MapPost("/heartbeat", (HttpContext ctx, string id, Heartbeat req) => {
    if (!store.Auth(id, Bearer(ctx))) return Results.Unauthorized();
    if (req.Snapshot is { } s && (s.Devices is null || s.Devices.Length > 500 || s.Machine is null || s.Os is null || s.Devices.Any(d=>d is null || d.Name is null || d.Class is null || d.Status is null || d.Name.Length>512 || d.Class.Length>128 || d.Status.Length>128) || s.Displays is {Length:>16} || s.Displays?.Any(d=>d==null||d.Name==null||d.Name.Length>256||d.Code?.Length>128||d.Width is <1 or >32768||d.Height is <1 or >32768||d.Hertz is <2 or >1000)==true || s.InventoryAt>DateTimeOffset.UtcNow.AddMinutes(2)||!RgbControllers.Valid(s.Rgb,DateTimeOffset.UtcNow)||!AiRuntimePolicy.Valid(s.Ai,DateTimeOffset.UtcNow))) return Results.BadRequest();
    var pause=releases.Target(id)?.State=="applying";Job? job=null;
    if(!store.AgentWrite(id,Bearer(ctx),()=>{
        if(req.Usage is {} usage&&UsageCatalog.Valid(usage)){try{analytics.Observe(id,usage,DateTimeOffset.UtcNow);}catch(Microsoft.Data.Sqlite.SqliteException e){dependencyDiagnostics.Report(DependencyDiagnostics.Failure.Analytics,e);/* Optional analytics must not block heartbeat. */}}
        job=store.Poll(id,req.Snapshot,false,pause:pause,adminSession:req.AdminSession,pinProtection:req.PinProtection,stationTools:req.StationTools);
        if(req.Snapshot!=null){hardware.ObservePeripherals(id,store.HealthContext(id).Inventory);aiTuning.Observe(id,req.Snapshot.Ai);}
        if(req.AudioStatus is {} audio&&AudioStatusPolicy.Valid(audio,DateTimeOffset.UtcNow)){try{audioStatus.Observe(id,audio,DateTimeOffset.UtcNow);}catch(Microsoft.Data.Sqlite.SqliteException){app.Logger.LogWarning("Optional audio status unavailable");}}
    }))return Results.Unauthorized();
    return Results.Ok(new PollResponse(job,releases.Target(id)?.State=="applying"?null:live.Poll(id),store.HasSnapshot(id),store.ActiveServiceJob(id),(aiTuning.Policy(id,guestSupport.State(id)) with{Tariff=store.ClubOf(id) is {} tariffClub?stationGroups.Context(id,tariffClub):null}),store.PinStatus(id,req.AdminSession),stationTransfers.PendingFor(id),AudioStatusEnabled:audioStatus.Enabled(id)));
});
agent.MapGet("/software", (HttpContext ctx,string id)=>!store.Auth(id,Bearer(ctx))?Results.Unauthorized():store.PinStatus(id,null).Configured?Results.StatusCode(403):Results.Ok(software.Read(id,vendorCatalog.View(),store.RgbSnapshot(id))));
agent.MapPost("/admin-pin/logout",(HttpContext ctx,string id,AdminPinSession req)=>{
    if(!store.Auth(id,Bearer(ctx)))return Results.Unauthorized();
    store.RevokePin(id,req.Session);return Results.NoContent();
});
// Disabled by default; only the explicitly configured station may consume a pilot permit.
agent.MapPost("/admin-pin/game-update-pilot",(HttpContext ctx,string id,AdminPinSession req)=>{
    IResult result=Results.StatusCode(403);
    if(!store.AgentWrite(id,Bearer(ctx),()=>{
        if(!string.Equals(Environment.GetEnvironmentVariable("F5_GAME_UPDATE_PILOT_STATION"),id,StringComparison.Ordinal)||
           !store.PinStatus(id,req.Session).SessionValid||GameWindow(id)==null||store.PcBusy(id)||store.GameReviewPending(id)||
           releases.Target(id)?.State=="applying")return;
        var saved=gamePlans.PilotPlan(id,DateTimeOffset.UtcNow);
        if(saved==null)return;
        var run=saved.Runs!.Single(r=>r.Closed==null);var plan=CalculateGamePlan(saved.Request);
        if(plan!=null&&gamePlans.ClaimPilot(saved.Id,run.Id,id,plan,DateTimeOffset.UtcNow))result=Results.NoContent();
    }))return Results.Unauthorized();
    return result;
});
agent.MapPost("/admin-pin/software",(HttpContext ctx,string id,AdminPinSession req)=>!store.Auth(id,Bearer(ctx))?Results.Unauthorized():!store.PinStatus(id,req.Session).SessionValid?Results.StatusCode(403):Results.Ok(software.Read(id,vendorCatalog.View(),store.RgbSnapshot(id))));
agent.MapPost("/process-view", (HttpContext ctx,string id,ProcessReport req)=>!store.Auth(id,Bearer(ctx))?Results.Unauthorized():live.Report(id,req)?Results.NoContent():Results.Conflict());
agent.MapPost("/jobs/{jobId}/result", (HttpContext ctx, string id, string jobId, JobResult req) => {
    if (!store.Auth(id, Bearer(ctx))) return Results.Unauthorized();
    if (req.State is not ("completed" or "failed" or "declined") || req.Summary is null || req.Summary.Length > 8000) return Results.BadRequest();
    return store.Complete(id, jobId, req, false) ? Results.Ok() : Results.NotFound();
});
var service = app.MapGroup("/api/v1/service/{id}");
service.MapGet("/management-address",(HttpContext ctx,string id)=>!store.Auth(id,Bearer(ctx),true)?Results.Unauthorized():Results.Ok(new ManagementAddress(ctx.Request.IsHttps&&ctx.Connection.LocalIpAddress is {} ip&&SshManagement.PrivateIp(ip.MapToIPv4().ToString())?ip.MapToIPv4().ToString():null)));
service.MapPost("/local-job", (HttpContext ctx,string id,LocalJobRequest req)=>store.ServiceWrite(id,Bearer(ctx),()=>{
    if(req.Kind==null||req.Kind==MaintenanceJobs.PreparationRecheck||MaintenanceJobs.GameNetwork(req.Kind)||MaintenanceJobs.Servicing(req.Kind)||MaintenanceJobs.PackageStage(req.Kind)||MaintenanceJobs.NetworkFix(req.Kind)||req.Kind=="restart-firmware"||!MaintenanceJobs.Privileged(req.Kind)||!MaintenanceJobs.Valid(req.Kind,null))return Results.BadRequest();
    return Results.Ok(store.Batch(new BatchJob([id],req.Kind,ConfirmRestart:true,ConfirmInstallation:true),"local-service"));
}));
service.MapGet("/release", (HttpContext ctx,string id) => {
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();var target=releases.Target(id);if(target==null||target.State is "completed" or "failed" or "rolled-back")return Results.NoContent();
    if(target.RepairId!=null&&ctx.Request.Headers["X-F5-Repair-Protocol"].ToString()!="2")return Results.NoContent();
    return Results.Ok(new {target.Version,target.State,busy=store.PcBusy(id),target.RepairId,target.RepairExpires});
});
service.MapGet("/release/{version}/{name}", (HttpContext ctx,string id,string version,string name)=>{
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();var t=releases.Target(id);if(t==null||t.Version!=version||t.RepairId!=null&&ctx.Request.Headers["X-F5-Repair-Protocol"].ToString()!="2"||t.State is "completed" or "failed" or "rolled-back")return Results.NotFound();var path=releases.FilePath(version,name);return path==null?Results.NotFound():Results.File(path,"application/octet-stream",enableRangeProcessing:true);
});
service.MapPost("/release/report", (HttpContext ctx,string id,ReleaseReport report)=>{
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();if(report.RepairId!=null&&report.State is ("waiting" or "downloading" or "applying")&&ctx.Request.Headers["X-F5-Repair-Protocol"].ToString()!="2")return Results.Conflict();if(report.State=="applying"&&store.PcBusy(id))return Results.Conflict();return releases.Report(id,report)?Results.NoContent():Results.Conflict();
});
service.MapPost("/jobs/{jobId}/package", async Task<IResult> (HttpContext ctx,string id,string jobId,PackageRequest req) => {
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();
    var kind=store.ActiveInstall(id,jobId);if(kind==null)return Results.NotFound();
    if(req.Url is not {Length:>0 and <=1024}||!Uri.TryCreate(req.Url,UriKind.Absolute,out var uri)||!CentralAssets.AllowedUrl(kind,uri))return Results.BadRequest(new {error="Недопустимый URL пакета"});
    try{var club=store.ClubOf(id);if(club==null)return Results.NotFound();var cached=await assets.Get(club,kind,uri,ctx.RequestAborted);if(!store.Auth(id,Bearer(ctx),true)||store.ActiveInstall(id,jobId)!=kind){await cached.Stream.DisposeAsync();return Results.NotFound();}ctx.Response.Headers["X-F5-SHA256"]=cached.Sha256;ctx.Response.Headers["X-F5-Cache"]=cached.Hit?"HIT":"MISS";return Results.File(cached.Stream,"application/octet-stream");}
    catch(Exception e) when(e is IOException or HttpRequestException or OperationCanceledException or InvalidDataException){return Results.Problem("Кеш или источник производителя недоступен",statusCode:502);}
});
service.MapGet("/jobs/{jobId}/scenario/{sha}", (HttpContext ctx,string id,string jobId,string sha) => {
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();var kind=store.ActiveInstall(id,jobId);if(kind==null)return Results.NotFound();if(!CentralAssets.HashValid(sha))return Results.BadRequest();var scenario=assets.Scenario(kind,sha);return scenario==null?Results.NotFound():Results.Ok(scenario);
});
service.MapPost("/software", (HttpContext ctx,string id,PcSoftware req)=>store.ServiceWrite(id,Bearer(ctx),()=>{
    if(req.ScanJobId!=null&&(!Guid.TryParseExact(req.ScanJobId,"N",out _)||store.SoftwareScanJob(id,req.ScanJobId)?.State!="delivered"))
        return Results.BadRequest(new{error="Идентификатор отчёта не соответствует выданному заданию этой станции."});
    return software.Write(id,req)?Results.NoContent():Results.BadRequest();
}));
service.MapPost("/network-traffic",(HttpContext ctx,string id,NetworkSample sample)=>store.ServiceWrite(id,Bearer(ctx),()=>!NetworkTrafficStore.Valid(sample)?Results.BadRequest():traffic.Append(id,ctx.Connection.RemoteIpAddress,sample)?Results.NoContent():Results.StatusCode(429)));
service.MapPost("/peripheral-presence",(HttpContext ctx,string id,PeripheralPresenceSample sample)=>store.ServiceWrite(id,Bearer(ctx),()=>{
    return peripheralPresence.Append(id,sample,DateTimeOffset.UtcNow) switch{
        "ok"=>Results.NoContent(),"missing"=>Results.NotFound(),"invalid"=>Results.BadRequest(),_=>Results.Conflict()};
}));
service.MapPost("/restart-evidence",(HttpContext ctx,string id,RestartEvidenceBatch batch)=>store.ServiceWrite(id,Bearer(ctx),()=>{
    if(!RestartEvidencePolicy.ValidBatch(batch,DateTimeOffset.UtcNow))return Results.BadRequest();
    if(!hardware.AppendRestartEvidence(id,batch))return Results.NotFound();
    signals.Events();return Results.NoContent();
}));
service.MapPost("/hardware", (HttpContext ctx,string id,HardwareSample sample) => {
    // Resolve policy outside the Store lock: bootstrap registration takes locks in the opposite order.
    string? sshSource=null;SshProfile? sshPolicy=null;
    if(ctx.Request.IsHttps&&ctx.Connection.RemoteIpAddress is {} source&&SshManagement.OnLink(source.MapToIPv4().ToString())&&
       (sample.PreparationRecheck??sample.Preparation)?.SshHost!=null&&store.Auth(id,Bearer(ctx),true)&&bootstrap.RemoteDefaults() is {} policy&&
       store.Views().Any(a=>a.Id==id&&a.Club.Equals(policy.Club,StringComparison.OrdinalIgnoreCase))){sshSource=source.MapToIPv4().ToString();sshPolicy=policy.Ssh;}
    return store.ServiceWrite(id,Bearer(ctx),()=>{if(!HardwareStore.Valid(sample)||sample.Preparation is {} initial&&(initial.StationId!=id||initial.At>DateTimeOffset.UtcNow.AddMinutes(2))||sample.PreparationRecheck is {} check&&(check.StationId!=id||check.At>DateTimeOffset.UtcNow.AddMinutes(2)||check.WindowsWakeAction!=null))return Results.BadRequest();var health=store.HealthContext(id);if(!hardware.Append(id,sample,health.Inventory,health.Jobs,sshSource,sshPolicy))return Results.StatusCode(429);return Results.NoContent();});
});
service.MapPost("/events",(HttpContext ctx,string id,EventBatch batch)=>!store.Auth(id,Bearer(ctx),true)?Results.Unauthorized():events.Append(id,"service",batch)?Results.NoContent():Results.BadRequest());
service.MapPost("/component-events/{source}",(HttpContext ctx,string id,string source,EventBatch batch)=>!store.Auth(id,Bearer(ctx),true)?Results.Unauthorized():!ComponentEventSpool.SourceValid(source)?Results.BadRequest():events.Append(id,source,batch)?Results.NoContent():Results.BadRequest());
service.MapPost("/heartbeat", (HttpContext ctx, string id, ServiceHeartbeat req) => {
    if (!store.Auth(id, Bearer(ctx), true)) return Results.Unauthorized();
    if(req.Version?.Length>20||req.Progress?.Length>500||req.JobId?.Length>32)return Results.BadRequest();
    websitePolicies.Report(id,req.WebsitePolicyReport);
    compatibilityMonitor.Observe(id,req.Compatibility,DateTimeOffset.UtcNow);
    return Results.Ok(new PollResponse(store.Poll(id, null, true, req, req.MaintenancePaused||releases.Target(id)?.State=="applying"),WebsitePolicy:websitePolicies.ForStation(id)));
});
service.MapPost("/jobs/{jobId}/result", (HttpContext ctx, string id, string jobId, JobResult req) => {
    if (!store.Auth(id, Bearer(ctx), true)) return Results.Unauthorized();
    if (req.State is not ("completed" or "failed" or "declined") || req.Summary is null || req.Summary.Length > 8000) return Results.BadRequest();
    return store.Complete(id, jobId, req, true) ? Results.Ok() : Results.NotFound();
});
app.MapGet("/api/openapi.json", () => Results.File(Path.Combine(app.Environment.WebRootPath, "openapi.json"), "application/json"));
app.Run();
static string Bearer(HttpContext c) { var h = c.Request.Headers.Authorization.ToString(); return h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? h[7..] : ""; }

static class Secrets {
    public static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    public static bool Match(string supplied, string expected) => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(supplied)), Encoding.ASCII.GetBytes(expected));
}
record SshCandidateCheckRequest(bool Confirm);
record ServerClubRequest(string Name,bool Confirm);
record EnrollmentRow(string Machine,string Name,string Club="");
record EnrollmentCreated(string Machine,string Name,string Club,string Id,string Token,string ServiceToken);

record ClubPinChange(string Pin,bool Confirm);

record StaffInvitationConfirmation(long UserId,bool Confirm);
