namespace F5.Shared;

/// <summary>Условия отдельного разрешения доступа к сетевым инструментам до входа в профиль гостя.</summary>
public static class GuestInternetPolicy
{
    /// <summary>Выбирает разрешение только в известном клубе, с активными гостевыми аккаунтами и сетевыми инструментами. Явное исключение станции важнее настройки клуба.</summary>
    public static bool Effective(string? club,string? configuredClub,bool networkTools,bool accountsEnabled,bool clubDefault,bool? stationOverride)=>
        !string.IsNullOrWhiteSpace(club)&&!string.IsNullOrWhiteSpace(configuredClub)&&
        string.Equals(club,configuredClub,StringComparison.Ordinal)&&networkTools&&accountsEnabled&&(stationOverride??clubDefault);
}
