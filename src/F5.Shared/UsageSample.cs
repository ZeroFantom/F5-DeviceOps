namespace F5.Shared;
public sealed record UsageSample(string RunId,long Sequence,string[] Running,string? Foreground,bool Idle);
public static class UsageCatalog {
    static readonly Dictionary<string,string> Games=new(StringComparer.OrdinalIgnoreCase){
        ["cs2"]="Counter-Strike 2",["csgo"]="Counter-Strike",["dota2"]="Dota 2",["valorant-win64-shipping"]="VALORANT",["r5apex"]="Apex Legends",["r5apex_dx12"]="Apex Legends",["tslgame"]="PUBG: BATTLEGROUNDS",["fortniteclient-win64-shipping"]="Fortnite",["gta5"]="GTA V",["gta5_enhanced"]="GTA V",["fivem"]="FiveM",["league of legends"]="League of Legends",["overwatch"]="Overwatch 2",["rocketleague"]="Rocket League",["rainbowsix"]="Rainbow Six Siege",["rainbowsix_vulkan"]="Rainbow Six Siege",["robloxplayerbeta"]="Roblox",["minecraft.windows"]="Minecraft",["phasmophobia"]="Phasmophobia",["rustclient"]="Rust",["eldenring"]="Elden Ring",["deadbydaylight-win64-shipping"]="Dead by Daylight",["cod"]="Call of Duty",["warframe.x64"]="Warframe",["helldivers2"]="Helldivers 2",["marvel-win64-shipping"]="Marvel Rivals"
    };
    public static bool ValidName(string? n)=>n is {Length:>0 and <=80}&&n==n.Trim()&&!n.Any(c=>char.IsControl(c)||c is '/' or '\\' or ':');
    public static string? Game(string name)=>Games.GetValueOrDefault(name);
    public static bool Include(string name)=>ValidName(name)&&!NetworkRouting.IsTool(name)&&!name.StartsWith("F5.",StringComparison.OrdinalIgnoreCase)&&!new[]{"explorer","dwm","winlogon","logonui","lockapp","shellexperiencehost","startmenuexperiencehost","searchhost","textinputhost","taskmgr","applicationframehost","systemsettings","system","idle","sihost","taskhostw","steamwebhelper","msedgewebview2"}.Contains(name,StringComparer.OrdinalIgnoreCase);
    public static bool Valid(UsageSample s)=>Guid.TryParseExact(s.RunId,"N",out _)&&s.Sequence>0&&s.Running is {Length:<=64}&&s.Running.All(ValidName)&&s.Running.Distinct(StringComparer.OrdinalIgnoreCase).Count()==s.Running.Length&&(s.Foreground==null||s.Running.Contains(s.Foreground,StringComparer.OrdinalIgnoreCase));
    public static string Key(string name)=>Game(name) is {} game?"game:"+game:"app:"+name.ToLowerInvariant();
}
