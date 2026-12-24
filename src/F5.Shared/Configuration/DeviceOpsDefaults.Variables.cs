namespace F5.Shared;

public static partial class DeviceOpsDefaults
{
    /// <summary>Имена переменных окружения. Значения паролей и ключей остаются на машине оператора.</summary>
    public static class Variables
    {
        /// <summary>Имя локальной модели для помощника администратора.</summary>
        public const string AdminAiModel = "F5_ADMIN_AI_MODEL";
        /// <summary>Значение серверного ключа для авторизации запросов администратора.</summary>
        public const string AdminKey = "F5_ADMIN_KEY";
        /// <summary>Учётная запись Windows для запуска интерактивного агента станции.</summary>
        public const string AgentUser = "F5_AGENT_USER";
        /// <summary>Управляет автоматической подготовкой HTTPS в локальной сети.</summary>
        public const string AutoHttps = "F5_AUTO_HTTPS";
        /// <summary>Включает локальный журнал начальной установки при значении 1.</summary>
        public const string BootstrapLog = "F5_BOOTSTRAP_LOG";
        /// <summary>Адрес сервера, который получит устанавливаемая станция.</summary>
        public const string BootstrapOrigin = "F5_BOOTSTRAP_ORIGIN";
        /// <summary>Идентификатор станции для проверки доступности сетевого кабинета.</summary>
        public const string CabinetPingStationId = "F5_CABINET_PING_STATION_ID";
        /// <summary>Каталог данных сервера, включая рабочую базу SQLite.</summary>
        public const string DataDir = "F5_DATA_DIR";
        /// <summary>Префикс группы настроек интеграции с FACEIT.</summary>
        public const string Faceit = "F5_FACEIT_";
        /// <summary>Идентификатор приложения для привязки профиля FACEIT.</summary>
        public const string FaceitClientId = "F5_FACEIT_CLIENT_ID";
        /// <summary>Конфигурация оборудования с поддержкой управления питанием по IPMI.</summary>
        public const string IpmiTargets = "F5_IPMI_TARGETS";
        /// <summary>Ожидаемая контрольная сумма компонента IPMI для Windows.</summary>
        public const string IpmiWindowsSha256 = "F5_IPMI_WINDOWS_SHA256";
        /// <summary>Управляет обнаружением станций в локальной сети.</summary>
        public const string LanDiscovery = "F5_LAN_DISCOVERY";
        /// <summary>Перечень адресов, исключаемых из обнаружения станций.</summary>
        public const string LanExcludeIps = "F5_LAN_EXCLUDE_IPS";
        /// <summary>Идентификатор станции для пробного обслуживания игровых клиентов.</summary>
        public const string LauncherClientPilotStation = "F5_LAUNCHER_CLIENT_PILOT_STATION";
        /// <summary>Исходный путь к общему хранилищу клуба.</summary>
        public const string NasRoot = "F5_NAS_ROOT";
        /// <summary>Управляет определением географической информации о внешнем подключении.</summary>
        public const string NetworkGeo = "F5_NETWORK_GEO";
        /// <summary>Управляет проверкой публичного IP станции для сетевой диагностики.</summary>
        public const string NetworkPublicIp = "F5_NETWORK_PUBLIC_IP";
        /// <summary>Соответствие станций и назначенных устройств PiKVM.</summary>
        public const string PikvmByStation = "F5_PIKVM_BY_STATION";
        /// <summary>Конфигурация доступных целей управления питанием.</summary>
        public const string PowerTargets = "F5_POWER_TARGETS";
        /// <summary>Назначенные клубом контроллеры питания с интерфейсом Redfish.</summary>
        public const string RedfishTargets = "F5_REDFISH_TARGETS";
        /// <summary>Путь к файлу открытого ключа для проверки подписей пакетов.</summary>
        public const string ReleasePublicKeyFile = "F5_RELEASE_PUBLIC_KEY_FILE";
        /// <summary>Пароль служебной учётной записи RouterOS.</summary>
        public const string RouterosPassword = "F5_ROUTEROS_PASSWORD";
        /// <summary>Адрес API маршрутизатора для управления ограничениями трафика.</summary>
        public const string RouterosUrl = "F5_ROUTEROS_URL";
        /// <summary>Имя служебной учётной записи RouterOS.</summary>
        public const string RouterosUser = "F5_ROUTEROS_USER";
        /// <summary>Модель для подготовки предложений по сценариям автоматизации.</summary>
        public const string ScenarioAiModel = "F5_SCENARIO_AI_MODEL";
        /// <summary>Имя администратора для управления станцией по SSH.</summary>
        public const string SshAdminUser = "F5_SSH_ADMIN_USER";
        /// <summary>Путь к списку доверенных ключей хостов SSH.</summary>
        public const string SshKnownHostsFile = "F5_SSH_KNOWN_HOSTS_FILE";
        /// <summary>Идентификатор станции для пробного обновления отдельной игры.</summary>
        public const string TargetGameUpdatePilotStation = "F5_TARGET_GAME_UPDATE_PILOT_STATION";
        /// <summary>Идентификатор станции для проверки пакета перед массовым обновлением.</summary>
        public const string UpdatePilotStationId = "F5_UPDATE_PILOT_STATION_ID";
        /// <summary>Управляет фоновой проверкой выпусков программ у издателей.</summary>
        public const string VendorCatalog = "F5_VENDOR_CATALOG";
    }
}
