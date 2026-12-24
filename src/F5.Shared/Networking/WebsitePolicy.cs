using System.Net;
namespace F5.Shared;
/// <summary>Правила доступа к сайтам, подготовленные для применения на станции.</summary>
public sealed record WebsitePolicy(long Revision,string[] Domains);
/// <summary>Отчёт станции о применении политики сайтов.</summary>
public sealed record WebsitePolicyReport(long Revision,string State,string? Reason=null,string? Browser=null,DateTimeOffset? CheckedAt=null);
/// <summary>Проверяет домены правил и формирует фильтры для браузера.</summary>
public static class WebsiteDomains {
    /// <summary>Максимальное количество доменов в наборе правил доступа.</summary>
    public const int Limit=1000;
    // Chrome/Edge URLBlocklist: plain host matches the host and all descendants.
    // A leading dot would disable subdomain matching; never generate it.
    /// <summary>Определяет, распространяется ли правило на заданное имя сайта.</summary>
    public static bool Covers(string domain,string host)=>Valid(domain)&&Valid(host)&&(host.Equals(domain,StringComparison.OrdinalIgnoreCase)||host.EndsWith("."+domain,StringComparison.OrdinalIgnoreCase));
    /// <summary>Преобразует допустимое доменное правило в формат браузерного фильтра.</summary>
    public static string BrowserFilter(string domain)=>Valid(domain)?domain:throw new InvalidDataException("Invalid domain filter");
    /// <summary>Проверяет синтаксис доменного имени до применения политики.</summary>
    public static bool Valid(string? s)=>s is {Length:>=4 and <=253}&&s==s.ToLowerInvariant()&&s.Contains('.')&&!s.EndsWith('.')&&Uri.CheckHostName(s)==UriHostNameType.Dns&&!IPAddress.TryParse(s,out _)&&s.Split('.').All(x=>x.Length is >=1 and <=63&&x[0]!='-'&&x[^1]!='-'&&x.All(c=>c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'));
}
