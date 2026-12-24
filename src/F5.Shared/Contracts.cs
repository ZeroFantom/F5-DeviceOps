namespace F5.Shared;
public record Device(string Class, string Name, string Status);
public record Snapshot(string Machine, string Os, Device[] Devices, string? InventoryError, string? AgentVersion = null, bool MaintenanceAllowed = false, bool Elevated = false, DisplayMode[]? Displays = null, DateTimeOffset? InventoryAt = null, bool GameRecoveryReady = false, RgbWatch? Rgb = null, AiRuntime? Ai = null, bool PeripheralHealthReady=false,bool TargetGameUpdateReady=false,bool LinuxLightingCommands=false);
public record Heartbeat(Snapshot? Snapshot, string? AdminSession = null, bool PinProtection = false, bool StationTools = false,UsageSample? Usage=null,AudioEndpointReport? AudioStatus=null,bool RemoteCommands=false,string? RecordingDeclined=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? GameBuild=null);
public record AdminPinSet(string[] AgentIds, string Pin);
public record AdminPinAttempt(string Pin);
public record AdminPinSession(string Session);
public record AdminPinStatus(bool Configured, bool SessionValid);
public record AdminPinGrant(string Session, DateTimeOffset ExpiresAt);
public record Job(string Id, string Kind, DateTimeOffset Created, string State = "queued", string? Result = null, DateTimeOffset? Updated = null, string? Color = null, string? Progress = null, DiagnosticFinding[]? Findings = null, string? Origin = null, string? Actor = null, string? RestartConsent = null, string? RestartReason = null, string? GameMaintenanceWindowId = null, DateTimeOffset? GameDeliveredAt = null, GameRecoveryReview? GameReview = null,DateTimeOffset? GameUpdatePermitAt=null,string? OperatorNote=null,string? CancelledBy=null,BrowserChange[]? BrowserChanges=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool CancelRequested=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool ConfirmNvidiaBundle=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] MouseContinuation? MouseAfterGHub=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool ConfirmNvidiaAppTerms=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool WaitForDesktop=false);
public record MouseContinuation(string JobId,string Color){
    public static bool Authorized(Job job)=>job is {Kind:"update-ghub",Origin:"admin-api",Color:null,ConfirmNvidiaBundle:false,ConfirmNvidiaAppTerms:false,
        MouseAfterGHub:{} next}&&next.JobId!=job.Id&&Guid.TryParseExact(next.JobId,"N",out _)&&MaintenanceJobs.Valid("rgb-mouse",next.Color);
}
public record RgbTargets(string? Pc=null,string? Mouse=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]string? Dram=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]string? Keyboard=null);
public record PollResponse(Job? Job, ProcessLease? Inspection = null, bool? SnapshotStored = null, Job? ServiceJob = null, GuestState? Guest = null, AdminPinStatus? AdminPin = null, bool TransferPending = false,WebsitePolicy? WebsitePolicy=null,bool AudioStatusEnabled=false,bool DeviceUseEnabled=false,RgbTargets? DesiredRgb=null,RecordingOrder? Recording=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? CancelJobId=null,bool ZapretAllowed=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] NetworkBadges? NetworkBadges=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? RgbRefresh=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string[]? CabinetRelays=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] AltHints? AltHints=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? ClubGameDigest=null);
public record JobResult(string State, string Summary, DiagnosticFinding[]? Findings = null,string? OperatorNote=null);
public record LocalPeripheralReport(string Id,string Session,JobResult Result);
public record DiagnosticFinding(string Key,string State,[property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]string? Control=null);
public static class DiagnosticFindings {
    public static bool ValidNote(string kind,JobResult result)=>result.OperatorNote==null||kind=="device-test-local"&&result.State=="completed"&&result.OperatorNote is {Length:>0 and <=500} n&&!string.IsNullOrWhiteSpace(n)&&!n.Any(char.IsControl);
    public static string[] Keys(string kind)=>kind switch {
        "device-test-local"=>["keyboard-input","mouse-buttons","button-hold","wheel-up","wheel-down","pointer-movement","audio-left","audio-right"],
        "fix-boot-diagnose"=>["boot-bcd","boot-efi","boot-winre"],
        "fix-windows-diagnose"=>["filesystem","update-services","profile-markers","tpm","secure-boot","vbs","hvci"],
        "fix-windows-dism-check" or "fix-windows-dism-scan" or "fix-windows-dism-restore"=>["component-store"],
        "fix-windows-sfc-verify" or "fix-windows-sfc-repair"=>["system-files"],
        "fix-windows-chkdsk-read"=>["chkdsk"],
        _=>[]
    };
    public const string PeripheralIssue="Локальный тест периферии: оператор отметил замечания. Требуется проверка. Нажатия и аудио не сохранены.";
    public const string PeripheralNoIssue="Локальный тест периферии: оператор не отметил замечаний.";
    public static bool ValidControl(string category,string value)=>category switch{
        "keyboard-input"=>value.Length==1&&value[0] is >= 'A' and <= 'Z'||value is "Space" or "Escape" or "Tab" or "Enter" or "Back" or "LeftShift" or "RightShift" or "LeftCtrl" or "RightCtrl" or "Up" or "Down" or "Left" or "Right"||
            value.Length is 2 or 3&&value[0]=='F'&&int.TryParse(value.AsSpan(1),out var f)&&f is >=1 and <=12&&value=="F"+f,
        "mouse-buttons" or "button-hold"=>value is "mouse-left" or "mouse-right" or "mouse-middle" or "mouse-side1" or "mouse-side2",
        _=>false
    };
    public static bool Valid(string kind,DiagnosticFinding[]? data)=>data==null||data.Length<=Keys(kind).Length&&data.All(x=>x!=null&&Keys(kind).Contains(x.Key)&&(x.State is "ok" or "attention" or "unknown")&&(x.Control==null||kind=="device-test-local"&&x.State=="attention"&&ValidControl(x.Key,x.Control)))&&data.Select(x=>x.Key).Distinct(StringComparer.Ordinal).Count()==data.Length;
}
public record RegisterAgent(string Name, string Club="");
// A digest is reported only to match an existing, unmanaged installation to the
// club's manifest. The server publishes only short issue codes in AgentView.
public record NetworkProbe(string Zapret,string Warp);
public record NetworkIssues(string? Zapret,string? Warp);
public record AgentView(string Id, string Name, string Club, DateTimeOffset? LastSeen, Snapshot? Snapshot, Job[] Jobs, bool Online, bool ServiceOnline = false, DateTimeOffset? ServiceLastSeen = null, string? ServiceVersion = null, bool AutomationReady = false, bool FirmwareRestartReady = false, bool FixesReady = false, bool ApexNetworkReady = false, bool ZapretStageReady = false, bool WarpFallbackReady = false, bool AdminPinConfigured = false, bool AdminPinReady = false, bool StationToolsReady = false, bool WindowsHealthReady = false, bool WindowsServicingReady = false, bool StorageHealthReady = false, HealthSummary? Health = null, bool BootHealthReady = false, EquipmentSummary? Equipment = null, bool GameNetworkReady = false,bool BrowserRollbackReady=false,bool LauncherWorkflowReady=false,BrowserMode[]? BrowserModes=null,UpdaterObservation? Updater=null,RgbTargets? DesiredRgb=null,bool RemoteCommands=false,string? AutomationStatus=null,bool DesktopAppsReady=false,NetworkIssues? NetworkIssues=null,bool ZapretAllowed=false,string[]? PolicyBrowsers=null,bool PolicyRgbReady=false,NetworkBadges? NetworkBadges=null,bool ServerHost=false,bool LauncherOpenReady=false,string? AppsStatus=null,PeripheralLinkReport? PeripheralLinks=null);
public record ServiceHeartbeat(string? Version = null, string? JobId = null, string? Progress = null, bool AutomationReady = false, bool MaintenancePaused = false, bool FirmwareRestartReady = false, bool FixesReady = false, bool ApexNetworkReady = false, bool ZapretStageReady = false, bool WarpFallbackReady = false, bool WindowsHealthReady = false, bool WindowsServicingReady = false, bool StorageHealthReady = false, bool BootHealthReady = false, bool GameNetworkReady = false,bool BrowserRollbackReady=false,WebsitePolicyReport? WebsitePolicyReport=null,StationCompatibilityObservation? Compatibility=null,bool RestartConsentReady=false,bool LauncherWorkflowReady=false,BrowserMode[]? BrowserModes=null,UpdaterObservation? Updater=null,bool CombinedNetworkReady=false,bool ClubNetworkInstallers=false,bool ExtendedWebsiteRules=false,string? AutomationStatus=null,bool DesktopAppsReady=false,NetworkProbe? NetworkProbe=null,[property:System.Text.Json.Serialization.JsonIgnore]NetworkIssues? NetworkIssues=null,bool LauncherOpenReady=false,string? AppsStatus=null,
    string? AltCatalog=null,AltCheck[]? AltChecks=null);
