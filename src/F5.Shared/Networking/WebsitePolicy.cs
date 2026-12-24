using System.Net;
namespace F5.Shared;
public sealed record WebsitePolicy(long Revision,string[] Domains);
public sealed record WebsitePolicyReport(long Revision,string State,string? Reason=null,string? Browser=null,DateTimeOffset? CheckedAt=null);
public static class WebsiteDomains {
    public const int Limit=1000;
    // Chrome/Edge URLBlocklist: plain host matches the host and all descendants.
    // A leading dot would disable subdomain matching; never generate it.
    public static bool Covers(string domain,string host)=>Valid(domain)&&Valid(host)&&(host.Equals(domain,StringComparison.OrdinalIgnoreCase)||host.EndsWith("."+domain,StringComparison.OrdinalIgnoreCase));
    public static string BrowserFilter(string domain)=>Valid(domain)?domain:throw new InvalidDataException("Invalid domain filter");
    public static bool Valid(string? s)=>s is {Length:>=4 and <=253}&&s==s.ToLowerInvariant()&&s.Contains('.')&&!s.EndsWith('.')&&Uri.CheckHostName(s)==UriHostNameType.Dns&&!IPAddress.TryParse(s,out _)&&s.Split('.').All(x=>x.Length is >=1 and <=63&&x[0]!='-'&&x[^1]!='-'&&x.All(c=>c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'));
}
