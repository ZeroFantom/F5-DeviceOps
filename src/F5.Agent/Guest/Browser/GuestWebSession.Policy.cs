using System.Text.RegularExpressions;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestWebSession {
    const RegexOptions MatchOptions=RegexOptions.CultureInvariant|RegexOptions.IgnoreCase|RegexOptions.NonBacktracking;
    static readonly Regex Sensitive=new(@"(?:^|[^\p{L}])(?:login|log[ -]?in|sign[ -]?(?:in|up|out)|signup|logout|register|account|auth|oauth|pay|payment|buy|checkout|cart|orders?|password|token|key|secret|download|install|delete|upload|submit|subscribe|redirect|reset|войти|вход|выйти|логин\w*|секрет\w*|оплат\w*|купить|скачать|установить|удалить|парол\w*|ключ\w*|токен\w*|сброс\w*|регистрац\w*|отправить|подписаться)(?:$|[^\p{L}])",MatchOptions);
    static readonly Regex PrivateQuery=new(@"(?:\d[ .()-]*){7}|(?:\d{1,3}\.){3}\d{1,3}|(?:[\da-z_-]{32,})|почт[уаы]|телефон|код подтверждения|паспорт|(?:sms|смс|otp|pin)\b",MatchOptions);
    static bool Clean(string value)=>!GuestPrompt.IsInternal(value)&&!Sensitive.IsMatch(value)&&
        !value.Any(c=>char.IsControl(c)||char.IsSurrogate(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format||c is '<' or '>' or '@');

    internal static bool ValidQuery(string? query)=>GuestBrowserCommands.ValidSearch(query)&&Clean(query!)&&
        !PrivateQuery.IsMatch(query!)&&query!.All(c=>char.IsLetterOrDigit(c)||" .,?!()_+-–:«»".Contains(c));

    // Only public reading routes. No URL from page text, model output or user input
    // can supply a selector, an action endpoint, a redirect or an opaque query.
    internal static bool ValidUrl(string? url){
        if(!GuestBrowserCommands.ValidUrl(url)||!Uri.TryCreate(url,UriKind.Absolute,out var page))return false;
        var origin="https://"+page.IdnHost;
        if(!url!.Equals(origin,StringComparison.OrdinalIgnoreCase)&&!url.StartsWith(origin+"/",StringComparison.OrdinalIgnoreCase))return false;
        if(url.Contains('?')||url.Contains("/../")||url.Contains("/./")||url.Contains("%2f",StringComparison.OrdinalIgnoreCase)||
           url.Contains("%2e",StringComparison.OrdinalIgnoreCase))return false;
        var path=Uri.UnescapeDataString(page.AbsolutePath);
        var fragment=Uri.UnescapeDataString(page.Fragment);
        if(!Clean(path)||!Clean(fragment)||path.Contains("//")||path.Contains("..")||
           !path.All(c=>char.IsLetterOrDigit(c)||"/._-(),~ ".Contains(c))||
           !fragment.All(c=>char.IsLetterOrDigit(c)||"#_.-".Contains(c)))return false;
        if(Regex.IsMatch(path,@"\.[a-z0-9]{2,6}/?$",MatchOptions)&&
           !Regex.IsMatch(path,@"\.(?:html?|md)/?$",MatchOptions))return false;
        bool Route(string pattern)=>Regex.IsMatch(path,pattern,MatchOptions);
        return page.IdnHost switch{
            "f5center.com" or "www.f5center.com"=>Route(@"^/(?:rules/?|price/?|app/?|all-center/[a-z0-9_-]*/?)?$"),
            "ru.wikipedia.org" or "en.wikipedia.org"=>Route(@"^/wiki/[^/]+$"),
            "www.counter-strike.net" or "www.dota2.com"=>Route(@"^/(?:news|patches|updates)(?:/|$)"),
            "store.steampowered.com"=>Route(@"^/app/\d+(?:/[\w_-]*)?/?$"),
            "help.steampowered.com"=>Route(@"^/[a-z-]+/faqs/view/[a-z0-9-]+/?$"),
            "support.google.com"=>Route(@"^/(?:chrome|youtube)/answer/\d+/?$"),
            "support.microsoft.com"=>Route(@"^/[a-z-]+/(?:windows|office|topic)/.+"),
            "learn.microsoft.com"=>Route(@"^/[a-z-]+/(?:windows|dotnet|gaming|microsoft-edge)/"),
            "support.logi.com" or "support.discord.com" or "help.minecraft.net" or "support-valorant.riotgames.com"=>Route(@"^/hc/[a-z-]+/articles/\d+"),
            "help.ea.com"=>Route(@"^/[a-z-]+/(?:help|articles)/"),
            "developer.mozilla.org"=>Route(@"^/[a-z-]+/docs/"),
            "docs.python.org"=>Route(@"^/3(?:\.\d+)?/"),
            "docs.github.com"=>Route(@"^/[a-z-]+/"),
            "www.selenium.dev"=>Route(@"^/documentation/"),
            "github.com"=>!Route(@"^/(?:settings|users|apps|orgs|features|enterprise|organizations|marketplace|sponsors|notifications|sessions|security|codespaces|dashboard|new|contact|site|search)/")&&Route(@"^/[a-z0-9-]+/[a-z0-9_-]+(?:/blob/(?:main|master)/README\.md)?/?$"),
            _=>false
        };
    }

    static bool Caption(string caption)=>caption.Length is >0 and <=120&&Clean(caption)&&!PrivateQuery.IsMatch(caption)&&
        !caption.Contains("://")&&!caption.Contains('\\')&&caption.Any(char.IsLetterOrDigit);
}