public static class DeviceTests
{
    public const string AutoLaunchAgentVersion = "0.3.1";
    public static bool Supports(string? v)=>v==AutoLaunchAgentVersion||ReleaseVersion.ServiceCompatible(v);
    public static readonly string[] Names = ["Наушники", "Микрофон", "Клавиатура", "Мышь"];
    public static readonly string[] Urls = ["https://checkdevice.online/ru/audio/headphones/", "https://checkdevice.online/ru/mic/", "https://checkdevice.online/ru/keyboard/", "https://checkdevice.online/ru/mouse/"];
}

public record BatchJob(string[] AgentIds, string Kind, string? Color = null, bool ConfirmRestart = false, bool ConfirmInstallation = false, bool ConfirmNetwork = false, bool ConfirmServicing = false, bool UrgentRestart=false,string? RestartReason=null,bool SilentRestart=false,BrowserChange[]? BrowserChanges=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool ConfirmNvidiaBundle=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool ConfirmGHubBeforeMouse=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool ConfirmNvidiaAppTerms=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool WaitForDesktop=false){
    // For USB, reject even unrecognized arguments such as a caller-supplied device path.
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string,System.Text.Json.JsonElement>? Extra {get;init;}
}
public static class MaintenanceJobs {
    public static bool SupportsFullscreen(string? v) => ReleaseVersion.StableV1(v)||Version.TryParse(v,out var n) && n.Major==0 && n.Minor==9 && n.Build>=2;
    public static bool SupportsSoftwareRefresh(string? v) => ReleaseVersion.StableV1(v)||Version.TryParse(v,out var n) && n.Major==0 && (n.Minor==9 || n.Minor==8 || n.Minor==7 && n.Build>=9);
    public static bool SupportsRestart(string? v) => ReleaseVersion.StableV1(v)||Version.TryParse(v,out var n) && n.Major==0 && (n.Minor==9 || n.Minor==8 || n.Minor==7 && n.Build>=6);
    public static bool SupportsSteamUpdate(string? v) => ReleaseVersion.StableV1(v)||Version.TryParse(v,out var n) && n.Major==0 && (n.Minor==9 || n.Minor==8 && n.Build>=3);
    public static bool NeedsAutomation(string kind) => CentralAssets.KindValid(kind);
    static bool DesktopUpdate(string? kind,bool bundle,bool terms)=>kind switch{
        "update-ghub"=>!bundle&&!terms,
        "update-nvidia-app"=>!bundle,
        "update-nvidia-driver"=>!terms,
        _=>false
    };
    public static bool ConfirmedDesktopWait(BatchJob request)=>request is {
        WaitForDesktop:true,AgentIds:[var id],ConfirmInstallation:true,ConfirmRestart:false,
        ConfirmGHubBeforeMouse:false,ConfirmNetwork:false,ConfirmServicing:false,UrgentRestart:false,
        SilentRestart:false,RestartReason:null,BrowserChanges:null,Color:null,Extra:null or {Count:0}}
        &&Guid.TryParseExact(id,"N",out _)&&DesktopUpdate(request.Kind,request.ConfirmNvidiaBundle,request.ConfirmNvidiaAppTerms);
    public static bool AuthorizedDesktopWait(Job job)=>job is {
        WaitForDesktop:true,Origin:"admin-api",State:"queued" or "delivered",MouseAfterGHub:null,
        Color:null,BrowserChanges:null,RestartConsent:null,RestartReason:null,GameMaintenanceWindowId:null,
        GameDeliveredAt:null,GameReview:null,GameUpdatePermitAt:null}
        &&Guid.TryParseExact(job.Id,"N",out _)&&DesktopUpdate(job.Kind,job.ConfirmNvidiaBundle,job.ConfirmNvidiaAppTerms);
    public static bool ConfirmedNvidiaAppTerms(BatchJob request)=>request is {
        Kind:"update-nvidia-app",AgentIds:[var id],ConfirmInstallation:true,ConfirmNvidiaAppTerms:true,
        ConfirmNvidiaBundle:false,ConfirmGHubBeforeMouse:false,ConfirmRestart:false,ConfirmNetwork:false,
        ConfirmServicing:false,UrgentRestart:false,SilentRestart:false,RestartReason:null,BrowserChanges:null,
        Color:null,Extra:null or {Count:0}}&&Guid.TryParseExact(id,"N",out _);
    public static bool AuthorizedNvidiaAppTerms(Job job)=>job is {Kind:"update-nvidia-app",Origin:"admin-api",
        State:"queued" or "delivered",ConfirmNvidiaAppTerms:true,ConfirmNvidiaBundle:false,MouseAfterGHub:null,
        Color:null,BrowserChanges:null,RestartConsent:null,RestartReason:null,GameMaintenanceWindowId:null,
        GameDeliveredAt:null,GameReview:null,GameUpdatePermitAt:null}&&Guid.TryParseExact(job.Id,"N",out _);
    public static bool Restart(string? kind)=>kind is "restart-pc" or "restart-firmware";
    public const string KeyboardInstall="update-keyboard-install";
    public static bool KeyboardSupport(string? kind)=>kind is "update-keyboard-check" or "update-keyboard-cache" or KeyboardInstall;
    public static bool KeyboardLight(string? kind)=>kind is "rgb-keyboard" or "rgb-keyboard-persist" or "rgb-keyboard-restore";
    public static bool KeyboardLightOrigin(string? kind,string? origin)=>
        origin=="admin-api"&&KeyboardLight(kind)||origin=="telegram"&&kind=="rgb-keyboard-persist";
    public static bool KeyboardLightRequest(BatchJob request)=>KeyboardLight(request.Kind)&&Valid(request.Kind,request.Color)&&
        request.AgentIds is {Length:>0} ids&&ids.Length<=MaintenanceCommandCatalog.Find(request.Kind)!.MaxTargets&&
        ids.All(x=>Guid.TryParseExact(x,"N",out _))&&ids.Distinct(StringComparer.OrdinalIgnoreCase).Count()==ids.Length&&request is {
        WaitForDesktop:false,ConfirmServicing:false,ConfirmInstallation:false,ConfirmNetwork:false,ConfirmRestart:false,
        ConfirmNvidiaBundle:false,ConfirmNvidiaAppTerms:false,ConfirmGHubBeforeMouse:false,BrowserChanges:null,RestartReason:null,
        SilentRestart:false,UrgentRestart:false,Extra:null or {Count:0}};
    public static bool ConfirmedKeyboardSupport(BatchJob request)=>KeyboardSupport(request.Kind)&&
        request.ConfirmInstallation==(request.Kind==KeyboardInstall)&&request is {
        AgentIds.Length:1,ConfirmServicing:true,ConfirmNetwork:false,ConfirmRestart:false,
        ConfirmNvidiaBundle:false,ConfirmNvidiaAppTerms:false,ConfirmGHubBeforeMouse:false,Color:null,BrowserChanges:null,RestartReason:null,
        SilentRestart:false,UrgentRestart:false,Extra:null or {Count:0}};
    public static bool UsbReconnect(string? kind)=>kind is "usb-reconnect-headset" or "usb-reconnect-mouse" or "usb-reconnect-keyboard";
    public static bool ConfirmedUsbReconnect(BatchJob request)=>UsbReconnect(request.Kind)&&request is {
        AgentIds.Length:1,ConfirmServicing:true,ConfirmNvidiaBundle:false,ConfirmNvidiaAppTerms:false,ConfirmGHubBeforeMouse:false,Color:null,BrowserChanges:null,RestartReason:null,
        SilentRestart:false,UrgentRestart:false,Extra:null or {Count:0}};
    public static bool ZapretNetworkFix(string? kind)=>kind is "fix-apex-network" or "fix-apex-network-restart";
    public static bool WarpFix(string? kind)=>kind=="fix-apex-warp";
    public static bool StartsZapret(string? kind)=>kind is "fix-apex-network" or "fix-apex-network-restart" or "fix-apex-warp"||DesktopApps.Media(kind);
    public static bool NetworkStop(string? kind)=>kind is "network-stop-zapret" or "network-stop-warp" or "network-stop-both";
    public static bool NetworkFix(string? kind)=>ZapretNetworkFix(kind)||WarpFix(kind);
    public static bool PackageStage(string? kind)=>kind=="fix-network-stage-zapret";
    public static bool StorageHealth(string? kind)=>kind is "fix-storage-health" or "fix-windows-chkdsk-read";
    public static bool Servicing(string? kind)=>kind is "fix-windows-chkdsk-read" or "fix-windows-sfc-verify" or "fix-windows-dism-check" or "fix-windows-dism-scan" or "fix-windows-dism-restore" or "fix-windows-sfc-repair";
    public static bool BootHealth(string? kind)=>kind=="fix-boot-diagnose";
    public static bool WindowsHealth(string? kind)=>kind=="fix-windows-diagnose";
    public static bool GameNetwork(string? kind)=>kind=="fix-game-network-diagnose";
    public const string BrowserRollback="fix-browser-privacy-rollback";
    public const string Faceit="fix-faceit-ac";
    public const string PreparationRecheck="preparation-recheck";
    public static bool Fix(string? kind)=>kind==BrowserRollback||GameNetwork(kind)||BootHealth(kind)||StorageHealth(kind)||Servicing(kind)||WindowsHealth(kind)||NetworkFix(kind)||PackageStage(kind)||kind is "fix-browser-privacy" or "fix-apex-diagnose";
    public static bool Privileged(string kind) => kind==Faceit || UsbReconnect(kind) || NetworkStop(kind) || DesktopApps.Valid(kind) || kind==PreparationRecheck || Restart(kind) || Fix(kind) || kind.StartsWith("browser-", StringComparison.Ordinal) || kind.StartsWith("update-", StringComparison.Ordinal);
    public const string MsiBoard="rgb-msi-board",MsiRam="rgb-msi-dram",MsiBoth="rgb-msi-both";
    public static bool MsiColor(string? kind)=>kind is MsiBoard or MsiRam or MsiBoth;
    public static bool LightingSetup(string? kind)=>kind is "rgb-setup-ghub" or "rgb-setup-msi";
    public static bool SignalRgb(string? kind)=>kind is "rgb-signal-on" or "rgb-signal-off" or "rgb-signal-brightness";
    public static bool Valid(string? kind, string? color) => MaintenanceCommandCatalog.Valid(kind,color);
}

