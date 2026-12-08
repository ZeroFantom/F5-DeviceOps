using System.Net;
namespace F5.Shared;
public sealed record WebsitePolicy(long Revision,string[] Domains);
public sealed record WebsitePolicyReport(long Revision,string State);
public static class WebsiteDomains {
    public static bool Valid(string? s)=>s is {Length:>=4 and <=253}&&s==s.ToLowerInvariant()&&s.Contains('.')&&!s.EndsWith('.')&&Uri.CheckHostName(s)==UriHostNameType.Dns&&!IPAddress.TryParse(s,out _)&&s.Split('.').All(x=>x.Length is >=1 and <=63&&x[0]!='-'&&x[^1]!='-'&&x.All(c=>c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'));
}
