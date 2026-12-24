namespace F5.Shared;

public static partial class DeviceOpsDefaults
{
    /// <summary>
    /// Общие параметры Agent. Все интервалы относятся к локальному клиенту.
    /// Формат данных и ограничения серверных команд принадлежат F5.Shared.
    /// </summary>
    public static class Agent
    {
        /// <summary>Публичный статус в трее не раскрывает название задания, пути и данные гостя.</summary>
        public static class Activity
        {
            public const string IdleTooltip = "F5 DeviceOps";
            public const string TransferSuffix = " · запрос передачи файла";
            public const string AudioSuffix = " · статус Mute и громкости передаётся";
            public const string BusyTooltip = IdleTooltip + " · Выполняется обслуживание ПК";
            public const string AssistantWaiting = "Ожидаем подтверждения";
            public const string AssistantUnloading = "Освобождаем ресурсы";
            public const string AssistantPreparing = "Подготавливаем помощника";
        }

        /// <summary>Имена файлов регистрации и расположение данных текущего пользователя Windows.</summary>
        public static class Files
        {
            public const string Settings = "settings.json";
            public const string PreviousSettings = Settings + ".previous-*";
            public const string Knowledge = "guest-knowledge.json";
            public const string Journal = "journal";
            public const string MaintenanceJobs = "maintenance-jobs";
            public const string PresentMonEnabled = "presentmon.enabled";

            public static string UserFolder => Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F5-DeviceOps", "agent");
        }

        /// <summary>Период опроса и предельный возраст данных, после которого требуется повторная проверка.</summary>
        public static class Timing
        {
            public static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(10);
            public static readonly TimeSpan ActiveHeartbeat = TimeSpan.FromSeconds(20);
            public static readonly TimeSpan GuestPolicyLifetime = TimeSpan.FromSeconds(30);
            public static readonly TimeSpan GuestDesktopRefresh = TimeSpan.FromMilliseconds(400);
            public static readonly TimeSpan ExplorationConsent = TimeSpan.FromSeconds(30);
            public static readonly TimeSpan ActionOfferLifetime = TimeSpan.FromSeconds(45);
        }

        /// <summary>Одинаковые варианты размера страницы для всех локальных списков.</summary>
        public static class Inspector
        {
            public const int DefaultPageSize = 25;
            public const int MaxPageSize = 100;
            public static readonly IReadOnlyList<int> PageSizes =
                Array.AsReadOnly<int>([10, DefaultPageSize, 50, MaxPageSize]);
            public const string AllCategories = "Все категории";
        }

        /// <summary>Лимиты разбора и частота обновления гостевого таймера.</summary>
        public static class Timer
        {
            public const int MaxSeconds = 24 * 60 * 60;
            public const int MaxQuestionLength = 200;
            public static readonly TimeSpan ParseTimeout = TimeSpan.FromMilliseconds(100);
            public static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(250);
            public static readonly TimeSpan ExpiryNotice = TimeSpan.FromSeconds(5);
        }

        /// <summary>Подписи разделов и переходов административной части окна.</summary>
        public static class Pages
        {
            public const string Overview = "Обзор";
            public const string Lighting = "Подсветка";
            public const string Peripherals = "Периферия";
            public const string Software = "ПО и игры";
            public const string Processes = "Процессы";
            public const string Maintenance = "Обслуживание";
            public const string Browsers = "Браузеры";
            public const string Journal = "Журнал";
            public const string Transfers = "Передача файлов";
            public const string Settings = "Настройки";
            public const string Assistant = "ИИ-помощник";
        }

        /// <summary>Состав карточки периферии. Несколько классов Windows могут обозначать одну категорию.</summary>
        public static class Overview
        {
            public const int DevicesShown = 2;
            public static readonly IReadOnlyList<(string Label, IReadOnlyList<string> Classes)> DeviceGroups =
            [
                ("Клавиатура", ["Keyboard"]),
                ("Мышь", ["Mouse"]),
                ("Аудио", ["AudioEndpoint", "MEDIA"]),
                ("Дисплей", ["Monitor"])
            ];
        }

        /// <summary>Предустановки редактора. Применение режима по-прежнему проверяется драйвером монитора.</summary>
        public static class GameHub
        {
            public const string InitialGame = "cs2";
            public const string TargetGame = "valorant";
            public const int MicrophoneTestSeconds = 20;
            public const string IssueCode = "gaming-profile/issue";
            public const string RedeemCode = "gaming-profile/redeem";
            public const int MinCodeLength = 24;
            public const int MaxCodeLength = 29;
            public static readonly IReadOnlyList<(string Key, string Label)> Scales =
            [
                ("native", "Нативное / без указания"),
                ("stretch", "Растянуть (вручную)"),
                ("aspect", "Сохранить пропорции (вручную)")
            ];
            public static readonly IReadOnlyList<(int Width, int Height, string Note)> Resolutions =
            [
                (1920, 1080, "16:9"), (1440, 1080, "4:3"), (1280, 960, "4:3"),
                (1024, 768, "4:3"), (1280, 1024, "5:4"), (1080, 1080, "1:1"),
                (800, 600, "только игра")
            ];
        }

        /// <summary>Идентификаторы гостевых инструментов. Изменения требуют согласования с контрактом MCP и сервером.</summary>
        public static class GuestTools
        {
            public const string Browser = "open_browser";
            public const string Apex = "apex_launch";
            public const string Page = "open_page";
            public const string Search = "browser_search";
            public const string WikiSearch = "browser_wiki_search";
            public const string WikiSections = "browser_wiki_sections";
            public const string WikiSection = "browser_wiki_section";
            public const string PcRgb = "rgb_pc";
            public const string BoardRgb = "rgb_board";
            public const string MemoryRgb = "rgb_memory";
            public const string KeyboardRgb = "rgb_keyboard";
            public const string MouseRgb = "rgb_mouse";
            public const string Warp = "warp_connect";
            public const string Fixnet = "fixnet_launch";
            public const string Zapret = "zapret_start";
            public const string ApexNetwork = "apex_network_fix";
            public const string ApexWarp = "apex_warp";
        }

        /// <summary>Объём снимка PnP и время ожидания Windows при локальной инвентаризации.</summary>
        public static class Inventory
        {
            public const int DeviceLimit = 500;
            public const int TimeoutSeconds = 20;
            public const int LabelLength = 512;
        }
    }
}
