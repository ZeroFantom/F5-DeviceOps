using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Hosting;
using F5.Shared;
using F5.SharedStartup;
using static RequestProtocol;

/// <summary>Связывает модули HTTP с общим состоянием клуба и регистрирует фоновые задачи после настройки.</summary>
internal static class EndpointRegistration
{
    /// <summary>Создаёт группы маршрутов один раз и возвращает точку входа локального мастера.</summary>
    internal static async Task<InitializationEndpoints> MapDeviceOpsAsync(
        this WebApplication app,
        string dataDir,
        string? advertisedOrigin,
        AutomaticLocalHttps? automaticHttps,
        InitializationTls? initializationTls,
        bool desktop)
    {
        var database = app.Services.GetRequiredService<Database>();
        var adminAiPolicy = app.Services.GetRequiredService<AdminAiPolicy>();
        var rgbProfiles = app.Services.GetRequiredService<ClubRgbProfiles>();
        var store = app.Services.GetRequiredService<Store>();
        var compatibilityMonitor = app.Services.GetRequiredService<ClubCompatibilityMonitor>();
        var compatibilityPolicy = app.Services.GetRequiredService<ClubCompatibilityPolicy>();
        var accounts = app.Services.GetRequiredService<AdminAccounts>();
        var adminSessions = app.Services.GetRequiredService<AdminSessions>();
        var initialization = app.Services.GetRequiredService<ServerInitialization>();
        var initializationGate = app.Services.GetRequiredService<InitializationGate>();
        var initializationSessions = app.Services.GetRequiredService<InitializationSession>();
        var initializationOwner = app.Services.GetRequiredService<InitializationOwner>();
        var initializationTelegram = app.Services.GetRequiredService<InitializationTelegram>();
        var staffInvitations = app.Services.GetRequiredService<StaffInvitations>();
        var signals = app.Services.GetRequiredService<RealtimeSignals>();
        var events = app.Services.GetRequiredService<EventStore>();
        var operations = app.Services.GetRequiredService<OperationTracker>();
        var guestTickets = app.Services.GetRequiredService<GuestTickets>();
        var guestSupport = app.Services.GetRequiredService<GuestSupport>();
        var guestAccounts = app.Services.GetRequiredService<GuestAccounts>();
        var guestFriends = app.Services.GetRequiredService<GuestFriends>();
        var guestLanRooms = app.Services.GetRequiredService<GuestLanRooms>();
        var assets = app.Services.GetRequiredService<AssetStore>();
        var releases = app.Services.GetRequiredService<Releases>();
        var persistence = app.Services.GetRequiredService<ReleasePersistenceGate>();
        var legacyTransitions = app.Services.GetRequiredService<LegacyTransitionAuthorizations>();
        var updaterSelfRelease = app.Services.GetRequiredService<UpdaterSelfRelease>();
        var hardware = app.Services.GetRequiredService<HardwareStore>();
        var stationGroups = app.Services.GetRequiredService<StationGroups>();
        var analytics = app.Services.GetRequiredService<ClubAnalytics>();
        var traffic = app.Services.GetRequiredService<NetworkTrafficStore>();
        var altHistory = app.Services.GetRequiredService<AltHistory>();
        var trafficLimits = app.Services.GetRequiredService<RouterTrafficLimits>();
        var live = app.Services.GetRequiredService<LiveProcesses>();
        var recordings = app.Services.GetRequiredService<RecordingSessions>();
        var software = app.Services.GetRequiredService<SoftwareStore>();
        var launcherMaintenance = app.Services.GetRequiredService<LauncherMaintenance>();
        var vendorCatalog = app.Services.GetRequiredService<VendorCatalog>();
        var discovery = app.Services.GetRequiredService<LanDiscovery>();
        var bootstrap = app.Services.GetRequiredService<BootstrapEnrollment>();
        var stationRelease = app.Services.GetRequiredService<BundledStationRelease>();
        var access = app.Services.GetRequiredService<IRequestAccess>();
        var availability = app.Services.GetRequiredService<GameAvailability>();
        var diagnosticStore = app.Services.GetRequiredService<DiagnosticStore>();
        var dependencyDiagnostics = app.Services.GetRequiredService<DependencyDiagnostics>();
        traffic.Diagnostics = dependencyDiagnostics;
        var workerDiagnostics = new WorkerDiagnostics(app.Logger, events.Audit, diagnosticStore);
        void RegisterOperational(
            string name,
            Func<CancellationToken, Task> work) => workerDiagnostics.Register(app.Lifetime, name, ct =>
                initializationGate.AfterReady(work, ct));
        app.UseDeviceOps(automaticHttps, diagnosticStore, initializationGate, adminSessions, accounts, access, signals, events);
        app.MapHub<F5RealtimeHub>(DeviceOpsDefaults.Protocol.Hub);
        app.MapGet("/api/health", () => new { status = "ok", version = ReleaseVersion.Current });
        var admin = app.MapGroup(DeviceOpsDefaults.Protocol.Admin);
        new AdminCompatibilityEndpoints(compatibilityMonitor, store, access, compatibilityPolicy, releases, persistence).Map(admin);
        DiagnosticEndpoints.Map(admin, new StationDiagnostics(database), diagnosticStore, workerDiagnostics, store,
            hardware, software, vendorCatalog, traffic, analytics, ctx =>
            AdminSessions.SameOrigin(ctx) && adminSessions.Authorize(ctx, Bearer(ctx)), ctx =>
            initialization.IsOwner(adminSessions.Find(ctx, Bearer(ctx))?.AccountId), adminAiPolicy);
        new AdminSessionEndpoints(adminSessions, accounts, events).Map(admin, app);
        new AdminAccountEndpoints(accounts, access, adminSessions, initialization, events).Map(admin);
        bootstrap.Map(app, admin);
        new AdminNetworkSetupEndpoints(advertisedOrigin).Map(admin);
        var clubStorage = new ClubStorage(dataDir, app.Services.GetRequiredService<IDataProtectionProvider>(),
            dependencyDiagnostics);
        guestLanRooms.SetViceLink(clubStorage.LoadGtaLan());
        try
        {
            await clubStorage.InstallStarter(app.Lifetime.ApplicationStopping);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            app.Logger.LogWarning("Не удалось установить стартовое сохранение GTA 6 на сервере.");
        }

        var storageStartup = new GuestStorageStartup(initializationGate, initialization, clubStorage, app.Logger);
        storageStartup.Register(app.Lifetime);
        assets.Nas = clubStorage;
        assets.Audit = events.Audit;
        ClubStorage.Map(admin, clubStorage, operations, store, discovery);
        var powerControl = new PowerControl(database, app.Logger, store.UniqueStation);
        new AdminPowerEndpoints(store, powerControl, access).Map(admin);
        var telegram = new TelegramClub(dataDir, app.Services.GetRequiredService<IDataProtectionProvider>(), accounts);
        var initializationEndpoints = new InitializationEndpoints(
            initialization,
            initializationSessions,
            store,
            initializationOwner,
            accounts,
            initializationTelegram,
            telegram,
            clubStorage,
            initializationTls);
        initializationEndpoints.Map(app);
        var console = new InitializationWorker(initializationGate, initializationEndpoints,
            app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>(), desktop);
        workerDiagnostics.Register(app.Lifetime, "initialization-console", console.RunAsync);
        TelegramClub.Map(
            admin,
            app,
            telegram,
            store,
            software,
            vendorCatalog,
            hardware,
            events,
            releases,
            live,
            traffic,
            trafficLimits,
            guestTickets,
            guestLanRooms,
            initialization,
            access.CanManageStaff);
        new AdminGameTrustEndpoints(store, access, releases).Map(admin);
        new AdminStaffEndpoints(telegram, initializationTelegram, access, staffInvitations, accounts, initialization,
            adminSessions).Map(admin);
        RegisterOperational("telegram-health", ct => telegram.DeliverHealthAlerts(store, hardware, database, events, ct));
        RegisterOperational("telegram-guest", ct => telegram.DeliverGuestAlerts(store, database, events, ct));
        RegisterOperational("telegram-equipment", ct => telegram.DeliverEquipmentAlerts(store, database, events, ct));
        RegisterOperational("telegram-notices", ct => telegram.DeliverNotices(store, events, ct));
        workerDiagnostics.Register(app.Lifetime, "telegram-local-polling", ct =>
                telegram.PollLocalBot(store, ct, initializationTelegram, (
            ) => initializationGate.Ready, (
            ) => initializationGate.Damaged, staffInvitations, powerControl, releases, guestTickets, hardware, stationGroups));
        new AdminHistoryEndpoints(operations, events, store).Map(admin);
        var updatePilot = Releases.ReadPilot();
        new AdminReleaseEndpoints(releases, stationRelease, updatePilot, store, bootstrap).Map(admin);
        new AdminScenarioEndpoints(assets).Map(admin);
        var clubMap = new ClubMap(database);
        var websitePolicies = new WebsitePolicies(database);
        RegisterOperational("website-feeds", ct => websitePolicies.Run(app.Logger, ct));
        new AdminWebPolicyEndpoints(websitePolicies, app, events, store).Map(admin);
        new AdminFleetEndpoints(store, clubMap, hardware, events, stationGroups).Map(admin);
        var langameVpn = new LangameVpnSwitch(dataDir, app.Services.GetRequiredService<IDataProtectionProvider>());
        app.Lifetime.ApplicationStopped.Register(langameVpn.Dispose);
        new LangameVpnEndpoints(langameVpn, store, operations, events, access).Map(admin);
        TelemetryEndpoints.MapNetwork(admin, store, analytics, traffic, trafficLimits, events);
        var lanLabels = new LanLabels(database);
        var deploymentGate = app.Services.GetRequiredService<DeploymentOperationGate>().Value;
        RemoteDeployment.Map(admin, new RemoteDeployment(dataDir, discovery, store, operations, events, bootstrap,
            deploymentGate, database, releases, stationRelease) { UpdatePilot = updatePilot });
        new DeploymentPreflight(discovery, bootstrap, dataDir, deploymentGate).Map(admin);
        new DeploymentAcceptance(store, releases).Map(admin);
        new AdminDiscoveryEndpoints(discovery, lanLabels, traffic, store).Map(admin);
        new AdminProcessEndpoints(releases, store, recordings, live, signals).Map(admin);
        TelemetryEndpoints.MapInventory(admin, store, software, vendorCatalog, hardware);
        new AdminStationTrustEndpoints(store, initializationGate, bootstrap, database, access, dataDir, releases,
            updatePilot, deploymentGate, persistence, app.Services.GetRequiredService<AutomaticLegacyTransition>()).Map(admin);
        new PeripheralAssets(database).Map(admin, store);
        var peripheralPresence = new PeripheralPresenceStore(database);
        var downloadPolicies = new DownloadPolicies(database);
        RegisterOperational("download-feeds", ct => downloadPolicies.Run(app.Logger, ct));
        var downloadAlerts = new DownloadAlertStore(database, downloadPolicies);
        RegisterOperational("download-alert-cleanup", downloadAlerts.Cleanup);
        new AdminDownloadEndpoints(downloadPolicies, events, app, downloadAlerts, store).Map(admin);
        var deviceUse = new DeviceUseStore(database);
        RegisterOperational("device-use-cleanup", deviceUse.Cleanup);
        new AdminDeviceCareEndpoints(deviceUse, store, signals, database).Map(admin);
        var audioStatus = new AudioStatusStore(database);
        new AdminPeripheralEndpoints(store, audioStatus, peripheralPresence).Map(admin);
        new AdminEnrollmentEndpoints(store).Map(admin);
        new AdminStationJobEndpoints(store, access).Map(admin);
        new AdminLightingEndpoints(store, rgbProfiles).Map(admin);
        // Legacy experimental game plans are deliberately not exposed. The external club server owns game images.
        admin.MapMethods("/game-updates/{**path}", ["GET", "POST", "DELETE"], (
            ) => Results.Json(new { error = "Обновление игр выполняет внешняя система управления клубом." }, statusCode: 410));
        new AdminGameEndpoints(store, launcherMaintenance, access, availability, releases, compatibilityPolicy,
            analytics).Map(admin);
        new AdminPolicyEndpoints(store, access, events, releases).Map(admin);
        new AdminBatchEndpoints(access, releases, store).Map(admin);
        new AdminRemovalEndpoints(guestAccounts, store, websitePolicies, traffic, altHistory, compatibilityPolicy,
            compatibilityMonitor).Map(admin);
        var agent = app.MapGroup(DeviceOpsDefaults.Protocol.Agent);
        recordings.Map(admin, agent, store, releases, Bearer);
        // Guest endpoints require a live account on the authenticated station. PIN, heartbeat,
        // managed jobs, update traffic and administrative notices are intentionally independent.
        var guestFilter = new GuestSessionFilter(store, guestSupport, guestAccounts);
        agent.AddEndpointFilter(guestFilter);
        var stationTransfers = new StationTransfers(store, signals);
        stationTransfers.Map(agent, Bearer);
        RegisterOperational("station-transfer-cleanup", ct => stationTransfers.Cleanup(ct));
        var desktopLayouts = new DesktopLayouts(store, signals, database);
        desktopLayouts.Map(admin, agent, Bearer);
        new AgentLocalApprovalEndpoints(store).Map(agent);
        guestAccounts.Map(admin, agent, store, guestSupport, Bearer);
        var guestNetwork = new GuestNetworkAccess();
        new AgentGuestNetworkEndpoints(store, guestSupport, guestAccounts, guestNetwork, langameVpn, operations, events).Map(agent);
        guestFriends.Map(agent, store, guestSupport, Bearer);
        var faceitLinks = new FaceitLinks(database, FaceitClient.FromEnvironment());
        var guestClub = new GuestClub(store, guestAccounts, guestFriends, guestSupport, faceitLinks);
        guestClub.Map(agent, Bearer);
        RegisterOperational("guest-club-cleanup", guestClub.Cleanup);
        new PublicFaceitEndpoints(faceitLinks, guestAccounts, guestSupport).Map(app);
        guestLanRooms.Map(admin, agent, Bearer);
        new GuestGamingTransfers().Map(agent, store, guestSupport, Bearer);
        new GuestGtaSaves(clubStorage, guestLanRooms).Map(admin, agent, store, guestSupport, guestAccounts, Bearer,
            access.StaffOwner);
        var inferencePool = new GuestInferencePool(database);
        RegisterOperational("station-pool-cleanup", inferencePool.Cleanup);
        var poolAccess = new PoolAccess(store, guestAccounts, guestSupport);
        new GuestsPoolEndpoints(store, access, poolAccess, inferencePool).Map(admin, agent);
        var aiTuning = new AiTuning(database, hardware);
        new AdminModelStationsEndpoints(aiTuning, store, guestSupport).Map(admin);
        var aiDownloads = new AiDownloadSlots(database);
        var modelCacheReports = new System.Collections.Concurrent.ConcurrentDictionary<string, (string Revision,
            ModelCacheReport Report)>(StringComparer.Ordinal);
        var modelCacheTransfers = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var modelCacheJobs = new ModelCacheJobs(database, clubStorage, app.Lifetime.ApplicationStopping);
        guestSupport.Map(admin, agent, store, signals, Bearer, guestAccounts);
        var guestScenarioLibrary = new GuestScenarioLibrary(dataDir);
        guestScenarioLibrary.Map(admin, agent, store, guestSupport, Bearer);
        new GuestGraphLibrary(dataDir).Map(admin, agent, store, guestSupport, Bearer);
        new GuestScenarioDraftStore(dataDir).Map(admin);
        new GuestGraphDraftStore(dataDir).Map(admin);
        new GuestFeedback(database).Map(admin, agent, store, guestSupport, stationGroups, Bearer);
        guestTickets.Map(admin, agent, store, guestSupport, Bearer, accounts, hardware);
        new AgentModelLeaseEndpoints(store, aiTuning, guestSupport, aiDownloads, clubStorage).Map(agent);
        new AdminModelCacheEndpoints(store, clubStorage, modelCacheReports, modelCacheJobs, dependencyDiagnostics).Map(admin);
        new AgentModelStreamEndpoints(store, aiTuning, guestSupport, aiDownloads, modelCacheTransfers, clubStorage,
            dependencyDiagnostics).Map(agent);
        new AdminModelPolicyEndpoints(store, aiDownloads, aiTuning, signals).Map(admin);
        var profileWorker = new AiProfileWorker(store, guestSupport, aiTuning, signals, workerDiagnostics);
        RegisterOperational(AiProfileWorker.Name, profileWorker.RunAsync);
        RegisterOperational("guest-knowledge", ct => guestSupport.Run(ct));
        new AgentObservationEndpoints(store, downloadPolicies, downloadAlerts, signals, deviceUse, events).Map(agent);
        new AgentHeartbeatEndpoints(
            store,
            releases,
            analytics,
            dependencyDiagnostics,
            recordings,
            hardware,
            aiTuning,
            audioStatus,
            app,
            traffic,
            live,
            inferencePool,
            guestSupport, guestAccounts,
            stationGroups,
            stationTransfers,
            deviceUse).Map(agent);
        // Game content is maintained by the club image/snapshot system, never by DeviceOps.
        new AgentLocalAdminEndpoints(store, software, vendorCatalog).Map(agent);
        new AgentResultEndpoints(store, live).Map(agent);
        var service = app.MapGroup(DeviceOpsDefaults.Protocol.Service);
        new ServicePoolWorkerEndpoints(store, inferencePool, poolAccess).Map(service);
        new ServiceManagementEndpoints(store, bootstrap).Map(service);
        // Service token and current club policy, not the guest or Agent token.
        new ServiceUpdateEndpoints(updatePilot, store, updaterSelfRelease, bootstrap, stationRelease, releases, persistence, legacyTransitions).Map(service);
        var networkPackages = new NetworkPackages(Path.Combine(dataDir, "network-profiles"));
        new ServicePackageEndpoints(store, networkPackages, assets).Map(service);
        new ServiceInventoryEndpoints(store, software, signals, traffic, peripheralPresence, hardware).Map(service);
        new ServiceTelemetryEndpoints(store, bootstrap, initializationGate, releases, recordings, database, signals,
            hardware).Map(service);
        new ServiceHistoryEndpoints(store, events, releases, recordings).Map(service);
        new ServiceHeartbeatEndpoints(
            store,
            recordings,
            networkPackages,
            websitePolicies,
            compatibilityMonitor,
            releases,
            discovery,
            traffic,
            guestNetwork,
            guestAccounts,
            guestSupport,
            altHistory).Map(service);
        new ServiceJobEndpoints(store).Map(service);
        app.MapGet(DeviceOpsDefaults.Protocol.OpenApi, (
            ) => Results.File(Path.Combine(app.Environment.WebRootPath, "openapi.json"), "application/json"));
        return initializationEndpoints;
    }
}
