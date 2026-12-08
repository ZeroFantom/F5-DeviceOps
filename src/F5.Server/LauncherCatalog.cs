using System.Text.RegularExpressions;
// All URLs are fixed vendor endpoints. Versions are compared only within the same scheme.
static class LauncherCatalog {
    public static readonly (string Key,string Url,string Note)[] Sources=[
        ("steam","https://cdn.steamstatic.com/client/steam_client_win32","Стабильная сборка Steam Windows; сравнивается только номер клиентского манифеста"),
        ("epic","https://launcher.epicgames.com/release-notes","Только Epic Preview; Legacy проверяется встроенным обновлятором"),
        ("riot","https://support.riotgames.com/en-us/riot/client/riot-client-faq","Нет подтверждённого публичного номера сборки Riot Client"),
        ("battlenet","https://download.battle.net/en-us/desktop","Официальный установщик; сопоставимый номер клиентской сборки не подтверждён"),
        ("tlauncher","https://tlauncher.org/en/news_26/","Версии Minecraft не являются версиями TLauncher; сравнение не подтверждено")];
    public static string? Parse(string key,string content){
        if(key=="steam"){var m=Regex.Match(content,"\"version\"\\s+\"([0-9]{10})\"",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1));return m.Success?m.Groups[1].Value:null;}
        if(key=="epic"){var clean=System.Net.WebUtility.HtmlDecode(Regex.Replace(content,@"<[^>]+>"," ",RegexOptions.None,TimeSpan.FromSeconds(1)));var m=Regex.Match(clean,@"\bVersion\s+(0\.\d{1,4}\.\d{1,4})\b",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1));return m.Success?m.Groups[1].Value:null;}
        return null;
    }
}
