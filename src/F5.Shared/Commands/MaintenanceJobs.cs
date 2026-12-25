using CommandId = F5.Shared.DeviceOpsDefaults.Commands;

namespace F5.Shared;

/// <summary>Проверки совместимости версий, требуемых прав, подтверждений и категорий команд обслуживания.</summary>
public static class MaintenanceJobs
{
    /// <summary>Проверяет возможность переключить полноэкранный режим окна этой версии агента.</summary>
    public static bool SupportsFullscreen(string? v) => ReleaseVersion.StableV1(v) ||
        Version.TryParse(v, out var n) && n.Major == 0 && n.Minor == 9 && n.Build >= 2;

    /// <summary>Проверяет, поддерживает ли клиент обновление сведений об установленном ПО.</summary>
    public static bool SupportsSoftwareRefresh(string? v) => ReleaseVersion.StableV1(v) ||
        Version.TryParse(v, out var n) && n.Major == 0 && (n.Minor == 9 || n.Minor == 8 || n.Minor == 7 && n.Build >= 9);

    /// <summary>Сверяет версию станции с поддерживаемыми версиями протокола перезагрузки.</summary>
    public static bool SupportsRestart(string? v) => ReleaseVersion.StableV1(v) ||
        Version.TryParse(v, out var n) && n.Major == 0 && (n.Minor == 9 || n.Minor == 8 || n.Minor == 7 && n.Build >= 6);

    /// <summary>Проверяет совместимость клиента с командой обновления Steam.</summary>
    public static bool SupportsSteamUpdate(string? v) => ReleaseVersion.StableV1(v) ||
        Version.TryParse(v, out var n) && n.Major == 0 && (n.Minor == 9 || n.Minor == 8 && n.Build >= 3);

    /// <summary>Определяет, требуется ли механизм автоматизации установщика для выбранного пакета.</summary>
    public static bool NeedsAutomation(string kind) => CentralAssets.KindValid(kind);

    /// <summary>Сверяет вид обновления рабочего стола и совместимость дополнительных согласий G HUB и NVIDIA.</summary>
    static bool DesktopUpdate(string? kind, bool bundle, bool terms) => kind switch
    {
        CommandId.UpdateGhub => !bundle && !terms,
        CommandId.UpdateNvidiaApp => !bundle,
        CommandId.UpdateNvidiaDriver => !terms,
        _ => false
    };

    /// <summary>Проверяет область явного согласия, исключая пустые, повторяющиеся и неверные идентификаторы.</summary>
    static bool UniqueTargets(BatchJob request) =>
        request.AgentIds is { Length: > 0 } ids && MaintenanceCommandCatalog.Find(request.Kind) is { } command &&
        ids.Length <= command.MaxTargets && ids.All(id => Guid.TryParseExact(id, "N", out _)) &&
        ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() == ids.Length;

    /// <summary>Проверяет явное согласие на отложенное обновление выбранных станций без посторонних параметров.</summary>
    public static bool ConfirmedDesktopWait(BatchJob request) =>
        request is { WaitForDesktop: true, ConfirmInstallation: true, ConfirmRestart: false,
        ConfirmGHubBeforeMouse: false, ConfirmNetwork: false, ConfirmServicing: false, UrgentRestart: false,
        SilentRestart: false, RestartReason: null, BrowserChanges: null, Color: null, Extra: null or { Count: 0 } } &&
        UniqueTargets(request) &&
        DesktopUpdate(request.Kind, request.ConfirmNvidiaBundle, request.ConfirmNvidiaAppTerms);

    /// <summary>Повторно проверяет происхождение и состояние задания перед ожиданием свободного рабочего стола.</summary>
    public static bool AuthorizedDesktopWait(Job job) =>
        job is { WaitForDesktop: true, Origin: F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin, State: "queued" or "delivered", MouseAfterGHub: null,
        Color: null, BrowserChanges: null, RestartConsent: null, RestartReason: null, GameMaintenanceWindowId: null,
        GameDeliveredAt: null, GameReview: null, GameUpdatePermitAt: null } && Guid.TryParseExact(job.Id, "N", out _) &&
        DesktopUpdate(job.Kind, job.ConfirmNvidiaBundle, job.ConfirmNvidiaAppTerms);

    /// <summary>Требует отдельного подтверждения условий NVIDIA App в заявке на установку на выбранных ПК.</summary>
    public static bool ConfirmedNvidiaAppTerms(BatchJob request) =>
        request is { Kind: CommandId.UpdateNvidiaApp, ConfirmInstallation: true,
        ConfirmNvidiaAppTerms: true, ConfirmNvidiaBundle: false, ConfirmGHubBeforeMouse: false, ConfirmRestart: false,
        ConfirmNetwork: false, ConfirmServicing: false, UrgentRestart: false, SilentRestart: false, RestartReason: null,
        BrowserChanges: null, Color: null, Extra: null or { Count: 0 } } && UniqueTargets(request);

