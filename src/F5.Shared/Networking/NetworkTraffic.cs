namespace F5.Shared;
public sealed record NetworkApplication(string Name,double DownloadMbps,double UploadMbps,bool Routing);
public sealed record NetworkSample(string[] LocalIps,double? DownloadMbps,double? UploadMbps,NetworkApplication[] Applications,string ApplicationState,string? PublicIp=null,long? DownloadBytes=null,long? UploadBytes=null,double? IntervalSeconds=null,StationNetwork? StationNetwork=null,string? TraceState=null,NetworkTools? Tools=null,AdapterFlow[]? Flows=null);
// One measurement per physical adapter, even when it has multiple IP addresses.
// Gateway is configuration evidence, not proof of the route used by every packet.
public sealed record AdapterFlow(string Adapter,string LocalIp,int Prefix,string? Gateway,long? LinkMbps,double? DownloadMbps,double? UploadMbps);
public sealed record NetworkTools(bool Zapret,bool Warp,bool Fixnet);
public sealed record NetworkBadges(string? PublicIp,string? CountryCode,string? Country,string? Region,bool? Zapret,bool? Warp,bool? Fixnet,bool? Vpn);

public static class NetworkRouting {
    public static bool WarpAdapter(string name,string description){
        static bool Match(string value){
            var normalized=value.Replace(" ","").Replace("-","");
            return normalized.Equals("CloudflareWARP",StringComparison.OrdinalIgnoreCase)||
                normalized.StartsWith("CloudflareWARPTunnel",StringComparison.OrdinalIgnoreCase)||
                normalized.StartsWith("CloudflareWARP#",StringComparison.OrdinalIgnoreCase);
        }
        return Match(name)||Match(description);
    }
    public static bool IsTool(string name){
        var n=name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?name[..^4].ToLowerInvariant():name.ToLowerInvariant();
        return n is "warp" or "goodbyedpi" or "nfqws" or "cloudflare warp" or "cloudflare-warp"||
            n.StartsWith("zapret",StringComparison.Ordinal)||n.StartsWith("winws",StringComparison.Ordinal)||n.StartsWith("fixnet",StringComparison.Ordinal)||n.StartsWith("warp-",StringComparison.Ordinal);
    }
}
