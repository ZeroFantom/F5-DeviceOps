using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Hosting;
using F5.Shared;
using F5.SharedStartup;

#if F5_LINUX_UNIFIED
await LinuxRun.Dispatch(args, RunServer);
static async Task RunServer(string[] args, LinuxHost? localHost){
#endif
if(args is ["--prepare-openssh-client"] or ["--prepare-openssh-client","--interactive"]){Environment.ExitCode=await OpenSshClientSetup.Run(args.Length==2);return;}
if(args is ["--linux-server-self-test"]){await LinuxServer.SelfTest();return;}
if(args is ["--station-pool-self-test"]){GuestInferencePool.SelfTest();DeviceUseTests.Run();return;}
if(args is ["--game-trust-self-test"]){Store.GameTrustSelfTest();return;}
if(args is ["--peripheral-presence-self-test"]){PeripheralPresenceStore.SelfTest();AudioStatusStore.SelfTest();return;}
if(args is ["--startup-diagnostics-self-test"]){StartupDiagnostics.SelfTest();return;}
if(args is ["--operation-history-self-test"]){OperationTracker.SelfTest();return;}
if(args is ["--admin-key-self-test"]){await ServerAdminKey.SelfTest();return;}
if(args is ["--station-diagnostics-self-test"]){StationDiagnostics.SelfTest();StationRecommendations.SelfTest();LiveProcesses.SelfTest();return;}
if(args is ["--diagnostic-store-self-test"]){await DiagnosticStore.SelfTestAsync();DependencyDiagnostics.SelfTest();return;}
if(args is ["--worker-diagnostics-self-test"]){await WorkerDiagnostics.SelfTestAsync();return;}
if(args is ["--api-diagnostics-self-test"]){await ApiDiagnostics.SelfTestAsync();return;}
if(args is ["--scenario-mcp"]){await ScenarioMcp.Run(Console.In,Console.Out);return;}
if(args is ["--peripheral-mcp"]){await ScenarioMcp.Run(Console.In,Console.Out,peripheral:true);return;}
if(args.Length>0&&args[0] is "--guest-scenario-public-key" or "--guest-scenario-sign" or "--guest-scenario-verify" or "--guest-graph-sign" or "--guest-graph-verify"){Environment.ExitCode=GuestScenarioTool.Run(args);return;}
if(args is ["--software-status-self-test"]){NetworkPackages.SelfTest();GameDiagnostics.SelfTest();GameRepairCatalog.SelfTest();LauncherMaintenance.SelfTest();LauncherWorkflow.SelfTest();Store.LauncherWorkflowSelfTest();Store.NvidiaAppTermsSelfTest();Store.DesktopWaitSelfTest();Store.MouseUpdateSelfTest();GameRecoveryEvidence.SelfTest();Store.GameRecoveryReviewSelfTest();Store.TargetGameUpdateSelfTest();GameUpdatePlanner.SelfTest();GameUpdateReservations.SelfTest();ClubStorage.GameBackupSelfTest();RgbRecommendation.SelfTest();Environment.ExitCode=SoftwareStatus.SelfTest()?0:1;return;}
if(args is ["--updater-release-self-test"]){UpdaterSelfRelease.SelfTest();return;}
if(args is ["--ssh-deployment-self-test"]){Releases.SelfTest();LanIdentity.SelfTest();NasLocalDns.SelfTest();ClubStorage.TrashSelfTest();ClubStorage.InitializationProbeSelfTest();await ClubStorage.LocalStorageSelfTest();SshDeployment.InitializationIdentitySelfTest();await InitializationTls.SelfTest();LanPeripheralIdentity.SelfTest();LanLabels.SelfTest();LanVendor.SelfTest();SshDeployment.SelfTest();StationSshTrust.SelfTest();RemoteDeployment.SelfTest();OpenSshClientSetup.SelfTest();ServerInitialization.SelfTest();InitializationSession.SelfTest();InitializationOwner.SelfTest();await InitializationEndpoints.SelfTest();BootstrapBundles.SelfTest();await BootstrapLocalTest.Run();StationRecoveryLedger.SelfTest();Store.ClubPinSelfTest();LocalTls.SelfTest();HealthAssessment.SelfTest();AdminAiContext.SelfTest();AdminAiTools.SelfTest();AdminAiStation.SelfTest();AdminAiPerformance.SelfTest();AdminAiModel.SelfTest();AdminAiPolicy.SelfTest();LocalAiMemory.SelfTest();ComponentInventory.SelfTest();EquipmentHistory.PersistenceTest();AutomaticPassport.SelfTest();FleetInventory.SelfTest();PeripheralConfirmation.SelfTest();EquipmentRuntime.SelfTest();MaintenanceTrends.SelfTest();FleetMaintenance.SelfTest();ConfigurationProfiles.SelfTest();ClubMap.SelfTest();HardwareStore.EquipmentSummaryTest();GuestInferencePool.SelfTest();DeviceUseTests.Run();AiTuning.SelfTest();AiPerformance.PersistenceTest();AiDownloadSlots.PersistenceTest();ModelCacheCatalog.SelfTest().GetAwaiter().GetResult();ModelCacheJobs.PersistenceTest();ClubRgbProfiles.PersistenceTest();DesktopLayouts.DispatchSelfTest();StationGroups.SelfTest();WebsitePolicies.SelfTest();await DownloadPolicies.SelfTest();NetworkTrafficStore.SelfTest();AltHistory.SelfTest();RouterTrafficLimits.SelfTest();ClubAnalytics.SelfTest();StationCompatibility.SelfTest();ClubCompatibilityMonitor.SelfTest();ClubCompatibilityPolicy.SelfTest();OperationTracker.SelfTest();GuestTickets.SelfTest();AdminAccounts.SelfTest();SignedGuestScenarios.SelfTest();GuestScenarioGraph.SelfTest();SignedGuestScenarioGraphs.SelfTest();GuestGraphLibrary.SelfTest();GuestScenarioDraftStore.SelfTest();GuestGraphDraftStore.SelfTest();GuestScenarioLibrary.SelfTest();ServerScenarioTrust.SelfTest();GuestFeedback.SelfTest();GuestLanGames.SelfTest();GuestGamePresets.SelfTest();GuestLanRooms.SelfTest();GuestGamingTransfers.SelfTest();PeripheralAssets.SelfTest();PeripheralPresenceStore.SelfTest();AudioStatusStore.SelfTest();PowerControl.SelfTest();GuestAccounts.SelfTest();GuestFriends.SelfTest();await FaceitLinks.SelfTest();return;}
if(args is ["--telegram-self-test"]){TelegramWidgets.SelfTest();TelegramClub.MenuSelfTest();InitializationTelegram.SelfTest();StaffInvitations.SelfTest();HealthAlerts.PersistenceTest();EquipmentAlerts.PersistenceTest();GuestTicketAlerts.PersistenceTest();if(!TelegramClub.SelfTest()){Environment.ExitCode=1;return;}await TelegramClub.AccountsSelfTest();return;}

if(args is ["--configure-guest-scenario-trust"]){Environment.ExitCode=ServerScenarioTrust.Run();return;}
if(args is ["--backup-data"] or ["--backup-data","--interactive"]){try{Console.WriteLine("Резервная копия: "+ServerDataSafety.Backup(ServerDataSafety.DataDirectory()));}catch(Exception e){Console.Error.WriteLine("Резервная копия не создана: "+e.Message);Environment.ExitCode=1;}if(args.Length==2&&!Console.IsInputRedirected){Console.WriteLine("Нажмите Enter, чтобы закрыть окно.");Console.ReadLine();}return;}
if(args is ["--export-encrypted-backup",var exportSource,var exportArchive]){
    byte[]? backupKey=null;
    try{backupKey=ServerDataSafety.ReadBackupKey();ServerDataSafety.ExportEncryptedBackup(exportSource,exportArchive,backupKey);Console.WriteLine("Зашифрованный снимок экспортирован и проверен.");}
    catch(Exception e){Console.Error.WriteLine("Экспорт отклонён: "+e.GetType().Name);Environment.ExitCode=1;}
    finally{if(backupKey!=null)CryptographicOperations.ZeroMemory(backupKey);}
    return;
}
if(args is ["--verify-encrypted-backup",var verifyArchive]){
    byte[]? backupKey=null;
    try{backupKey=ServerDataSafety.ReadBackupKey();ServerDataSafety.VerifyEncryptedBackup(verifyArchive,backupKey);Console.WriteLine("Подлинность относительно ключа и целостность архива подтверждены.");}
    catch(Exception e){Console.Error.WriteLine("Архив не подтверждён: "+e.GetType().Name);Environment.ExitCode=1;}
    finally{if(backupKey!=null)CryptographicOperations.ZeroMemory(backupKey);}
    return;
}
if(args is ["--stage-encrypted-backup",var encryptedSource,var encryptedDestination]){
    byte[]? backupKey=null;
    try{
        backupKey=ServerDataSafety.ReadBackupKey();
        ServerDataSafety.StageEncryptedBackup(encryptedSource,encryptedDestination,backupKey);
        Console.WriteLine("Архив расшифрован и проверен в отдельном каталоге. Сервер не запущен. Перед восстановлением сверьте клуб и актуальность регистраций.");
    }catch(Exception e){Console.Error.WriteLine("Подготовка зашифрованного снимка отклонена. "+e.GetType().Name);Environment.ExitCode=1;}
    finally{if(backupKey!=null)CryptographicOperations.ZeroMemory(backupKey);}
    return;
}
if(args is ["--stage-backup",var stageSource, var stageDestination]){
    try{ServerDataSafety.StageBackup(stageSource,stageDestination);Console.WriteLine("Проверенный снимок подготовлен в отдельном каталоге. Сервер не запущен, действующая база не изменена.");}
    catch(Exception e){Console.Error.WriteLine("Подготовка снимка отклонена: "+e.GetType().Name);Environment.ExitCode=1;}
    return;
}
if(args is ["--verify-backup"]){try{ServerDataSafety.VerifyBackup(ServerDataSafety.DataDirectory());Console.WriteLine("Целостность резервной копии подтверждена.");}catch(Exception e){Console.Error.WriteLine("Снимок не подтверждён: "+e.GetType().Name);Environment.ExitCode=1;}return;}
if(args is ["--backup-if-due",var hoursText]){
    try{
        if(!int.TryParse(hoursText,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var hours)||hours is <1 or >720)throw new ArgumentException("Интервал: 1–720 часов.");
        var backup=ServerDataSafety.BackupIfDue(ServerDataSafety.DataDirectory(),hours);
        Console.WriteLine(backup==null?"Свежая проверенная резервная копия уже существует.":"Резервная копия: "+backup);
    }catch(Exception e){Console.Error.WriteLine("Плановое копирование не выполнено: "+e.Message);Environment.ExitCode=1;}
    return;
}
// Never fall through to a live server when an offline command has missing or extra arguments.
if(args.Length>0&&args[0] is "--stage-backup" or "--stage-encrypted-backup" or "--export-encrypted-backup" or "--verify-encrypted-backup" or "--verify-backup" or "--backup-data" or "--backup-if-due"){
    Console.Error.WriteLine("Неверные аргументы команды резервного копирования. Сервер не запущен.");
    Environment.ExitCode=1;return;
}
#if F5_LINUX_UNIFIED
if(args is not ([] or ["--urls", _] or ["--configured-https"])){LinuxRun.InvalidOptions();return;}
#endif
var startupStage="launch-options";
try{
if(args.Contains("--managed-service",StringComparer.Ordinal))throw new InvalidOperationException("Сервер F5 больше не запускается как служба. Используйте обычный запуск или --configured-https.");
ServerWindowIcon.Apply();
startupStage="https-configuration";
var serviceMode=args.Contains("--configured-https",StringComparer.Ordinal)||(args.Length==0&&OperatingSystem.IsWindows()&&File.Exists(ManagedServerSettings.SettingsPath));
ManagedServerSettings? hosted=null;
if(serviceMode){
    if(!OperatingSystem.IsWindows()||args.Length>1)throw new InvalidOperationException("Некорректный запуск сервера с настроенным HTTPS.");
    hosted=StartupDiagnostics.ReadHttpsSettings(ManagedServerSettings.SettingsPath);
}
startupStage="host-builder";
var builder = serviceMode?WebApplication.CreateBuilder(new WebApplicationOptions{Args=[],ContentRootPath=AppContext.BaseDirectory}):WebApplication.CreateBuilder(new WebApplicationOptions{Args=args,ContentRootPath=Directory.Exists(Path.Combine(AppContext.BaseDirectory,"wwwroot"))?AppContext.BaseDirectory:null});

// Keep startup/listening information and operational warnings. Routine HTTP
// traffic (including OAuth query strings) must not scroll through the console.
builder.Logging.AddFilter<Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider>("Microsoft.AspNetCore",LogLevel.Warning);
builder.Logging.AddFilter<Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider>("System.Net.Http.HttpClient",LogLevel.Warning);
if(Environment.GetEnvironmentVariable("F5_FACEIT_CLIENT_ID")!=null)
    builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics",LogLevel.Warning);
startupStage="data-directory";
var dataDir = ServerDataSafety.DataDirectory();
if(LinuxServerPackage.Bundled){
    try{LinuxServer.EnsurePrivate(dataDir);}
    catch(Exception e) when(e is IOException or UnauthorizedAccessException){
        Console.Error.WriteLine("Нужен личный каталог F5_DATA_DIR без ссылок с правами 0700.");
        Environment.ExitCode=1;return;
    }
}
FileStream dataLock;
try{dataLock=ServerDataSafety.Lock(dataDir);}
catch(Exception e) when(e is IOException or UnauthorizedAccessException){
    StartupDiagnostics.Record(startupStage,e);
    Console.Error.WriteLine("Не удалось открыть каталог данных F5 Server. Закройте другие экземпляры сервера или резервное копирование и проверьте доступ к каталогу.");
    Environment.ExitCode=1;return;
}
using var ownedDataLock=dataLock;
startupStage="linux-station-payload";
using var linuxPackage=LinuxServerPackage.Load();
startupStage="admin-key";
string key;
try{
    var supplied=Environment.GetEnvironmentVariable("F5_ADMIN_KEY");
    key=string.IsNullOrWhiteSpace(supplied)?ServerAdminKey.LoadOrCreate(dataDir):supplied;
    if(key.Length<32)throw new InvalidDataException("Некорректный ключ администратора (минимум 32 символа).");
}catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException){
    StartupDiagnostics.Record(startupStage,e);
    Console.Error.WriteLine("Не удалось прочитать или создать admin.key. Закройте программу, удерживающую файл, и повторите запуск. Проверьте права доступа и целостность ключа. Не удаляйте существующий ключ.");
    Environment.ExitCode=1;return;
}
startupStage="database-and-services";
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
var compatibilityMonitor=new ClubCompatibilityMonitor(database);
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
var updaterSelfRelease=new UpdaterSelfRelease(dataDir);
var hardware = new HardwareStore(database);
var stationGroups=new StationGroups(database);
var analytics=new ClubAnalytics(database);
store.DesktopReadyAfter=analytics.DesktopReadyAfter;
string? GameWindow(string id){
    try{
        if(!store.PcServiceOnline(id))return null;
        var now=DateTimeOffset.UtcNow;
        var policy=compatibilityPolicy.Read(id);
        // Explicit legacy approvals remain valid. Current agents report desktop access independently of recent input.
        var approval=policy.Policy.Mode=="ordinary"&&policy.Maintenance is {} window&&window.Until>now?window.Id:null;
        return analytics.RecoveryWindow(id,now,approval);
    }catch(Exception e) when(e is Microsoft.Data.Sqlite.SqliteException or InvalidDataException or System.Text.Json.JsonException){return null;}
}
store.GameMaintenanceWindow=id=>GameWindow(id);
var traffic=new NetworkTrafficStore(analytics){AddressesChanged=signals.Fleet};
store.NetworkTraffic=traffic;
var altHistory=new AltHistory(database);
var trafficLimits=new RouterTrafficLimits();
var live = new LiveProcesses(dataDir);
var recordings = new RecordingSessions(database);
store.RecordingActive=recordings.Busy;
var software = new SoftwareStore(database);
store.TargetGameUpdateAllowed=(id,kind)=>{
    try{
        if(!string.Equals(Environment.GetEnvironmentVariable("F5_TARGET_GAME_UPDATE_PILOT_STATION"),id,StringComparison.Ordinal)||
           releases.Target(id)?.State=="applying")return false;
        var now=DateTimeOffset.UtcNow;var sample=software.ReadSample(id);
        if(sample==null||sample.At>now.AddSeconds(5)||now-sample.At>TimeSpan.FromMinutes(3))return false;
        var key=GameRecovery.UpdateGame(kind);if(key==null)return false;
        var game=GameDiagnostics.VersionEvidence(key,sample,now);
        return game!=null&&game.ProductId==GameRecovery.UpdateAppId(kind)&&
            sample.Games.Count(x=>x.Launcher=="Steam"&&x.ProductId==game.ProductId)==1;
    }catch(Exception e) when(e is Microsoft.Data.Sqlite.SqliteException or InvalidDataException or System.Text.Json.JsonException){return false;}
};
var launcherMaintenance=new LauncherMaintenance(database,software);
store.LauncherClientPilotReady=(id,kind)=>{
    try{
        if(!string.Equals(Environment.GetEnvironmentVariable("F5_LAUNCHER_CLIENT_PILOT_STATION"),id,StringComparison.Ordinal)||
           GameWindow(id)==null||store.GameReviewPending(id)||releases.Target(id)?.State=="applying")return false;
        var product=LauncherWorkflow.FromKind(kind);if(product==null)return false;
        var sample=software.ReadSample(id);var now=DateTimeOffset.UtcNow;
        if(sample==null||sample.At>now.AddSeconds(5)||now-sample.At>TimeSpan.FromMinutes(3))return false;
        var client=(sample.Launchers??[]).Concat(sample.AdditionalLaunchers??[]).SingleOrDefault(x=>x.Key==product.Key);
        return client!=null&&LauncherLocation.Candidate(client)&&(product.Key!="steam"||client.Evidence=="Steam client manifest");
    }catch(Exception e) when(e is Microsoft.Data.Sqlite.SqliteException or InvalidDataException or System.Text.Json.JsonException){return false;}
};
var vendorCatalog = new VendorCatalog(initializationGate);
store.GHubUpdateAvailable=id=>software.ReadAssessments(id,vendorCatalog.View(),DateTimeOffset.UtcNow).Assessments
    .Any(x=>x is {Key:"ghub",State:"update",Source:"catalog",Stale:false}&&x.SourceUrl==VendorReleases.GHubNotes);
builder.Services.AddSingleton(vendorCatalog);
if (!string.Equals(Environment.GetEnvironmentVariable("F5_VENDOR_CATALOG"),"false",StringComparison.OrdinalIgnoreCase)) builder.Services.AddHostedService<VendorCatalog>(sp=>sp.GetRequiredService<VendorCatalog>());
startupStage="https-certificates";
AutomaticLocalHttps? automaticHttps=null;
InitializationTls? initializationTls=null;
if(hosted==null&&(OperatingSystem.IsWindows()||linuxPackage!=null)&&args.Length==0&&string.IsNullOrWhiteSpace(builder.Configuration["urls"])&&string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("F5_BOOTSTRAP_ORIGIN"))&& !string.Equals(Environment.GetEnvironmentVariable("F5_AUTO_HTTPS"),"false",StringComparison.OrdinalIgnoreCase)){
    try{
        if(OperatingSystem.IsWindows())automaticHttps=AutomaticLocalHttps.Prepare(dataDir);
        else if(AutomaticLocalHttps.SelectAddress() is {} lan)automaticHttps=LinuxServer.PrepareHttps(dataDir,lan);
        else Console.Error.WriteLine("Для первого запуска и подключения ПК нужен активный частный IPv4 в сети клуба.");
    }
    catch(Exception e){StartupDiagnostics.Record("automatic-https",e);Console.Error.WriteLine("Автоподготовка LAN HTTPS: "+e.GetType().Name);}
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
var stationRelease = new BundledStationRelease(dataDir,releases,bootstrap.ConfiguredReleaseKey);
bootstrap.LocalReleaseKey = () => stationRelease.LocalKey;
builder.Services.AddHostedService<BundledStationRelease>(_ => stationRelease);
builder.Services.AddHostedService<BootstrapEnrollment>(_=>bootstrap);
builder.Services.AddHostedService<AutomaticStationSshProbe>(sp=>new AutomaticStationSshProbe(database,store,bootstrap,dataDir,sp.GetRequiredService<ILogger<AutomaticStationSshProbe>>(),initializationGate));
builder.Services.AddHostedService<LanDiscovery>(sp => sp.GetRequiredService<LanDiscovery>());
if (OperatingSystem.IsWindows()) builder.Services.AddDataProtection().SetApplicationName("F5.DeviceOps.ClubStorage").PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir,"storage-keys"))).ProtectKeysWithDpapi(protectToLocalMachine:false);
else if(linuxPackage!=null)LinuxServer.ConfigureKeys(builder.Services,dataDir);
else builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
startupStage="host-build";
var app = builder.Build();
startupStage="endpoint-registration";
var diagnosticStore = app.Services.GetRequiredService<DiagnosticStore>();
var dependencyDiagnostics=app.Services.GetRequiredService<DependencyDiagnostics>();
traffic.Diagnostics=dependencyDiagnostics;
var workerDiagnostics = new WorkerDiagnostics(app.Logger, events.Audit, diagnosticStore);
void RegisterOperational(string name,Func<CancellationToken,Task> work)=>workerDiagnostics.Register(app.Lifetime,name,ct=>initializationGate.AfterReady(work,ct));
app.Use((HttpContext ctx, RequestDelegate next) => ApiDiagnostics.InvokeAsync(ctx, next, app.Logger, diagnosticStore));
app.Use(async (ctx, next) => {
    if (!ctx.Request.IsHttps && (ctx.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip))) { ctx.Response.StatusCode = 403; await ctx.Response.WriteAsync("HTTPS required"); return; }
    if(automaticHttps!=null&&ctx.Request.IsHttps&&ctx.Connection.RemoteIpAddress is {} source&& !IPAddress.IsLoopback(source)&&!BootstrapBundles.AllowLanHttps(ctx)){
        if(ctx.Request.Path.StartsWithSegments("/api/bootstrap"))ctx.Response.Headers["X-F5-Bootstrap-Reason"]="network";
        ctx.Response.StatusCode=403;return;
    }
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
        if(path.StartsWith("/api/v1/admin/",StringComparison.Ordinal) && !path.Contains("/process-view",StringComparison.Ordinal) && !path.EndsWith("/recording",StringComparison.Ordinal)){signals.Fleet();signals.Events();}
        else if((path.StartsWith("/api/v1/service/",StringComparison.Ordinal)||path.StartsWith("/api/v1/agent/",StringComparison.Ordinal)) && (path.EndsWith("/events",StringComparison.Ordinal)||path.Contains("/component-events/",StringComparison.Ordinal)))signals.Events();
    }
    if(ctx.Request.Path.StartsWithSegments("/api/v1/admin") && ctx.Request.Method!="GET" && ctx.Response.StatusCode!=401 && !ctx.Items.ContainsKey("recording-poll")){try{var route=(ctx.GetEndpoint() as Microsoft.AspNetCore.Routing.RouteEndpoint)?.RoutePattern.RawText??"admin";events.Audit(ctx.Request.Method+" "+route+" : "+ctx.Response.StatusCode+" actor="+(auditActor??"server-key"));}catch(Exception e){ApiDiagnostics.AuditFailure(ctx,app.Logger,e,diagnosticStore);}}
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
admin.MapGet("/station-compatibility/{id}/policy",(string id)=>{
    if(store.Views().FirstOrDefault(s=>s.Id==id) is not {} station)return Results.NotFound();
    return Results.Ok(compatibilityPolicy.Read(id) with{ReleaseEvidence=ClubCompatibilityPolicy.CheckRelease(station,releases.ObservedTarget(id))});
});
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
admin.MapPost("/accounts/me/workspace",(HttpContext ctx,AdminAccounts.Workspace req)=>{
    var id=adminSessions.Find(ctx,Bearer(ctx))?.AccountId;
    if(id==null)return Results.Unauthorized();
    return accounts.SetWorkspace(id,req)?Results.NoContent():Results.BadRequest(new{error="Проверьте вид панели и порядок станций."});
});
admin.MapPost("/accounts/me/password",(HttpContext ctx,AdminAccounts.PasswordChange req)=>{
    var id=adminSessions.Find(ctx,Bearer(ctx))?.AccountId;
    if(id==null||!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!accounts.AllowAttempt(ctx))return Results.StatusCode(429);
    if(!accounts.ChangePassword(id,req))return Results.BadRequest(new{error=$"Проверьте текущий пароль и новый пароль ({AdminAccounts.PasswordRange})."});
    adminSessions.RevokeAccount(id);
    return Results.NoContent();
});
admin.MapPost("/accounts/{id}/reset-password",(HttpContext ctx,string id,AdminAccounts.PasswordReset req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!CanManageStaff(ctx)||initialization.IsOwner(id))return Results.StatusCode(403);
    if(!accounts.AllowAttempt(ctx))return Results.StatusCode(429);
    if(!accounts.ResetPassword(id,req))return Results.BadRequest(new{error=$"Проверьте аккаунт, подтверждение и новый пароль ({AdminAccounts.PasswordRange})."});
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
    // Local accounts do not require Telegram; only the personal owner may create them.
    if(!accounts.AllowAttempt(ctx))return Results.StatusCode(429);
    var account=accounts.Create(req);
    if(account==null)return Results.BadRequest(new{error=$"Проверьте имя, уникальный логин (3–48 латинских символов) и пароль ({AdminAccounts.PasswordRange})."});
    return Results.Ok(new{account.Id,account.Login,account.Name,role="admin"});
});
bootstrap.Map(app,admin);
admin.MapGet("/network-setup",(HttpContext ctx,Microsoft.AspNetCore.Hosting.Server.IServer server)=>Results.Ok(SetupNetwork.Read(ctx,server,advertisedOrigin)));
var clubStorage=new ClubStorage(dataDir,app.Services.GetRequiredService<IDataProtectionProvider>(),dependencyDiagnostics);
guestLanRooms.SetViceLink(clubStorage.LoadGtaLan());
try{await clubStorage.InstallStarter(app.Lifetime.ApplicationStopping);}
catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException){
    app.Logger.LogWarning("Не удалось установить стартовое сохранение GTA 6 на сервере.");
}
// Setup and storage changes already prepare the selected volume. Provision existing
// installations after listening so an offline NAS cannot delay startup.
app.Lifetime.ApplicationStarted.Register(()=>{_=Task.Run(async ()=>{
    var ct=app.Lifetime.ApplicationStopping;
    try{
        if(initializationGate.Ready&&initialization.Read()?.Club is {} club)
            await clubStorage.PrepareGuestStorage(club,ct);
    }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
    catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or
        System.Security.Cryptography.CryptographicException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException){
        app.Logger.LogWarning("Не удалось подготовить хранилище для гостевых сохранений GTA 6.");
    }
});});
assets.Nas=clubStorage;assets.Audit=events.Audit;
ClubStorage.Map(admin,clubStorage,operations,store,discovery);
var powerControl=new PowerControl(database,app.Logger,store.UniqueStation);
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
#if F5_LINUX_UNIFIED
    if(localHost?.Desktop==true){await Task.Delay(Timeout.Infinite,ct);return;}