public static class ReleaseVersion {
    public static string Current => typeof(ReleaseVersion).Assembly.GetName().Version!.ToString(3);
    // Only the explicitly reviewed stable release is added; future versions require review.
    public static bool StableV1(string? v)=>v is "1.0.0" or "1.1.0" or "1.1.1" or "1.1.2" or "1.1.3" or "1.1.4" or "1.1.5" or "1.1.6" or "1.1.7" or "1.1.8" or "1.1.9" or "1.1.10" or "1.1.11" or "1.1.12" or "1.1.13" or "1.1.14" or "1.1.15" or "1.1.16" or "1.1.17" or "1.1.18" or "1.1.19" or "1.1.20" or "1.1.21" or "1.1.22" or "1.1.23" or "1.1.24" or "1.1.25" or "1.1.26" or "1.1.27" or "1.1.28" or "1.1.29" or "1.1.30" or "1.1.31" or "1.1.32" or "1.1.33" or "1.1.34" or "1.1.35" or "1.1.36" or "1.1.37" or "1.1.38" or "1.1.39" or "1.1.40" or "1.1.41" or "1.1.42" or "1.1.43";
    public static bool ServiceCompatible(string? v)=>StableV1(v)||v=="0.4.3"||(Version.TryParse(v,out var n)&&n.Major==0&&(n.Minor==5||n.Minor==6||n.Minor==7||n.Minor==8||n.Minor==9));
    // Package protocol 1 is independent of the runtime API capability whitelist.
    // Canonical 1.x.y releases use the same signed manifest contract; a new major
    // or manifest schema still requires an explicitly compatible updater.
    public static bool UpdateCompatible(string? v)=>
        v!=null&&System.Text.RegularExpressions.Regex.IsMatch(v,@"\A(?:1\.\d{1,5}\.\d{1,5}|0\.9\.\d{1,5})\z")&&
        Version.TryParse(v,out var n)&&n.ToString(3)==v&&(n.Major==1||n>=new Version(0,9,5));
}

