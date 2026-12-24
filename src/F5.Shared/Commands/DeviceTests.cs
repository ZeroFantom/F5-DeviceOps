namespace F5.Shared;

/// <summary>Согласованный порядок тестов периферии и адресов страниц, открываемых агентом.</summary>
public static class DeviceTests
{
    public const string AutoLaunchAgentVersion = "0.3.1";

    /// <summary>Проверяет, поддерживает ли версия агента автоматическое открытие тестов устройств.</summary>
    public static bool Supports(string? v) => v == AutoLaunchAgentVersion || ReleaseVersion.ServiceCompatible(v);
    public static readonly string[] Names = ["Наушники", "Микрофон", "Клавиатура", "Мышь"];
    public static readonly string[] Urls = [
        "https://checkdevice.online/ru/audio/headphones/",
        "https://checkdevice.online/ru/mic/",
        "https://checkdevice.online/ru/keyboard/",
        "https://checkdevice.online/ru/mouse/"
    ];
}
