namespace F5.Shared;

public static partial class DeviceOpsDefaults
{
    /// <summary>Имена команд на проводе. Добавление имени не даёт разрешения на запуск.</summary>
    public static class Commands
    {
        /// <summary>Открыть главное окно агента во весь экран.</summary>
        public const string AgentFullscreen = "agent-fullscreen";
        /// <summary>Подготовить сетевой профиль для Discord и открыть клиент.</summary>
        public const string AppDiscord = "app-discord";
        /// <summary>Открыть пользовательский клиент Logitech G HUB.</summary>
        public const string AppOpenGhub = "app-open-ghub";
        /// <summary>Открыть пользовательский клиент MSI Center.</summary>
        public const string AppOpenMsi = "app-open-msi";
        /// <summary>Открыть пользовательский клиент NVIDIA App.</summary>
        public const string AppOpenNvidiaApp = "app-open-nvidia-app";
        /// <summary>Проверить компоненты игры и состояние хоста без запуска.</summary>
        public const string AppCheckGta6 = "app-check-gta6";
        /// <summary>Проверить завершение игры и доступность блокировки без изменения слотов.</summary>
        public const string AppCheckGtaSession = "app-check-gta-session";
        /// <summary>Проверить состояние установки приложений.</summary>
        public const string AppCheckInstallation = "app-check-installation";
        /// <summary>Прочитать состояние сетевого профиля F5.</summary>
        public const string AppCheckProfile = "app-check-profile";
        /// <summary>Проверить доступ к starter в контексте гостя.</summary>
        public const string AppCheckTlauncher = "app-check-tlauncher";
        /// <summary>Восстановить пускатель TLauncher без запуска установщика.</summary>
        public const string AppRepairTlauncher = "app-refresh-tlauncher-repair";
        /// <summary>Разрешить автообновление пускателя TLauncher перед запуском.</summary>
        public const string AppTlauncherAutoOn = "app-refresh-tlauncher-auto-on";
        /// <summary>Отключить автообновление пускателя TLauncher перед запуском.</summary>
        public const string AppTlauncherAutoOff = "app-refresh-tlauncher-auto-off";
        /// <summary>Закрыть пользовательский клиент Logitech G HUB.</summary>
        public const string AppCloseGhub = "app-close-ghub";
        /// <summary>Закрыть пользовательский клиент MSI Center.</summary>
        public const string AppCloseMsi = "app-close-msi";
        /// <summary>Закрыть пользовательский клиент NVIDIA App.</summary>
        public const string AppCloseNvidiaApp = "app-close-nvidia-app";
        /// <summary>Закрыть пользовательский клиент Discord.</summary>
        public const string AppCloseDiscord = "app-close-discord";
        /// <summary>Однократно запросить Counter-Strike 2 из каталога LANGAME на активном рабочем столе.</summary>
        public const string AppLangameCs2 = "app-langame-cs2";
        /// <summary>Проверить и при необходимости восстановить Roblox Player перед запуском.</summary>
        public const string AppOpenRoblox = "app-open-roblox";
        /// <summary>Запустить GTA 6 в обычном режиме.</summary>
        public const string AppOpenGta6 = "app-open-gta6";
        /// <summary>Открыть расширенный запуск GTA 6 с гостевым профилем.</summary>
        public const string AppOpenGta6Plus = "app-open-gta6-plus";
        /// <summary>Открыть лаунчер VODKA отдельно от игры.</summary>
        public const string AppOpenVodka = "app-open-vodka";
        /// <summary>Остановить только медиапрофиль Zapret, запущенный через F5 на этой станции.</summary>
        public const string AppStopMedia = "app-stop-media";
        /// <summary>Подготовить сетевой профиль для YouTube и открыть сайт.</summary>
        public const string AppYoutube = "app-youtube";
        /// <summary>Запретить приватные окна общей политикой для браузеров прежних версий агента.</summary>
        public const string BrowserNoPrivate = "browser-no-private";
        /// <summary>Вернуть обычный режим браузеров через прежнюю общую политику.</summary>
        public const string BrowserNormal = "browser-normal";
        /// <summary>Применить отдельные настройки приватности для выбранных браузеров.</summary>
        public const string BrowserOverrides = "browser-overrides";
        /// <summary>Включить обязательный приватный режим через прежнюю общую политику.</summary>
        public const string BrowserPrivate = "browser-private";
        /// <summary>Проверить готовность Chrome и ChromeDriver к автоматизации.</summary>
        public const string ChromeCheck = "chrome-check";
        /// <summary>Проверить доступность веб-клиента Discord в Chrome.</summary>
        public const string ChromeCheckDiscord = "chrome-check-discord";
        /// <summary>Проверить доступность сайта Steam в Chrome.</summary>
        public const string ChromeCheckSteam = "chrome-check-steam";
        /// <summary>Проверить доступность YouTube в Chrome.</summary>
        public const string ChromeCheckYoutube = "chrome-check-youtube";
        /// <summary>Открыть сайты проверки устройств и запросить результаты тестов.</summary>
        public const string DeviceTest = "device-test";
        /// <summary>Запустить локальную диагностику периферии на выбранной станции.</summary>
        public const string DeviceTestLocal = "device-test-local";
        /// <summary>Проверить установку и состояние сетевых компонентов Apex.</summary>
        public const string FixApexDiagnose = "fix-apex-diagnose";
        /// <summary>Запустить Zapret с подбором профиля по доступности целевых сервисов.</summary>
        public const string FixApexNetwork = "fix-apex-network";
        /// <summary>Перезапустить утверждённый профиль Zapret.</summary>
        public const string FixApexNetworkRestart = "fix-apex-network-restart";
        /// <summary>Запустить Zapret и проверить подключение WARP.</summary>
        public const string FixApexWarp = "fix-apex-warp";
        /// <summary>Проверить конфигурацию загрузки Windows, EFI и среду восстановления.</summary>
        public const string FixBootDiagnose = "fix-boot-diagnose";
        /// <summary>Восстановить настройки приватности браузеров.</summary>
        public const string FixBrowserPrivacy = "fix-browser-privacy";
        /// <summary>Вернуть настройки браузеров из копии, созданной при восстановлении приватности.</summary>
        public const string FixBrowserPrivacyRollback = "fix-browser-privacy-rollback";
        /// <summary>Запустить восстановление FACEIT Anti-Cheat.</summary>
        public const string FixFaceitAc = "fix-faceit-ac";
        /// <summary>Собрать результаты диагностики сетевых подключений игр.</summary>
        public const string FixGameNetworkDiagnose = "fix-game-network-diagnose";
        /// <summary>Подготовить проверенный пакет Zapret отдельно от запуска профиля.</summary>
        public const string FixNetworkStageZapret = "fix-network-stage-zapret";
        /// <summary>Запросить показатели SMART и оценку состояния накопителей.</summary>
        public const string FixStorageHealth = "fix-storage-health";
        /// <summary>Проверить файловую систему с помощью CHKDSK в режиме чтения.</summary>
        public const string FixWindowsChkdskRead = "fix-windows-chkdsk-read";
        /// <summary>Собрать диагностические сведения о состоянии Windows.</summary>
        public const string FixWindowsDiagnose = "fix-windows-diagnose";
        /// <summary>Быстро проверить наличие ранее отмеченных повреждений образа Windows через DISM.</summary>
        public const string FixWindowsDismCheck = "fix-windows-dism-check";
        /// <summary>Восстановить хранилище компонентов Windows через DISM.</summary>
        public const string FixWindowsDismRestore = "fix-windows-dism-restore";
        /// <summary>Просканировать хранилище компонентов Windows на повреждения через DISM.</summary>
        public const string FixWindowsDismScan = "fix-windows-dism-scan";
        /// <summary>Проверить и восстановить защищённые системные файлы через SFC.</summary>
        public const string FixWindowsSfcRepair = "fix-windows-sfc-repair";
        /// <summary>Проверить целостность системных файлов через SFC без исправлений.</summary>
        public const string FixWindowsSfcVerify = "fix-windows-sfc-verify";
        /// <summary>Обновить снимок оборудования и конфигурации станции.</summary>
        public const string Inventory = "inventory";
        /// <summary>Отключить WARP и остановить Zapret на станции.</summary>
        public const string NetworkStopBoth = "network-stop-both";
        /// <summary>Отключить текущее соединение WARP.</summary>
        public const string NetworkStopWarp = "network-stop-warp";
        /// <summary>Остановить сетевой профиль Zapret на станции.</summary>
        public const string NetworkStopZapret = "network-stop-zapret";
        /// <summary>Повторно проверить готовность станции и обновить отчёт о подготовке.</summary>
        public const string PreparationRecheck = "preparation-recheck";
        /// <summary>Перезагрузить станцию с переходом в настройки UEFI.</summary>
        public const string RestartFirmware = "restart-firmware";
        /// <summary>Перезагрузить операционную систему станции.</summary>
        public const string RestartPc = "restart-pc";
        /// <summary>Временно изменить цвет клавиатуры без сохранения эффекта.</summary>
        public const string RgbKeyboard = "rgb-keyboard";
        /// <summary>Задать и сохранить цвет подсветки клавиатуры.</summary>
        public const string RgbKeyboardPersist = "rgb-keyboard-persist";
        /// <summary>Вернуть ранее установленный эффект клавиатуры.</summary>
        public const string RgbKeyboardRestore = "rgb-keyboard-restore";
        /// <summary>Изменить цвет мыши Logitech через SDK подсветки.</summary>
        public const string RgbMouse = "rgb-mouse";
        /// <summary>Задать цвет материнской платы с приоритетом MSI Center.</summary>
        public const string RgbMsiBoard = "rgb-msi-board";
        /// <summary>Изменить подсветку платы и памяти с приоритетом MSI Center.</summary>
        public const string RgbMsiBoth = "rgb-msi-both";
        /// <summary>Задать цвет модулей оперативной памяти с приоритетом MSI Center.</summary>
        public const string RgbMsiDram = "rgb-msi-dram";
        /// <summary>Управлять подсветкой материнской платы через OpenRGB.</summary>
        public const string RgbOpenrgbBoard = "rgb-openrgb-board";
        /// <summary>Изменить цвет платы и оперативной памяти через OpenRGB.</summary>
        public const string RgbOpenrgbBoth = "rgb-openrgb-both";
        /// <summary>Задать цвет модулей оперативной памяти через OpenRGB.</summary>
        public const string RgbOpenrgbDram = "rgb-openrgb-dram";
        /// <summary>Применить цвет ко всем поддерживаемым зонам ПК через OpenRGB.</summary>
        public const string RgbOpenrgbPc = "rgb-openrgb-pc";
        /// <summary>Изменить общую подсветку ПК на станциях с поддержкой единого цвета.</summary>
        public const string RgbPc = "rgb-pc";
        /// <summary>Применить параметры G HUB для управления подсветкой мыши.</summary>
        public const string RgbSetupGhub = "rgb-setup-ghub";
        /// <summary>Подготовить настройки MSI Center для управления подсветкой ПК.</summary>
        public const string RgbSetupMsi = "rgb-setup-msi";
        /// <summary>Изменить яркость подсветки через SignalRGB.</summary>
        public const string RgbSignalBrightness = "rgb-signal-brightness";
        /// <summary>Выключить подсветку через SignalRGB.</summary>
        public const string RgbSignalOff = "rgb-signal-off";
        /// <summary>Включить подсветку через SignalRGB.</summary>
        public const string RgbSignalOn = "rgb-signal-on";
        /// <summary>Проверить и применить обновление Logitech G HUB.</summary>
        public const string UpdateGhub = "update-ghub";
        /// <summary>Загрузить пакеты обслуживания клавиатуры в локальный кэш.</summary>
        public const string UpdateKeyboardCache = "update-keyboard-cache";
        /// <summary>Проверить модель клавиатуры и установленное ПО Redragon.</summary>
        public const string UpdateKeyboardCheck = "update-keyboard-check";
        /// <summary>Установить ПО Redragon для поддерживаемой клавиатуры UCAL.</summary>
        public const string UpdateKeyboardInstall = "update-keyboard-install";
        /// <summary>Обновить приложение NVIDIA App.</summary>
        public const string UpdateNvidiaApp = "update-nvidia-app";
        /// <summary>Проверить доступность обновлений NVIDIA.</summary>
        public const string UpdateNvidiaCheck = "update-nvidia-check";
        /// <summary>Установить обновление графического драйвера NVIDIA.</summary>
        public const string UpdateNvidiaDriver = "update-nvidia-driver";
        /// <summary>Подготовить библиотеки SDK для управления подсветкой.</summary>
        public const string UpdateRgbSdk = "update-rgb-sdk";
        /// <summary>Обновить сведения об установленных программах и доступных версиях.</summary>
        public const string UpdateSoftwareScan = "update-software-scan";
        /// <summary>Прежний идентификатор обслуживания Steam для совместимости со старыми клиентами.</summary>
        public const string UpdateSteam = "update-steam";
        /// <summary>Переподключить USB-гарнитуру без удаления драйвера.</summary>
        public const string UsbReconnectHeadset = "usb-reconnect-headset";
        /// <summary>Переподключить USB-клавиатуру без удаления драйвера.</summary>
        public const string UsbReconnectKeyboard = "usb-reconnect-keyboard";
        /// <summary>Переподключить USB-мышь без удаления драйвера.</summary>
        public const string UsbReconnectMouse = "usb-reconnect-mouse";
    }

    /// <summary>Общие имена артефактов установки, службы и блокировки операций.</summary>
    public static class Station
    {
        /// <summary>Имя файла блокировки одновременных операций обслуживания станции.</summary>
        public const string OperationLock = "operation.lock";
        /// <summary>Системное имя службы станции в диспетчере служб Windows.</summary>
        public const string ServiceName = "F5DeviceOpsService";
        /// <summary>Имя файла отчёта о работоспособности службы.</summary>
        public const string ServiceHealth = "service-health.json";
        /// <summary>Имя исполняемого файла агента в сеансе пользователя.</summary>
        public const string AgentExecutable = "F5.Agent.exe";
        /// <summary>Имя исполняемого файла службы станции.</summary>
        public const string ServiceExecutable = "F5.Service.exe";
        /// <summary>Имя исполняемого файла обновления компонентов станции.</summary>
        public const string UpdaterExecutable = "F5.Updater.exe";
    }
}