public static class LauncherReview {
    public static bool Supports(string? v)=>ReleaseVersion.StableV1(v)||Version.TryParse(v,out var n)&&n.Major==0&&(n.Minor==9||n.Minor==8||n.Minor==7&&n.Build>=4);
    public static bool SupportsKind(string kind,string? v)=>kind.StartsWith("software-review-",StringComparison.Ordinal)?MaintenanceJobs.SupportsSteamUpdate(v):Supports(v);
    public static string? Url(string kind)=>kind switch {
        "software-review-msi"=>"https://www.msi.com/support/technical_details/MB_SW_MSI_Center",
        "software-review-warp"=>"https://developers.cloudflare.com/cloudflare-one/team-and-resources/devices/cloudflare-one-client/download/",
        "software-review-fixnet"=>"https://fixnet.gg/",
        "launcher-review-steam"=>"https://store.steampowered.com/about/",
        "launcher-review-epic"=>"https://www.epicgames.com/help/c-32735058/c-36403860/epic-games-launcher-a12304262",
        "launcher-review-riot"=>"https://support.riotgames.com/en-us/riot/client/riot-client-faq",
        "launcher-review-battlenet"=>"https://download.battle.net/en-us/desktop",
        "launcher-review-tlauncher"=>"https://tlauncher.org/en/news_26/",
        _=>null};
    public static bool Valid(string kind)=>Url(kind)!=null;
}

