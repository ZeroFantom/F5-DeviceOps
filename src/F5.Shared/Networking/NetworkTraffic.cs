namespace F5.Shared;
/// <summary>Скорости передачи данных наблюдаемого приложения.</summary>
public sealed record NetworkApplication(string Name,double DownloadMbps,double UploadMbps,bool Routing);
/// <summary>Снимок адресов и сетевой нагрузки станции за интервал измерения.</summary>
public sealed record NetworkSample(string[] LocalIps,double? DownloadMbps,double? UploadMbps,NetworkApplication[] Applications,string ApplicationState,string? PublicIp=null,long? DownloadBytes=null,long? UploadBytes=null,double? IntervalSeconds=null,StationNetwork? StationNetwork=null,string? TraceState=null,NetworkTools? Tools=null,AdapterFlow[]? Flows=null);
// One measurement per physical adapter, even when it has multiple IP addresses.
// Gateway is configuration evidence, not proof of the route used by every packet.
/// <summary>Параметры адресации и трафика по отдельному сетевому адаптеру.</summary>
public sealed record AdapterFlow(string Adapter,string LocalIp,int Prefix,string? Gateway,long? LinkMbps,double? DownloadMbps,double? UploadMbps);
/// <summary>Признаки работы сетевых инструментов на станции.</summary>
public sealed record NetworkTools(bool Zapret,bool Warp,bool Fixnet);
/// <summary>Краткие сведения о внешнем подключении для карточки станции.</summary>
public sealed record NetworkBadges(string? PublicIp,string? CountryCode,string? Country,string? Region,bool? Zapret,bool? Warp,bool? Fixnet,bool? Vpn){
    /// <summary>Оценивает вероятное переключение VPN LANGAME по стране внешнего IP, если WARP и Fixnet подтверждённо выключены.</summary>
    /// <remarks>Это клубная эвристика, не доказательство конкретного адаптера или провайдера VPN. Null означает, что исходных данных недостаточно; сервер связывает страну со свежим IP.</remarks>
    public bool? LangameVpnByIp=>!string.IsNullOrEmpty(PublicIp)&&CountryCode is {Length:2} code&&code.All(char.IsAsciiLetterUpper)&&Warp==false&&Fixnet==false?code!="RU":null;
}

/// <summary>Классифицирует сетевые адаптеры и служебные процессы.</summary>
public static class NetworkRouting {
    /// <summary>Проверяет имя и описание адаптера на признаки туннеля WARP.</summary>
    public static bool WarpAdapter(string name,string description){
        static bool Match(string value){
            var normalized=value.Replace(" ","").Replace("-","");
            return normalized.Equals("CloudflareWARP",StringComparison.OrdinalIgnoreCase)||
                normalized.StartsWith("CloudflareWARPTunnel",StringComparison.OrdinalIgnoreCase)||
                normalized.StartsWith("CloudflareWARP#",StringComparison.OrdinalIgnoreCase);
        }
        return Match(name)||Match(description);
    }
    /// <summary>Отличает сетевые утилиты от обычных приложений по имени процесса.</summary>
    public static bool IsTool(string name){
        var n=name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?name[..^4].ToLowerInvariant():name.ToLowerInvariant();
        return n is "warp" or "goodbyedpi" or "nfqws" or "cloudflare warp" or "cloudflare-warp"||
            n.StartsWith("zapret",StringComparison.Ordinal)||n.StartsWith("winws",StringComparison.Ordinal)||n.StartsWith("fixnet",StringComparison.Ordinal)||n.StartsWith("warp-",StringComparison.Ordinal);
    }
}
