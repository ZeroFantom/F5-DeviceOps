using F5.Shared;
using Microsoft.AspNetCore.DataProtection;

/// <summary>Связывает службы до построения контейнера. Фоновые задачи и HTTP работают с одними экземплярами.</summary>
internal static class DeviceOpsRegistration
{
    /// <summary>Регистрирует по одному экземпляру хранилищ, служб и источников уведомлений на процесс.</summary>
    internal static void AddDeviceOps(
        this IServiceCollection services,
        string dataDir,
        string key,
        string? advertisedOrigin,
        AutomaticLocalHttps? automaticHttps,
        bool linuxBundle)
    {
        var database = new Database(dataDir);
        services.AddSingleton(database);
        services.AddSingleton(new AdminAiPolicy(database));
        services.AddSingleton(new ClubRgbProfiles(database));
        AddDiagnostics(services);

        // A custom data directory must not consume the station recovery ledger of a different installation.
        var customDirectory = Environment.GetEnvironmentVariable(DeviceOpsDefaults.Variables.DataDir);
        var recovery = OperatingSystem.IsWindows() && string.IsNullOrWhiteSpace(customDirectory)
            ? StationRecoveryLedger.Windows(dataDir)
            : null;
        var store = new Store(database, recovery);
        services.AddSingleton(store);
        var (gate, sessions) = AddAdministration(services, dataDir, database, key);
        var signals = AddRealtime(services, store, key, sessions);
        AddGuestServices(services, dataDir, database, store);
        var releases = new Releases(dataDir);
        services.AddSingleton(releases);
        AddStationServices(services, dataDir, database, store, signals, gate, releases);
        AddEnrollment(services, dataDir, database, store, gate, releases, advertisedOrigin, automaticHttps);
        ConfigureKeyStorage(services, dataDir, linuxBundle);
    }

    /// <summary>Подключает очередь диагностических сообщений и периодическое обслуживание SQLite.</summary>
    static void AddDiagnostics(IServiceCollection services)
    {
        services.AddSingleton<DiagnosticStore>();
        services.AddSingleton(sp =>
        {
            var logger = sp.GetRequiredService<ILogger<DependencyDiagnostics>>();
            var diagnostics = sp.GetRequiredService<DiagnosticStore>();
            return new DependencyDiagnostics(logger, (code, component, context) => diagnostics.Record(code, component, context));
        });
        services.AddHostedService<DiagnosticStore>(sp => sp.GetRequiredService<DiagnosticStore>());
        services.AddHostedService<DatabaseMaintenance>();
    }

    /// <summary>Создаёт владельца, сессии и общую границу готовности всех сервисов клуба.</summary>
    static (InitializationGate Gate, AdminSessions Sessions) AddAdministration(
        IServiceCollection services, string dataDir, Database database, string key)
    {
        var accounts = new AdminAccounts(dataDir, database);
        var adminSessions = new AdminSessions(key, accounts);
        var initialization = new ServerInitialization(dataDir);
        var initializationGate = new InitializationGate(initialization);
        var initializationSessions = new InitializationSession(initialization);
        services.AddSingleton(initializationGate);
        var initializationOwner = new InitializationOwner(database, accounts, initialization);
        var initializationTelegram = new InitializationTelegram(initialization, initializationOwner, accounts,
            database: database);
        var staffInvitations = new StaffInvitations(initialization, accounts);
        var access = new RequestAccess(adminSessions, initialization);
        services.AddSingleton(accounts);
        services.AddSingleton(adminSessions);
        services.AddSingleton(initialization);
        services.AddSingleton(initializationSessions);
        services.AddSingleton(initializationOwner);
        services.AddSingleton(initializationTelegram);
        services.AddSingleton(staffInvitations);
        services.AddSingleton<IRequestAccess>(access);
        return (initializationGate, adminSessions);
    }