#endif
    await InitializationConsole.Run(initializationGate,initializationEndpoints,local,ct);
    await Task.Delay(Timeout.Infinite,ct);
});
TelegramClub.Map(admin,app,telegram,store,software,vendorCatalog,hardware,events,releases,live,traffic,trafficLimits,guestTickets,guestLanRooms,initialization,CanManageStaff);
// Invitations use only a current personal owner session, not a server key or local station PIN.
string? StaffActor(HttpContext ctx)=>adminSessions.Find(ctx,Bearer(ctx))?.AccountId;
bool StaffOwner(HttpContext ctx)=>initialization.IsOwner(StaffActor(ctx));
string? GameOwnerClub(HttpContext ctx)=>StaffOwner(ctx)?initialization.Read()?.Club:null;
admin.MapGet("/game-trust/{id}",(HttpContext ctx,string id)=>{
    ctx.Response.Headers.CacheControl="no-store";
    return store.GameTrust(id,()=>GameOwnerClub(ctx));
});
admin.MapPost("/game-trust/{id}",(HttpContext ctx,string id,Store.GameTrustChange req)=>{
    ctx.Response.Headers.CacheControl="no-store";
    if(!AdminSessions.SameOrigin(ctx)||!StaffOwner(ctx))return Results.StatusCode(403);
    if(req.Digest!=null&&releases.Target(id)?.State=="applying")return Results.Conflict(new{error="На ПК применяется выпуск F5."});
    return store.GameTrust(id,()=>GameOwnerClub(ctx),req);
});
admin.MapPost("/telegram/owner/link",async Task<IResult>(HttpContext ctx,InitializationEndpoints.LinkRequest req)=>{
    if(!AdminSessions.SameOrigin(ctx)||!StaffOwner(ctx))return Results.StatusCode(403);
    try{var challenge=await telegram.BeginOwnerLink(initializationTelegram,req.Target,ctx.RequestAborted);
        return challenge==null?Results.Conflict(new{error="Проверьте бота и Telegram ID или @username."}):Results.Ok(challenge);}
    catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
});
admin.MapGet("/telegram/owner/link",(HttpContext ctx)=>{
    if(!StaffOwner(ctx))return Results.StatusCode(403);
    return telegram.OwnerLinkStatus(initializationTelegram) is {} status?Results.Ok(status):Results.NoContent();
});
admin.MapPost("/telegram/owner/confirm",async Task<IResult>(HttpContext ctx,InitializationEndpoints.LinkConfirm req)=>{
    if(!AdminSessions.SameOrigin(ctx)||!StaffOwner(ctx))return Results.StatusCode(403);
    if(!req.Confirm)return Results.BadRequest();
    return await telegram.ConfirmOwnerLink(initializationTelegram,req.ChallengeId,req.UserId,ctx.RequestAborted)
        ?Results.NoContent():Results.Conflict(new{error="Не подтверждена доставка или код истёк."});
});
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
workerDiagnostics.Register(app.Lifetime, "telegram-local-polling", ct => telegram.PollLocalBot(store,ct,initializationTelegram,()=>initializationGate.Ready,()=>initializationGate.Damaged,staffInvitations,powerControl,releases,guestTickets,hardware,stationGroups));
admin.MapGet("/operations",(string? status,int? limit)=>{try{return Results.Ok(operations.List(status,limit??100));}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}});
admin.MapGet("/operations/history",(string? status,string? kind,string? query,int? limit,int? offset)=>{
    try{return Results.Ok(operations.History(status,kind,query,limit??50,offset??0));}
    catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
});
admin.MapGet("/operations/{id}",(string id)=>operations.Get(id) is {} state?Results.Ok(state):Results.NotFound());
admin.MapGet("/events",(int? limit)=>Results.Ok(events.View("server",limit??200)));
admin.MapGet("/agents/{id}/events",(string id,int? limit)=>store.Exists(id)?Results.Ok(events.View(id,limit??200)):Results.NotFound());
var updatePilot=Releases.ReadPilot();
admin.MapGet("/releases", () => new { versions=releases.List(), targets=releases.Views(), automaticStatus=stationRelease.Status,
    pilotStationId=updatePilot==null?null:Releases.Allowed(updatePilot,updatePilot)?updatePilot:"invalid" });
