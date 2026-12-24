namespace F5.Shared;

/// <summary>Параметры, общие для сервера, станции и панели. Секреты считываются только во время работы.</summary>
public static partial class DeviceOpsDefaults
{
    /// <summary>Публичные пути API и имена уведомлений. Панель получает копию из scripts/sync_contracts.py.</summary>
    public static class Protocol
    {
        public const string Admin = "/api/v1/admin";
        public const string Agent = "/api/v1/agent/{id}";
        public const string Service = "/api/v1/service/{id}";
        public const string Auth = "/api/v1/auth";
        public const string Setup = "/api/v1/setup";
        public const string Hub = "/hubs/f5";
        public const string OpenApi = "/api/openapi.json";
        public const string Job = "JobAvailable";
        public const string Fleet = "FleetChanged";
        public const string Events = "EventsChanged";
        public const string AdminGroup = "f5-admin";
        public const string StationGroupPrefix = "f5-pc:";
        public const string SessionMarker = "f5-session:";
    }

    /// <summary>Настройки прослушивания, предельных размеров и частоты фоновых проверок.</summary>
    public static class Server
    {
        public const int Port = 5275;
        public const long MaxBodyBytes = 512 * 1024;
        public const int HubMessageBytes = 4096;
        public const int ParallelHubCalls = 1;
        public const int MinimumAdminKeyLength = 32;
        public const int MaxStationsPerBatch = 100;
        public const int MaxRestartReasonLength = 200;
        public const string AdminJobOrigin = "admin-api";
        public static readonly TimeSpan AiReviewInterval = TimeSpan.FromMinutes(10);
        public const int DefaultEventCount = 200;
        public static readonly TimeSpan DispatchInterval = TimeSpan.FromMilliseconds(100);
        public static readonly TimeSpan PresenceInterval = TimeSpan.FromSeconds(5);
        public static readonly TimeSpan SoftwareFreshness = TimeSpan.FromMinutes(3);
        public static readonly TimeSpan ClockTolerance = TimeSpan.FromSeconds(5);
    }

    /// <summary>Параметры локальной SQLite. Один интервал применяется к соединению и ожиданию блокировок.</summary>
    public static class Storage
    {
        public const string DatabaseName = "deviceops.sqlite3";
        public const string DesktopArchives = "desktop-archives";
        public const int BusySeconds = 5;
    }
}