public record GameRecoveryRequest(bool Confirm,string? Action=null);
public record GameRecoveryGuide(string Name,string Url,string Steps);
public static class GameRecovery {
    public static string? UpdateGame(string? kind)=>kind switch{"game-update-pubg"=>"pubg","game-update-phasmophobia"=>"phasmophobia",_=>null};
    public static string? UpdateAppId(string? kind)=>UpdateGame(kind) switch{"pubg"=>"578080","phasmophobia"=>"739630",_=>null};
    public static GameRecoveryGuide? Guide(string kind)=>kind switch {
        "game-update-pubg"=>new("PUBG: BATTLEGROUNDS","https://help.steampowered.com/en/faqs/view/71AB-698D-57EB-178C","Откройте страницу именно PUBG: BATTLEGROUNDS в библиотеке Steam. Обновите игру штатной кнопкой; дождитесь окончания и проверьте запуск."),
        "game-update-phasmophobia"=>new("Phasmophobia","https://help.steampowered.com/en/faqs/view/71AB-698D-57EB-178C","Откройте страницу именно Phasmophobia в библиотеке Steam. Обновите игру штатной кнопкой; дождитесь окончания и проверьте запуск."),
        "game-recovery-roblox"=>new("Roblox","https://en.help.roblox.com/hc/en-us/articles/203312870-General-Desktop-Roblox-Issues","Закройте Roblox штатно. Проверьте обновление клиента и запуск; переустановка только вручную после согласования."),
        "game-recovery-pubg"=>new("PUBG","https://support.pubg.com/hc/en-us/articles/18408669229465-How-to-verify-the-integrity-of-game-files","Закройте игру. Steam → Библиотека → Свойства PUBG → Установленные файлы → Проверить целостность. После завершения проверьте запуск."),
        "game-recovery-fortnite"=>new("Fortnite","https://www.epicgames.com/help/c-32735058/c-36403860/a17813569?lang=en-US","Закройте игру. Epic Games Launcher → Библиотека → Fortnite → Управление → Проверить. Дождитесь окончания и проверьте запуск."),
        "game-recovery-phasmophobia"=>new("Phasmophobia","https://help.steampowered.com/en/faqs/view/0C48-FCBD-DA71-93EB","Закройте игру. Steam → Свойства Phasmophobia → Установленные файлы → Проверить целостность. Проверьте запуск и подключение."),
        "game-recovery-warzone"=>new("Warzone","https://support.activision.com/content/atvi/support/web/en/warzone-2/articles/warzone-2-pc-troubleshooting.html","Закройте игру. Убедитесь, что установлен пакет Warzone; запустите штатную проверку Steam или Scan and Repair Battle.net. FlaUI поддерживает только однозначную область Call of Duty/Warzone в Battle.net; финальное подтверждение ремонта вручную. Не отключайте защиту."),
        _=>null};
}

