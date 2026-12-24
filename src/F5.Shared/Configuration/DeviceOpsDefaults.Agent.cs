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
            /// <summary>Подсказка значка в трее, когда станция свободна.</summary>
            public const string IdleTooltip = "F5 DeviceOps";
            /// <summary>Дополнение к статусу при запросе на передачу файла.</summary>
            public const string TransferSuffix = " · запрос передачи файла";
            /// <summary>Уведомление о передаче состояния звука и уровня громкости.</summary>
            public const string AudioSuffix = " · статус Mute и громкости передаётся";
            /// <summary>Подсказка при обслуживании ПК без раскрытия деталей операции.</summary>
            public const string BusyTooltip = IdleTooltip + " · Выполняется обслуживание ПК";
            /// <summary>Текст индикатора, пока помощник ждёт решения гостя.</summary>
            public const string AssistantWaiting = "Ожидаем подтверждения";
            /// <summary>Текст индикатора при выгрузке модели из памяти.</summary>
            public const string AssistantUnloading = "Освобождаем ресурсы";
            /// <summary>Текст индикатора при подготовке локального помощника.</summary>
            public const string AssistantPreparing = "Подготавливаем помощника";
        }

        /// <summary>Имена файлов регистрации и расположение данных текущего пользователя Windows.</summary>
        public static class Files
        {
            /// <summary>Имя файла регистрации и настроек текущего агента.</summary>
            public const string Settings = "settings.json";
            /// <summary>Маска для поиска предыдущих копий настроек после смены регистрации.</summary>
            public const string PreviousSettings = Settings + ".previous-*";
            /// <summary>Имя локального файла базы знаний гостевого помощника.</summary>
            public const string Knowledge = "guest-knowledge.json";
            /// <summary>Подкаталог локального журнала событий станции.</summary>
            public const string Journal = "journal";
            /// <summary>Подкаталог для учёта заданий обслуживания между запусками агента.</summary>
            public const string MaintenanceJobs = "maintenance-jobs";
            /// <summary>Имя файла, разрешающего сбор статистики кадров PresentMon.</summary>
            public const string PresentMonEnabled = "presentmon.enabled";

            /// <summary>Корень данных агента в локальном профиле текущего пользователя Windows.</summary>
            public static string UserFolder => Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F5-DeviceOps", "agent");
        }

        /// <summary>Период опроса и предельный возраст данных, после которого требуется повторная проверка.</summary>
        public static class Timing
        {
            /// <summary>Интервал планового обмена агента со службой.</summary>
            public static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(10);
            /// <summary>Предельный возраст успешного обмена для операций, требующих действующей связи.</summary>
            public static readonly TimeSpan ActiveHeartbeat = TimeSpan.FromSeconds(20);
            /// <summary>Срок действия полученных разрешений гостя без повторного подтверждения сервером.</summary>
            public static readonly TimeSpan GuestPolicyLifetime = TimeSpan.FromSeconds(30);
            /// <summary>Интервал обновления состояния гостевого виджета и рабочего стола.</summary>
            public static readonly TimeSpan GuestDesktopRefresh = TimeSpan.FromMilliseconds(400);
            /// <summary>Время ожидания согласия гостя на взаимодействие с элементами окна.</summary>
            public static readonly TimeSpan ExplorationConsent = TimeSpan.FromSeconds(30);
            /// <summary>Время, в течение которого гость может принять предложение помощника.</summary>
            public static readonly TimeSpan ActionOfferLifetime = TimeSpan.FromSeconds(45);
        }

        /// <summary>Одинаковые варианты размера страницы для всех локальных списков.</summary>
        public static class Inspector
        {
            /// <summary>Число строк при первом открытии списка.</summary>
            public const int DefaultPageSize = 25;
            /// <summary>Верхняя граница числа строк на странице.</summary>
            public const int MaxPageSize = 100;
            /// <summary>Доступные варианты числа строк в переключателе страниц.</summary>
            public static readonly IReadOnlyList<int> PageSizes =
                Array.AsReadOnly<int>([10, DefaultPageSize, 50, MaxPageSize]);
            /// <summary>Заголовок пункта, снимающего фильтр по категории.</summary>
            public const string AllCategories = "Все категории";
        }

        /// <summary>Лимиты разбора и частота обновления гостевого таймера.</summary>
        public static class Timer
        {
            /// <summary>Наибольшая длительность одного таймера в секундах.</summary>
            public const int MaxSeconds = 24 * 60 * 60;
            /// <summary>Предел длины запроса на установку таймера в символах.</summary>
            public const int MaxQuestionLength = 200;
            /// <summary>Ограничение времени на распознавание длительности в тексте гостя.</summary>
            public static readonly TimeSpan ParseTimeout = TimeSpan.FromMilliseconds(100);
            /// <summary>Интервал перерисовки оставшегося времени на экране.</summary>
            public static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(250);
            /// <summary>Длительность показа уведомления об окончании отсчёта.</summary>
            public static readonly TimeSpan ExpiryNotice = TimeSpan.FromSeconds(5);
        }

        /// <summary>Подписи разделов и переходов административной части окна.</summary>
        public static class Pages
        {
            /// <summary>Переход к сводке состояния станции.</summary>
            public const string Overview = "Обзор";
            /// <summary>Переход к настройкам цвета оборудования.</summary>
            public const string Lighting = "Подсветка";
            /// <summary>Переход к проверке подключённых устройств.</summary>
            public const string Peripherals = "Периферия";
            /// <summary>Переход к описи программ и игр.</summary>
            public const string Software = "ПО и игры";
            /// <summary>Переход к списку запущенных процессов.</summary>
            public const string Processes = "Процессы";
            /// <summary>Переход к операциям обслуживания станции.</summary>
            public const string Maintenance = "Обслуживание";
            /// <summary>Переход к настройкам браузеров.</summary>
            public const string Browsers = "Браузеры";
            /// <summary>Переход к локальной истории событий.</summary>
            public const string Journal = "Журнал";
            /// <summary>Переход к запросам на обмен файлами.</summary>
            public const string Transfers = "Передача файлов";
            /// <summary>Переход к параметрам агента.</summary>
            public const string Settings = "Настройки";
            /// <summary>Переход к диалогу с помощником.</summary>
            public const string Assistant = "ИИ-помощник";
        }

        /// <summary>Состав карточки периферии. Несколько классов Windows могут обозначать одну категорию.</summary>
        public static class Overview
        {
            /// <summary>Число названий в каждой группе до сворачивания остальных в счётчик.</summary>
            public const int DevicesShown = 2;
            /// <summary>Соответствие подписей на карточке классам устройств Windows.</summary>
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
            /// <summary>Идентификатор исходной игры при первом открытии редактора.</summary>
            public const string InitialGame = "cs2";
            /// <summary>Игра по умолчанию для пересчёта чувствительности мыши.</summary>
            public const string TargetGame = "valorant";
            /// <summary>Длительность проверки микрофона в секундах.</summary>
            public const int MicrophoneTestSeconds = 20;
            /// <summary>Относительный маршрут выдачи одноразового кода переноса игрового профиля.</summary>
            public const string IssueCode = "gaming-profile/issue";
            /// <summary>Относительный маршрут получения игрового профиля по коду.</summary>
            public const string RedeemCode = "gaming-profile/redeem";
            /// <summary>Минимальная длина кода переноса перед отправкой на проверку.</summary>
            public const int MinCodeLength = 24;
            /// <summary>Ограничение длины поля ввода кода переноса в символах.</summary>
            public const int MaxCodeLength = 29;
            /// <summary>Идентификаторы и подписи режимов масштабирования изображения.</summary>
            public static readonly IReadOnlyList<(string Key, string Label)> Scales =
            [
                ("native", "Нативное / без указания"),
                ("stretch", "Растянуть (вручную)"),
                ("aspect", "Сохранить пропорции (вручную)")
            ];
            /// <summary>Пресеты разрешений в пикселях с подсказками о пропорциях и применимости.</summary>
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
            /// <summary>Инструмент открытия стартовой страницы браузера.</summary>
            public const string Browser = "open_browser";
            /// <summary>Инструмент запуска Apex Legends.</summary>
            public const string Apex = "apex_launch";
            /// <summary>Инструмент открытия проверенного адреса страницы.</summary>
            public const string Page = "open_page";
            /// <summary>Инструмент поиска в браузере по запросу гостя.</summary>
            public const string Search = "browser_search";
            /// <summary>Инструмент поиска статей в энциклопедии.</summary>
            public const string WikiSearch = "browser_wiki_search";
            /// <summary>Инструмент получения списка разделов выбранной статьи.</summary>
            public const string WikiSections = "browser_wiki_sections";
            /// <summary>Инструмент перехода к конкретному разделу статьи.</summary>
            public const string WikiSection = "browser_wiki_section";
            /// <summary>Инструмент общей настройки подсветки системного блока.</summary>
            public const string PcRgb = "rgb_pc";
            /// <summary>Инструмент изменения цвета подсветки материнской платы.</summary>
            public const string BoardRgb = "rgb_board";
            /// <summary>Инструмент изменения цвета подсветки модулей памяти.</summary>
            public const string MemoryRgb = "rgb_memory";
            /// <summary>Инструмент изменения цвета подсветки клавиатуры.</summary>
            public const string KeyboardRgb = "rgb_keyboard";
            /// <summary>Инструмент изменения цвета подсветки мыши.</summary>
            public const string MouseRgb = "rgb_mouse";
            /// <summary>Инструмент подключения WARP по запросу гостя.</summary>
            public const string Warp = "warp_connect";
            /// <summary>Инструмент запуска Fixnet на станции гостя.</summary>
            public const string Fixnet = "fixnet_launch";
            /// <summary>Инструмент запуска выбранного профиля Zapret.</summary>
            public const string Zapret = "zapret_start";
            /// <summary>Инструмент исправления сетевого подключения Apex Legends.</summary>
            public const string ApexNetwork = "apex_network_fix";
            /// <summary>Инструмент подключения WARP для Apex Legends.</summary>
            public const string ApexWarp = "apex_warp";
        }

        /// <summary>Объём снимка PnP и время ожидания Windows при локальной инвентаризации.</summary>
        public static class Inventory
        {
            /// <summary>Максимальное число устройств PnP в одном снимке станции.</summary>
            public const int DeviceLimit = 500;
            /// <summary>Предельное время ожидания описи оборудования в секундах.</summary>
            public const int TimeoutSeconds = 20;
            /// <summary>Максимальная длина поля описания устройства в символах.</summary>
            public const int LabelLength = 512;
        }
    }
}
