namespace F5.Shared;

public static partial class DeviceOpsDefaults
{
    /// <summary>Имена переменных окружения. Значения паролей и ключей остаются на машине оператора.</summary>
    public static class Variables
    {
        public const string AdminAiModel = "F5_ADMIN_AI_MODEL";
        public const string AdminKey = "F5_ADMIN_KEY";
        public const string AgentUser = "F5_AGENT_USER";
        public const string AutoHttps = "F5_AUTO_HTTPS";
        public const string BootstrapLog = "F5_BOOTSTRAP_LOG";
        public const string BootstrapOrigin = "F5_BOOTSTRAP_ORIGIN";
        public const string CabinetPingStationId = "F5_CABINET_PING_STATION_ID";
        public const string DataDir = "F5_DATA_DIR";
        public const string Faceit = "F5_FACEIT_";
        public const string FaceitClientId = "F5_FACEIT_CLIENT_ID";
        public const string IpmiTargets = "F5_IPMI_TARGETS";
        public const string IpmiWindowsSha256 = "F5_IPMI_WINDOWS_SHA256";
        public const string LanDiscovery = "F5_LAN_DISCOVERY";
        public const string LanExcludeIps = "F5_LAN_EXCLUDE_IPS";
        public const string LauncherClientPilotStation = "F5_LAUNCHER_CLIENT_PILOT_STATION";
        public const string NasRoot = "F5_NAS_ROOT";
        public const string NetworkGeo = "F5_NETWORK_GEO";
        public const string NetworkPublicIp = "F5_NETWORK_PUBLIC_IP";
        public const string PikvmByStation = "F5_PIKVM_BY_STATION";
        public const string PowerTargets = "F5_POWER_TARGETS";
        public const string RedfishTargets = "F5_REDFISH_TARGETS";
        public const string ReleasePublicKeyFile = "F5_RELEASE_PUBLIC_KEY_FILE";
        public const string RouterosPassword = "F5_ROUTEROS_PASSWORD";
        public const string RouterosUrl = "F5_ROUTEROS_URL";
        public const string RouterosUser = "F5_ROUTEROS_USER";
        public const string ScenarioAiModel = "F5_SCENARIO_AI_MODEL";
        public const string SshAdminUser = "F5_SSH_ADMIN_USER";
        public const string SshKnownHostsFile = "F5_SSH_KNOWN_HOSTS_FILE";
        public const string TargetGameUpdatePilotStation = "F5_TARGET_GAME_UPDATE_PILOT_STATION";
        public const string UpdatePilotStationId = "F5_UPDATE_PILOT_STATION_ID";
        public const string VendorCatalog = "F5_VENDOR_CATALOG";
    }
}
