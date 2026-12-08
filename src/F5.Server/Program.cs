using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Hosting;
using F5.Shared;

if(args is ["--station-diagnostics-self-test"]){StationDiagnostics.SelfTest();StationRecommendations.SelfTest();return;}
if(args is ["--diagnostic-store-self-test"]){await DiagnosticStore.SelfTestAsync();DependencyDiagnostics.SelfTest();return;}
if(args is ["--worker-diagnostics-self-test"]){await WorkerDiagnostics.SelfTestAsync();return;}
if(args is ["--api-diagnostics-self-test"]){await ApiDiagnostics.SelfTestAsync();return;}
if(args is ["--scenario-mcp"]){await ScenarioMcp.Run(Console.In,Console.Out);return;}
if(args.Length>0&&args[0] is "--guest-scenario-public-key" or "--guest-scenario-sign" or "--guest-scenario-verify" or "--guest-graph-sign" or "--guest-graph-verify"){Environment.ExitCode=GuestScenarioTool.Run(args);return;}
if(args is ["--software-status-self-test"]){GameDiagnostics.SelfTest();RgbRecommendation.SelfTest();Environment.ExitCode=SoftwareStatus.SelfTest()?0:1;return;}
if(args is ["--ssh-deployment-self-test"]){LanIdentity.SelfTest();LanPeripheralIdentity.SelfTest();SshDeployment.SelfTest();HealthAssessment.SelfTest();ComponentInventory.SelfTest();EquipmentHistory.PersistenceTest();HardwareStore.EquipmentSummaryTest();AiTuning.SelfTest();AiPerformance.PersistenceTest();AiDownloadSlots.PersistenceTest();ModelCacheCatalog.SelfTest().GetAwaiter().GetResult();ModelCacheJobs.PersistenceTest();ClubRgbProfiles.PersistenceTest();StationGroups.SelfTest();WebsitePolicies.SelfTest();NetworkTrafficStore.SelfTest();RouterTrafficLimits.SelfTest();ClubAnalytics.SelfTest();OperationTracker.SelfTest();GuestTickets.SelfTest();AdminAccounts.SelfTest();SignedGuestScenarios.SelfTest();GuestScenarioGraph.SelfTest();SignedGuestScenarioGraphs.SelfTest();GuestGraphLibrary.SelfTest();GuestScenarioDraftStore.SelfTest();GuestGraphDraftStore.SelfTest();GuestScenarioLibrary.SelfTest();GuestFeedback.SelfTest();GuestLanGames.SelfTest();GuestGamePresets.SelfTest();GuestLanRooms.SelfTest();return;}
if(args is ["--telegram-self-test"]){HealthAlerts.PersistenceTest();EquipmentAlerts.PersistenceTest();GuestTicketAlerts.PersistenceTest();if(!TelegramClub.SelfTest()){Environment.ExitCode=1;return;}await TelegramClub.AccountsSelfTest();return;}

if(args is ["--backup-data"] or ["--backup-data","--interactive"]){try{Console.WriteLine("Резервная копия: "+ServerDataSafety.Backup(ServerDataSafety.DataDirectory()));}catch(Exception e){Console.Error.WriteLine("Резервная копия не создана: "+e.Message);Environment.ExitCode=1;}if(args.Length==2&&!Console.IsInputRedirected){Console.WriteLine("Нажмите Enter, чтобы закрыть окно.");Console.ReadLine();}return;}
if(args.Contains("--managed-service",StringComparer.Ordinal))throw new InvalidOperationException("Сервер F5 больше не запускается как служба. Используйте обычный запуск или --configured-https.");
var serviceMode=args.Contains("--configured-https",StringComparer.Ordinal)||(args.Length==0&&OperatingSystem.IsWindows()&&File.Exists(ManagedServerSettings.SettingsPath));
ManagedServerSettings? hosted=null;
if(serviceMode){
    if(!OperatingSystem.IsWindows()||args.Length>1)throw new InvalidOperationException("Некорректный запуск сервера с настроенным HTTPS.");
    hosted=JsonSerializer.Deserialize<ManagedServerSettings>(File.ReadAllText(ManagedServerSettings.SettingsPath))??throw new InvalidDataException("Нет конфигурации сервера.");
    if(!hosted.Valid())throw new InvalidDataException("Некорректная конфигурация HTTPS.");
}
var builder = serviceMode?WebApplication.CreateBuilder(new WebApplicationOptions{Args=[],ContentRootPath=AppContext.BaseDirectory}):WebApplication.CreateBuilder(new WebApplicationOptions{Args=args,ContentRootPath=Directory.Exists(Path.Combine(AppContext.BaseDirectory,"wwwroot"))?AppContext.BaseDirectory:null});