    /// <summary>Связывает очередь станций с диспетчером SignalR до запуска фоновых задач.</summary>
    static RealtimeSignals AddRealtime(IServiceCollection services, Store store, string key, AdminSessions adminSessions)
    {
        var signals = new RealtimeSignals(store, key, adminSessions);
        store.Changed = signals.Fleet;
        store.Queued = signals.Wake;
        services.AddSingleton(signals);
        services.AddSignalR(o =>
        {
            o.MaximumReceiveMessageSize = DeviceOpsDefaults.Server.HubMessageBytes;
            o.MaximumParallelInvocationsPerClient = DeviceOpsDefaults.Server.ParallelHubCalls;
        });
        services.AddHostedService<RealtimeDispatch>();
        return signals;
    }

    /// <summary>Использует общие учётные записи в гостевых обращениях, списке друзей и комнатах.</summary>
    static void AddGuestServices(IServiceCollection services, string dataDir, Database database, Store store)
    {
        var events = new EventStore(database);
        var operations = new OperationTracker(database, events);
        var guestTickets = new GuestTickets(database, events);
        var guestSupport = new GuestSupport(dataDir);
        var guestAccounts = new GuestAccounts(database);
        var guestFriends = new GuestFriends(database, guestAccounts);
        var guestLanRooms = new GuestLanRooms(store, guestSupport, new GamePresetLibrary(database), guestAccounts,
            guestFriends);
        services.AddSingleton(events);
        services.AddSingleton(operations);
        services.AddSingleton(guestTickets);
        services.AddSingleton(guestSupport);
        services.AddSingleton(guestAccounts);
        services.AddSingleton(guestFriends);
        services.AddSingleton(guestLanRooms);
    }

    /// <summary>Подключает сбор данных, проверку совместимости и ограничения обслуживания станций.</summary>
    static void AddStationServices(
        IServiceCollection services, string dataDir, Database database, Store store,
        RealtimeSignals signals, InitializationGate initializationGate, Releases releases)
    {
        var compatibilityMonitor = new ClubCompatibilityMonitor(database);
        var compatibilityPolicy = new ClubCompatibilityPolicy(database);
        var assets = new AssetStore(dataDir);
        var updaterSelfRelease = new UpdaterSelfRelease(dataDir);
        var hardware = new HardwareStore(database);
        var stationGroups = new StationGroups(database);
        var analytics = new ClubAnalytics(database);
        store.DesktopReadyAfter = analytics.DesktopReadyAfter;
        var traffic = new NetworkTrafficStore(analytics)
        {
            AddressesChanged = signals.Fleet
        };
        store.NetworkTraffic = traffic;
        var altHistory = new AltHistory(database);
        var trafficLimits = new RouterTrafficLimits();
        var live = new LiveProcesses(dataDir);
        var recordings = new RecordingSessions(database);
        store.RecordingActive = recordings.Busy;
        var software = new SoftwareStore(database);
        var launcherMaintenance = new LauncherMaintenance(database, software);
        var availability = new GameAvailability(store, compatibilityPolicy, analytics, releases, software);
        store.GameMaintenanceWindow = availability.GameWindow;
        store.TargetGameUpdateAllowed = availability.AllowUpdate;
        store.LauncherClientPilotReady = availability.AllowLauncher;
        var vendorCatalog = new VendorCatalog(initializationGate);
        store.GHubUpdateAvailable = id =>
            software.ReadAssessments(id, vendorCatalog.View(), DateTimeOffset.UtcNow).Assessments.Any(x =>
            x is { Key: "ghub", State: "update", Source: "catalog", Stale: false } && x.SourceUrl == VendorReleases.GHubNotes);
        services.AddSingleton(vendorCatalog);
        if (!string.Equals(Environment.GetEnvironmentVariable(DeviceOpsDefaults.Variables.VendorCatalog), "false",
            StringComparison.OrdinalIgnoreCase))
            services.AddHostedService<VendorCatalog>(sp => sp.GetRequiredService<VendorCatalog>());
        services.AddSingleton(compatibilityMonitor);
        services.AddSingleton(compatibilityPolicy);
        var legacyLedger=new LegacyTransitionLedger(database);
        services.AddSingleton(legacyLedger);
        services.AddSingleton(new ReleasePersistenceGate(store, compatibilityMonitor, compatibilityPolicy, releases,legacyLedger:legacyLedger));
        services.AddSingleton(new LegacyTransitionAuthorizations());
        services.AddSingleton(new DeploymentOperationGate());
        services.AddSingleton<AutomaticLegacyTransition>(sp=>new AutomaticLegacyTransition(database,store,sp.GetRequiredService<BootstrapEnrollment>(),releases,
            sp.GetRequiredService<ReleasePersistenceGate>(),sp.GetRequiredService<LegacyTransitionAuthorizations>(),legacyLedger,
            sp.GetRequiredService<DeploymentOperationGate>(),initializationGate,sp.GetRequiredService<BundledStationRelease>(),hardware,dataDir,Releases.ReadPilot(),sp.GetRequiredService<ILogger<AutomaticLegacyTransition>>()));
        services.AddHostedService<AutomaticLegacyTransition>(sp=>sp.GetRequiredService<AutomaticLegacyTransition>());
        services.AddSingleton(assets);
        services.AddSingleton(updaterSelfRelease);
        services.AddSingleton(hardware);
        services.AddSingleton(stationGroups);
        services.AddSingleton(analytics);
        services.AddSingleton(traffic);
        services.AddSingleton(altHistory);
        services.AddSingleton(trafficLimits);
        services.AddSingleton(live);
        services.AddSingleton(recordings);
        services.AddSingleton(software);
        services.AddSingleton(launcherMaintenance);
        services.AddSingleton(availability);
    }

