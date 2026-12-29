namespace F5.Shared;

/// <summary>Имя станции и клуб, указанные при регистрации агента на сервере.</summary>
public record RegisterAgent(string Name, string Club = "");
// A digest is reported only to match an existing, unmanaged installation to the
// club's manifest. The server publishes only short issue codes in AgentView.
/// <summary>Сведения службы для сопоставления установленных сетевых профилей с утверждёнными пакетами.</summary>
public record NetworkProbe(string Zapret, string Warp);

/// <summary>Краткие коды несоответствий профилей Zapret и WARP, отображаемые оператору.</summary>
public record NetworkIssues(string? Zapret, string? Warp);

/// <summary>Карточка станции для панели управления. Состояние агента и службы передаётся отдельно для выбора доступных команд.</summary>
public record AgentView(
    string Id,
    string Name,
    string Club,
    DateTimeOffset? LastSeen,
    Snapshot? Snapshot,
    Job[] Jobs,
    bool Online,
    bool ServiceOnline = false,
    DateTimeOffset? ServiceLastSeen = null,
    string? ServiceVersion = null,
    bool AutomationReady = false,
    bool FirmwareRestartReady = false,
    bool FixesReady = false,
    bool ApexNetworkReady = false,
    bool ZapretStageReady = false,
    bool WarpFallbackReady = false,
    bool AdminPinConfigured = false,
    bool AdminPinReady = false,
    bool StationToolsReady = false,
    bool WindowsHealthReady = false,
    bool WindowsServicingReady = false,
    bool StorageHealthReady = false,
    HealthSummary? Health = null,
    bool BootHealthReady = false,
    EquipmentSummary? Equipment = null,
    bool GameNetworkReady = false,
    bool BrowserRollbackReady = false,
    bool LauncherWorkflowReady = false,
    BrowserMode[]? BrowserModes = null,
    UpdaterObservation? Updater = null,
    RgbTargets? DesiredRgb = null,
    bool RemoteCommands = false,
    string? AutomationStatus = null,
    bool DesktopAppsReady = false,
    NetworkIssues? NetworkIssues = null,
    bool ZapretAllowed = false,
    string[]? PolicyBrowsers = null,
    bool PolicyRgbReady = false,
    NetworkBadges? NetworkBadges = null,
    bool ServerHost = false,
    bool LauncherOpenReady = false,
    string? AppsStatus = null,
    PeripheralLinkReport? PeripheralLinks = null,
    string? AgentImageState = null,
    string? ServiceScmState = null,
    bool RobloxLaunchReady = false);

/// <summary>Отчёт службы о версии, выполняемой задаче, доступных функциях и результатах локальных проверок.</summary>
public record ServiceHeartbeat(
    string? Version = null,
    string? JobId = null,
    string? Progress = null,
    bool AutomationReady = false,
    bool MaintenancePaused = false,
    bool FirmwareRestartReady = false,
    bool FixesReady = false,
    bool ApexNetworkReady = false,
    bool ZapretStageReady = false,
    bool WarpFallbackReady = false,
    bool WindowsHealthReady = false,
    bool WindowsServicingReady = false,
    bool StorageHealthReady = false,
    bool BootHealthReady = false,
    bool GameNetworkReady = false,
    bool BrowserRollbackReady = false,
    WebsitePolicyReport? WebsitePolicyReport = null,
    StationCompatibilityObservation? Compatibility = null,
    bool RestartConsentReady = false,
    bool LauncherWorkflowReady = false,
    BrowserMode[]? BrowserModes = null,
    UpdaterObservation? Updater = null,
    bool CombinedNetworkReady = false,
    bool ClubNetworkInstallers = false,
    bool ExtendedWebsiteRules = false,
    string? AutomationStatus = null,
    bool DesktopAppsReady = false,
    NetworkProbe? NetworkProbe = null,
    [property: System.Text.Json.Serialization.JsonIgnore]
        NetworkIssues? NetworkIssues = null,
    bool LauncherOpenReady = false,
    string? AppsStatus = null,
    string? AltCatalog = null,
    AltCheck[]? AltChecks = null,
    string? AgentImageState = null);
