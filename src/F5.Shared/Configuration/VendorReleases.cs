using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Net;
using System.Text.RegularExpressions;

namespace F5.Shared;

/// <summary>Shared, fixed official application release sources for the server catalogue and station preflight.</summary>
public static class VendorReleases {
    /// <summary>Страница Logitech для проверки доступной версии G HUB.</summary>
    public const string GHubNotes="https://marketplace.logi.com/releasenotes/ghub/en";
    /// <summary>Адрес штатного установщика G HUB на сервере Logitech.</summary>
    public const string GHubInstaller="https://download01.logi.com/web/ftp/pub/techsupport/gaming/lghub_installer.exe";
    /// <summary>Страница NVIDIA App для поиска выпуска издателя.</summary>
    public const string NvidiaPage="https://www.nvidia.com/en-us/software/nvidia-app/";
    /// <summary>Версия программы и адрес установщика, полученные из каталога издателя.</summary>
    public record Release(Version Version,Uri Installer);
    static readonly TimeSpan Limit=TimeSpan.FromSeconds(2);
    /// <summary>Извлекает сведения о выпуске Logitech из страницы поддержки.</summary>
    public static Release? Logitech(string html){
        var plain=WebUtility.HtmlDecode(Regex.Replace(html,@"<[^>]+>"," ",RegexOptions.None,Limit));
        var versions=new HashSet<Version>();
        foreach(Match match in Regex.Matches(plain,@"(?<!\d)(20\d{2}\.\d{1,2}\.\d{4,9})(?:\s*&\s*(20\d{2}\.\d{1,2}\.\d{4,9}))?\s*Latest\b",RegexOptions.IgnoreCase,Limit)){
            var first=Version.Parse(match.Groups[1].Value);
            if(first.Minor is <1 or >12)return null;
            if(match.Groups[2].Success){
                var second=Version.Parse(match.Groups[2].Value);
                if(first.Major!=second.Major||first.Minor!=second.Minor)return null;
                if(second<first)first=second;
            }
            versions.Add(first);
        }
        // Windows/macOS build numbers are adjacent in release notes. The lower one is a minimum.
        return versions.Count==1?new(versions.Single(),new(GHubInstaller)):null;
    }
    /// <summary>Извлекает сведения о выпуске NVIDIA из ответа издателя.</summary>
    public static Release? Nvidia(string html){
        var items=new HashSet<Release>();
        foreach(Match match in Regex.Matches(WebUtility.HtmlDecode(html),
            @"\bhref\s*=\s*[""'](https://(?:us|international)\.download\.nvidia\.com/nvapp/client/(\d{1,3}(?:\.\d{1,6}){3})/x64/NVIDIA_app_v\2_x64\.exe)[""']",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,Limit)){
            var uri=new Uri(match.Groups[1].Value);
            if(CentralAssets.AllowedUrl(CommandId.UpdateNvidiaApp,uri))items.Add(new(Version.Parse(match.Groups[2].Value),uri));
        }
        return items.Count==1?items.Single():null;
    }
}
