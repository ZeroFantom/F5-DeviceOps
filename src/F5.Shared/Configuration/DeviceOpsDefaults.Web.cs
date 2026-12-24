namespace F5.Shared;

public static partial class DeviceOpsDefaults
{
    /// <summary>Параметры веб-панели, экспортируемые в TypeScript при синхронизации контрактов.</summary>
    public static class Web
    {
        /// <summary>Начальная задержка повторного подключения к SignalR.</summary>
        public const int HubInitialRetryMs = 2_000;
        /// <summary>Верхняя граница задержки между попытками подключения.</summary>
        public const int HubMaximumRetryMs = 60_000;
        /// <summary>Случайный разброс для повторного подключения нескольких клиентов.</summary>
        public const int HubJitterMs = 1_000;
        /// <summary>Интервал отправки сообщений для поддержания соединения.</summary>
        public const int HubHeartbeatMs = 5_000;
        /// <summary>Время ожидания согласования протокола с хабом.</summary>
        public const int HubHandshakeTimeoutMs = 10_000;
        /// <summary>Допустимая пауза между входящими сообщениями.</summary>
        public const int HubIdleTimeoutMs = 45_000;

        /// <summary>Задержка объединения срочных событий перед обновлением экрана.</summary>
        public const int RefreshUrgentMs = 350;
        /// <summary>Задержка объединения обычных событий.</summary>
        public const int RefreshNormalMs = 2_000;
        /// <summary>Интервал опроса активного раздела.</summary>
        public const int PollActiveMs = 3_000;
        /// <summary>Интервал проверки задания станции.</summary>
        public const int PollJobMs = 5_000;
        /// <summary>Интервал загрузки состояния операций.</summary>
        public const int PollOperationsMs = 10_000;
        /// <summary>Интервал обновления списка станций.</summary>
        public const int PollFleetMs = 15_000;
        /// <summary>Интервал фонового опроса.</summary>
        public const int PollBackgroundMs = 30_000;
        /// <summary>Время жизни временной ссылки на скачиваемый файл.</summary>
        public const int ObjectUrlLifetimeMs = 30_000;

        /// <summary>Максимальная длина буфера SignalR в кодовых единицах UTF-16.</summary>
        public const int HubBuffer = 65_536;
        /// <summary>Количество станций на странице выбора.</summary>
        public const int StationPage = 12;
        /// <summary>Максимальное число выбранных элементов для массовой операции в хранилище.</summary>
        public const int StorageBatch = 20;
        /// <summary>Максимальный размер файла при отправке или копировании в хранилище в байтах.</summary>
        public const long StorageUploadBytes = 2_147_483_648;
        /// <summary>Предельный размер скачиваемого файла в байтах.</summary>
        public const int StorageDownloadBytes = 536_870_912;
        /// <summary>Предельный размер стартового сохранения GTA в байтах.</summary>
        public const int GtaStarterBytes = 8_388_608;
        /// <summary>Максимальное количество шагов в сценарии.</summary>
        public const int ScenarioSteps = 40;
        /// <summary>Максимальный размер подписанного сценария в байтах.</summary>
        public const int SignedScenarioBytes = 16_384;
    }
}
