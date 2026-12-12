using System.Net;
namespace F5.Shared;

/// <summary>Ограниченные гостевые запросы навигации. Не WebDriver и не разрешение на действие.</summary>
public static class GuestBrowserCommands {
    public static bool ValidUrl(string? value){
        if(value==null||value.Length>500||value.Any(char.IsControl)||value.Contains('\\')||!Uri.TryCreate(value,UriKind.Absolute,out var u)||u.Scheme!="https"||!u.IsDefaultPort||u.UserInfo.Length!=0||u.HostNameType!=UriHostNameType.Dns||u.IsLoopback)return false;
        var host=u.IdnHost.TrimEnd('.');return host.Contains('.')&&!IPAddress.TryParse(host,out _)&&!new[]{".local",".localhost",".internal",".lan",".home",".test",".invalid",".onion"}.Any(s=>host.EndsWith(s,StringComparison.OrdinalIgnoreCase))&&!host.Equals("localhost",StringComparison.OrdinalIgnoreCase);
    }

    public static bool ValidSearch(string? value)=>value is {Length:>0 and <=160}&&value.Trim()==value&&!value.Any(char.IsControl)&&!string.IsNullOrWhiteSpace(value);
    public static bool Pilot(string? kind)=>kind is "browser_wiki_search" or "browser_wiki_sections" or "browser_wiki_section";
    public static bool Valid(string? kind,string? value)=>kind switch{"open_browser"=>value==null,"open_page"=>ValidUrl(value),"browser_search" or "browser_wiki_search"=>ValidSearch(value),"browser_wiki_sections"=>WikiArticle(value),"browser_wiki_section"=>TrySection(value,out _,out _),_=>false};
    public static string Url(string kind,string? value)=>!Valid(kind,value)?throw new ArgumentException("Browser command"):kind switch{
        "open_browser"=>"https://f5center.com/","open_page"=>value!,"browser_search"=>"https://www.google.com/search?q="+Uri.EscapeDataString(value!),_=>throw new ArgumentException("Requires isolated browser pilot")
    };
    public static bool WikiPage(string? value)=>ValidUrl(value)&&Uri.TryCreate(value,UriKind.Absolute,out var uri)&&uri.IdnHost=="ru.wikipedia.org"&&(uri.AbsolutePath.StartsWith("/wiki/",StringComparison.Ordinal)||uri.AbsolutePath=="/w/index.php");
    // Only article paths, not special pages, login, edit, query parameters or arbitrary fragments.
    public static bool WikiArticle(string? value){
        if(!WikiPage(value)||!Uri.TryCreate(value,UriKind.Absolute,out var uri)||!uri.AbsolutePath.StartsWith("/wiki/",StringComparison.Ordinal)||uri.Query.Length!=0||uri.Fragment.Length!=0)return false;
        var title=Uri.UnescapeDataString(uri.AbsolutePath[6..]);
        return title.Length>0&&!title.Any(char.IsControl)&&!title.Contains(':')&&!title.Contains('/')&&!title.Contains('\\')&&!title.Contains('?')&&!title.Contains('#')&&!title.Contains('%');
    }
    public static bool TrySection(string? value,out string url,out string section){
        url="";section="";
        if(value==null||value.Length>664)return false;
        var parts=value.Split(" | ",StringSplitOptions.None);
        if(parts.Length!=2||!WikiArticle(parts[0])||!ValidSearch(parts[1]))return false;
        url=parts[0];section=parts[1];return true;
    }
    public static bool SectionTarget(string article,string? candidate,string fragment){
        if(!WikiArticle(article)||!ValidUrl(candidate)||!Uri.TryCreate(candidate,UriKind.Absolute,out var target)||target.Fragment.Length<2||fragment.Length==0)return false;
        var baseline=new Uri(article);
        return target.IdnHost==baseline.IdnHost&&target.AbsolutePath==baseline.AbsolutePath&&target.Query.Length==0&&Uri.UnescapeDataString(target.Fragment[1..])==fragment;
    }
    public static string Label(string kind,string? value)=>kind switch{"open_browser"=>"Открыть браузер","open_page"=>"Открыть "+value,"browser_wiki_search"=>"Найти в Википедии через отдельный сеанс Chrome и открыть результат: "+value,"browser_wiki_sections"=>"Показать разделы публичной статьи (только в чате гостя): "+value,"browser_wiki_section"=>"Перейти к разделу статьи: "+value,_=>"Найти в интернете: "+value};
}
public sealed record GuestBrowserRequest(string Id,string Kind,string? Value,DateTimeOffset Expires,string State);
public sealed record GuestBrowserSubmit(string SessionId,string Kind,string? Value,bool Confirm);
public sealed record GuestBrowserDecision(string Id,string State);