    /// <summary>Проверяет право применить подтверждение условий NVIDIA App к конкретному доставленному заданию.</summary>
    public static bool AuthorizedNvidiaAppTerms(Job job) =>
        job is { Kind: CommandId.UpdateNvidiaApp, Origin: F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin, State: "queued" or "delivered",
        ConfirmNvidiaAppTerms: true, ConfirmNvidiaBundle: false, MouseAfterGHub: null, Color: null, BrowserChanges: null,
        RestartConsent: null, RestartReason: null, GameMaintenanceWindowId: null, GameDeliveredAt: null, GameReview: null,
        GameUpdatePermitAt: null } && Guid.TryParseExact(job.Id, "N", out _);

    /// <summary>Распознаёт обычную перезагрузку и переход в настройки прошивки.</summary>
    public static bool Restart(string? kind) => kind is CommandId.RestartPc or CommandId.RestartFirmware;
    /// <summary>Установка подготовленного пакета ПО клавиатуры с подтверждением оператора.</summary>
    public const string KeyboardInstall = CommandId.UpdateKeyboardInstall;

    /// <summary>Объединяет проверку, кеширование и установку ПО для клавиатуры.</summary>
    public static bool KeyboardSupport(string? kind) =>
        kind is CommandId.UpdateKeyboardCheck or CommandId.UpdateKeyboardCache or KeyboardInstall;

    /// <summary>Распознаёт временную смену цвета, сохранение и восстановление подсветки клавиатуры.</summary>
    public static bool KeyboardLight(string? kind) =>
        kind is CommandId.RgbKeyboard or CommandId.RgbKeyboardPersist or CommandId.RgbKeyboardRestore;

    /// <summary>Ограничивает допустимые источники команд клавиатуры. Telegram может только сохранить цвет.</summary>
    public static bool KeyboardLightOrigin(string? kind, string? origin) => origin == F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin && KeyboardLight(kind) ||
        origin == "telegram" && kind == CommandId.RgbKeyboardPersist;

    /// <summary>Сверяет цвет, количество уникальных станций и отсутствие посторонних параметров в запросе подсветки.</summary>
    public static bool KeyboardLightRequest(BatchJob request) =>
        KeyboardLight(request.Kind) && Valid(request.Kind, request.Color) && UniqueTargets(request) &&
        request is { WaitForDesktop: false, ConfirmServicing: false, ConfirmInstallation: false, ConfirmNetwork: false,
        ConfirmRestart: false, ConfirmNvidiaBundle: false, ConfirmNvidiaAppTerms: false, ConfirmGHubBeforeMouse: false,
        BrowserChanges: null, RestartReason: null, SilentRestart: false, UrgentRestart: false, Extra: null or { Count: 0 } };

    /// <summary>Проверяет обязательные подтверждения и состав параметров для обслуживания клавиатуры.</summary>
    public static bool ConfirmedKeyboardSupport(BatchJob request) =>
        KeyboardSupport(request.Kind) && request.ConfirmInstallation == (request.Kind == KeyboardInstall) &&
        UniqueTargets(request) && request is { ConfirmServicing: true, ConfirmNetwork: false, ConfirmRestart: false,
        ConfirmNvidiaBundle: false, ConfirmNvidiaAppTerms: false, ConfirmGHubBeforeMouse: false, Color: null,
        BrowserChanges: null, RestartReason: null, SilentRestart: false, UrgentRestart: false, Extra: null or { Count: 0 } };

    /// <summary>Распознаёт команды переподключения поддерживаемых типов USB-периферии.</summary>
    public static bool UsbReconnect(string? kind) =>
        kind is CommandId.UsbReconnectHeadset or CommandId.UsbReconnectMouse or CommandId.UsbReconnectKeyboard;

    /// <summary>Проверяет разрешение на обслуживание выбранных ПК и отклоняет дополнительные аргументы переподключения.</summary>
    public static bool ConfirmedUsbReconnect(BatchJob request) =>
        UsbReconnect(request.Kind) &&
        UniqueTargets(request) && request is { ConfirmServicing: true, ConfirmNvidiaBundle: false, ConfirmNvidiaAppTerms: false,
        ConfirmGHubBeforeMouse: false, Color: null, BrowserChanges: null, RestartReason: null, SilentRestart: false,
        UrgentRestart: false, Extra: null or { Count: 0 } };

    /// <summary>Выделяет общий запуск и перезапуск сетевого профиля Zapret.</summary>
    public static bool ZapretNetworkFix(string? kind) => kind is CommandId.FixApexNetwork or CommandId.FixApexNetworkRestart;

    /// <summary>Определяет комбинированную операцию запуска Zapret с последующим подключением WARP.</summary>
    public static bool WarpFix(string? kind) => kind == CommandId.FixApexWarp;