public record RgbProcess(string Key,string State);
public record OpenRgbDevice(string Name,string Vendor,int Type,int Leds,string Mode,string[] Zones,bool Direct,string? Target=null);
public record RgbSdkReport(string Key,string Version,string State,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]bool RuntimeMissing=false);
public record GHubLightingStatus(string State,DateTimeOffset At){
    public bool Valid(DateTimeOffset now)=>At<=now.AddMinutes(2)&&At>DateTimeOffset.UnixEpoch&&
        State is "waiting" or "ready" or "applied" or "not-running" or "unverified" or "hidden" or "unsupported" or "blocked" or "uncertain";
}
public record RgbWatch(DateTimeOffset At,RgbProcess[] Processes,OpenRgbDevice[]? OpenRgb=null,RgbRecoveryReport? Recovery=null,RgbSdkReport[]? Sdks=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    GHubLightingStatus? GhubSettings=null,bool SetupAvailable=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    PcLightingReport? PcLighting=null);
public static class RgbControllers {
    public static readonly string[] Keys=["ghub","msi","signalrgb","fury-ctrl","openrgb"];
    static bool ValidSdks(RgbSdkReport[]? rows)=>rows==null||rows.Length is 1 or 2&&rows.Any(r=>r?.Key=="ghub")&&
        rows.All(r=>r!=null&&(!r.RuntimeMissing||r.Key=="ghub")&&r.Key is "ghub" or "msi"&&r.Version is {Length:>0 and <=24}&&Version.TryParse(r.Version,out _)&&
            r.State is "installed" or "manual" or "cached" or "missing" or "damaged" or "setup-required" or "unavailable")&&
        rows.Select(x=>x.Key).Distinct().Count()==rows.Length;
    public static bool Valid(RgbWatch? watch,DateTimeOffset now)=>watch==null||OpenRgbMachine.Valid(watch.PcLighting)&&(watch.GhubSettings?.Valid(now)??true)&&ValidSdks(watch.Sdks)&&watch.At<=now.AddMinutes(2)&&watch.Processes is {Length:5}&&watch.Processes.All(p=>p!=null&&Keys.Contains(p.Key)&&p.State is ("observed" or "not-observed" or "unknown"))&&watch.Processes.Select(p=>p.Key).Distinct().Count()==5&&RgbRecoveryPolicy.Valid(watch.Recovery,now)&&(watch.OpenRgb==null||watch.OpenRgb.Length<=32&&watch.OpenRgb.All(d=>d!=null&&Safe(d.Name,160)&&Safe(d.Vendor,160)&&Safe(d.Mode,160)&&d.Leds is >=0 and <=4096&&d.Zones is {Length:<=64}&&d.Zones.All(z=>Safe(z,160))&&(d.Target==null||OpenRgbCommand.ValidTarget(d.Target)))&&watch.OpenRgb.Sum(d=>d.Name.Length+d.Vendor.Length+d.Mode.Length+d.Zones.Sum(z=>z.Length))<=24000);
    static bool Safe(string? s,int max)=>s!=null&&s.Length<=max&&!s.Any(char.IsControl);
}

