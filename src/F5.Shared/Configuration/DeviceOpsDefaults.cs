namespace F5.Shared;

/// <summary>Параметры, общие для сервера, станции и панели. Секреты считываются только во время работы.</summary>
public static partial class DeviceOpsDefaults
{
    /// <summary>Публичные пути API и имена уведомлений. Панель получает копию из scripts/sync_contracts.py.</summary>
    public static class Protocol
    {
        /// <summary>Базовый путь HTTP-операций административной панели.</summary>
        public const string Admin = "/api/v1/admin";
        /// <summary>Шаблон пути интерактивного агента с идентификатором станции в {id}.</summary>
        public const string Agent = "/api/v1/agent/{id}";
        /// <summary>Шаблон пути службы Windows с идентификатором станции в {id}.</summary>
        public const string Service = "/api/v1/service/{id}";
        /// <summary>Базовый путь запросов аутентификации.</summary>
        public const string Auth = "/api/v1/auth";
        /// <summary>Базовый путь API мастера первичной настройки сервера.</summary>
        public const string Setup = "/api/v1/setup";
        /// <summary>Путь подключения панели и станций к концентратору SignalR.</summary>
        public const string Hub = "/hubs/f5";
        /// <summary>Путь к JSON-описанию API для встроенного справочника.</summary>
        public const string OpenApi = "/api/openapi.json";
        /// <summary>Событие SignalR, по которому станция запрашивает доступное задание.</summary>
        public const string Job = "JobAvailable";
        /// <summary>Событие SignalR для обновления данных о парке станций.</summary>
        public const string Fleet = "FleetChanged";
        /// <summary>Событие SignalR для обновления журнала в панели.</summary>
        public const string Events = "EventsChanged";
        /// <summary>Имя группы подписчиков административных уведомлений.</summary>
        public const string AdminGroup = "f5-admin";
        /// <summary>Начало имени группы SignalR перед идентификатором станции и ролью клиента.</summary>
        public const string StationGroupPrefix = "f5-pc:";
        /// <summary>Префикс токена сеанса, отличающий его от ключа администратора.</summary>
        public const string SessionMarker = "f5-session:";
    }

    /// <summary>Настройки прослушивания, предельных размеров и частоты фоновых проверок.</summary>
    public static class Server
    {
        /// <summary>Локальный порт HTTP по умолчанию при отсутствии явной настройки адреса.</summary>
        public const int Port = 5275;
        /// <summary>Базовый предел размера тела HTTP-запроса в байтах.</summary>
        public const long MaxBodyBytes = 512 * 1024;
        /// <summary>Максимальный размер входящего сообщения SignalR в байтах.</summary>
        public const int HubMessageBytes = 4096;
        /// <summary>Число вызовов методов SignalR, выполняемых параллельно для одного клиента.</summary>
        public const int ParallelHubCalls = 1;
        /// <summary>Минимальная длина ключа администратора в символах.</summary>
        public const int MinimumAdminKeyLength = 32;
        /// <summary>Предел числа ПК в одной массовой команде до применения ограничений самой операции.</summary>
        public const int MaxStationsPerBatch = 100;
        /// <summary>Предельная длина пояснения к перезагрузке в символах.</summary>
        public const int MaxRestartReasonLength = 200;
        /// <summary>Метка источника заданий, поступивших через административный API.</summary>
        public const string AdminJobOrigin = "admin-api";
        /// <summary>Интервал повторной оценки профилей ИИ у доступных станций.</summary>
        public static readonly TimeSpan AiReviewInterval = TimeSpan.FromMinutes(10);
        /// <summary>Число последних событий в ответе, если клиент не указал лимит.</summary>
        public const int DefaultEventCount = 200;
        /// <summary>Период отправки накопленных уведомлений SignalR.</summary>
        public static readonly TimeSpan DispatchInterval = TimeSpan.FromMilliseconds(100);
        /// <summary>Интервал сверки присутствия станций при отсутствии новых сигналов.</summary>
        public static readonly TimeSpan PresenceInterval = TimeSpan.FromSeconds(5);
        /// <summary>Предельный возраст снимка программ для проверки доступности обслуживания.</summary>
        public static readonly TimeSpan SoftwareFreshness = TimeSpan.FromMinutes(3);
        /// <summary>Допустимое опережение серверных часов отметкой времени снимка программ.</summary>
        public static readonly TimeSpan ClockTolerance = TimeSpan.FromSeconds(5);
    }

    /// <summary>Параметры локальной SQLite. Один интервал применяется к соединению и ожиданию блокировок.</summary>
    public static class Storage
    {
        /// <summary>Имя файла SQLite в каталоге данных сервера.</summary>
        public const string DatabaseName = "deviceops.sqlite3";
        /// <summary>Подкаталог архивов рабочего стола станций.</summary>
        public const string DesktopArchives = "desktop-archives";
        /// <summary>Время ожидания блокировки SQLite в секундах.</summary>
        public const int BusySeconds = 5;
    }
}
