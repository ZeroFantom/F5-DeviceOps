namespace F5.Shared;

public static partial class DeviceOpsDefaults
{
    /// <summary>Имена команд на проводе. Добавление имени не даёт разрешения на запуск.</summary>
    public static class Commands
    {
        public const string AgentFullscreen = "agent-fullscreen";
        public const string AppDiscord = "app-discord";
        public const string AppOpenGta6 = "app-open-gta6";
        public const string AppOpenGta6Plus = "app-open-gta6-plus";
        public const string AppOpenVodka = "app-open-vodka";
        public const string AppStopMedia = "app-stop-media";
        public const string AppYoutube = "app-youtube";
        public const string BrowserNoPrivate = "browser-no-private";
        public const string BrowserNormal = "browser-normal";
        public const string BrowserOverrides = "browser-overrides";
        public const string BrowserPrivate = "browser-private";
        public const string ChromeCheck = "chrome-check";
        public const string ChromeCheckDiscord = "chrome-check-discord";
        public const string ChromeCheckSteam = "chrome-check-steam";
        public const string ChromeCheckYoutube = "chrome-check-youtube";
        public const string DeviceTest = "device-test";
        public const string DeviceTestLocal = "device-test-local";
        public const string FixApexDiagnose = "fix-apex-diagnose";
        public const string FixApexNetwork = "fix-apex-network";
        public const string FixApexNetworkRestart = "fix-apex-network-restart";
        public const string FixApexWarp = "fix-apex-warp";
        public const string FixBootDiagnose = "fix-boot-diagnose";
        public const string FixBrowserPrivacy = "fix-browser-privacy";
        public const string FixBrowserPrivacyRollback = "fix-browser-privacy-rollback";
        public const string FixFaceitAc = "fix-faceit-ac";
        public const string FixGameNetworkDiagnose = "fix-game-network-diagnose";
        public const string FixNetworkStageZapret = "fix-network-stage-zapret";
        public const string FixStorageHealth = "fix-storage-health";
        public const string FixWindowsChkdskRead = "fix-windows-chkdsk-read";
        public const string FixWindowsDiagnose = "fix-windows-diagnose";
        public const string FixWindowsDismCheck = "fix-windows-dism-check";
        public const string FixWindowsDismRestore = "fix-windows-dism-restore";
        public const string FixWindowsDismScan = "fix-windows-dism-scan";
        public const string FixWindowsSfcRepair = "fix-windows-sfc-repair";
        public const string FixWindowsSfcVerify = "fix-windows-sfc-verify";
        public const string Inventory = "inventory";
        public const string NetworkStopBoth = "network-stop-both";
        public const string NetworkStopWarp = "network-stop-warp";
        public const string NetworkStopZapret = "network-stop-zapret";
        public const string PreparationRecheck = "preparation-recheck";
        public const string RestartFirmware = "restart-firmware";
        public const string RestartPc = "restart-pc";
        public const string RgbKeyboard = "rgb-keyboard";
        public const string RgbKeyboardPersist = "rgb-keyboard-persist";
        public const string RgbKeyboardRestore = "rgb-keyboard-restore";
        public const string RgbMouse = "rgb-mouse";
        public const string RgbMsiBoard = "rgb-msi-board";
        public const string RgbMsiBoth = "rgb-msi-both";
        public const string RgbMsiDram = "rgb-msi-dram";
        public const string RgbOpenrgbBoard = "rgb-openrgb-board";
        public const string RgbOpenrgbBoth = "rgb-openrgb-both";
        public const string RgbOpenrgbDram = "rgb-openrgb-dram";
        public const string RgbOpenrgbPc = "rgb-openrgb-pc";
        public const string RgbPc = "rgb-pc";
        public const string RgbSetupGhub = "rgb-setup-ghub";
        public const string RgbSetupMsi = "rgb-setup-msi";
        public const string RgbSignalBrightness = "rgb-signal-brightness";
        public const string RgbSignalOff = "rgb-signal-off";
        public const string RgbSignalOn = "rgb-signal-on";
        public const string UpdateGhub = "update-ghub";
        public const string UpdateKeyboardCache = "update-keyboard-cache";
        public const string UpdateKeyboardCheck = "update-keyboard-check";
        public const string UpdateKeyboardInstall = "update-keyboard-install";
        public const string UpdateNvidiaApp = "update-nvidia-app";
        public const string UpdateNvidiaCheck = "update-nvidia-check";
        public const string UpdateNvidiaDriver = "update-nvidia-driver";
        public const string UpdateRgbSdk = "update-rgb-sdk";
        public const string UpdateSoftwareScan = "update-software-scan";
        public const string UpdateSteam = "update-steam";
        public const string UsbReconnectHeadset = "usb-reconnect-headset";
        public const string UsbReconnectKeyboard = "usb-reconnect-keyboard";
        public const string UsbReconnectMouse = "usb-reconnect-mouse";
    }

    /// <summary>Общие имена артефактов установки, службы и блокировки операций.</summary>
    public static class Station
    {
        public const string OperationLock = "operation.lock";
        public const string ServiceName = "F5DeviceOpsService";
        public const string ServiceHealth = "service-health.json";
        public const string AgentExecutable = "F5.Agent.exe";
        public const string ServiceExecutable = "F5.Service.exe";
        public const string UpdaterExecutable = "F5.Updater.exe";
    }
}