    /// <summary>Определяет команды, требующие проверки разрешения на запуск Zapret, включая вызовы из приложений.</summary>
    public static bool StartsZapret(string? kind) =>
        kind is CommandId.FixApexNetwork or CommandId.FixApexNetworkRestart or CommandId.FixApexWarp || DesktopApps.Media(kind);

    /// <summary>Распознаёт остановку Zapret, WARP или обоих подключений.</summary>
    public static bool NetworkStop(string? kind) =>
        kind is CommandId.NetworkStopZapret or CommandId.NetworkStopWarp or CommandId.NetworkStopBoth;

    /// <summary>Объединяет запуск сетевого профиля и вариант с подключением WARP.</summary>
    public static bool NetworkFix(string? kind) => ZapretNetworkFix(kind) || WarpFix(kind);

    /// <summary>Выделяет подготовку пакета Zapret без запуска профиля.</summary>
    public static bool PackageStage(string? kind) => kind == CommandId.FixNetworkStageZapret;

    /// <summary>Выделяет проверку накопителей и диагностику файловой системы в режиме чтения.</summary>
    public static bool StorageHealth(string? kind) => kind is CommandId.FixStorageHealth or CommandId.FixWindowsChkdskRead;

    /// <summary>Распознаёт операции проверки и восстановления компонентов Windows.</summary>
    public static bool Servicing(string? kind) =>
        kind is CommandId.FixWindowsChkdskRead or CommandId.FixWindowsSfcVerify or CommandId.FixWindowsDismCheck or
        CommandId.FixWindowsDismScan or CommandId.FixWindowsDismRestore or CommandId.FixWindowsSfcRepair;

    /// <summary>Выделяет диагностику загрузки Windows.</summary>
    public static bool BootHealth(string? kind) => kind == CommandId.FixBootDiagnose;

    /// <summary>Определяет запрос общей диагностики состояния Windows.</summary>
    public static bool WindowsHealth(string? kind) => kind == CommandId.FixWindowsDiagnose;

    /// <summary>Выделяет диагностику игровой сети и доступности сервисов.</summary>
    public static bool GameNetwork(string? kind) => kind == CommandId.FixGameNetworkDiagnose;
    /// <summary>Восстановление настроек браузеров из выбранной резервной копии.</summary>
    public const string BrowserRollback = CommandId.FixBrowserPrivacyRollback;
    /// <summary>Восстановление клиента FACEIT Anti-Cheat.</summary>
    public const string Faceit = CommandId.FixFaceitAc;
    /// <summary>Повторное получение отчёта о готовности станции.</summary>
    public const string PreparationRecheck = CommandId.PreparationRecheck;

    /// <summary>Определяет, применяется ли к операции общий порядок диагностики и исправления неисправностей.</summary>
    public static bool Fix(string? kind) => kind == BrowserRollback || GameNetwork(kind) || BootHealth(kind) ||
        StorageHealth(kind) || Servicing(kind) || WindowsHealth(kind) || NetworkFix(kind) || PackageStage(kind) ||
        kind is CommandId.FixBrowserPrivacy or CommandId.FixApexDiagnose;

    /// <summary>Определяет, должна ли команда обрабатываться службой с системными полномочиями.</summary>
    public static bool Privileged(string kind) => kind == Faceit || UsbReconnect(kind) || NetworkStop(kind) ||
        DesktopApps.Valid(kind) || ManagedApplications.Close(kind) != null || kind == PreparationRecheck || Restart(kind) || Fix(kind) ||
        kind.StartsWith("browser-", StringComparison.Ordinal) || kind.StartsWith("update-", StringComparison.Ordinal);
    /// <summary>Команда изменения цвета подсветки системной платы.</summary>
    public const string MsiBoard = CommandId.RgbMsiBoard;
    /// <summary>Команда изменения цвета подсветки модулей памяти.</summary>
    public const string MsiRam = CommandId.RgbMsiDram;
    /// <summary>Команда одновременного изменения цвета платы и памяти.</summary>
    public const string MsiBoth = CommandId.RgbMsiBoth;

    /// <summary>Выделяет команды подсветки системной платы, памяти или обеих зон сразу.</summary>
    public static bool MsiColor(string? kind) => kind is MsiBoard or MsiRam or MsiBoth;

    /// <summary>Распознаёт подготовку штатных приложений для управления подсветкой.</summary>
    public static bool LightingSetup(string? kind) => kind is CommandId.RgbSetupGhub or CommandId.RgbSetupMsi;

    /// <summary>Определяет включение, выключение или настройку яркости SignalRGB.</summary>
    public static bool SignalRgb(string? kind) =>
        kind is CommandId.RgbSignalOn or CommandId.RgbSignalOff or CommandId.RgbSignalBrightness;

    /// <summary>Проверяет совместимость переданного аргумента с типом команды по общему каталогу.</summary>
    public static bool Valid(string? kind, string? color) => MaintenanceCommandCatalog.Valid(kind, color);
}