    /// <summary>Настраивает обнаружение в LAN, доверие к пакету и проверку подключения новых станций.</summary>
    static void AddEnrollment(
        IServiceCollection services, string dataDir, Database database, Store store,
        InitializationGate initializationGate, Releases releases, string? advertisedOrigin, AutomaticLocalHttps? automaticHttps)
    {
        var discovery = new LanDiscovery(dataDir,
            !string.Equals(Environment.GetEnvironmentVariable(DeviceOpsDefaults.Variables.LanDiscovery), "false",
            StringComparison.OrdinalIgnoreCase), initializationGate);
        services.AddSingleton(discovery);
        var bootstrap = new BootstrapEnrollment(store, database, advertisedOrigin, automaticHttps?.Pin, initializationGate);
        var stationRelease = new BundledStationRelease(dataDir, releases, bootstrap.ConfiguredReleaseKey);
        bootstrap.LocalReleaseKey = () => stationRelease.LocalKey;
        services.AddHostedService<BundledStationRelease>(_ => stationRelease);
        services.AddHostedService<BootstrapEnrollment>(_ => bootstrap);
        services.AddHostedService<AutomaticStationSshProbe>(sp =>
            new AutomaticStationSshProbe(database, store, bootstrap, dataDir,
            sp.GetRequiredService<ILogger<AutomaticStationSshProbe>>(), initializationGate, sp.GetRequiredService<ReleasePersistenceGate>()));
        services.AddHostedService<LanDiscovery>(sp => sp.GetRequiredService<LanDiscovery>());
        services.AddSingleton(bootstrap);
        services.AddSingleton(stationRelease);
    }

    /// <summary>Выбирает хранилище ключей защиты данных с учётом платформы и типа поставки.</summary>
    static void ConfigureKeyStorage(IServiceCollection services, string dataDir, bool linuxBundle)
    {
        if (OperatingSystem.IsWindows())
            services.AddDataProtection()
                .SetApplicationName("F5.DeviceOps.ClubStorage")
                .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "storage-keys")))
                .ProtectKeysWithDpapi(protectToLocalMachine: false);
        else if (linuxBundle)
            LinuxServer.ConfigureKeys(services, dataDir);
        else
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
    }
}
