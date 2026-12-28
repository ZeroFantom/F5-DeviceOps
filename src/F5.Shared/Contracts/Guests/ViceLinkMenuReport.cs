namespace F5.Shared;

/// <summary>Результат настройки меню в текущем сеансе агента. Не подтверждает язык внутри игры.</summary>
public sealed record ViceLinkMenuReport(string Version, string Status, string? Language, DateTimeOffset At)
{
    /// <summary>Агент проверил совпадение настроек с выбранным языком.</summary>
    public const string Written = "written";
    /// <summary>Запись либо проверка настроек не завершилась.</summary>
    public const string Error = "error";
    /// <summary>Для оригинального клиента запросили русский язык.</summary>
    public const string Unsupported = "unsupported";

    /// <summary>Разрешает только известные версии и согласованные статусы. Старый агент может не присылать отчёт.</summary>
    public static bool Valid(ViceLinkMenuReport? report, DateTimeOffset now)
    {
        if (report is null) return true;
        if (report.Version is not (ViceLinkEdition.StandardVersion or ViceLinkEdition.LocalizedVersion) ||
            report.At < DateTimeOffset.UnixEpoch || report.At > now.AddMinutes(2)) return false;
        return report.Status switch
        {
            Written => report.Language is "en" or "ar" ||
                       report.Language == "ru" && report.Version == ViceLinkEdition.LocalizedVersion,
            Error => report.Language is null,
            Unsupported => report.Language is null && report.Version == ViceLinkEdition.StandardVersion,
            _ => false
        };
    }
}