var dataDir = ServerDataSafety.DataDirectory();
using var dataLock=ServerDataSafety.Lock(dataDir);
var key = Environment.GetEnvironmentVariable("F5_ADMIN_KEY");
if (string.IsNullOrWhiteSpace(key)) {
    var path=Path.Combine(dataDir,"admin.key");
    if(!File.Exists(path)) {
        try { using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None); using var w=new StreamWriter(f); w.Write(Convert.ToHexString(RandomNumberGenerator.GetBytes(32))); }
        catch(IOException) when(File.Exists(path)) { }
    }
    key=File.ReadAllText(path).Trim();
}
if(key.Length<32) throw new InvalidOperationException("Некорректный ключ администратора (минимум 32 символа).");
var database = new Database(dataDir);
var rgbProfiles=new ClubRgbProfiles(database);
builder.Services.AddSingleton(database);
builder.Services.AddSingleton<DiagnosticStore>();
builder.Services.AddSingleton<DependencyDiagnostics>(sp=>new DependencyDiagnostics(sp.GetRequiredService<ILogger<DependencyDiagnostics>>(),(code,component,context)=>sp.GetRequiredService<DiagnosticStore>().Record(code,component,context)));
builder.Services.AddHostedService<DiagnosticStore>(sp=>sp.GetRequiredService<DiagnosticStore>());
builder.Services.AddHostedService<DatabaseMaintenance>();
var store = new Store(database);
var accounts=new AdminAccounts(dataDir,database);
var adminSessions=new AdminSessions(key!,accounts);
var signals = new RealtimeSignals(store,key!,adminSessions);
store.Changed=signals.Fleet;store.Queued=signals.Wake;
builder.Services.AddSingleton(signals);
builder.Services.AddSignalR(o=>{o.MaximumReceiveMessageSize=4096;o.MaximumParallelInvocationsPerClient=1;});
builder.Services.AddHostedService<RealtimeDispatch>();
var events = new EventStore(database);
var operations = new OperationTracker(database,events);
var guestTickets=new GuestTickets(database,events);
var guestSupport=new GuestSupport(dataDir);
var guestLanRooms=new GuestLanRooms(store,guestSupport);
var assets = new AssetStore(dataDir);
var releases = new Releases(dataDir);
var hardware = new HardwareStore(database);
var analytics=new ClubAnalytics(database);
var traffic=new NetworkTrafficStore(analytics);
var trafficLimits=new RouterTrafficLimits();
var live = new LiveProcesses(dataDir);
var software = new SoftwareStore(database);
var vendorCatalog = new VendorCatalog();
builder.Services.AddSingleton(vendorCatalog);
if (!string.Equals(Environment.GetEnvironmentVariable("F5_VENDOR_CATALOG"),"false",StringComparison.OrdinalIgnoreCase)) builder.Services.AddHostedService<VendorCatalog>(sp=>sp.GetRequiredService<VendorCatalog>());
if(hosted is {} settings){
    using var certificates=new X509Store(StoreName.My,StoreLocation.LocalMachine);certificates.Open(OpenFlags.ReadOnly);
    var matches=certificates.Certificates.Find(X509FindType.FindByThumbprint,settings.Thumbprint,false);
    if(matches.Count!=1||!matches[0].HasPrivateKey||matches[0].NotAfter<=DateTime.Now||matches[0].NotBefore>DateTime.Now)throw new InvalidOperationException("Сертификат HTTPS отсутствует, недействителен или без закрытого ключа.");
    var cert=matches[0];
    builder.Configuration["AllowedHosts"]=settings.Host;
    builder.WebHost.ConfigureKestrel(o=>o.ListenAnyIP(settings.Port,listen=>listen.UseHttps(cert)));
}else if (string.IsNullOrWhiteSpace(builder.Configuration["urls"])) builder.WebHost.UseUrls("http://127.0.0.1:5275");
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 512 * 1024);
var discovery = new LanDiscovery(dataDir, !string.Equals(Environment.GetEnvironmentVariable("F5_LAN_DISCOVERY"), "false", StringComparison.OrdinalIgnoreCase));
builder.Services.AddSingleton(discovery);
var bootstrap=new BootstrapEnrollment(store,database,hosted?.Origin??Environment.GetEnvironmentVariable("F5_BOOTSTRAP_ORIGIN"));
builder.Services.AddHostedService<BootstrapEnrollment>(_=>bootstrap);
builder.Services.AddHostedService<LanDiscovery>(sp => sp.GetRequiredService<LanDiscovery>());
if (OperatingSystem.IsWindows()) builder.Services.AddDataProtection().SetApplicationName("F5.DeviceOps.ClubStorage").PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir,"storage-keys"))).ProtectKeysWithDpapi(protectToLocalMachine:false);
else builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
var app = builder.Build();
var diagnosticStore = app.Services.GetRequiredService<DiagnosticStore>();
var dependencyDiagnostics=app.Services.GetRequiredService<DependencyDiagnostics>();
traffic.Diagnostics=dependencyDiagnostics;
var workerDiagnostics = new WorkerDiagnostics(app.Logger, events.Audit, diagnosticStore);
app.Use((HttpContext ctx, RequestDelegate next) => ApiDiagnostics.InvokeAsync(ctx, next, app.Logger, diagnosticStore));
app.Use(async (ctx, next) => {
    if (!ctx.Request.IsHttps && (ctx.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip))) { ctx.Response.StatusCode = 403; await ctx.Response.WriteAsync("HTTPS required"); return; }
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    if(ctx.Request.Path.StartsWithSegments("/telegram")) {
        ctx.Response.Headers.Remove("X-Frame-Options");
        ctx.Response.Headers["Content-Security-Policy"]="default-src 'self'; style-src 'self'; script-src 'self' https://telegram.org; connect-src 'self'; frame-ancestors https://web.telegram.org https://*.telegram.org; base-uri 'none'; form-action 'none'";
    } else ctx.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self'; script-src 'self'; connect-src 'self' ws: wss:; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
    if (ctx.Request.Path.StartsWithSegments("/api")) ctx.Response.Headers.CacheControl = "no-store";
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
app.UseDefaultFiles(); app.UseStaticFiles();
app.MapHub<F5RealtimeHub>("/hubs/f5");
app.MapGet("/api/health", () => new { status = "ok", version = ReleaseVersion.Current });
var admin = app.MapGroup("/api/v1/admin");
var stationDiagnostics = new StationDiagnostics(database);
admin.MapGet("/diagnostics/stations", (string? stationId, string? component, string? severity, int? limit) =>
{
    try { return Results.Ok(stationDiagnostics.Read(stationId, component, severity, limit ?? 100)); }
    catch (InvalidDataException e) { return Results.BadRequest(new { error = e.Message }); }
});
admin.MapGet("/diagnostics/recommendations/{id}",(string id)=>{
    if(!Guid.TryParseExact(id,"N",out _))return Results.BadRequest(new {error="Неверный ID станции."});
    if(store.Views().FirstOrDefault(a=>a.Id==id) is not {} pc)return Results.NotFound();
    var now=DateTimeOffset.UtcNow;var sw=software.ReadAssessments(id,vendorCatalog.View(),now);
    return Results.Ok(StationRecommendations.Evaluate(pc,hardware.ReadRecommendationInput(pc,now),sw.Sample,sw.Assessments,traffic.Read(pc,false),now));
});
admin.MapGet("/diagnostics/workers", () => Results.Ok(workerDiagnostics.Snapshot()));
admin.MapGet("/diagnostics/errors", (string? severity, string? errorId, int? limit) =>
{
    try
    {
        var view = diagnosticStore.Read(severity, errorId, limit ?? 100);
        return Results.Ok(new { entries = view.Entries.Select(e => new { e.Id, e.At, e.Severity, e.Code, e.Component, e.Context, e.ErrorId, e.Status, recommendation = DiagnosticStore.Recommendation(e.Code) }), view.DroppedSinceStart, view.RetentionDays, view.MaxEntries });
    }
    catch (InvalidDataException e) { return Results.BadRequest(new { error = e.Message }); }
});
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
    return a==null?Results.Ok(new{personal=false}):Results.Ok(new{personal=true,a.Id,a.Login,a.Name,a.TelegramId,role="admin"});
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
    if(!accounts.AllowAttempt(ctx))return Results.StatusCode(429);
    if(!accounts.ResetPassword(id,req))return Results.BadRequest(new{error="Проверьте аккаунт, подтверждение и новый пароль (12–128 символов)."});
    var actor=adminSessions.Find(ctx,Bearer(ctx))?.AccountId??"server-key";
    adminSessions.RevokeAccount(id);
    events.Audit("admin password reset target="+id+" actor="+actor);
    return Results.NoContent();
});
admin.MapDelete("/accounts/{id}",(HttpContext ctx,string id)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!accounts.SetEnabled(id,false))return Results.NotFound();
    adminSessions.RevokeAccount(id);
    return Results.NoContent();
});
admin.MapPost("/accounts/{id}/enable",(HttpContext ctx,string id)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    return accounts.SetEnabled(id,true)?Results.NoContent():Results.NotFound();
});
admin.MapPost("/accounts",(HttpContext ctx,AdminAccounts.Credentials req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!accounts.AllowAttempt(ctx))return Results.StatusCode(429);
    var account=accounts.Create(req);
    if(account==null)return Results.BadRequest(new{error="Проверьте имя, уникальный логин (3–48 латинских символов), пароль от 12 символов."});
    return Results.Ok(new{account.Id,account.Login,account.Name,role="admin"});
});
bootstrap.Map(app,admin);
admin.MapGet("/network-setup",(HttpContext ctx,Microsoft.AspNetCore.Hosting.Server.IServer server)=>Results.Ok(SetupNetwork.Read(ctx,server,hosted?.Origin??Environment.GetEnvironmentVariable("F5_BOOTSTRAP_ORIGIN"))));
var clubStorage=new ClubStorage(dataDir,app.Services.GetRequiredService<IDataProtectionProvider>());
assets.Nas=clubStorage;assets.Audit=events.Audit;
ClubStorage.Map(admin,clubStorage,operations,store);
var telegram=new TelegramClub(dataDir,app.Services.GetRequiredService<IDataProtectionProvider>(),accounts);
TelegramClub.Map(admin,app,telegram,store,software,vendorCatalog,hardware,events,releases,live,traffic,trafficLimits,guestTickets,guestLanRooms);
admin.MapPost("/accounts/{id}/unlink-telegram",async Task<IResult>(HttpContext ctx,string id)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    return await telegram.UnlinkAccount(id,adminSessions,ctx.RequestAborted);
});
workerDiagnostics.Register(app.Lifetime, "telegram-health", ct => telegram.DeliverHealthAlerts(store,hardware,database,events,ct));
workerDiagnostics.Register(app.Lifetime, "telegram-guest", ct => telegram.DeliverGuestAlerts(store,database,events,ct));
workerDiagnostics.Register(app.Lifetime, "telegram-equipment", ct => telegram.DeliverEquipmentAlerts(store,database,events,ct));
workerDiagnostics.Register(app.Lifetime, "telegram-notices", ct => telegram.DeliverNotices(store,events,ct));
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
admin.MapDelete("/releases/targets/{id}", (string id)=>releases.Cancel(id)?Results.NoContent():Results.Conflict());
admin.MapGet("/assets", () => assets.Stats());
admin.MapGet("/scenarios", () => assets.List());
admin.MapGet("/guest-scenarios",()=>Results.Ok(new{revision=GuestScenarioCatalog.Revision,maxSteps=GuestScenarioCatalog.MaxSteps,maxNodes=GuestScenarioCatalog.MaxNodes,maxDepth=GuestScenarioCatalog.MaxDepth,maxCandidates=GuestScenarioCatalog.MaxCandidates,guestConfirmationRequired=true,source="built-in",dialogs=GuestScenarioCatalog.List()}));
admin.MapPost("/scenarios", (RecordedScenario req) => {try{assets.Publish(req);return Results.NoContent();}catch(InvalidDataException e){return Results.BadRequest(new {error=e.Message});}});
admin.MapDelete("/scenarios/{kind}/{sha}", (string kind,string sha) => {try{return assets.Delete(kind,sha)?Results.NoContent():Results.NotFound();}catch(InvalidDataException){return Results.BadRequest();}});
var stationGroups=new StationGroups(database);
var websitePolicies=new WebsitePolicies(database);
HashSet<string> WebsiteIds()=>store.Views().Select(a=>a.Id).ToHashSet(StringComparer.Ordinal);
admin.MapGet("/website-rules",()=>Results.Ok(websitePolicies.Read(WebsiteIds())));
admin.MapGet("/website-rules/status",()=>Results.Ok(websitePolicies.Status(store.Views())));
admin.MapPost("/website-rules",(WebsiteUpdate req)=>{try{store.RequireClub();}catch(InvalidDataException e){return Results.Conflict(new{error=e.Message});}var ids=WebsiteIds();if(!req.Confirm||!WebsitePolicies.Valid(req.Categories,ids))return Results.BadRequest(new{error="Проверьте домены, названия, назначение и лимит 200 доменов на ПК."});var next=websitePolicies.Replace(req,ids);if(next==null)return Results.Conflict(new{error="Правила изменены другим администратором. Обновите список."});events.Audit("website rules changed");return Results.Ok(next);});
Dictionary<string,string> GroupClubs()=>store.Views().ToDictionary(a=>a.Id,a=>a.Club,StringComparer.Ordinal);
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
admin.MapGet("/analytics",(string? id,int? days)=>{var all=store.Views();if(id!=null&&!all.Any(a=>a.Id==id))return Results.NotFound();return Results.Ok(analytics.Read(id==null?all:all.Where(a=>a.Id==id).ToArray(),days??7,DateTimeOffset.UtcNow));});
admin.MapGet("/network-traffic",()=>Results.Ok(store.Views().Select(a=>traffic.Read(a,false))));
admin.MapGet("/network-traffic/{id}",(string id)=>store.Views().FirstOrDefault(a=>a.Id==id) is {} a?Results.Ok(traffic.Read(a,true)):Results.NotFound());
admin.MapGet("/network-traffic/{id}/limit",async Task<IResult>(string id,HttpContext ctx)=>store.Views().Any(a=>a.Id==id)?Results.Ok(await trafficLimits.Read(id,ctx.RequestAborted)):Results.NotFound());
admin.MapPost("/network-traffic/{id}/limit",async Task<IResult>(string id,TrafficLimitRequest req,HttpContext ctx)=>{var all=store.Views();if(!all.Any(a=>a.Id==id))return Results.NotFound();var result=await trafficLimits.Change(id,traffic.Target(id,all),req,ctx.RequestAborted);events.Audit("traffic limit requested pc="+id+" mbps="+req.Mbps);return result;});
admin.MapGet("/lan", () => discovery.View());
admin.MapPost("/lan/scan",()=>discovery.RequestScan()?Results.Accepted():Results.Conflict(new{error="Обнаружение LAN отключено на сервере."}));
admin.MapPost("/lan/approvals/batch",(ApproveHostBatch req)=>{try{if(req.Hosts==null||req.Hosts.Any(h=>h==null))return Results.BadRequest();return Results.Ok(discovery.ApproveBatch(req with{Hosts=req.Hosts.Select(h=>h with{Club=store.RequireClub(h.Club)}).ToArray()}));}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}});
var deploymentGate=new SemaphoreSlim(1,1);
RemoteDeployment.Map(admin,new RemoteDeployment(dataDir,discovery,store,operations,events,bootstrap,deploymentGate));
new DeploymentPreflight(discovery,bootstrap,dataDir,deploymentGate).Map(admin);
new DeploymentAcceptance(store,releases).Map(admin);
admin.MapPost("/lan/approvals", (ApproveHost req) => {try{return Results.Ok(discovery.Approve(req with{Club=store.RequireClub(req.Club)}));}catch(InvalidDataException e){return Results.BadRequest(new {error=e.Message});}});
admin.MapDelete("/lan/approvals/{id}", (string id)=>discovery.Revoke(id)?Results.NoContent():Results.NotFound());
admin.MapPost("/agents/{id}/process-view", (string id,LeaseRequest req)=>{if(!store.Exists(id))return Results.NotFound();try{return Results.Ok(live.Renew(id,req.LeaseId));}catch(InvalidDataException e){return Results.Conflict(new {error=e.Message});}});
admin.MapPost("/agents/{id}/process-view/stop", (string id,LeaseRequest req)=>{live.Stop(id,req.LeaseId);return Results.NoContent();});
admin.MapPost("/agents/{id}/process-view/close", (string id,CloseRequest req)=>{if(!store.Exists(id))return Results.NotFound();try{live.Close(id,req);return Results.NoContent();}catch(InvalidDataException e){return Results.Conflict(new {error=e.Message});}});
admin.MapGet("/agents/{id}/software", (string id)=>store.Exists(id)?Results.Ok(software.Read(id,vendorCatalog.View(),store.RgbSnapshot(id))):Results.NotFound());
admin.MapGet("/software/baselines", ()=>software.Baselines());
admin.MapPost("/software/baselines", (Dictionary<string,string> req)=>{try{software.Set(req);return Results.NoContent();}catch(InvalidDataException e){return Results.BadRequest(new {error=e.Message});}});
admin.MapGet("/agents/{id}/hardware", (string id) => store.Views().FirstOrDefault(a=>a.Id==id) is {} a ? Results.Ok(hardware.ReadStation(a)) : Results.NotFound());
admin.MapPost("/agents/{id}/hardware/component-baseline", (string id,ComponentCaptureRequest req)=>{
    if(!req.Confirm)return Results.BadRequest(new {error="Требуется подтверждение сохранения эталона"});
    if(store.Views().FirstOrDefault(a=>a.Id==id) is not {} a)return Results.NotFound();
    if(!hardware.CaptureComponentBaseline(a,req.ReadingAt))return Results.Conflict(new {error="Нужен актуальный полный снимок комплектующих от работающей службы. Обновите данные ПК."});
    return Results.NoContent();
});
admin.MapPost("/agents/{id}/hardware/peripheral-baseline", (string id,PeripheralCaptureRequest req)=>{
    if(!req.Confirm)return Results.BadRequest(new {error="Требуется подтверждение сохранения эталона"});
    if(store.Views().FirstOrDefault(a=>a.Id==id) is not {} a)return Results.NotFound();
    if(!hardware.CapturePeripheralBaseline(a,req.InventoryAt))return Results.Conflict(new {error="Инвентаризация изменилась, устарела или недоступна. Обновите данные ПК."});
    return Results.NoContent();
});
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
admin.MapPost("/agents/{id}/game-recovery/{game}",(string id,string game,GameRecoveryRequest req)=>{
    var kind="game-recovery-"+game;if(!req.Confirm||GameRecovery.Guide(kind)==null)return Results.BadRequest(new {error="Требуется подтверждение и поддерживаемая игра."});
    return store.Queue(id,kind) switch {null=>Results.NotFound(),{State:"busy"}=>Results.Conflict(new {error="ПК занят"}),{State:"offline"}=>Results.Conflict(new {error="Агент не в сети"}),{State:"old-agent"}=>Results.Conflict(new {error="Требуется новый агент и настроенный PIN"}),var j=>Results.Ok(j)};
});
admin.MapPost("/agents/{id}/launcher-review/{launcher}",(string id,string launcher)=>{
    var kind="launcher-review-"+launcher;if(!LauncherReview.Valid(kind))return Results.BadRequest(new {error="Неизвестный лаунчер"});
    return store.Queue(id,kind) switch {null=>Results.NotFound(),{State:"busy"}=>Results.Conflict(new {error="ПК занят"}),{State:"offline"}=>Results.Conflict(new {error="Агент не в сети"}),{State:"old-agent"}=>Results.Conflict(new {error="Требуется агент 0.7.4+ (серии 0.7–0.8)"}),var j=>Results.Ok(j)};
});
admin.MapPost("/agents/{id}/software-review/{component}",(string id,string component)=>{
    var kind="software-review-"+component;if(!LauncherReview.Valid(kind))return Results.BadRequest(new {error="Неизвестный компонент"});
    return store.Queue(id,kind) switch {null=>Results.NotFound(),{State:"busy"}=>Results.Conflict(new {error="ПК занят"}),{State:"offline"}=>Results.Conflict(new {error="Агент не в сети"}),{State:"old-agent"}=>Results.Conflict(new {error="Требуется агент 0.8.3+"}),var j=>Results.Ok(j)};
});
admin.MapPost("/agents/admin-pin", (AdminPinSet req) => {
    if(!AdminPins.Valid(req.Pin)||req.AgentIds is not {Length:>=1 and <=100}||req.AgentIds.Any(id=>!Guid.TryParseExact(id,"N",out _)))return Results.BadRequest(new {error="Выберите 1–100 ПК и PIN из 6–10 цифр."});
    return store.SetPins(req.AgentIds,req.Pin)?Results.NoContent():Results.NotFound();
});
admin.MapPost("/agents/{id}/browser-privacy/rollback",(string id,BrowserRollbackRequest req)=>{
    if(!req.Confirm||!Guid.TryParseExact(req.BackupId,"N",out _))return Results.BadRequest();
    if(releases.Target(id)?.State=="applying")return Results.Conflict(new{error="На ПК применяется релиз F5"});
    return store.QueueBrowserRollback(id,req.BackupId) switch{null=>Results.NotFound(),{State:"busy"}=>Results.Conflict(new{error="ПК занят"}),{State:"old-service"}=>Results.Conflict(new{error="Требуется совместимая служба"}),{State:"not-ready"}=>Results.Conflict(new{error="Выберите последнюю успешную операцию приватности без последующих изменений или попыток отката"}),var j=>Results.Ok(j)};
});
admin.MapPost("/jobs/batch", (BatchJob req) => {
    if(req.Kind==MaintenanceJobs.BrowserRollback)return Results.BadRequest(new{error="Используйте отдельную операцию отката"});
    if(MaintenanceJobs.SignalRgb(req.Kind))return Results.BadRequest(new {error="Используйте отдельную подтверждаемую операцию SignalRGB."});
    if (!MaintenanceJobs.Valid(req.Kind, req.Color) || req.AgentIds is null || req.AgentIds.Length is < 1 or > 100 || req.AgentIds.Any(id => !Guid.TryParseExact(id,"N",out _))) return Results.BadRequest(new { error="Некорректная команда или список ПК (1–100)." });
    if(MaintenanceJobs.Servicing(req.Kind)&&(!req.ConfirmServicing||req.AgentIds.Length!=1))return Results.BadRequest(new {error="Выберите один ПК и подтвердите окно системного обслуживания."});
    if(MaintenanceJobs.Servicing(req.Kind)&&req.AgentIds.Any(id=>releases.Target(id)?.State=="applying"))return Results.Conflict(new {error="На ПК применяется релиз F5."});
    if(MaintenanceJobs.NetworkFix(req.Kind)&&!req.ConfirmNetwork)return Results.BadRequest(new {error="Требуется явное подтверждение сетевого фикса."});
    if(MaintenanceJobs.NetworkFix(req.Kind)&&req.AgentIds.Any(id=>releases.Target(id)?.State=="applying"))return Results.Conflict(new {error="На выбранном ПК применяется релиз F5."});
    if(MaintenanceJobs.PackageStage(req.Kind)&&!req.ConfirmInstallation)return Results.BadRequest(new {error="Требуется подтверждение подготовки пакета Zapret."});
    if(req.Kind=="update-steam"&&!req.ConfirmInstallation)return Results.BadRequest(new {error="Требуется явное подтверждение обновления Steam."});
    if(MaintenanceJobs.Restart(req.Kind)&&!req.ConfirmRestart)return Results.BadRequest(new {error="Требуется явное подтверждение перезагрузки."});
    if(MaintenanceJobs.Restart(req.Kind) && req.AgentIds.Any(id=>releases.Target(id)?.State=="applying"))return Results.Conflict(new {error="На выбранном ПК применяется релиз F5."});
    if(req.Kind=="restart-firmware"&&req.AgentIds.Length!=1)return Results.BadRequest(new {error="Для входа в UEFI выберите ровно один ПК."});
    return Results.Ok(store.Batch(req));
});
admin.MapDelete("/agents/{id}", (string id) => {if(!store.Remove(id))return Results.NotFound();websitePolicies.Remove(id);traffic.Remove(id);return Results.NoContent();});
var agent = app.MapGroup("/api/v1/agent/{id}");
var stationTransfers=new StationTransfers(store,signals);stationTransfers.Map(agent,Bearer);
workerDiagnostics.Register(app.Lifetime, "station-transfer-cleanup", ct => stationTransfers.Cleanup(ct));
var desktopLayouts=new DesktopLayouts(store,signals,database);desktopLayouts.Map(admin,agent,Bearer);
agent.MapPost("/admin-pin/verify",(HttpContext ctx,string id,AdminPinAttempt req)=>store.Auth(id,Bearer(ctx))?store.VerifyPin(id,req.Pin):Results.Unauthorized());
guestLanRooms.Map(admin,agent,Bearer);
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
guestTickets.Map(admin,agent,store,guestSupport,Bearer);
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
workerDiagnostics.Register(app.Lifetime, "ai-profile", async ct =>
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
workerDiagnostics.Register(app.Lifetime, "guest-knowledge", ct => guestSupport.Run(ct));
agent.MapPost("/events",(HttpContext ctx,string id,EventBatch batch)=>!store.Auth(id,Bearer(ctx))?Results.Unauthorized():events.Append(id,"agent",batch)?Results.NoContent():Results.BadRequest());
agent.MapPost("/heartbeat", (HttpContext ctx, string id, Heartbeat req) => {
    if (!store.Auth(id, Bearer(ctx))) return Results.Unauthorized();
    if (req.Snapshot is { } s && (s.Devices is null || s.Devices.Length > 500 || s.Machine is null || s.Os is null || s.Devices.Any(d=>d is null || d.Name is null || d.Class is null || d.Status is null || d.Name.Length>512 || d.Class.Length>128 || d.Status.Length>128) || s.Displays is {Length:>16} || s.Displays?.Any(d=>d==null||d.Name==null||d.Name.Length>256||d.Code?.Length>128||d.Width is <1 or >32768||d.Height is <1 or >32768||d.Hertz is <2 or >1000)==true || s.InventoryAt>DateTimeOffset.UtcNow.AddMinutes(2)||!RgbControllers.Valid(s.Rgb,DateTimeOffset.UtcNow)||!AiRuntimePolicy.Valid(s.Ai,DateTimeOffset.UtcNow))) return Results.BadRequest();
    var pause=releases.Target(id)?.State=="applying";Job? job=null;
    if(!store.AgentWrite(id,Bearer(ctx),()=>{
        job=store.Poll(id,req.Snapshot,false,pause:pause,adminSession:req.AdminSession,pinProtection:req.PinProtection,stationTools:req.StationTools);
        if(req.Snapshot!=null){hardware.ObservePeripherals(id,store.HealthContext(id).Inventory);aiTuning.Observe(id,req.Snapshot.Ai);}
        if(req.Usage is {} usage&&UsageCatalog.Valid(usage)){try{analytics.Observe(id,usage,DateTimeOffset.UtcNow);}catch(Microsoft.Data.Sqlite.SqliteException e){dependencyDiagnostics.Report(DependencyDiagnostics.Failure.Analytics,e);/* Optional analytics must not block heartbeat. */}}
    }))return Results.Unauthorized();
    return Results.Ok(new PollResponse(job,releases.Target(id)?.State=="applying"?null:live.Poll(id),store.HasSnapshot(id),store.ActiveServiceJob(id),(aiTuning.Policy(id,guestSupport.State(id)) with{Tariff=store.ClubOf(id) is {} tariffClub?stationGroups.Context(id,tariffClub):null}),store.PinStatus(id,req.AdminSession),stationTransfers.PendingFor(id)));
});
agent.MapGet("/software", (HttpContext ctx,string id)=>!store.Auth(id,Bearer(ctx))?Results.Unauthorized():store.PinStatus(id,null).Configured?Results.StatusCode(403):Results.Ok(software.Read(id,vendorCatalog.View(),store.RgbSnapshot(id))));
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
    if(req.Kind==null||MaintenanceJobs.GameNetwork(req.Kind)||MaintenanceJobs.Servicing(req.Kind)||MaintenanceJobs.PackageStage(req.Kind)||MaintenanceJobs.NetworkFix(req.Kind)||req.Kind=="restart-firmware"||!MaintenanceJobs.Privileged(req.Kind)||!MaintenanceJobs.Valid(req.Kind,null))return Results.BadRequest();
    return Results.Ok(store.Batch(new BatchJob([id],req.Kind,ConfirmRestart:true,ConfirmInstallation:true)));
}));
service.MapGet("/release", (HttpContext ctx,string id) => {
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();var target=releases.Target(id);if(target==null||target.State is "completed" or "failed" or "rolled-back")return Results.NoContent();
    return Results.Ok(new {target.Version,target.State,busy=store.PcBusy(id)});
});
service.MapGet("/release/{version}/{name}", (HttpContext ctx,string id,string version,string name)=>{
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();var t=releases.Target(id);if(t==null||t.Version!=version||t.State is "completed" or "failed" or "rolled-back")return Results.NotFound();var path=releases.FilePath(version,name);return path==null?Results.NotFound():Results.File(path,"application/octet-stream",enableRangeProcessing:true);
});
service.MapPost("/release/report", (HttpContext ctx,string id,ReleaseReport report)=>{
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();if(report.State=="applying"&&store.PcBusy(id))return Results.Conflict();return releases.Report(id,report)?Results.NoContent():Results.Conflict();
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
service.MapPost("/software", (HttpContext ctx,string id,PcSoftware req)=>store.ServiceWrite(id,Bearer(ctx),()=>software.Write(id,req)?Results.NoContent():Results.BadRequest()));
service.MapPost("/network-traffic",(HttpContext ctx,string id,NetworkSample sample)=>store.ServiceWrite(id,Bearer(ctx),()=>!NetworkTrafficStore.Valid(sample)?Results.BadRequest():traffic.Append(id,ctx.Connection.RemoteIpAddress,sample)?Results.NoContent():Results.StatusCode(429)));
service.MapPost("/hardware", (HttpContext ctx,string id,HardwareSample sample) => {
    return store.ServiceWrite(id,Bearer(ctx),()=>{if(!HardwareStore.Valid(sample))return Results.BadRequest();var health=store.HealthContext(id);if(!hardware.Append(id,sample,health.Inventory,health.Jobs))return Results.StatusCode(429);return Results.NoContent();});
});
service.MapPost("/events",(HttpContext ctx,string id,EventBatch batch)=>!store.Auth(id,Bearer(ctx),true)?Results.Unauthorized():events.Append(id,"service",batch)?Results.NoContent():Results.BadRequest());
service.MapPost("/component-events/{source}",(HttpContext ctx,string id,string source,EventBatch batch)=>!store.Auth(id,Bearer(ctx),true)?Results.Unauthorized():!ComponentEventSpool.SourceValid(source)?Results.BadRequest():events.Append(id,source,batch)?Results.NoContent():Results.BadRequest());
service.MapPost("/heartbeat", (HttpContext ctx, string id, ServiceHeartbeat req) => {
    if (!store.Auth(id, Bearer(ctx), true)) return Results.Unauthorized();
    if(req.Version?.Length>20||req.Progress?.Length>500||req.JobId?.Length>32)return Results.BadRequest();
    websitePolicies.Report(id,req.WebsitePolicyReport);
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
record ServerClubRequest(string Name,bool Confirm);
record EnrollmentRow(string Machine,string Name,string Club="");
record EnrollmentCreated(string Machine,string Name,string Club,string Id,string Token,string ServiceToken);
record AgentRecord(string Id, string Name, string Club, string TokenHash, DateTimeOffset? LastSeen, Snapshot? Snapshot, List<Job> Jobs, string? ServiceTokenHash = null, DateTimeOffset? ServiceLastSeen = null, string? ServiceVersion = null, bool AutomationReady = false, bool FirmwareRestartReady = false, bool FixesReady = false, bool ApexNetworkReady = false, bool ZapretStageReady = false, bool WarpFallbackReady = false, PinVerifier? AdminPin = null, bool PinProtection = false, bool StationTools = false, bool WindowsHealthReady = false, bool WindowsServicingReady = false, bool StorageHealthReady = false, bool BootHealthReady = false, bool GameNetworkReady = false,bool BrowserRollbackReady=false);
sealed class Store {
    readonly object gate = new(); readonly Database database; readonly List<AgentRecord> records;
    readonly Dictionary<string,PinGrant> pinGrants=new(StringComparer.Ordinal);
    public Action? Changed {get;set;}
    public Action<string,bool>? Queued {get;set;}
    static bool SameSnapshot(Snapshot? a,Snapshot b)=>a!=null&&a.Machine==b.Machine&&a.Os==b.Os&&a.InventoryError==b.InventoryError&&a.AgentVersion==b.AgentVersion&&a.MaintenanceAllowed==b.MaintenanceAllowed&&a.Elevated==b.Elevated&&a.Devices.SequenceEqual(b.Devices)&&a.InventoryAt==b.InventoryAt&&a.GameRecoveryReady==b.GameRecoveryReady&&a.Ai==b.Ai&&a.Rgb?.At==b.Rgb?.At&&(a.Rgb?.Processes??[]).SequenceEqual(b.Rgb?.Processes??[])&&(a.Displays??[]).SequenceEqual(b.Displays??[]);
    public string OnlineSignature(){lock(gate){var now=DateTimeOffset.UtcNow;return string.Join(";",records.Select(a=>a.Id+":"+(a.LastSeen is {} t&&now-t<TimeSpan.FromSeconds(45)?"1":"0")+(ServiceOnline(a)?"1":"0")));}}
    public Store(Database database) { this.database=database; using var c=database.Open();using var cmd=Database.Command(c,null,"SELECT payload FROM agents ORDER BY rowid");using var r=cmd.ExecuteReader();records=[];while(r.Read())records.Add(Database.Decode<AgentRecord>(r.GetString(0))); }
    void Save(AgentRecord a){SaveMany([a]);var i=records.FindIndex(x=>x.Id==a.Id);if(i>=0)records[i]=a;}
    static AgentRecord Copy(AgentRecord a)=>a with{Jobs=new List<Job>(a.Jobs)};
    AgentRecord ExpiredCopy(AgentRecord a){if(!a.Jobs.Any(j=>j.State is "queued" or "delivered"))return a;var copy=Copy(a);if(Expire(copy)){Save(copy);return copy;}return a;}
    void SaveMany(IEnumerable<AgentRecord> changed){using var c=database.Open();using var t=c.BeginTransaction();foreach(var a in changed)Database.Put(c,t,"agents",a.Id,Database.Json(a));t.Commit();}
    public AgentView[] Views() { lock(gate) { for(var i=0;i<records.Count;i++)ExpiredCopy(records[i]); return records.Select(a=>new AgentView(a.Id,a.Name,a.Club,a.LastSeen,a.Snapshot,a.Jobs.ToArray(),a.LastSeen is {} t && DateTimeOffset.UtcNow-t < TimeSpan.FromSeconds(45), ServiceOnline(a), a.ServiceLastSeen, a.ServiceVersion, ServiceOnline(a)&&a.AutomationReady,ServiceOnline(a)&&a.FirmwareRestartReady,ServiceOnline(a)&&a.FixesReady,ServiceOnline(a)&&a.ApexNetworkReady,ServiceOnline(a)&&a.ZapretStageReady,ServiceOnline(a)&&a.WarpFallbackReady,a.AdminPin!=null,a.LastSeen is {} pinSeen&&DateTimeOffset.UtcNow-pinSeen<TimeSpan.FromSeconds(45)&&a.PinProtection,a.LastSeen is {} toolSeen&&DateTimeOffset.UtcNow-toolSeen<TimeSpan.FromSeconds(45)&&a.StationTools,ServiceOnline(a)&&a.WindowsHealthReady,ServiceOnline(a)&&a.WindowsServicingReady,ServiceOnline(a)&&a.StorageHealthReady,BootHealthReady:ServiceOnline(a)&&a.BootHealthReady,GameNetworkReady:ServiceOnline(a)&&a.GameNetworkReady,BrowserRollbackReady:ServiceOnline(a)&&a.BrowserRollbackReady)).ToArray(); } }
    const string ClubSetting="server-club:v1";
    internal record ClubIdentity(string? Name,string[] ExistingClubs,bool Conflict);
    internal ClubIdentity ClubState(){lock(gate){
        var names=records.Select(a=>a.Club).Distinct(StringComparer.Ordinal).Order().ToArray();
        using var c=database.Open();var saved=EquipmentHistory.Read<ServerClubSetting>(c,null,ClubSetting);
        if(saved==null&&names.Length==1){using var t=c.BeginTransaction();saved=new(names[0]);Database.Put(c,t,"settings",ClubSetting,Database.Json(saved));t.Commit();}
        return new(saved?.Name,names,names.Length>1||(saved!=null&&names.Any(n=>n!=saved.Name)));
    }}
    sealed record ServerClubSetting(string Name);
    internal ClubIdentity ConfigureClub(string? name){lock(gate){
        if(string.IsNullOrWhiteSpace(name)||name.Trim().Length>80||name.Any(char.IsControl))throw new InvalidDataException("Укажите название клуба (1–80 символов).");
        name=name.Trim();var state=ClubState();
        if(state.Conflict||state.Name!=null&&state.Name!=name)throw new InvalidDataException("Клуб уже закреплён за сервером или есть конфликт старых регистраций. Используйте отдельный сервер для другого клуба.");
        if(state.Name==null){using var c=database.Open();using var t=c.BeginTransaction();Database.Put(c,t,"settings",ClubSetting,Database.Json(new ServerClubSetting(name)));t.Commit();}
        return ClubState();
    }}
    internal string RequireClub(string? supplied=null){lock(gate){var s=ClubState();if(s.Conflict||s.Name==null)throw new InvalidDataException("Сначала настройте единственный клуб сервера и устраните конфликт старых регистраций.");
        if(!string.IsNullOrWhiteSpace(supplied)&&!string.Equals(s.Name,supplied.Trim(),StringComparison.Ordinal))throw new InvalidDataException("Этот сервер обслуживает только клуб "+s.Name+".");
        return s.Name;
    }}
    public object Create(RegisterAgent r) { lock(gate) { r=r with{Club=RequireClub(r.Club)}; var id=Guid.NewGuid().ToString("N"); var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32)); var serviceToken=Convert.ToHexString(RandomNumberGenerator.GetBytes(32)); var created=new AgentRecord(id,r.Name.Trim(),r.Club.Trim(),Secrets.Hash(token),null,null,[],Secrets.Hash(serviceToken)); Save(created); records.Add(created); return new { id, token, serviceToken }; } }
    public EnrollmentCreated[] CreateBatch(EnrollmentRow[] rows) { lock(gate) {
        rows=rows.Select(r=>r with{Club=RequireClub(r.Club)}).ToArray();
        var names=new HashSet<(string,string)>();
        foreach(var r in rows) {var pair=(r.Club.Trim().ToUpperInvariant(),r.Name.Trim().ToUpperInvariant());if(!names.Add(pair)||records.Any(a=>string.Equals(a.Name,r.Name.Trim(),StringComparison.OrdinalIgnoreCase)&&string.Equals(a.Club,r.Club.Trim(),StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException("Повторяющийся ПК: "+r.Club+" / "+r.Name);}
        var created=new List<AgentRecord>();var results=new List<EnrollmentCreated>();
        foreach(var r in rows){var id=Guid.NewGuid().ToString("N");var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));var serviceToken=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));created.Add(new(id,r.Name.Trim(),r.Club.Trim(),Secrets.Hash(token),null,null,[],Secrets.Hash(serviceToken)));results.Add(new(r.Machine,r.Name,r.Club,id,token,serviceToken));}
        SaveMany(created);records.AddRange(created);return results.ToArray();
    } }
    public string? ReissueInitialAgentToken(string id){lock(gate){var i=records.FindIndex(a=>a.Id==id&&a.LastSeen==null&&a.Snapshot==null);if(i<0)return null;var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));var old=records[i];records[i]=old with{TokenHash=Secrets.Hash(token)};try{Save(records[i]);}catch{records[i]=old;throw;}return token;}}
    // Updater and deployment checks do not materialize the full fleet or copy its histories.
    public bool PcBusy(string id){lock(gate){var a=records.Find(x=>x.Id==id);return a==null||ExpiredCopy(a).Jobs.Any(j=>j.State is "queued" or "delivered");}}
    public bool PcServiceOnline(string id,string? version=null){lock(gate){var a=records.Find(x=>x.Id==id);return a!=null&&ServiceOnline(a)&&(version==null||a.ServiceVersion==version);}}
    public Job? ActiveServiceJob(string id){lock(gate){var a=records.Find(x=>x.Id==id);return a?.Jobs.FirstOrDefault(j=>MaintenanceJobs.Privileged(j.Kind)&&(j.State is "queued" or "delivered"));}}
    public bool HasSnapshot(string id){lock(gate)return records.Any(a=>a.Id==id&&a.Snapshot!=null);}
    public bool Exists(string id){lock(gate)return records.Any(a=>a.Id==id);}
    public bool Auth(string id,string token,bool service=false) { lock(gate) return records.Find(a=>a.Id==id) is {} a && (service?a.ServiceTokenHash:a.TokenHash) is {} hash && Secrets.Match(token,hash); }
    static bool ServiceOnline(AgentRecord a) => a.ServiceLastSeen is {} t && DateTimeOffset.UtcNow-t<TimeSpan.FromSeconds(45);
    public Job? JobStatus(string id,string job,string club){lock(gate){var a=records.Find(x=>x.Id==id&&string.Equals(x.Club,club,StringComparison.OrdinalIgnoreCase));return a==null?null:ExpiredCopy(a).Jobs.FirstOrDefault(j=>j.Id==job);}}
    public bool SetPins(string[] ids,string pin){
        var unique=ids.Distinct(StringComparer.Ordinal).ToArray();
        // Independent random salts, even when administrators select a shared PIN for several PCs.
        lock(gate){if(unique.Any(id=>!records.Any(a=>a.Id==id)))return false;}
        var verifiers=unique.ToDictionary(id=>id,_=>AdminPins.Create(pin),StringComparer.Ordinal);
        lock(gate){if(unique.Any(id=>!records.Any(a=>a.Id==id)))return false;var updates=unique.Select(id=>records.First(a=>a.Id==id) with{AdminPin=verifiers[id],Snapshot=records.First(a=>a.Id==id).Snapshot is {} s?s with{MaintenanceAllowed=false}:null}).ToArray();SaveMany(updates);foreach(var a in updates){records[records.FindIndex(x=>x.Id==a.Id)]=a;pinGrants.Remove(a.Id);}Changed?.Invoke();return true;}
    }
    public IResult VerifyPin(string id,string? pin){lock(gate){
        var a=records.Find(x=>x.Id==id);if(a?.AdminPin is not {} v)return Results.StatusCode(403);
        var now=DateTimeOffset.UtcNow;if(v.BlockedUntil is {} until&&until>now)return Results.StatusCode(429);
        if(!AdminPins.Valid(pin)||!AdminPins.Verify(pin!,v)){
            var count=v.BlockedUntil!=null?1:v.Failures+1;Save(a with{AdminPin=v with{Failures=count,BlockedUntil=count>=5?now.AddMinutes(5):null}});return Results.StatusCode(count>=5?429:403);
        }
        if(v.Failures!=0||v.BlockedUntil!=null)Save(a with{AdminPin=v with{Failures=0,BlockedUntil=null}});
        var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));var expires=now.AddMinutes(5);pinGrants[id]=new(AdminPins.Hash(token),expires);return Results.Ok(new AdminPinGrant(token,expires));
    }}
    public AdminPinStatus PinStatus(string id,string? token){lock(gate){var configured=records.Any(a=>a.Id==id&&a.AdminPin!=null);if(!configured||!AdminPins.ValidSession(token)||!pinGrants.TryGetValue(id,out var grant))return new(configured,false);if(grant.ExpiresAt<=DateTimeOffset.UtcNow){pinGrants.Remove(id);return new(configured,false);}return new(true,CryptographicOperations.FixedTimeEquals(Convert.FromHexString(grant.Hash),Convert.FromHexString(AdminPins.Hash(token!))));}}
    public string? ClubOf(string id){lock(gate)return records.Find(x=>x.Id==id)?.Club;}
    public string? ActiveInstall(string id,string jobId){lock(gate){var a=records.Find(x=>x.Id==id);return a?.Jobs.FirstOrDefault(j=>j.Id==jobId&&j.State=="delivered"&&CentralAssets.KindValid(j.Kind))?.Kind;}}
    internal Snapshot? RgbSnapshot(string id){lock(gate){var a=records.Find(x=>x.Id==id);return a?.LastSeen is {} t&&DateTimeOffset.UtcNow-t<TimeSpan.FromSeconds(45)?a.Snapshot:null;}}
    internal (StationInventory? Inventory,Job[] Jobs) HealthContext(string id){lock(gate){var a=records.Find(a=>a.Id==id);if(a==null)return (null,[]);var s=a.Snapshot;return (s==null?null:new(s.InventoryAt,s.Devices,s.Displays??[],a.LastSeen is {} t&&DateTimeOffset.UtcNow-t<TimeSpan.FromSeconds(45),s.InventoryError),a.Jobs.ToArray());}}
    public bool AgentWrite(string id,string token,Action action){lock(gate){if(!Auth(id,token))return false;action();return true;}}
    public IResult ServiceWrite(string id,string token,Func<IResult> action){lock(gate){return Auth(id,token,true)?action():Results.Unauthorized();}}
    public bool Remove(string id,Action? removed=null) { lock(gate) { if(!records.Any(a=>a.Id==id))return false; using(var c=database.Open())using(var t=c.BeginTransaction()){Database.Execute(c,t,"DELETE FROM agents WHERE id=$id",("$id",id));Database.Execute(c,t,"DELETE FROM hardware_latest WHERE id=$id",("$id",id));Database.Execute(c,t,"DELETE FROM hardware_points WHERE id=$id",("$id",id));Database.Execute(c,t,"DELETE FROM software WHERE id=$id",("$id",id));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id","peripheral-baseline:"+id));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id","component-baseline:"+id));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",EquipmentHistory.Key(id)));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",AiTuning.Key(id)));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",AiPerformance.Key(id)));t.Commit();}records.RemoveAll(a=>a.Id==id);pinGrants.Remove(id);removed?.Invoke();return true; } }
    public object[] Batch(BatchJob req) { lock(gate) { return req.AgentIds.Distinct().Select(id => {
        var a=records.Find(x=>x.Id==id);
        object Status(string status)=>new {id,status,jobId=(string?)null};
        if(a==null)return Status("not-found");
        a=ExpiredCopy(a);
        if(MaintenanceJobs.Servicing(req.Kind)&&(!req.ConfirmServicing||req.AgentIds.Length!=1))return Status("not-ready");
        if(a.Jobs.Any(j=>j.State is "queued" or "delivered"))return Status("busy");
        if(MaintenanceJobs.Privileged(req.Kind)) { if(!ServiceOnline(a))return Status("service-offline"); if(MaintenanceJobs.Fix(req.Kind)&&!a.FixesReady)return Status("old-service"); if(MaintenanceJobs.GameNetwork(req.Kind)&&!a.GameNetworkReady)return Status("old-service"); if(MaintenanceJobs.BootHealth(req.Kind)&&!a.BootHealthReady)return Status("old-service"); if(MaintenanceJobs.StorageHealth(req.Kind)&&!a.StorageHealthReady)return Status("old-service"); if(MaintenanceJobs.Servicing(req.Kind)&&!a.WindowsServicingReady)return Status("old-service"); if(MaintenanceJobs.WindowsHealth(req.Kind)&&!a.WindowsHealthReady)return Status("old-service"); if(MaintenanceJobs.PackageStage(req.Kind)&&!a.ZapretStageReady)return Status("old-service"); if(MaintenanceJobs.ZapretNetworkFix(req.Kind)&&!a.ApexNetworkReady)return Status("network-profile-not-ready"); if(MaintenanceJobs.WarpFix(req.Kind)&&!a.WarpFallbackReady)return Status("warp-profile-not-ready"); if(req.Kind=="update-steam"&&!MaintenanceJobs.SupportsSteamUpdate(a.ServiceVersion))return Status("old-service"); if(MaintenanceJobs.Restart(req.Kind)&&!MaintenanceJobs.SupportsRestart(a.ServiceVersion))return Status("old-service"); if(req.Kind=="restart-firmware"&&!a.FirmwareRestartReady)return Status("firmware-unavailable"); if(req.Kind=="update-software-scan"&&!MaintenanceJobs.SupportsSoftwareRefresh(a.ServiceVersion))return Status("old-service"); if(req.Kind.StartsWith("update-")&&!ReleaseVersion.ServiceCompatible(a.ServiceVersion))return Status("old-service"); if(MaintenanceJobs.NeedsAutomation(req.Kind)&&!a.AutomationReady)return Status("automation-not-ready"); }
        else {
            if(a.LastSeen is not {} t || DateTimeOffset.UtcNow-t>=TimeSpan.FromSeconds(45))return Status("offline");
            if(req.Kind.StartsWith("rgb-")) { if(a.Snapshot?.AgentVersion!="0.3.0"&&!DeviceTests.Supports(a.Snapshot?.AgentVersion))return Status("old-agent"); if(!a.Snapshot.MaintenanceAllowed)return Status("not-ready"); }
        }
        var j=Queue(id,req.Kind,req.Color); return (object)new {id,status=j?.State??"not-found",jobId=j?.State=="queued"?j.Id:null};
    }).ToArray(); } }
    public Job? QueueBrowserRollback(string id,string backup){lock(gate){var a=records.Find(x=>x.Id==id);if(a==null)return null;a=ExpiredCopy(a);Job Reject(string state)=>new("",MaintenanceJobs.BrowserRollback,DateTimeOffset.UtcNow,state);if(a.Jobs.Any(j=>j.State is "queued" or "delivered"))return Reject("busy");if(!ServiceOnline(a)||!a.FixesReady||!a.BrowserRollbackReady)return Reject("old-service");var last=a.Jobs.LastOrDefault(j=>j.Kind=="fix-browser-privacy"||j.Kind==MaintenanceJobs.BrowserRollback||j.Kind.StartsWith("browser-",StringComparison.Ordinal));if(last?.Id!=backup||last.Kind!="fix-browser-privacy"||last.State!="completed")return Reject("not-ready");return Queue(id,MaintenanceJobs.BrowserRollback,backup);}}
    static bool SignalReady(Snapshot? s)=>s?.Rgb is {} w&&w.At<=DateTimeOffset.UtcNow.AddMinutes(1)&&DateTimeOffset.UtcNow-w.At<=TimeSpan.FromSeconds(90)&&RgbControllers.Valid(w,DateTimeOffset.UtcNow)&&w.Processes.All(p=>p.Key=="signalrgb"?p.State=="observed":p.State=="not-observed");
    public Job? Queue(string id,string kind,string? color=null) { lock(gate) { var a=records.Find(a=>a.Id==id); if(a==null)return null; a=ExpiredCopy(a); if(a.Jobs.Any(j=>j.State is "queued" or "delivered"))return new("",kind,DateTimeOffset.UtcNow,"busy"); if(kind==OpenRgbCommand.Kind){if(a.LastSeen is not {} rgbTime||DateTimeOffset.UtcNow-rgbTime>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline");if(a.AdminPin==null||!a.PinProtection||a.Snapshot?.MaintenanceAllowed!=true||!OpenRgbCommand.Ready(a.Snapshot.Rgb,color,DateTimeOffset.UtcNow))return new("",kind,DateTimeOffset.UtcNow,"old-agent");} if(MaintenanceJobs.SignalRgb(kind)){if(a.LastSeen is not {} rgbSeen||DateTimeOffset.UtcNow-rgbSeen>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline");if(a.AdminPin==null||!a.PinProtection||a.Snapshot?.MaintenanceAllowed!=true||!SignalReady(a.Snapshot))return new("",kind,DateTimeOffset.UtcNow,"old-agent");} if(GameRecovery.Guide(kind)!=null){if(a.LastSeen is not {} seenRecovery||DateTimeOffset.UtcNow-seenRecovery>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline");if(a.Snapshot?.GameRecoveryReady!=true||a.AdminPin==null||!a.PinProtection)return new("",kind,DateTimeOffset.UtcNow,"old-agent");} if(LauncherReview.Valid(kind)){if(a.LastSeen is not {} last||DateTimeOffset.UtcNow-last>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline");if(!LauncherReview.SupportsKind(kind,a.Snapshot?.AgentVersion))return new("",kind,DateTimeOffset.UtcNow,"old-agent");} if(kind=="agent-fullscreen") { if(a.LastSeen is not {} fullSeen || DateTimeOffset.UtcNow-fullSeen>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline");if(!MaintenanceJobs.SupportsFullscreen(a.Snapshot?.AgentVersion))return new("",kind,DateTimeOffset.UtcNow,"old-agent"); } if(kind=="device-test") { if(a.LastSeen is not {} seen || DateTimeOffset.UtcNow-seen>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline"); if(!DeviceTests.Supports(a.Snapshot?.AgentVersion))return new("",kind,DateTimeOffset.UtcNow,"old-agent"); } var j=new Job(Guid.NewGuid().ToString("N"),kind,DateTimeOffset.UtcNow,Color:color); a=Copy(a);a.Jobs.Add(j); if(a.Jobs.Count>100)a.Jobs.RemoveAt(0);Save(a);Changed?.Invoke();Queued?.Invoke(id,MaintenanceJobs.Privileged(kind));return j; } }
    static bool Expire(AgentRecord a) { var changed=false; var now=DateTimeOffset.UtcNow; for(int i=0;i<a.Jobs.Count;i++){var j=a.Jobs[i]; if(MaintenanceJobs.Restart(j.Kind)&&j.State=="delivered"&&now-j.Created>TimeSpan.FromHours(24))a.Jobs[i]=j with {State="expired",Progress=null,Result="Нет подтверждения перезагрузки за 24 часа.",Updated=now}; else if((j.State=="queued" || (j.State=="delivered" && !MaintenanceJobs.Privileged(j.Kind))) && now-j.Created>TimeSpan.FromMinutes((MaintenanceJobs.Servicing(j.Kind)||j.Kind==MaintenanceJobs.BrowserRollback||j.Kind is "restart-pc" or "restart-firmware" or "agent-fullscreen" or OpenRgbCommand.Kind)?2:j.State=="delivered"?120:30)) a.Jobs[i]=j with { State="expired", Updated=now };if(!ReferenceEquals(j,a.Jobs[i]))changed=true;} return changed; }
    public Job? Poll(string id,Snapshot? s,bool service,ServiceHeartbeat? heartbeat=null,bool pause=false,string? adminSession=null,bool pinProtection=false,bool stationTools=false) { lock(gate) { var i=records.FindIndex(a=>a.Id==id); if(i<0)return null; var a=records[i]; a=Copy(ExpiredCopy(a));
        if(!service&&a.AdminPin!=null&&!PinStatus(id,adminSession).SessionValid){if(s!=null)s=s with{MaintenanceAllowed=false};else if(a.Snapshot?.MaintenanceAllowed==true)s=a.Snapshot with{MaintenanceAllowed=false};}
        if((!service&&(a.PinProtection!=pinProtection||a.StationTools!=stationTools))||(s!=null && !SameSnapshot(a.Snapshot,s)) || (service && (a.ServiceVersion!=(heartbeat?.Version??"0.3.0")||a.AutomationReady!=(heartbeat?.AutomationReady??false)||a.FirmwareRestartReady!=(heartbeat?.FirmwareRestartReady??false)||a.FixesReady!=(heartbeat?.FixesReady??false)||a.ApexNetworkReady!=(heartbeat?.ApexNetworkReady??false)||a.ZapretStageReady!=(heartbeat?.ZapretStageReady??false)||a.WarpFallbackReady!=(heartbeat?.WarpFallbackReady??false)||a.WindowsHealthReady!=(heartbeat?.WindowsHealthReady??false)||a.WindowsServicingReady!=(heartbeat?.WindowsServicingReady??false)||a.StorageHealthReady!=(heartbeat?.StorageHealthReady??false)||a.BootHealthReady!=(heartbeat?.BootHealthReady??false)||a.GameNetworkReady!=(heartbeat?.GameNetworkReady??false)||a.BrowserRollbackReady!=(heartbeat?.BrowserRollbackReady??false))))Changed?.Invoke();
        a=service?a with { ServiceLastSeen=DateTimeOffset.UtcNow, ServiceVersion=heartbeat?.Version??"0.3.0", AutomationReady=heartbeat?.AutomationReady??false,FirmwareRestartReady=heartbeat?.FirmwareRestartReady??false, FixesReady=heartbeat?.FixesReady??false, ApexNetworkReady=heartbeat?.ApexNetworkReady??false,ZapretStageReady=heartbeat?.ZapretStageReady??false,WarpFallbackReady=heartbeat?.WarpFallbackReady??false,WindowsHealthReady=heartbeat?.WindowsHealthReady??false,WindowsServicingReady=heartbeat?.WindowsServicingReady??false,StorageHealthReady=heartbeat?.StorageHealthReady??false,BootHealthReady=heartbeat?.BootHealthReady??false,GameNetworkReady=heartbeat?.GameNetworkReady??false,BrowserRollbackReady=heartbeat?.BrowserRollbackReady??false }:a with { LastSeen=DateTimeOffset.UtcNow,Snapshot=s??a.Snapshot,PinProtection=pinProtection,StationTools=stationTools }; if(pause){Save(a);return null;} var n=a.Jobs.FindIndex(j=>j.State=="delivered" && MaintenanceJobs.Privileged(j.Kind)==service); if(service&&n>=0&&heartbeat?.JobId==a.Jobs[n].Id&&heartbeat.Progress!=null&&a.Jobs[n].Progress!=heartbeat.Progress){a.Jobs[n]=a.Jobs[n] with { Progress=heartbeat.Progress };Changed?.Invoke();} Job? job=n>=0?a.Jobs[n]:null; if(job!=null&&service&&job.Kind==MaintenanceJobs.BrowserRollback&&heartbeat?.BrowserRollbackReady!=true){Save(a);return null;} if(job!=null&&service&&MaintenanceJobs.GameNetwork(job.Kind)&&heartbeat?.GameNetworkReady!=true){Save(a);return null;} if(job!=null&&service&&MaintenanceJobs.BootHealth(job.Kind)&&heartbeat?.BootHealthReady!=true){Save(a);return null;} if(job!=null&&service&&MaintenanceJobs.StorageHealth(job.Kind)&&heartbeat?.StorageHealthReady!=true){Save(a);return null;} if(job!=null&&service&&MaintenanceJobs.Servicing(job.Kind)&&heartbeat?.WindowsServicingReady!=true){Save(a);return null;} if(job!=null&&service&&MaintenanceJobs.WindowsHealth(job.Kind)&&heartbeat?.WindowsHealthReady!=true){Save(a);return null;} if(job!=null&&service&&MaintenanceJobs.PackageStage(job.Kind)&&heartbeat?.ZapretStageReady!=true){Save(a);return null;} if(job!=null&&service&&MaintenanceJobs.Fix(job.Kind)&&heartbeat?.FixesReady!=true){Save(a);return null;} if(job!=null&&service&&job.Kind=="update-steam"&&!MaintenanceJobs.SupportsSteamUpdate(heartbeat?.Version)){Save(a);return null;} if(job!=null&&service&&MaintenanceJobs.Restart(job.Kind)&&!MaintenanceJobs.SupportsRestart(heartbeat?.Version)){Save(a);return null;} if(job!=null&&service&&job.Kind=="update-software-scan"&&!MaintenanceJobs.SupportsSoftwareRefresh(heartbeat?.Version)){Save(a);return null;} if(job!=null&&service&&job.Kind.StartsWith("update-")&&!ReleaseVersion.ServiceCompatible(heartbeat?.Version)){Save(a);return null;} n=a.Jobs.FindIndex(j=>j.State=="queued" && MaintenanceJobs.Privileged(j.Kind)==service); if(job!=null&&job.Kind==OpenRgbCommand.Kind&&(!OpenRgbCommand.Ready(a.Snapshot?.Rgb,job.Color,DateTimeOffset.UtcNow)||a.Snapshot?.MaintenanceAllowed!=true||!PinStatus(id,adminSession).SessionValid)){Save(a);return null;} if(job!=null&&MaintenanceJobs.SignalRgb(job.Kind)&&(!SignalReady(a.Snapshot)||a.Snapshot?.MaintenanceAllowed!=true||!PinStatus(id,adminSession).SessionValid)){Save(a);return null;} if(job!=null&&GameRecovery.Guide(job.Kind)!=null&&((s??a.Snapshot)?.GameRecoveryReady!=true||!PinStatus(id,adminSession).SessionValid)){Save(a);return null;} if(job!=null&&LauncherReview.Valid(job.Kind)&&!LauncherReview.SupportsKind(job.Kind,(s??a.Snapshot)?.AgentVersion)){Save(a);return null;} if(job!=null&&job.Kind=="agent-fullscreen"&&!MaintenanceJobs.SupportsFullscreen((s??a.Snapshot)?.AgentVersion)){Save(a);return null;} if(job==null && n>=0 && (a.Jobs[n].Kind!="agent-fullscreen"||MaintenanceJobs.SupportsFullscreen((s??a.Snapshot)?.AgentVersion)) && (a.Jobs[n].Kind!=OpenRgbCommand.Kind||(OpenRgbCommand.Ready(a.Snapshot?.Rgb,a.Jobs[n].Color,DateTimeOffset.UtcNow)&&a.Snapshot?.MaintenanceAllowed==true&&PinStatus(id,adminSession).SessionValid)) && (!MaintenanceJobs.SignalRgb(a.Jobs[n].Kind)||(SignalReady(a.Snapshot)&&a.Snapshot?.MaintenanceAllowed==true&&PinStatus(id,adminSession).SessionValid)) && (GameRecovery.Guide(a.Jobs[n].Kind)==null||((s??a.Snapshot)?.GameRecoveryReady==true&&PinStatus(id,adminSession).SessionValid)) && (!LauncherReview.Valid(a.Jobs[n].Kind)||LauncherReview.SupportsKind(a.Jobs[n].Kind,(s??a.Snapshot)?.AgentVersion)) && (!service||!a.Jobs[n].Kind.StartsWith("update-")||ReleaseVersion.ServiceCompatible(heartbeat?.Version)) && (a.Jobs[n].Kind!="update-software-scan"||MaintenanceJobs.SupportsSoftwareRefresh(heartbeat?.Version)) && (!MaintenanceJobs.Fix(a.Jobs[n].Kind)||heartbeat?.FixesReady==true) && (a.Jobs[n].Kind!=MaintenanceJobs.BrowserRollback||heartbeat?.BrowserRollbackReady==true) && (!MaintenanceJobs.GameNetwork(a.Jobs[n].Kind)||heartbeat?.GameNetworkReady==true) && (!MaintenanceJobs.BootHealth(a.Jobs[n].Kind)||heartbeat?.BootHealthReady==true) && (!MaintenanceJobs.StorageHealth(a.Jobs[n].Kind)||heartbeat?.StorageHealthReady==true) && (!MaintenanceJobs.Servicing(a.Jobs[n].Kind)||heartbeat?.WindowsServicingReady==true) && (!MaintenanceJobs.WindowsHealth(a.Jobs[n].Kind)||heartbeat?.WindowsHealthReady==true) && (!MaintenanceJobs.ZapretNetworkFix(a.Jobs[n].Kind)||heartbeat?.ApexNetworkReady==true) && (!MaintenanceJobs.WarpFix(a.Jobs[n].Kind)||heartbeat?.WarpFallbackReady==true) && (!MaintenanceJobs.PackageStage(a.Jobs[n].Kind)||heartbeat?.ZapretStageReady==true) && (a.Jobs[n].Kind!="update-steam"||MaintenanceJobs.SupportsSteamUpdate(heartbeat?.Version)) && (!MaintenanceJobs.Restart(a.Jobs[n].Kind)||MaintenanceJobs.SupportsRestart(heartbeat?.Version)) && (a.Jobs[n].Kind!="restart-firmware"||heartbeat?.FirmwareRestartReady==true)) { job=a.Jobs[n] with { State="delivered",Updated=DateTimeOffset.UtcNow }; a.Jobs[n]=job;Changed?.Invoke(); } Save(a); return job; } }
    public bool Complete(string id,string jobId,JobResult r,bool service) { lock(gate) { var a=records.Find(a=>a.Id==id); if(a==null)return false; a=ExpiredCopy(a); var i=a.Jobs.FindIndex(j=>j.Id==jobId); if(i<0 || MaintenanceJobs.Privileged(a.Jobs[i].Kind)!=service||!DiagnosticFindings.Valid(a.Jobs[i].Kind,r.Findings)||r.Findings!=null&&!service||r.State!="completed"&&r.Findings?.Any(f=>f.State!="unknown")==true)return false; if(a.Jobs[i].State==r.State && a.Jobs[i].Result==r.Summary&&(a.Jobs[i].Findings??[]).SequenceEqual(r.Findings??[]))return true; if(a.Jobs[i].State!="delivered")return false; a=Copy(a);a.Jobs[i]=a.Jobs[i] with { State=r.State,Result=r.Summary,Findings=r.Findings,Progress=null,Updated=DateTimeOffset.UtcNow };Save(a);Changed?.Invoke();return true; } }
}
