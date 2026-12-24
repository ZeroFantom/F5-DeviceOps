using CommandId = F5.Shared.DeviceOpsDefaults.Commands;

namespace F5.Shared;

/// <summary>Явный каталог MaintenanceJobs; метаданные не предоставляют разрешения на исполнение.</summary>
public static class MaintenanceCommandCatalog
{
    /// <summary>Условия доставки команды, тип аргумента, исполнитель, ограничение числа станций и срок ожидания.</summary>
    public sealed record Descriptor(
        string Kind,
        string Executor,
        string Argument,
        string Route,
        int MaxTargets,
        int QueueMinutes,
        string Confirmation,
        bool Legacy = false);

    /// <summary>Описывает операцию интерактивного агента, сохраняя проверку полномочий за вызывающей стороной.</summary>
    static Descriptor Agent(string kind, string argument = "none", int targets = 100, int minutes = 30,
        string route = "batch", bool legacy = false) =>
        new(kind, "agent", argument, route, targets, minutes, "host-policy", legacy);

    /// <summary>Описывает операцию службы Windows с выбранным требованием к подтверждению.</summary>
    static Descriptor Service(string kind, string confirmation = "host-policy", int targets = 100, int minutes = 30,
        string route = "batch", string argument = "none", bool legacy = false) =>
        new(kind, "service", argument, route, targets, minutes, confirmation, legacy);
    static readonly Descriptor[] Entries = [
        Agent(CommandId.Inventory, legacy: true),
        Agent(CommandId.DeviceTest, legacy: true),
        Agent(CommandId.DeviceTestLocal, targets: 1),
        Agent(BrowserAutomation.Verify, minutes: 2),
        Agent(BrowserAutomation.YouTube, minutes: 2),
        Agent(BrowserAutomation.Steam, minutes: 2),
        Agent(BrowserAutomation.Discord, minutes: 2),
        Agent(CommandId.AgentFullscreen, minutes: 2),
        Agent(CommandId.RgbPc, "rgb"),
        Agent(OpenRgbMachine.Command, "rgb"),
        Agent(OpenRgbMachine.Board, "rgb"),
        Agent(CommandId.RgbMouse, "rgb"),
        Agent(OpenRgbMachine.Ram, "rgb"),
        Agent(OpenRgbMachine.Both, "rgb"),
        Agent(MaintenanceJobs.MsiBoard, "rgb"),
        Agent(MaintenanceJobs.MsiRam, "rgb"),
        Agent(MaintenanceJobs.MsiBoth, "rgb"),
        Agent(CommandId.RgbSetupGhub, targets: 1, minutes: 3),
        Agent(CommandId.RgbSetupMsi, targets: 1, minutes: 3),
        Agent(CommandId.RgbKeyboard, "rgb", 1, 2),
        Agent(CommandId.RgbKeyboardPersist, "rgb", minutes: 2),
        Agent(CommandId.RgbKeyboardRestore, targets: 1, minutes: 2),
        Agent(CommandId.RgbSignalOn, targets: 1, route: "signal-rgb"),
        Agent(CommandId.RgbSignalOff, targets: 1, route: "signal-rgb"),
        Agent(CommandId.RgbSignalBrightness, "brightness", targets: 1, route: "signal-rgb"),
        Service(CommandId.RestartPc, "restart", minutes: 2),
        Service(CommandId.RestartFirmware, "restart", targets: 1, minutes: 2),
        Service(CommandId.UsbReconnectHeadset, "servicing", 1, 2),
        Service(CommandId.UsbReconnectMouse, "servicing", 1, 2),
        Service(CommandId.UsbReconnectKeyboard, "servicing", 1, 2),
        Service(CommandId.UpdateKeyboardCheck, "servicing", 1, 2),
        Service(CommandId.UpdateKeyboardCache, "servicing", 1, 2),
        Service(MaintenanceJobs.KeyboardInstall, "installation", 1, 2),
        Service(CommandId.FixBootDiagnose),
        Service(CommandId.FixStorageHealth),
        Service(CommandId.FixWindowsDiagnose),
        Service(CommandId.FixWindowsChkdskRead, "servicing", 1, 2),
        Service(CommandId.FixWindowsSfcVerify, "servicing", 1, 2),
        Service(CommandId.FixWindowsDismCheck, "servicing", 1, 2),
        Service(CommandId.FixWindowsDismScan, "servicing", 1, 2),
        Service(CommandId.FixWindowsDismRestore, "servicing", 1, 2),
        Service(CommandId.FixWindowsSfcRepair, "servicing", 1, 2),
        Service(CommandId.NetworkStopZapret, "network", minutes: 2),
        Service(CommandId.NetworkStopWarp, "network", minutes: 2),
        Service(CommandId.NetworkStopBoth, "network", minutes: 2),
        Service(CommandId.FixApexWarp, "network"),
        Service(CommandId.FixNetworkStageZapret, "installation"),
        Service(CommandId.FixApexNetwork, "network"),
        Service(CommandId.FixApexNetworkRestart, "network"),
        Service(CommandId.FixBrowserPrivacy),
        Service(CommandId.FixApexDiagnose),
        Service(CommandId.FixGameNetworkDiagnose),
        Service(CommandId.FixBrowserPrivacyRollback, "host-policy", 1, 2, "browser-privacy/rollback", "guid"),
        Service(CommandId.PreparationRecheck, targets: 1, route: CommandId.PreparationRecheck),
        Service(BrowserModes.OverrideCommand),
        Service(CommandId.BrowserNormal, legacy: true),
        Service(CommandId.BrowserPrivate, legacy: true),
        Service(CommandId.BrowserNoPrivate, legacy: true),
        Service(CommandId.UpdateGhub),
        Service(CommandId.UpdateNvidiaApp),
        Service(CommandId.UpdateNvidiaDriver),
        Service(CommandId.UpdateNvidiaCheck),
        Service(CommandId.UpdateSoftwareScan),
        Service(MaintenanceJobs.Faceit, "installation", 1, minutes: 3),
        Service(RgbSdkProvisioning.Command, "installation", 1),
        Service(CommandId.UpdateSteam, "installation", 1, legacy: true),
        ..DesktopApps.Kinds.Select(k =>
            Service(k, DesktopApps.Network(k) ? "network" : DesktopApps.Upgrade(k) ? "installation" : "host-policy", 1, 2)),
        ..LauncherWorkflow.Products.Select(x => Service("update-launcher-" + x.Key, "installation", 1)),
        ..BrowserModes.Browsers.Select(x => x.Key).Append("all").SelectMany(x =>
            new[] { Service("browser-" + x + "-force"), Service("browser-" + x + "-normal") })
    ];
    static readonly Dictionary<string, Descriptor> ByKind = Entries.ToDictionary(x => x.Kind, StringComparer.Ordinal);

    /// <summary>Ищет команду по точному идентификатору без подстановки варианта по умолчанию.</summary>
    public static Descriptor? Find(string? kind) => kind == null ? null : ByKind.GetValueOrDefault(kind);

    /// <summary>Возвращает копию каталога, которую можно фильтровать без изменения исходного массива.</summary>
    public static Descriptor[] List() => Entries.ToArray();

    /// <summary>Проверяет аргумент по типу из каталога, включая наличие или отсутствие значения.</summary>
    public static bool Valid(string? kind, string? argument) => Find(kind)?.Argument switch
    {
        "none" => argument == null,
        "guid" => Guid.TryParseExact(argument, "N", out _),
        "rgb" => argument is { Length: 7 } && argument[0] == '#' && argument.Skip(1).All(Uri.IsHexDigit),
        "brightness" => int.TryParse(argument, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var brightness) && brightness is >= 0 and <= 100,
        _ => false
    };
}
