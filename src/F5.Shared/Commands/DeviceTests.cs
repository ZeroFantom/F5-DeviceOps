namespace F5.Shared;

/// <summary>Согласованный порядок тестов периферии и адресов страниц, открываемых агентом.</summary>
public static class DeviceTests
{
    /// <summary>Ранняя версия агента, совместимая с автоматическим открытием страниц тестирования.</summary>
    public const string AutoLaunchAgentVersion = "0.3.1";

    /// <summary>Проверяет, поддерживает ли версия агента автоматическое открытие тестов устройств.</summary>
    public static bool Supports(string? v) => v == AutoLaunchAgentVersion || ReleaseVersion.ServiceCompatible(v);
    /// <summary>Названия устройств в порядке показа тестов.</summary>
    public static readonly string[] Names = ["Наушники", "Микрофон", "Клавиатура", "Мышь"];
    /// <summary>Адреса тестов в том же порядке, что и названия устройств.</summary>
    public static readonly string[] Urls = [
        "https://checkdevice.online/ru/audio/headphones/",
        "https://checkdevice.online/ru/mic/",
        "https://checkdevice.online/ru/keyboard/",
        "https://checkdevice.online/ru/mouse/"
    ];
}
