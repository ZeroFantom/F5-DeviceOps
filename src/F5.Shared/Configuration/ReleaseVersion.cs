namespace F5.Shared;

/// <summary>Отделяет совместимость сетевых команд от совместимости подписанных пакетов обновления.</summary>
public static class ReleaseVersion
{
    /// <summary>Версия сборки без четвёртого компонента, общая для панели и станции.</summary>
    public static string Current => typeof(ReleaseVersion).Assembly.GetName().Version!.ToString(3);

    /// <summary>Допускает только проверенные версии протокола станции. Для новых версий требуется проверка совместимости.</summary>
    public static bool StableV1(string? v) => v is
        "1.0.0" or "1.1.0" or "1.1.1" or "1.1.2" or "1.1.3" or "1.1.4" or "1.1.5" or
        "1.1.6" or "1.1.7" or "1.1.8" or "1.1.9" or "1.1.10" or "1.1.11" or "1.1.12" or "1.1.13" or
        "1.1.14" or "1.1.15" or "1.1.16" or "1.1.17" or "1.1.18" or "1.1.19" or "1.1.20" or "1.1.21" or
        "1.1.22" or "1.1.23" or "1.1.24" or "1.1.25" or "1.1.26" or "1.1.27" or "1.1.28" or "1.1.29" or
        "1.1.30" or "1.1.31" or "1.1.32" or "1.1.33" or "1.1.34" or "1.1.35" or "1.1.36" or "1.1.37" or
        "1.1.38" or "1.1.39" or "1.1.40" or "1.1.41" or "1.1.42" or "1.1.43" or "1.2.1" or "1.2.2" or "1.2.3" or "1.2.4" or "1.2.5" or "1.3.0" or "1.3.1" or "1.4.0" or "1.4.1" or "1.4.2" or "1.4.3" or "1.4.4" or "1.4.5" or "1.4.6" or "1.4.7" or "1.4.8" or "1.4.9" or "1.4.10";

    /// <summary>Разрешает обмен со старыми службами на время их перехода на актуальную версию.</summary>
    public static bool ServiceCompatible(string? v) =>
        StableV1(v) || v == "0.4.3" || (Version.TryParse(v, out var n) && n.Major == 0 && n.Minor is >= 5 and <= 9);

    // Package protocol 1 is independent of the runtime API capability whitelist.
    // Canonical 1.x.y releases use the same signed manifest contract; a new major
    // or manifest schema still requires an explicitly compatible updater.
    /// <summary>Проверяет каноническую трёхкомпонентную версию для манифеста обновления.</summary>
    public static bool UpdateCompatible(string? v) =>
        v!=null&&System.Text.RegularExpressions.Regex.IsMatch(v,@"\A(?:1\.\d{1,5}\.\d{1,5}|0\.9\.\d{1,5})\z")&&
        Version.TryParse(v,out var n)&&n.ToString(3)==v&&(n.Major==1||n>=new Version(0,9,5));
}