admin.MapPost("/releases/assign", (ReleaseAssignment req) => {
    if(!Releases.ValidVersion(req.Version)||req.AgentIds is null||req.AgentIds.Length is <1 or >100||req.AgentIds.Any(id=>!Guid.TryParseExact(id,"N",out _)))return Results.BadRequest();
    var ids=req.AgentIds.Distinct().ToArray();var known=store.Views();if(ids.Any(id=>!known.Any(a=>a.Id==id)))return Results.BadRequest(new {error="Неизвестный ПК"});
    if(ids.Any(id=>{var current=known.First(a=>a.Id==id).ServiceVersion;return !Version.TryParse(current,out var cv)||((cv>=new Version(0,9,5))!=(Version.Parse(req.Version)>=new Version(0,9,5)));}))return Results.Conflict(new {error="Переход между старым и объединённым комплектом требует отдельной миграции."});
    if(known.Any(a=>ids.Contains(a.Id)&&Version.TryParse(a.ServiceVersion,out var current)&&current>Version.Parse(req.Version)))
        return Results.Conflict(new {error="Нельзя понизить версию Service. Выберите более новый выпуск или исключите обновлённые станции."});
    if(ids.Any(id=>!Releases.Allowed(updatePilot,id)))return Results.Conflict(new {error="Включён пилот обновления одной станции."});
    try{releases.Assign(req.Version,ids);return Results.NoContent();}catch(InvalidDataException e){return Results.Conflict(new {error=e.Message});}
});
admin.MapPost("/releases/repair/{id}",async Task<IResult>(string id,ReleaseRepairRequest req,HttpContext ctx)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!Releases.Allowed(updatePilot,id))return Results.Conflict(new {error="Включён пилот обновления одной станции."});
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
        if(await Task.Run(()=>releases.ReadExecutableReference(req.Version,policy.ReleasePublicKey!,timeout.Token),timeout.Token)==null||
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

var clubMap=new ClubMap(database);
var websitePolicies=new WebsitePolicies(database);
RegisterOperational("website-feeds",ct=>websitePolicies.Run(app.Logger,ct));
admin.MapPost("/website-rules/refresh",async (HttpContext ctx)=>{
    var refreshed=await websitePolicies.Refresh(app.Logger,true,ctx.RequestAborted);
    if(refreshed)events.Audit("website lists refreshed");
    return refreshed?Results.NoContent():Results.Conflict(new{error="Обновление уже выполняется или недавно завершилось. Повторите позже."});
});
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
var lanLabels=new LanLabels(database);
admin.MapGet("/lan", () => discovery.View(lanLabels.All(),traffic.StationNames(store.LanStations())));
admin.MapPost("/lan/label",(LanLabels.Edit req)=>lanLabels.Change(req,discovery.Observed)
    ?Results.Ok(new{ok=true})
    :Results.BadRequest(new{error="Выберите обнаруженный адрес и укажите подпись до 80 символов. Для удаления нажмите «Сбросить подпись»."}));
admin.MapPost("/lan/scan",()=>discovery.RequestScan()?Results.Accepted():Results.Conflict(new{error="Обнаружение LAN отключено на сервере."}));
admin.MapPost("/lan/approvals/batch",(ApproveHostBatch req)=>{try{if(req.Hosts==null||req.Hosts.Any(h=>h==null))return Results.BadRequest();return Results.Ok(discovery.ApproveBatch(req with{Hosts=req.Hosts.Select(h=>h with{Club=store.RequireClub(h.Club)}).ToArray()}));}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}});
var deploymentGate=new SemaphoreSlim(1,1);
RemoteDeployment.Map(admin,new RemoteDeployment(dataDir,discovery,store,operations,events,bootstrap,deploymentGate,database,releases,stationRelease){UpdatePilot=updatePilot});
new DeploymentPreflight(discovery,bootstrap,dataDir,deploymentGate).Map(admin);
new DeploymentAcceptance(store,releases).Map(admin);
admin.MapPost("/lan/approvals", (ApproveHost req) => {try{return Results.Ok(discovery.Approve(req with{Club=store.RequireClub(req.Club)}));}catch(InvalidDataException e){return Results.BadRequest(new {error=e.Message});}});
admin.MapDelete("/lan/approvals/{id}", (string id)=>discovery.Revoke(id)?Results.NoContent():Results.NotFound());
admin.MapPost("/agents/{id}/recording",(HttpContext ctx,string id,RecordingControl req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(req.Command=="read")ctx.Items["recording-poll"]=true;
    bool eligible=req.Command is "start" or "play"&&releases.Target(id)?.State!="applying"&&store.CanRecord(id);
    if(req.Command=="play"&&!store.PcServiceOnline(id,ReleaseVersion.Current))
        return Results.Conflict(new{error="Для воспроизведения обновите станцию."});
    return recordings.Control(id,Secrets.Hash(Bearer(ctx)),req,eligible);
});
admin.MapPost("/agents/{id}/process-view", (string id,LeaseRequest req)=>{if(!store.Exists(id))return Results.NotFound();try{return Results.Ok(live.Renew(id,req.LeaseId,req.StudioDialog,req.Startup,()=>signals.Wake(id,false)));}catch(InvalidDataException e){return Results.Conflict(new {error=e.Message});}});
admin.MapPost("/agents/{id}/process-view/stop", (string id,LeaseRequest req)=>{live.Stop(id,req.LeaseId);return Results.NoContent();});
admin.MapPost("/agents/{id}/process-view/startup", (string id,StartupRequest req)=>{
    if(!store.Exists(id))return Results.NotFound();
    try{live.ChangeStartup(id,req);signals.Wake(id,false);return Results.NoContent();}
    catch(InvalidDataException e){return Results.Conflict(new {error=e.Message});}
});
admin.MapPost("/agents/{id}/process-view/close", (string id,CloseRequest req)=>{if(!store.Exists(id))return Results.NotFound();try{live.Close(id,req);signals.Wake(id,false);return Results.NoContent();}catch(InvalidDataException e){return Results.Conflict(new {error=e.Message});}});
TelemetryEndpoints.MapInventory(admin, store, software, vendorCatalog, hardware);
admin.MapGet("/agents/{id}/ssh-candidate",IResult (string id,HttpContext ctx)=>{
    var station=store.Views().FirstOrDefault(a=>a.Id==id);
    if(station==null)return Results.NotFound();
    ctx.Response.Headers.CacheControl="no-store";
    var policy=initializationGate.Ready&&station.ServiceOnline?bootstrap.RemoteDefaults():null;
    var profile=policy!=null&&station.Club.Equals(policy.Club,StringComparison.OrdinalIgnoreCase)&&SshDeployment.Ready()?policy.Ssh:null;
    return Results.Ok(StationSshTrust.View(database,id,profile));
});
admin.MapPost("/agents/{id}/ssh-candidate/check",async Task<IResult>(string id,SshCandidateCheckRequest req,HttpContext ctx)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!req.Confirm)return Results.BadRequest(new{error="Подтвердите проверку SSH выбранного ПК."});
    if(store.Views().FirstOrDefault(a=>a.Id==id) is not {} a)return Results.NotFound();
    var policy=bootstrap.RemoteDefaults();
    if(!a.ServiceOnline||policy==null||!a.Club.Equals(policy.Club,StringComparison.OrdinalIgnoreCase))return Results.Conflict(new{error="Нужна онлайн-служба и действующая политика SSH клуба."});
    SshProfile? CurrentPolicy(){
        var station=store.Views().FirstOrDefault(a=>a.Id==id);var current=bootstrap.RemoteDefaults();
        return initializationGate.Ready&&station!=null&&station.ServiceOnline&&current!=null&&station.Club.Equals(current.Club,StringComparison.OrdinalIgnoreCase)?current.Ssh:null;
    }
    return await StationSshTrust.Check(database,dataDir,id,CurrentPolicy,ctx.RequestAborted);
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
        return policy.ReleasePublicKey is {} key?new(station.Online?station.Snapshot?.AgentVersion:null,station.ServiceVersion,key):null;
    }
    return await StationSshTrust.Diagnose(database,dataDir,id,req,CurrentPolicy,releases,ReferenceContext,ctx.RequestAborted);
});
admin.MapPost("/agents/{id}/updater-transition",async Task<IResult>(string id,StationSshTrust.UpdaterTransitionRequest req,HttpContext ctx)=>{
    if(!AdminSessions.SameOrigin(ctx)||!StaffOwner(ctx))return Results.StatusCode(403);
    if(!Releases.Allowed(updatePilot,id))return Results.Conflict(new {error="Включён пилот обновления одной станции."});
    if(!store.Exists(id))return Results.NotFound();
    if(!await deploymentGate.WaitAsync(0,ctx.RequestAborted))return Results.Conflict(new{error="Другое развёртывание выполняется."});
    try{
        SshProfile? CurrentPolicy(){
            var station=store.Views().FirstOrDefault(a=>a.Id==id);var policy=bootstrap.RemoteDefaults();
            return station!=null&&station.ServiceOnline&&policy!=null&&station.Club.Equals(policy.Club,StringComparison.OrdinalIgnoreCase)&&
                !store.PcBusy(id)&&releases.Target(id)?.State is not ("queued" or "waiting" or "downloading" or "applying")?policy.Ssh:null;
        }
        string? CurrentKey()=>CurrentPolicy()!=null?bootstrap.RemoteDefaults()?.ReleasePublicKey:null;
        return await StationSshTrust.TransitionUpdater(database,dataDir,id,req,CurrentPolicy,CurrentKey,ctx.RequestAborted);
    }finally{deploymentGate.Release();}
});
new PeripheralAssets(database).Map(admin,store);
var peripheralPresence=new PeripheralPresenceStore(database);
var downloadPolicies=new DownloadPolicies(database);
RegisterOperational("download-feeds",ct=>downloadPolicies.Run(app.Logger,ct));
admin.MapGet("/download-rules",()=>Results.Ok(downloadPolicies.Read()));
admin.MapPost("/download-rules",(HttpContext ctx,DownloadEdit edit)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.StatusCode(403);
    var result=downloadPolicies.Edit(edit);
    if(result is IStatusCodeHttpResult {StatusCode:200})events.Audit("download-rules-updated");
    return result;
});
admin.MapPost("/download-rules/refresh",async (HttpContext ctx)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.StatusCode(403);
    if(!await downloadPolicies.Refresh(app.Logger,true,ctx.RequestAborted))
        return Results.Conflict(new{error="Проверка уже выполняется или GitHub отключён."});
    events.Audit("download-rules-refreshed");
    return Results.Ok(downloadPolicies.Read());
});
var downloadAlerts=new DownloadAlertStore(database,downloadPolicies);
RegisterOperational("download-alert-cleanup",downloadAlerts.Cleanup);
admin.MapGet("/download-alerts",()=>downloadAlerts.View(store.Views));
admin.MapPost("/agents/{id}/download-alerts/dismiss",(HttpContext ctx,string id,DownloadAlertStore.Dismissal request)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.StatusCode(403);
    return downloadAlerts.Dismiss(id,request.Evidence);
});
var deviceUse=new DeviceUseStore(database);
RegisterOperational("device-use-cleanup",deviceUse.Cleanup);
admin.MapGet("/device-care",()=>deviceUse.View(store.Views(),DateTimeOffset.UtcNow));
admin.MapPost("/agents/{id}/device-use",(HttpContext ctx,string id,DeviceUseStore.Switch request)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.StatusCode(403);
    if(!store.Exists(id))return Results.NotFound();
    deviceUse.Configure(id,request.Enabled,DateTimeOffset.UtcNow);signals.Wake(id,false);return Results.NoContent();
});
admin.MapPost("/agents/{id}/device-care/dismiss",(HttpContext ctx,string id,DeviceUseStore.Acknowledge request)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.StatusCode(403);
    var pc=store.Views().FirstOrDefault(a=>a.Id==id);
    return pc==null?Results.NotFound():deviceUse.Dismiss(pc,request,DateTimeOffset.UtcNow);
});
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
admin.MapPost("/agents/{id}/jobs/{jobId}/cancel",(HttpContext ctx,string id,string jobId)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!Guid.TryParseExact(id,"N",out _)||!Guid.TryParseExact(jobId,"N",out _))return Results.BadRequest();
    var active=false;
    if(ctx.Request.Query.TryGetValue("active",out var values)&&(values.Count!=1||!bool.TryParse(values[0],out active)))return Results.BadRequest();
    return store.CancelJob(id,jobId,adminSessions.Find(ctx,Bearer(ctx))?.AccountId??"server-key",active) switch {
        null=>Results.NotFound(),
        {State:"cancelled"} j=>Results.Ok(j),
        {State:"delivered",CancelRequested:true} j when active=>Results.Ok(j),
        _=>Results.Conflict(new{error="Задание уже передано, завершено или истекло. Отмена после доставки не гарантируется."})};
});
admin.MapDelete("/agents/{id}/rgb-targets",(string id)=>store.ClearColors(id)?Results.NoContent():Results.Conflict());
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
    return store.Queue(id,OpenRgbCommand.Kind,req.Target+":"+req.Color) switch {null=>Results.NotFound(),{State:"busy"}=>Results.Conflict(new {error="ПК занят"}),{State:"offline"}=>Results.Conflict(new {error="Агент не в сети"}),{State:"old-agent"}=>Results.Conflict(new {error="Проверьте версию Agent, устройство и Direct Mode"}),var j=>Results.Ok(j)};
});
admin.MapPost("/agents/{id}/signal-rgb",(string id,SignalRgbRequest req)=>{
    var kind=req.Mode switch{"on"=>"rgb-signal-on","off"=>"rgb-signal-off","brightness"=>"rgb-signal-brightness",_=>""};
    var value=req.Brightness?.ToString(System.Globalization.CultureInfo.InvariantCulture);
    if(!req.Confirm||!MaintenanceJobs.SignalRgb(kind)||!MaintenanceJobs.Valid(kind,value))return Results.BadRequest();
    return store.Queue(id,kind,value) switch {null=>Results.NotFound(),{State:"busy"}=>Results.Conflict(new {error="ПК занят"}),{State:"offline"}=>Results.Conflict(new {error="Агент не в сети"}),{State:"old-agent"}=>Results.Conflict(new {error="Проверьте версию Agent и состояние SignalRGB"}),var j=>Results.Ok(j)};
});
// Legacy experimental game plans are deliberately not exposed. The external club server owns game images.
admin.MapMethods("/game-updates/{**path}",["GET","POST","DELETE"],()=>Results.Json(new{error="Обновление игр выполняет внешняя система управления клубом."},statusCode:410));
admin.MapGet("/agents/{id}/launcher-maintenance/{launcher}",(string id,string launcher)=>{
    if(!store.Exists(id))return Results.NotFound();
    if(LauncherWorkflow.Find(launcher)==null)return Results.BadRequest(new{error="Неизвестный лаунчер."});
    return Results.Ok(new{entry=launcherMaintenance.Read(id,launcher)});
});
admin.MapPost("/agents/{id}/launcher-maintenance/{launcher}/{action}",(HttpContext ctx,string id,string launcher,string action,LauncherMaintenance.Request req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!store.Exists(id))return Results.NotFound();
    if(LauncherWorkflow.Find(launcher)==null||action is not ("start" or "finish" or "cancel")||!req.Confirm)return Results.BadRequest(new{error="Подтвердите допустимое действие."});
    if(action=="start"&&(GameWindow(id)==null||store.PcBusy(id)||store.GameReviewPending(id)||releases.Target(id)?.State=="applying"))
        return Results.Conflict(new{error="Проверьте доступность рабочего стола, подключение станции и текущие задания."});
    try{
        var actor=adminSessions.Find(ctx,Bearer(ctx))?.AccountId??"server-key";
        return Results.Ok(new{entry=launcherMaintenance.Change(id,launcher,action,req,actor,DateTimeOffset.UtcNow)});
    }catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
});
admin.MapGet("/agents/{id}/game-maintenance",(string id)=>{
    if(!store.Exists(id))return Results.NotFound();
    var policy=compatibilityPolicy.Read(id);
    var activity=analytics.GameActivity(id,DateTimeOffset.UtcNow);
    var reviewPending=store.GameReviewPending(id);
    var station=store.Views().FirstOrDefault(a=>a.Id==id);
    var reason=station?.ServiceOnline!=true?"service":!station.Online?"agent":reviewPending?"review":
        station.Snapshot?.GameRecoveryReady!=true||!(station.RemoteCommands||station.AdminPinReady)?"unsupported":
        store.PcBusy(id)?"busy":activity=="unknown"?"unknown":
        GameWindow(id)==null?"idle":null;
    return Results.Ok(new{mode=policy.Policy.Mode,windowUntil=policy.Maintenance?.Until,activity,ready=reason==null,reason,reviewPending,sessionState=policy.SessionState});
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
admin.MapPost("/agents/{id}/game-recovery/{game}",(HttpContext ctx,string id,string game,GameRecoveryRequest req)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(req.Action is not (null or "repair" or "update"))return Results.BadRequest(new{error="Неизвестная операция."});
    var kind=(req.Action=="update"?"game-update-":"game-recovery-")+game;
    if(!req.Confirm||GameRecovery.Guide(kind)==null)return Results.BadRequest(new {error="Требуется подтверждение и поддерживаемая игра."});
    return store.Queue(id,kind,origin:"admin-api",actor:adminSessions.Find(ctx,Bearer(ctx))?.AccountId??"server-key") switch {null=>Results.NotFound(),{State:"not-ready"}=>Results.Conflict(new{error="Пилот обновления игры не допущен: проверьте новую версию агента и свежий однозначный манифест."}),{State:"busy"}=>Results.Conflict(new {error="ПК занят"}),{State:"offline"}=>Results.Conflict(new {error="Агент не в сети"}),{State:"old-agent"}=>Results.Conflict(new {error="Обновите Agent для удалённого обслуживания"}),{State:"review-required"}=>Results.Conflict(new {error="Сначала зафиксируйте фактический итог предыдущего восстановления."}),{State:"maintenance-blocked"}=>Results.Conflict(new {error="Для обслуживания нужен свежий отчёт от агента о доступности рабочего стола."}),var j=>Results.Ok(j)};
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
admin.MapGet("/station-policies",()=>Results.Ok(store.StationPolicies()));
admin.MapPost("/station-policies",(StationPolicyRequest req,HttpContext ctx)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(req.Steps() is not {} steps)return Results.BadRequest(new {error="Проверьте выбранные ПК и параметры. Установку Redragon подтвердите отдельно от браузеров и цветов."});
    return Results.Ok(store.AssignPolicies(req.AgentIds,steps,adminSessions.Find(ctx,Bearer(ctx))?.AccountId??"server-key"));
});
admin.MapPost("/station-policies/cancel",(CancelStationPolicy req,HttpContext ctx)=>{
    if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(!req.Confirm||!Guid.TryParseExact(req.Id,"N",out _)||!Guid.TryParseExact(req.PlanId,"N",out _))return Results.BadRequest();
    return store.CancelPolicy(req)?Results.NoContent():Results.Conflict(new {error="Назначение изменилось или уже передано."});
});
admin.MapGet("/jobs/catalog",()=>Results.Ok(MaintenanceCommandCatalog.List()));
admin.MapPost("/jobs/batch", (BatchJob req,HttpContext ctx) => {
    if(req.Kind==MaintenanceJobs.PreparationRecheck)return Results.BadRequest(new{error="Используйте отдельную проверку выбранной станции"});
    if(req.Kind==MaintenanceJobs.BrowserRollback)return Results.BadRequest(new{error="Используйте отдельную операцию отката"});
    if((MaintenanceJobs.MsiColor(req.Kind)||OpenRgbMachine.ColorJob(req.Kind))&&!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
    if(MaintenanceJobs.SignalRgb(req.Kind))return Results.BadRequest(new {error="Используйте отдельную подтверждаемую операцию SignalRGB."});
    if (!MaintenanceJobs.Valid(req.Kind, req.Color) || req.AgentIds is null || req.AgentIds.Length is < 1 or > 100 || req.AgentIds.Any(id => !Guid.TryParseExact(id,"N",out _))) return Results.BadRequest(new { error="Некорректная команда или список ПК (1–100)." });
    if(req.Kind==BrowserModes.OverrideCommand?!BrowserModes.ValidChanges(req.BrowserChanges):req.BrowserChanges!=null)return Results.BadRequest(new {error="Некорректные режимы браузеров"});
    if(req.WaitForDesktop){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        if(!MaintenanceJobs.ConfirmedDesktopWait(req))
            return Results.BadRequest(new{error="Для ожидания завершения игры выберите один ПК и подтвердите обновление NVIDIA или G HUB без дополнительных действий."});
        if(releases.Target(req.AgentIds[0])?.State=="applying")return Results.Conflict(new{error="На ПК применяется выпуск F5."});
    }
    if(req.ConfirmNvidiaAppTerms){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        if(!MaintenanceJobs.ConfirmedNvidiaAppTerms(req))
            return Results.BadRequest(new {error="Подтвердите установку и условия NVIDIA App для одного ПК без дополнительных параметров."});
        if(releases.Target(req.AgentIds[0])?.State=="applying")return Results.Conflict(new{error="На ПК применяется выпуск F5."});
    }
    if(req.ConfirmNvidiaBundle){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        if(req.Kind!="update-nvidia-driver"||!req.ConfirmInstallation)
            return Results.BadRequest(new {error="Подтверждение комплекта NVIDIA требует команды установки драйвера и подтверждения установки."});
    }
    if(req.ConfirmGHubBeforeMouse){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        if(req.Kind!="rgb-mouse"||!req.ConfirmInstallation)
            return Results.BadRequest(new {error="Обновление установленного G HUB требует подтверждения в команде подсветки мыши."});
        if(req.AgentIds.Any(id=>releases.Target(id)?.State=="applying"))
            return Results.Conflict(new{error="На выбранном ПК применяется выпуск F5."});
    }
    var descriptor=MaintenanceCommandCatalog.Find(req.Kind)!;
    if(req.AgentIds.Length>descriptor.MaxTargets)return Results.BadRequest(new{error="Превышено допустимое число ПК для команды."});
    if(MaintenanceJobs.KeyboardLight(req.Kind)){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        if(!MaintenanceJobs.KeyboardLightRequest(req))return Results.BadRequest(new{error="Проверьте список станций и параметры подсветки клавиатуры."});
        if(req.AgentIds.Any(id=>releases.Target(id)?.State=="applying"))return Results.Conflict(new{error="На выбранном ПК применяется выпуск F5."});
    }
    if(MaintenanceJobs.KeyboardSupport(req.Kind)){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        if(!MaintenanceJobs.ConfirmedKeyboardSupport(req))return Results.BadRequest(new{error="Подтвердите обслуживание клавиатуры на одном ПК. Для установки Redragon нужно также подтвердить установку."});
        if(releases.Target(req.AgentIds[0])?.State=="applying")return Results.Conflict(new{error="На ПК применяется выпуск F5."});
    }
    if(MaintenanceJobs.UsbReconnect(req.Kind)){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        if(!MaintenanceJobs.ConfirmedUsbReconnect(req))return Results.BadRequest(new{error="Подтвердите переподключение USB на одном ПК. Дополнительные параметры не допускаются."});
        if(releases.Target(req.AgentIds[0])?.State=="applying")return Results.Conflict(new{error="На ПК применяется выпуск F5."});
    }
    if(MaintenanceJobs.Servicing(req.Kind)&&(!req.ConfirmServicing||req.AgentIds.Length!=1))return Results.BadRequest(new {error="Выберите один ПК и подтвердите окно системного обслуживания."});
    if(MaintenanceJobs.Servicing(req.Kind)&&req.AgentIds.Any(id=>releases.Target(id)?.State=="applying"))return Results.Conflict(new {error="На ПК применяется релиз F5."});
    if(req.Kind==MaintenanceJobs.Faceit){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        if(!req.ConfirmInstallation)return Results.BadRequest(new {error="Подтвердите восстановление FACEIT AC."});
        if(releases.Target(req.AgentIds[0])?.State=="applying")return Results.Conflict(new {error="На ПК применяется выпуск F5."});
    }
    if(req.Kind==RgbSdkProvisioning.Command){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        if(!req.ConfirmInstallation)return Results.BadRequest(new{error="Подтвердите загрузку библиотек подсветки."});
        if(releases.Target(req.AgentIds[0])?.State=="applying")return Results.Conflict(new{error="На ПК применяется выпуск F5."});
    }
    if(DesktopApps.Valid(req.Kind)){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        if(DesktopApps.Network(req.Kind)&&!req.ConfirmNetwork||DesktopApps.Upgrade(req.Kind)&&!req.ConfirmInstallation)
            return Results.BadRequest(new {error="Подтвердите сетевое действие или обновление приложения."});
        if(releases.Target(req.AgentIds[0])?.State=="applying")return Results.Conflict(new {error="На ПК применяется выпуск F5."});
    }
    if((MaintenanceJobs.NetworkFix(req.Kind)||MaintenanceJobs.NetworkStop(req.Kind))&&!req.ConfirmNetwork)return Results.BadRequest(new {error="Требуется явное подтверждение сетевой команды."});
    if((MaintenanceJobs.NetworkFix(req.Kind)||MaintenanceJobs.NetworkStop(req.Kind))&&req.AgentIds.Any(id=>releases.Target(id)?.State=="applying"))return Results.Conflict(new {error="На выбранном ПК применяется релиз F5."});
    if(MaintenanceJobs.PackageStage(req.Kind)&&!req.ConfirmInstallation)return Results.BadRequest(new {error="Требуется подтверждение подготовки пакета Zapret."});
    if(req.Kind=="update-steam")req=req with{Kind="update-launcher-steam"};
    if(LauncherWorkflow.FromKind(req.Kind)!=null){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        if(!req.ConfirmInstallation||req.AgentIds.Length!=1)return Results.BadRequest(new{error="Пилот Launcher Manager: выберите один ПК и явно подтвердите обслуживание клиента."});
    }
    if(req.UrgentRestart&&req.SilentRestart)return Results.BadRequest();
    if((req.UrgentRestart||req.SilentRestart)&&(!MaintenanceJobs.Restart(req.Kind)||req.AgentIds.Length!=1||string.IsNullOrWhiteSpace(req.RestartReason)||req.RestartReason.Length>200||req.RestartReason.Any(char.IsControl)))return Results.BadRequest(new {error="Срочная перезагрузка: выберите один ПК и укажите причину (1–200 символов)."});
    if(MaintenanceJobs.Restart(req.Kind)&&!req.ConfirmRestart)return Results.BadRequest(new {error="Требуется явное подтверждение перезагрузки."});
    if(MaintenanceJobs.Restart(req.Kind) && req.AgentIds.Any(id=>releases.Target(id)?.State=="applying"))return Results.Conflict(new {error="На выбранном ПК применяется релиз F5."});
    if(req.Kind=="restart-firmware"&&req.AgentIds.Length!=1)return Results.BadRequest(new {error="Для входа в UEFI выберите ровно один ПК."});
    if(req.Kind=="device-test-local"&&req.AgentIds.Length!=1)return Results.BadRequest(new {error="Для локальной диагностики периферии выберите ровно один ПК."});
    return Results.Ok(store.Batch(req,"admin-api",adminSessions.Find(ctx,Bearer(ctx))?.AccountId??"server-key"));
});
admin.MapDelete("/agents/{id}", (string id) => {if(!guestAccounts.RemoveStation(id,()=>store.Remove(id)))return Results.NotFound();websitePolicies.Remove(id);traffic.Remove(id);altHistory.Forget(id);compatibilityPolicy.Forget(id);compatibilityMonitor.Forget(id);return Results.NoContent();});
var agent = app.MapGroup("/api/v1/agent/{id}");
recordings.Map(admin,agent,store,releases,Bearer);
// Guest endpoints require a live account on the authenticated station. PIN, heartbeat,
// managed jobs, update traffic and administrative notices are intentionally independent.
agent.AddEndpointFilter(async (context,next)=>{
    var http=context.HttpContext;
    if(GuestAccounts.RequiresProfile(http.Request.Path.Value)&&http.Request.RouteValues["id"] is string id&&store.Auth(id,Bearer(http))){
        if(!guestSupport.State(id).Enabled)return Results.StatusCode(403);
        var header=http.Request.Headers[LocalTransport.GuestSessionHeader];
        return await guestAccounts.WithGuestSession(id,header.Count==1?header[0]:null,()=>next(context));
    }
    return await next(context);
});
var stationTransfers=new StationTransfers(store,signals);stationTransfers.Map(agent,Bearer);
RegisterOperational("station-transfer-cleanup", ct => stationTransfers.Cleanup(ct));
var desktopLayouts=new DesktopLayouts(store,signals,database);desktopLayouts.Map(admin,agent,Bearer);
static bool LocalKind(string? kind)=>kind!=null&&kind!=MaintenanceJobs.PreparationRecheck&&!MaintenanceJobs.GameNetwork(kind)&&!MaintenanceJobs.UsbReconnect(kind)&&!MaintenanceJobs.KeyboardSupport(kind)&&
    !MaintenanceJobs.Servicing(kind)&&!MaintenanceJobs.PackageStage(kind)&&!MaintenanceJobs.NetworkFix(kind)&&!MaintenanceJobs.NetworkStop(kind)&&
    kind!="restart-firmware"&&MaintenanceJobs.Privileged(kind)&&MaintenanceJobs.Valid(kind,null);
agent.MapPost("/admin-pin/local-operation",(HttpContext ctx,string id,LocalApproval req)=>{
    if(!store.Auth(id,Bearer(ctx)))return Results.Unauthorized();
    if(!LocalKind(req.Kind))return Results.BadRequest();
    return store.ApproveLocal(id,req)?Results.NoContent():Results.StatusCode(403);
});
agent.MapPost("/admin-pin/verify",(HttpContext ctx,string id,AdminPinAttempt req)=>store.Auth(id,Bearer(ctx))?store.VerifyPin(id,req.Pin):Results.Unauthorized());
guestAccounts.Map(admin,agent,store,guestSupport,Bearer);
var guestNetwork=new GuestNetworkAccess();
agent.MapPost("/guest-network",(HttpContext ctx,string id,GuestConnectionRequest request)=>{
    if(!store.Auth(id,Bearer(ctx)))return Results.Unauthorized();
    if(!guestSupport.State(id).NetworkTools||guestAccounts.BrowserRequestSession(id) is not {} session)return Results.StatusCode(403);
    return guestNetwork.Request(store,id,session,request);
});
guestFriends.Map(agent,store,guestSupport,Bearer);
var faceitLinks=new FaceitLinks(database,FaceitClient.FromEnvironment());
var guestClub=new GuestClub(store,guestAccounts,guestFriends,guestSupport,faceitLinks);
guestClub.Map(agent,Bearer);
RegisterOperational("guest-club-cleanup",guestClub.Cleanup);
app.MapGet("/api/v1/faceit/callback",async (HttpContext ctx)=>{
    var q=ctx.Request.Query;
    var ok=q["state"].Count==1&&q["code"].Count==1&&q["iss"].Count<=1&&
        await faceitLinks.Callback(q["state"],q["code"],q["iss"],
            (station,session)=>guestAccounts.BrowserRequestSession(station)==session&&guestSupport.State(station).Enabled,ctx.RequestAborted);
    return Results.Text(ok?"FACEIT подтвердил вход. Вернитесь в F5 на своём ПК и подтвердите ник игрока.":
        "Не удалось подтвердить привязку. Получите новый QR-код в профиле F5.",statusCode:ok?200:400);
});
guestLanRooms.Map(admin,agent,Bearer);
new GuestGamingTransfers().Map(agent,store,guestSupport,Bearer);
new GuestGtaSaves(clubStorage,guestLanRooms).Map(admin,agent,store,guestSupport,guestAccounts,Bearer,StaffOwner);
var inferencePool=new GuestInferencePool(database);
RegisterOperational("station-pool-cleanup",inferencePool.Cleanup);
bool PoolSourceLive(string id,string session,string club)=>guestSupport.State(id).Enabled&&guestAccounts.BrowserRequestSession(id)==session&&store.ClubOf(id)==club;
bool PoolHostIdle(string id)=>guestAccounts.Current(id)==null&&!store.PcBusy(id)&&store.PcServiceOnline(id);
IResult PoolGuest(HttpContext ctx,string id,Func<string,string,IResult> handle){
    if(!store.Auth(id,Bearer(ctx)))return Results.Unauthorized();
    if(!guestSupport.State(id).Enabled||guestAccounts.BrowserRequestSession(id) is not {} session||store.ClubOf(id) is not {} club)return Results.StatusCode(403);
    return handle(session,club);
}
admin.MapGet("/station-pool/stations",()=>store.Views().Select(s=>new{s.Id,s.Name,s.Club}));
admin.MapGet("/station-pool",(HttpContext ctx)=>Results.Ok(inferencePool.View(StaffOwner(ctx))));
admin.MapPost("/station-pool",(HttpContext ctx,GuestInferencePool.Policy change)=>
    StaffOwner(ctx)&&AdminSessions.SameOrigin(ctx)?inferencePool.Configure(change,id=>store.ClubOf(id)!=null):Results.StatusCode(403));
agent.MapPost("/guest-pool/submit",(HttpContext ctx,string id,PoolQuestion q)=>PoolGuest(ctx,id,(session,club)=>inferencePool.Submit(id,session,club,q,store.ClubOf)));
agent.MapPost("/guest-pool/read",(HttpContext ctx,string id,PoolId q)=>PoolGuest(ctx,id,(session,club)=>inferencePool.Read(id,session,club,q,false)));
agent.MapPost("/guest-pool/cancel",(HttpContext ctx,string id,PoolId q)=>PoolGuest(ctx,id,(session,club)=>inferencePool.Read(id,session,club,q,true)));
agent.MapPost("/game-rooms/minecraft-host",(HttpContext ctx,string id)=>PoolGuest(ctx,id,(session,club)=>inferencePool.SelectWorld(id,session,club,store.ClubOf,PoolHostIdle)));
var aiTuning=new AiTuning(database,hardware);
admin.MapGet("/guest-support/ai-stations",()=>Results.Ok(aiTuning.Stations(store.Views(),guestSupport.Enabled)));
var aiDownloads=new AiDownloadSlots(database);
var modelCacheReports=new System.Collections.Concurrent.ConcurrentDictionary<string,(string Revision,ModelCacheReport Report)>(StringComparer.Ordinal);
var modelCacheTransfers=new System.Collections.Concurrent.ConcurrentDictionary<string,byte>(StringComparer.Ordinal);
var modelCacheJobs=new ModelCacheJobs(database,clubStorage,app.Lifetime.ApplicationStopping);
guestSupport.Map(admin,agent,store,signals,Bearer,guestAccounts);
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
        result=grant==null?Results.Conflict(new{error="Все слоты заняты"}):Results.Ok(grant with{UseCache=req.Profile=="enhanced"&&clubStorage.UseModelCache(pc.Club)});
    }))return Results.Unauthorized();
    return result;
});
agent.MapPost("/ai-download/finish",(HttpContext ctx,string id,AiDownloadFinish req)=>{
    if(!Guid.TryParseExact(req.Id,"N",out _))return Results.BadRequest();
    bool removed=false;if(!store.AgentWrite(id,Bearer(ctx),()=>removed=aiDownloads.Finish(id,req.Id,DateTimeOffset.UtcNow)))return Results.Unauthorized();
    return removed?Results.NoContent():Results.NotFound();
});
admin.MapGet("/guest-support/{id}/model-cache",(string id)=>{
    var club=store.ClubOf(id);if(club==null)return Results.NotFound();
    var revision=clubStorage.Revision(club);
    var last=modelCacheReports.GetValueOrDefault(club.Trim().ToUpperInvariant());
    var job=modelCacheJobs.View(club);
    return Results.Ok(new{configured=revision!=null,parts=ModelCacheCatalog.Parts,
        report=last.Revision==revision?last.Report:null,job=job?.Revision==revision?job:null});
});
admin.MapPost("/guest-support/{id}/model-cache/verify",async (HttpContext ctx,string id)=>{
    var club=store.ClubOf(id);if(club==null)return Results.NotFound();try{
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);limit.CancelAfter(TimeSpan.FromMinutes(10));
        var revision=clubStorage.Revision(club);
        var report=await clubStorage.VerifyModels(club,limit.Token);
        if(revision==null||revision!=clubStorage.Revision(club))return Results.Conflict(new{error="Хранилище изменилось. Повторите проверку."});
        modelCacheReports[club.Trim().ToUpperInvariant()]=(revision,report);return Results.Ok(report);
    }catch(OperationCanceledException) when(ctx.RequestAborted.IsCancellationRequested){throw;}
    catch(Exception e){dependencyDiagnostics.Report(DependencyDiagnostics.Failure.NasVerify,e);return Results.Json(new{error="Хранилище недоступно или проверка не завершена"},statusCode:502);}
});
admin.MapPost("/guest-support/{id}/model-cache/fill",(string id,ModelCacheFillRequest req)=>{
    if(!req.Confirm)return Results.BadRequest();
    var club=store.ClubOf(id);if(club==null)return Results.NotFound();if(clubStorage.Revision(club)==null)return Results.Conflict(new{error="Хранилище клуба недоступно"});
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
agent.MapGet("/download-rules",(HttpContext ctx,string id)=>
    store.Auth(id,Bearer(ctx))?Results.Ok(downloadPolicies.ForAgent()):Results.Unauthorized());
agent.MapPost("/download-alert",(HttpContext ctx,string id,DownloadMatch report)=>
    store.Auth(id,Bearer(ctx))?downloadAlerts.Record(id,report,signals.Events):Results.Unauthorized());
agent.MapPost("/device-use/record",(HttpContext ctx,string id,DeviceUseMinute report)=>store.Auth(id,Bearer(ctx))?deviceUse.Record(id,report,DateTimeOffset.UtcNow):Results.Unauthorized());
agent.MapPost("/events",(HttpContext ctx,string id,EventBatch batch)=>!store.Auth(id,Bearer(ctx))?Results.Unauthorized():events.Append(id,"agent",batch)?Results.NoContent():Results.BadRequest());
agent.MapPost("/heartbeat", (HttpContext ctx, string id, Heartbeat req) => {
    if (!store.Auth(id, Bearer(ctx))) return Results.Unauthorized();
    if(req.GameBuild!=null&&!Store.ValidGameDigest(req.GameBuild)){
        store.AgentWrite(id,Bearer(ctx),()=>store.ForgetGameBuild(id));
        return Results.BadRequest();
    }
    if (req.Snapshot is { } s && (s.Devices is null || s.Devices.Length > 500 || s.Machine is null || s.Os is null || s.Devices.Any(d=>d is null || d.Name is null || d.Class is null || d.Status is null || d.Name.Length>512 || d.Class.Length>128 || d.Status.Length>128) || s.Displays is {Length:>16} || s.Displays?.Any(d=>d==null||d.Name==null||d.Name.Length>256||d.Code?.Length>128||d.Width is <1 or >32768||d.Height is <1 or >32768||d.Hertz is <2 or >1000)==true || s.InventoryAt>DateTimeOffset.UtcNow.AddMinutes(2)||!RgbControllers.Valid(s.Rgb,DateTimeOffset.UtcNow)||!AiRuntimePolicy.Valid(s.Ai,DateTimeOffset.UtcNow))) return Results.BadRequest();
    var pause=releases.Target(id)?.State=="applying";Job? job=null;string? cancelJobId=null,clubGameDigest=null;
    if(!store.AgentWrite(id,Bearer(ctx),()=>{
        if(req.Usage is {} usage&&UsageCatalog.Valid(usage)){try{analytics.Observe(id,usage,DateTimeOffset.UtcNow);}catch(Microsoft.Data.Sqlite.SqliteException e){dependencyDiagnostics.Report(DependencyDiagnostics.Failure.Analytics,e);/* Optional analytics must not block heartbeat. */}}
        job=store.Poll(id,req.Snapshot,false,pause:pause||recordings.Busy(id),adminSession:req.AdminSession,pinProtection:req.PinProtection,stationTools:req.StationTools,remoteCommands:req.RemoteCommands);
        clubGameDigest=store.ExchangeGameBuild(id,req.GameBuild);
        cancelJobId=store.PendingCancellation(id,false);
        if(req.Snapshot!=null){hardware.ObservePeripherals(id,store.HealthContext(id).Inventory);aiTuning.Observe(id,req.Snapshot.Ai);}
        if(req.AudioStatus is {} audio&&AudioStatusPolicy.Valid(audio,DateTimeOffset.UtcNow)){try{audioStatus.Observe(id,audio,DateTimeOffset.UtcNow);}catch(Microsoft.Data.Sqlite.SqliteException){app.Logger.LogWarning("Optional audio status unavailable");}}
    }))return Results.Unauthorized();
    var badges=traffic.Badges(id);
    return Results.Ok(new PollResponse(job,pause||recordings.Busy(id)?null:live.Poll(id),store.HasSnapshot(id),store.ActiveServiceJob(id),(inferencePool.Apply(id,aiTuning.Policy(id,guestSupport.State(id)),store.ClubOf) with{Tariff=store.ClubOf(id) is {} tariffClub?stationGroups.Context(id,tariffClub):null}),store.PinStatus(id,req.AdminSession),stationTransfers.PendingFor(id),AudioStatusEnabled:audioStatus.Enabled(id),DeviceUseEnabled:deviceUse.Enabled(id),DesiredRgb:req.RemoteCommands||store.PinStatus(id,req.AdminSession).SessionValid?store.Colors(id):null,Recording:pause?null:recordings.Offer(id,req.RecordingDeclined),CancelJobId:cancelJobId,ZapretAllowed:badges?.CountryCode=="RU",NetworkBadges:badges,RgbRefresh:store.RgbRefresh(id),ClubGameDigest:clubGameDigest));
});
agent.MapGet("/software", (HttpContext ctx,string id)=>!store.Auth(id,Bearer(ctx))?Results.Unauthorized():store.PinStatus(id,null).Configured?Results.StatusCode(403):Results.Ok(software.Read(id,vendorCatalog.View(),store.RgbSnapshot(id))));
agent.MapPost("/admin-pin/logout",(HttpContext ctx,string id,AdminPinSession req)=>{
    if(!store.Auth(id,Bearer(ctx)))return Results.Unauthorized();
    store.RevokePin(id,req.Session);return Results.NoContent();
});
// Game content is maintained by the club image/snapshot system, never by DeviceOps.
agent.MapPost("/admin-pin/game-update-pilot",(HttpContext ctx,string id,AdminPinSession req)=>
    !store.Auth(id,Bearer(ctx))?Results.Unauthorized():Results.StatusCode(410));
agent.MapPost("/jobs/{jobId}/game-update-permit",(HttpContext ctx,string id,string jobId)=>{
    if(!store.Auth(id,Bearer(ctx)))return Results.Unauthorized();
    if(!Guid.TryParseExact(jobId,"N",out _))return Results.BadRequest();
    return store.ConsumeGameUpdatePermit(id,jobId,null,remote:true)?Results.NoContent():Results.StatusCode(403);
});
agent.MapPost("/admin-pin/game-update-permit/{jobId}",(HttpContext ctx,string id,string jobId,AdminPinSession req)=>{
    if(!store.Auth(id,Bearer(ctx)))return Results.Unauthorized();
    if(!Guid.TryParseExact(jobId,"N",out _))return Results.BadRequest();
    return store.ConsumeGameUpdatePermit(id,jobId,req.Session)?Results.NoContent():Results.StatusCode(403);
});
agent.MapPost("/admin-pin/software",(HttpContext ctx,string id,AdminPinSession req)=>!store.Auth(id,Bearer(ctx))?Results.Unauthorized():!store.PinStatus(id,req.Session).SessionValid?Results.StatusCode(403):Results.Ok(software.Read(id,vendorCatalog.View(),store.RgbSnapshot(id))));
agent.MapPost("/admin-pin/peripheral-report",(HttpContext ctx,string id,LocalPeripheralReport req)=>!store.Auth(id,Bearer(ctx))?Results.Unauthorized():store.SaveLocalPeripheralReport(id,req)?Results.NoContent():Results.StatusCode(403));
agent.MapPost("/process-view", (HttpContext ctx,string id,ProcessReport req)=>!store.Auth(id,Bearer(ctx))?Results.Unauthorized():live.Report(id,req)?Results.NoContent():Results.Conflict());
agent.MapPost("/jobs/{jobId}/result", (HttpContext ctx, string id, string jobId, JobResult req) => {
    if (!store.Auth(id, Bearer(ctx))) return Results.Unauthorized();
    if (req.State is not ("completed" or "failed" or "declined" or "cancelled") || req.Summary is null || req.Summary.Length > 8000) return Results.BadRequest();
    return store.Complete(id, jobId, req, false) ? Results.Ok() : Results.NotFound();
});
var service = app.MapGroup("/api/v1/service/{id}");
service.MapPost("/pool-worker/poll",(HttpContext ctx,string id,PoolWorker req)=>!store.Auth(id,Bearer(ctx),true)?Results.Unauthorized():
    store.ClubOf(id) is {} club?inferencePool.Poll(id,club,req,PoolHostIdle(id),PoolSourceLive):Results.NotFound());
service.MapPost("/pool-worker/result",(HttpContext ctx,string id,PoolResult req)=>!store.Auth(id,Bearer(ctx),true)?Results.Unauthorized():
    store.ClubOf(id) is {} club&&PoolHostIdle(id)?inferencePool.Complete(id,club,req,PoolSourceLive):Results.Conflict());
service.MapPost("/pool-worker/minecraft",(HttpContext ctx,string id,MinecraftStatus report)=>!store.Auth(id,Bearer(ctx),true)?Results.Unauthorized():
    store.ClubOf(id) is {} club?inferencePool.ReportWorld(id,club,ctx.Connection.RemoteIpAddress?.MapToIPv4().ToString(),report,PoolHostIdle(id)):Results.Conflict());
service.MapGet("/management-address",IResult (HttpContext ctx,string id,bool? sshRepair)=>{
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();
    var address=ctx.Request.IsHttps&&ctx.Connection.LocalIpAddress is {} ip&&SshManagement.PrivateIp(ip.MapToIPv4().ToString())?ip.MapToIPv4().ToString():null;
    SshProfile? ssh=null;
    if(sshRepair==true&&address!=null&&ctx.Connection.RemoteIpAddress is {} source&&
       SshManagement.OnLink(source.MapToIPv4().ToString())&&bootstrap.RemoteDefaults() is {} policy&&
       string.Equals(store.ClubOf(id),policy.Club,StringComparison.OrdinalIgnoreCase))ssh=policy.Ssh;
    return Results.Ok(new ManagementAddress(address,ssh));
});
service.MapPost("/local-job", (HttpContext ctx,string id,LocalJobRequest req)=>store.ServiceWrite(id,Bearer(ctx),()=>{
    if(!LocalKind(req.Kind))return Results.BadRequest();
    if(!store.ConsumeLocal(id,req))return Results.StatusCode(403);
    return Results.Ok(store.Batch(new BatchJob([id],req.Kind,ConfirmRestart:true,ConfirmInstallation:true),"local-service"));
}));
// Service token and current club policy, not the guest or Agent token.
string? UpdaterSelfKey(string id)=>Releases.Allowed(updatePilot,id)&&store.Exists(id)?StationReleaseKey(id):null;
service.MapGet("/updater-release",(HttpContext ctx,string id)=>{
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();
    var key=UpdaterSelfKey(id);
    if(key==null||!updaterSelfRelease.Ready(ReleaseVersion.Current,key))return Results.NoContent();
    return Results.Ok(new{version=ReleaseVersion.Current,protocol=1,busy=store.PcBusy(id)});
});
service.MapGet("/updater-release/{version}/{name}",(HttpContext ctx,string id,string version,string name)=>{
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();
    var key=UpdaterSelfKey(id);
    if(key==null||version!=ReleaseVersion.Current||!updaterSelfRelease.Ready(version,key))return Results.NotFound();
    var stream=updaterSelfRelease.Open(version,name);
    return stream==null?Results.NotFound():Results.File(stream,"application/octet-stream");
});
string? StationReleaseKey(string id){
    var policy=bootstrap.ReleaseDefaults();
    return policy==null?bootstrap.EffectiveReleaseKey():string.Equals(store.ClubOf(id),policy.Club,StringComparison.OrdinalIgnoreCase)?policy.ReleasePublicKey:null;
}
service.MapGet("/release-key",(HttpContext ctx,string id)=>{
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();
    return ctx.Request.IsHttps&&StationReleaseKey(id) is {} key?Results.Text(key):Results.NotFound();
});
service.MapGet("/release", (HttpContext ctx,string id) => {
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();
    if(!Releases.Allowed(updatePilot,id))return Results.NoContent();
    if(stationRelease.VerifiedKey is {} key && key==StationReleaseKey(id) && store.AutomaticUpdateCandidate(id))
        releases.QueueAutomatic(id);
    var target=releases.Target(id);if(target==null||target.State is "completed" or "failed" or "rolled-back")return Results.NoContent();
    if(target.RepairId!=null&&ctx.Request.Headers["X-F5-Repair-Protocol"].ToString()!="2")return Results.NoContent();
    var busy=store.PcBusy(id);
    var now=DateTimeOffset.UtcNow;
    if(ctx.Request.IsHttps&&!busy&&target.State=="waiting"&&target.RepairId==null&&
       ctx.Request.Headers["X-F5-Repair-Protocol"]=="2"&&store.WaitingUpdater(id,now) is {} waitingPc&&
       UpdaterSelfKey(id) is {} waitingKey&&updaterSelfRelease.Ready(ReleaseVersion.Current,waitingKey)&&
       releases.OfferWaitingUpdate(target,waitingPc,now))return Results.NoContent();
    if(ctx.Request.IsHttps&&Releases.Interrupted(target,now)){
        var protocol=ctx.Request.Headers["X-F5-Rollout-Check"].ToString();
        if(protocol=="1")
            return Results.Ok(new {target.Version,target.State,busy,target.RepairId,target.RepairExpires,applyingSince=target.Updated});
        if(protocol.Length==0&&!busy&&Releases.OfferSelfUpdate(target,store.RolloutEvidence(id),now)&&
           UpdaterSelfKey(id) is {} selfKey&&updaterSelfRelease.Ready(ReleaseVersion.Current,selfKey))
            return Results.NoContent();
    }
    return Results.Ok(new {target.Version,target.State,busy,target.RepairId,target.RepairExpires});
});
service.MapGet("/release/{version}/{name}", (HttpContext ctx,string id,string version,string name)=>{
    if(!Releases.Allowed(updatePilot,id))return Results.NotFound();
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();var t=releases.Target(id);if(t==null||t.Version!=version||t.RepairId!=null&&ctx.Request.Headers["X-F5-Repair-Protocol"].ToString()!="2"||t.State is "completed" or "failed" or "rolled-back")return Results.NotFound();var path=releases.FilePath(version,name);return path==null?Results.NotFound():Results.File(path,"application/octet-stream",enableRangeProcessing:true);
});
service.MapPost("/release/report", (HttpContext ctx,string id,ReleaseReport report)=>{
    if(report.State=="idle-check"||report.IdleCheck!=null)
        return store.ServiceWrite(id,Bearer(ctx),()=>
            ctx.Request.IsHttps&&Releases.Allowed(updatePilot,id)&&ctx.Request.Headers["X-F5-Rollout-Check"].ToString()=="1"&&
            releases.ConfirmIdle(id,report,store.RolloutEvidence(id),DateTimeOffset.UtcNow)?Results.NoContent():Results.Conflict());
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();if(report.RepairId!=null&&report.State is ("waiting" or "downloading" or "applying")&&ctx.Request.Headers["X-F5-Repair-Protocol"].ToString()!="2")return Results.Conflict();if(report.State=="applying"&&store.PcBusy(id))return Results.Conflict();return releases.Report(id,report)?Results.NoContent():Results.Conflict();
});
var networkPackages=new NetworkPackages(Path.Combine(dataDir,"network-profiles"));
service.MapGet("/jobs/{jobId}/network/{product}/{item}",(HttpContext ctx,string id,string jobId,string product,string item)=>{
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();
    if(!store.ActiveNetworkJob(id,jobId,product))return Results.NotFound();
    return networkPackages.Get(product,item,ctx.Request.IsHttps&&ctx.Request.Headers["X-F5-Network-Defaults"]=="1");
});
service.MapPost("/jobs/{jobId}/package", async Task<IResult> (HttpContext ctx,string id,string jobId,PackageRequest req) => {
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();
    var kind=store.ActiveInstall(id,jobId);if(kind==null)return Results.NotFound();
    var launcher=req.IsLauncherPackage(kind);
    Uri? uri=null;
    if(!launcher&&(req.Sha256!=null||req.Size!=null||req.Url is not {Length:>0 and <=1024}||!Uri.TryCreate(req.Url,UriKind.Absolute,out uri)||!CentralAssets.AllowedUrl(kind,uri)))return Results.BadRequest(new {error="Недопустимый URL пакета"});
    try{var club=store.ClubOf(id);if(club==null)return Results.NotFound();var cached=launcher?await assets.LauncherPackage(club,kind,req,ctx.RequestAborted):await assets.Get(club,kind,uri!,ctx.RequestAborted);if(!store.Auth(id,Bearer(ctx),true)||store.ActiveInstall(id,jobId)!=kind){await cached.Stream.DisposeAsync();return Results.NotFound();}ctx.Response.Headers["X-F5-SHA256"]=cached.Sha256;ctx.Response.Headers["X-F5-Cache"]=cached.Hit?"HIT":"MISS";return Results.File(cached.Stream,"application/octet-stream");}
    catch(Exception e) when(e is IOException or HttpRequestException or OperationCanceledException or InvalidDataException){return Results.Problem("Кеш или источник производителя недоступен",statusCode:502);}
});
service.MapGet("/jobs/{jobId}/scenario/{sha}", (HttpContext ctx,string id,string jobId,string sha) => {
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();var kind=store.ActiveInstall(id,jobId);if(kind==null)return Results.NotFound();if(!CentralAssets.HashValid(sha))return Results.BadRequest();var scenario=assets.Scenario(kind,sha);return scenario==null?Results.NotFound():Results.Ok(scenario);
});
service.MapPost("/software", (HttpContext ctx,string id,PcSoftware req)=>store.ServiceWrite(id,Bearer(ctx),()=>{
    if(req.ScanJobId!=null&&(!Guid.TryParseExact(req.ScanJobId,"N",out _)||store.SoftwareScanJob(id,req.ScanJobId)?.State!="delivered"))
        return Results.BadRequest(new{error="Идентификатор отчёта не соответствует выданному заданию этой станции."});
    if(!software.Write(id,req))return Results.BadRequest();
    signals.Fleet();return Results.NoContent();
}));
service.MapPost("/network-traffic",(HttpContext ctx,string id,NetworkSample sample)=>store.ServiceWrite(id,Bearer(ctx),()=>traffic.Receive(id,ctx.Connection.RemoteIpAddress,sample)));
service.MapPost("/peripheral-presence",(HttpContext ctx,string id,PeripheralPresenceSample sample)=>store.ServiceWrite(id,Bearer(ctx),()=>{
    var outcome=peripheralPresence.Append(id,sample,DateTimeOffset.UtcNow);if(outcome=="ok")signals.Fleet();return outcome switch{
        "ok"=>Results.NoContent(),"missing"=>Results.NotFound(),"invalid"=>Results.BadRequest(),_=>Results.Conflict()};
}));
service.MapPost("/restart-evidence",(HttpContext ctx,string id,RestartEvidenceBatch batch)=>store.ServiceWrite(id,Bearer(ctx),()=>{
    if(!RestartEvidencePolicy.ValidBatch(batch,DateTimeOffset.UtcNow))return Results.BadRequest();
    if(!hardware.AppendRestartEvidence(id,batch))return Results.NotFound();
    signals.Events();return Results.NoContent();
}));
(string? Source,SshProfile? Policy) TrustedSshSource(HttpContext ctx,string id){
    // Use the source of the authenticated direct HTTPS request, never a self-reported LAN or public IP.
    if(ctx.Request.IsHttps&&ctx.Connection.RemoteIpAddress is {} source&&
       (source.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork||source.IsIPv4MappedToIPv6)&&
       SshManagement.OnLink(source.MapToIPv4().ToString())&&store.Auth(id,Bearer(ctx),true)&&
       bootstrap.RemoteDefaults() is {} policy&&store.ClubOf(id) is {} club&&club.Equals(policy.Club,StringComparison.OrdinalIgnoreCase))
        return (source.MapToIPv4().ToString(),policy.Ssh);
    return (null,null);
}
service.MapPost("/ssh-observation",(HttpContext ctx,string id,StationPreparationReport report)=>{
    if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();
    if(report.StationId!=id||report.WindowsWakeAction!=null||report.SshPolicy!="unknown"||!StationPreparation.Valid(report))
        return Results.BadRequest();
    var (ip,policy)=TrustedSshSource(ctx,id);
    if(ip==null)return Results.StatusCode(403);
    var automatic=ctx.Request.Query["maintenance"]=="1"&&initializationGate.Ready&&policy!=null&&
        releases.Target(id)?.State is not ("queued" or "waiting" or "downloading" or "applying")&&!recordings.Busy(id);
    return store.ServiceWrite(id,Bearer(ctx),()=>{
        var free=automatic&&!store.PcBusy(id);
        using var c=database.Open();using var tx=c.BeginTransaction();
        var now=DateTimeOffset.UtcNow;
        StationSshTrust.Observe(c,tx,id,ip,report,policy,now,initial:false);
        var order=automatic?SshMaintenance.Plan(c,tx,id,ip,report,policy!,now,free):null;
        tx.Commit();signals.Fleet();
        if(order!=null)return Results.Ok(order);
        return Results.NoContent();
    });
});
service.MapPost("/hardware", (HttpContext ctx,string id,HardwareSample sample) => {
    // Resolve policy outside the Store lock to preserve the bootstrap lock order.
    (string? sshSource,SshProfile? sshPolicy)=(sample.PreparationRecheck??sample.Preparation)!=null?TrustedSshSource(ctx,id):(null,null);
    return store.ServiceWrite(id,Bearer(ctx),()=>{if(!HardwareStore.Valid(sample)||sample.Preparation is {} initial&&(initial.StationId!=id||initial.At>DateTimeOffset.UtcNow.AddMinutes(2))||sample.PreparationRecheck is {} check&&(check.StationId!=id||check.At>DateTimeOffset.UtcNow.AddMinutes(2)||check.WindowsWakeAction!=null))return Results.BadRequest();var health=store.HealthContext(id);if(!hardware.Append(id,sample,health.Inventory,health.Jobs,sshSource,sshPolicy))return Results.StatusCode(429);signals.Fleet();return Results.NoContent();});
});
service.MapPost("/events",(HttpContext ctx,string id,EventBatch batch)=>!store.Auth(id,Bearer(ctx),true)?Results.Unauthorized():events.Append(id,"service",batch)?Results.NoContent():Results.BadRequest());
service.MapPost("/component-events/{source}",(HttpContext ctx,string id,string source,EventBatch batch)=>!store.Auth(id,Bearer(ctx),true)?Results.Unauthorized():!ComponentEventSpool.SourceValid(source)?Results.BadRequest():events.Append(id,source,batch)?Results.NoContent():Results.BadRequest());
service.MapPost("/recording",(HttpContext ctx,string id,RecordingFrame frame)=>
    store.ServiceWrite(id,Bearer(ctx),()=>releases.Target(id)?.State=="applying"?Results.Conflict():recordings.Exchange(id,frame)));
service.MapPost("/heartbeat", (HttpContext ctx, string id, ServiceHeartbeat req) => {
    if (!store.Auth(id, Bearer(ctx), true)) return Results.Unauthorized();
    if(req.Version?.Length>20||req.Progress?.Length>500||req.JobId?.Length>32)return Results.BadRequest();
    if(recordings.Busy(id))req=req with{AutomationReady=false,AutomationStatus="recording",MaintenancePaused=true};
    if(req.AltChecks is { } checks&&(checks.Length>32||checks.Any(c=>c==null||!AltCheck.Profiles.Contains(c.Profile)||!AltCheck.Goal(c.Target))))return Results.BadRequest();
    req=networkPackages.Capabilities(req);
    websitePolicies.Report(id,req.WebsitePolicyReport);
    compatibilityMonitor.Observe(id,req.Compatibility,DateTimeOffset.UtcNow);
    var pause=req.MaintenancePaused||releases.Target(id)?.State=="applying";
    var websites=websitePolicies.ForStation(id,req.ExtendedWebsiteRules);
    Dictionary<string,LanLabels.Station>? stationIps=null;
    var relays=ctx.Request.IsHttps?discovery.CabinetRelays(id,ip=>
        (stationIps??=traffic.StationNames(store.LanStations())).ContainsKey(ip)):null;
    return guestNetwork.Dispatch(id,guestAccounts.BrowserRequestSession(id),guestSupport.State(id).NetworkTools,
        guestPermit=>store.ServiceWrite(id,Bearer(ctx),()=>{
        var job=store.Poll(id,null,true,req,pause,fromServerHost:ctx.Request.IsHttps&&BootstrapBundles.SameHost(ctx),guestPermit:guestPermit);
        if(req.Version!=ReleaseVersion.Current)store.ForgetGameBuild(id);
        var hints=altHistory.Exchange(store,id,req,job,store.ZapretAllowed(id));
        return Results.Ok(new PollResponse(job,WebsitePolicy:websites,CancelJobId:store.PendingCancellation(id,true),ZapretAllowed:store.ZapretAllowed(id),CabinetRelays:relays,AltHints:hints));
    }));
});
service.MapPost("/jobs/{jobId}/result", (HttpContext ctx, string id, string jobId, JobResult req) => {
    if (!store.Auth(id, Bearer(ctx), true)) return Results.Unauthorized();
    if (req.State is not ("completed" or "failed" or "declined" or "cancelled") || req.Summary is null || req.Summary.Length > 8000) return Results.BadRequest();
    return store.Complete(id, jobId, req, true) ? Results.Ok() : Results.NotFound();
});
app.MapGet("/api/openapi.json", () => Results.File(Path.Combine(app.Environment.WebRootPath, "openapi.json"), "application/json"));
startupStage="listen-or-run";
#if F5_LINUX_UNIFIED
if(localHost!=null){
    await localHost.Serve(app,store,automaticHttps,initializationGate,initializationEndpoints);
    return;
}
#endif
app.Run();
}catch(Exception e){
    StartupDiagnostics.Record(startupStage,e);
    Environment.ExitCode=1;
}
#if F5_LINUX_UNIFIED
finally{
    // Also cover early returns when the working directory is busy or inaccessible.
    if(Environment.ExitCode!=0)localHost?.Fail(startupStage);
}
}
#endif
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