public record SignalRgbRequest(string Mode,int? Brightness,bool Confirm);

public record OpenRgbRequest(string Target,string Color,bool Confirm);
public static class OpenRgbCommand {
    public const string Kind="rgb-openrgb-device";
    public static bool ValidTarget(string? s)=>s is {Length:64}&&s.All(Uri.IsHexDigit);
    public static bool ValidColor(string? s)=>s is {Length:7}&&s[0]=='#'&&s.Skip(1).All(Uri.IsHexDigit);
    public static bool Decode(string? value,out string target,out string color){
        target="";color="";if(value is not {Length:72}||value[64]!=':')return false;
        target=value[..64];color=value[65..];return ValidTarget(target)&&ValidColor(color);
    }
    public static bool Ready(RgbWatch? w,string? value,DateTimeOffset now){
        if(!Decode(value,out var key,out _)||w==null||w.At>now.AddMinutes(1)||now-w.At>TimeSpan.FromSeconds(90)||!RgbControllers.Valid(w,now)||w.OpenRgb==null||!w.Processes.All(p=>p.Key=="openrgb"?p.State=="observed":p.State=="not-observed"||p.Key=="ghub"&&w.PcLighting?.Mode=="openrgb"))return false;
        var matches=w.OpenRgb.Where(d=>d.Target==key).ToArray();return matches.Length==1&&matches[0].Direct&&matches[0].Leds>0&&
            (w.PcLighting==null||OpenRgbMachine.PcType(matches[0].Type));
    }
}

