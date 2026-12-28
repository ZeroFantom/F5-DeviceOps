using Id = F5.Shared.DeviceOpsDefaults.Commands;
namespace F5.Shared;

/// <summary>Разделяет установку пускателя, проверку Java-клиента и локальную политику автоматического обслуживания.</summary>
public static class TLauncherMaintenance
{
    /// <summary>Подтверждённое администратором обновление пускателя, включая совместимость со старой ручной командой.</summary>
    public const string Update = "app-refresh-tlauncher";
    /// <summary>Запуск клиента с проверкой готовности каталога starter.</summary>
    public const string Open = "app-open-tlauncher";
    /// <summary>Дополнительные команды с подтверждением установки, без входных путей или URL.</summary>
    public static IEnumerable<string> Kinds => [Id.AppRepairTlauncher, Id.AppTlauncherAutoOn, Id.AppTlauncherAutoOff];

    /// <summary>Принимает только точные числовые версии Windows EXE, привязанные к действию. Не подтверждает версию Java.</summary>
    public static string? Receipt(string? kind, string? code)
    {
        if (code is not { Length: > 0 and <= 48 } || code.IndexOf(':') is not (> 0 and < 24)) return null;
        var parts = code.Split(':', 2);
        if (!Version.TryParse(parts[1], out var version) || version.Major <= 0 || version.Revision < 0 ||
            version.ToString() != parts[1] || parts[1].Split('.').Any(p => p.Length > 5 || int.Parse(p) > 65535)) return null;
        string? status = (kind, parts[0]) switch
        {
            (Open, "tl-open") => "Запрос запуска передан Windows.",
            (Open, "tl-upgraded") => "Пускатель обновлён. Запрос запуска передан Windows.",
            (Open, "tl-offline") => "Сайт обновлений недоступен. Запрошен запуск проверенной локальной копии.",
            (Open, "tl-local") => "Новую сборку подтвердить не удалось. Запрошен запуск проверенной локальной копии.",
            (Update, "tl-current") => "Установлен проверенный выпуск издателя.",
            (Update, "tl-updated") => "Установлена более новая версия пускателя.",
            (Id.AppRepairTlauncher, "tl-restored") => "Пускатель восстановлен. Доступ к starter проверен.",
            (Id.AppRepairTlauncher, "tl-ready") => "Файл соответствует выпуску издателя. Доступ к starter проверен.",
            (Id.AppCheckTlauncher, "tl-checked") => "Подпись и доступ к starter проверены.",
            _ => null
        };
        return status == null ? null : $"TLauncher · EXE {version}. {status} Версия Java-клиента не проверена.";
    }
}
