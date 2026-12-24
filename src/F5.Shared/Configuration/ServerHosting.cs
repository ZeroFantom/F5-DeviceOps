namespace F5.Shared;
/// <summary>Настройки постоянного HTTPS-адреса сервера и сертификата из хранилища Windows.</summary>
public record ManagedServerSettings(string Host,int Port,string Thumbprint){
    /// <summary>Каталог установки сервера в Program Files.</summary>
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Server");
    /// <summary>Полный путь к настройкам HTTPS на сервере.</summary>
    public static string SettingsPath => Path.Combine(Root,"server-host.json");
    /// <summary>Историческое имя службы для обнаружения прежней установки.</summary>
    public const string ServiceName="F5DeviceOpsServer";
    /// <summary>Базовый HTTPS-адрес панели с учётом имени узла и порта.</summary>
    public string Origin=>new UriBuilder("https",Host,Port).Uri.GetLeftPart(UriPartial.Authority);
    /// <summary>Проверяет имя узла, диапазон порта и формат отпечатка сертификата.</summary>
    public bool Valid()=>!string.IsNullOrWhiteSpace(Host)&&Uri.CheckHostName(Host)==UriHostNameType.Dns&&Host.Length<=253&&Port is >=1024 and <=65535&&Thumbprint is {Length:40}&&Thumbprint.All(Uri.IsHexDigit);
}
