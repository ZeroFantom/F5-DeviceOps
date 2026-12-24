namespace F5.Shared;

/// <summary>Определяет, какие официальные страницы поддержки может открыть эта версия клиента.</summary>
public static class LauncherReview
{
    /// <summary>Проверяет совместимость версии агента с командами просмотра справки о лаунчерах.</summary>
    public static bool Supports(string? v) => ReleaseVersion.StableV1(v) ||
        Version.TryParse(v, out var n) && n.Major == 0 && (n.Minor == 9 || n.Minor == 8 || n.Minor == 7 && n.Build >= 4);

    /// <summary>Выбирает требование к версии для проверки ПО либо справки лаунчера.</summary>
    public static bool SupportsKind(string kind, string? v) =>
        kind.StartsWith("software-review-", StringComparison.Ordinal) ? MaintenanceJobs.SupportsSteamUpdate(v) : Supports(v);

    /// <summary>Возвращает фиксированный адрес издателя по коду операции либо пустое значение.</summary>
    public static string? Url(string kind) => kind switch
    {
        "software-review-msi" => "https://www.msi.com/support/technical_details/MB_SW_MSI_Center",
        "software-review-warp" =>
            "https://developers.cloudflare.com/cloudflare-one/team-and-resources/devices/cloudflare-one-client/download/",
        "software-review-fixnet" => "https://fixnet.gg/",
        "launcher-review-steam" => "https://store.steampowered.com/about/",
        "launcher-review-epic" => "https://www.epicgames.com/help/c-32735058/c-36403860/epic-games-launcher-a12304262",
        "launcher-review-riot" => "https://support.riotgames.com/en-us/riot/client/riot-client-faq",
        "launcher-review-battlenet" => "https://download.battle.net/en-us/desktop",
        "launcher-review-tlauncher" => "https://tlauncher.org/en/news_26/",
        _ => null
    };

    /// <summary>Проверяет наличие разрешённого адреса для команды просмотра.</summary>
    public static bool Valid(string kind) => Url(kind) != null;
}