public record RgbRecoveryReport(string Controller,string State,int Attempts,DateTimeOffset At,bool Persistent=false);
public static class RgbRecoveryPolicy {
    public static bool Supported(string? key)=>key is "ghub" or "openrgb";
    public static bool Valid(RgbRecoveryReport? r,DateTimeOffset now)=>r==null||Supported(r.Controller)&&r.Attempts is >=0 and <=2&&r.At!=default&&r.At<=now.AddMinutes(2)&&r.State is ("armed" or "observed" or "waiting" or "blocked" or "started" or "failed" or "limit" or "changed");
    public static bool Clear(RgbWatch watch,string key)=>RgbControllers.Keys.All(k=>watch.Processes.Any(p=>p.Key==k&&p.State=="not-observed"));
    public static bool Due(DateTimeOffset? absent,DateTimeOffset now,DateTimeOffset next,int attempts)=>absent is {} a&&now-a>=TimeSpan.FromSeconds(90)&&now>=next&&attempts<2;
}

public record BrowserRollbackRequest(string BackupId,bool Confirm);

/// <summary>Отдельное свидетельство сотрудника, не автоматический результат лаунчера.</summary>
public record GameRecoveryReview(string Outcome,string Note,string Actor,DateTimeOffset At);
public record GameRecoveryReviewRequest(string Outcome,string Note,bool Confirm);
public static class GameRecoveryEvidence {
    public static bool NeedsReview(Job job)=>GameRecovery.Guide(job.Kind)!=null&&job.GameReview==null&&
        (job.GameDeliveredAt!=null||job.GameMaintenanceWindowId!=null&&job.State is ("delivered" or "completed" or "failed" or "expired"));
    public static bool CanReview(Job job)=>NeedsReview(job)&&job.State is ("completed" or "failed" or "declined" or "cancelled" or "expired");
    public static bool Valid(GameRecoveryReviewRequest? request)=>request!=null&&request.Confirm&&
        request.Outcome is ("verified-working" or "verified-failed" or "stopped-unverified")&&
        !string.IsNullOrWhiteSpace(request.Note)&&request.Note.Trim().Length<=500&&!request.Note.Any(char.IsControl);
    public static void SelfTest(){
        var now=DateTimeOffset.UtcNow;var j=new Job("fixture","game-recovery-pubg",now,GameMaintenanceWindowId:"window");
        if(NeedsReview(j)||CanReview(j)||CanReview(j with{State="cancelled"}))throw new InvalidOperationException("Queued recovery must not require review");
        j=j with{State="delivered",GameDeliveredAt=now};
        if(!NeedsReview(j)||CanReview(j)||!CanReview(j with{State="cancelled"}))throw new InvalidOperationException("Delivered recovery must await terminal state");
        j=j with{State="completed"};
        if(!CanReview(j)||!NeedsReview(j with{State="expired"})||NeedsReview(j with{GameReview=new("verified-working","checked","fixture",now)})||
            !Valid(new("stopped-unverified","Проверка остановлена",true))||Valid(new("verified-working"," ",true))||Valid(new("verified-working","checked",false))||Valid(new("unknown","checked",true)))
            throw new InvalidOperationException("Recovery review evidence policy failed");
    }
}
