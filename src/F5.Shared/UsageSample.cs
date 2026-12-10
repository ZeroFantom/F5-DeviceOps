namespace F5.Shared;
public sealed record UsageResource(string Name,double? CpuPercent,long? RamBytes,double? GpuPercent=null,long? DedicatedGpuBytes=null,long? SharedGpuBytes=null);
public sealed record Cs2MapSample(string Map,string Mode,string Phase);
public sealed record DotaMatchSample(string MatchId,string Phase);
public sealed record UsageSample(string RunId,long Sequence,string[] Running,string? Foreground,bool Idle,UsageResource[]? Resources=null,Cs2MapSample? Cs2Map=null,DotaMatchSample? DotaMatch=null);
public static class UsageCatalog {
    static readonly Dictionary<string,string> Games=new(StringComparer.OrdinalIgnoreCase){
        ["cs2"]="Counter-Strike 2",["csgo"]="Counter-Strike",["dota2"]="Dota 2",["valorant-win64-shipping"]="VALORANT",["r5apex"]="Apex Legends",["r5apex_dx12"]="Apex Legends",["tslgame"]="PUBG: BATTLEGROUNDS",["fortniteclient-win64-shipping"]="Fortnite",["gta5"]="GTA V",["gta5_enhanced"]="GTA V",["fivem"]="FiveM",["league of legends"]="League of Legends",["overwatch"]="Overwatch 2",["rocketleague"]="Rocket League",["rainbowsix"]="Rainbow Six Siege",["rainbowsix_vulkan"]="Rainbow Six Siege",["robloxplayerbeta"]="Roblox",["minecraft.windows"]="Minecraft",["phasmophobia"]="Phasmophobia",["rustclient"]="Rust",["eldenring"]="Elden Ring",["deadbydaylight-win64-shipping"]="Dead by Daylight",["cod"]="Call of Duty",["warframe.x64"]="Warframe",["helldivers2"]="Helldivers 2",["marvel-win64-shipping"]="Marvel Rivals"
    };
    static readonly Dictionary<string,string> Launchers=new(StringComparer.OrdinalIgnoreCase){
        ["steam"]="Steam",["epicgameslauncher"]="Epic Games Launcher",["riotclientservices"]="Riot Client",
        ["battle.net"]="Battle.net",["eadesktop"]="EA app",["ubisoftconnect"]="Ubisoft Connect",["upc"]="Ubisoft Connect",
        ["tlauncher"]="TLauncher",["rockstarservice"]="Rockstar Games Launcher"
    };
    public static string? Launcher(string name)=>Launchers.GetValueOrDefault(name);
    public static bool ValidResources(UsageSample s)=>s.Resources==null||s.Resources.Length<=64&&
        s.Resources.All(x=>x!=null&&ValidName(x.Name)&&s.Running.Contains(x.Name,StringComparer.OrdinalIgnoreCase)&&
            (Game(x.Name)!=null||Launcher(x.Name)!=null)&&
            (x.CpuPercent==null||double.IsFinite(x.CpuPercent.Value)&&x.CpuPercent.Value>=0&&x.CpuPercent.Value<=100)&&
            ValidBytes(x.RamBytes)&&ValidBytes(x.DedicatedGpuBytes)&&ValidBytes(x.SharedGpuBytes)&&
            (x.GpuPercent==null||double.IsFinite(x.GpuPercent.Value)&&x.GpuPercent.Value>=0&&x.GpuPercent.Value<=100))&&
        s.Resources.Select(x=>x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==s.Resources.Length;
    static bool ValidBytes(long? value)=>value==null||value.Value>=0&&value.Value<=16L*1024*1024*1024*1024;
    static bool MapKey(string? value)=>value is {Length:>0 and <=64}&&value.All(c=>c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-');
    public static bool ValidCs2Map(Cs2MapSample? map)=>map!=null&&MapKey(map.Map)&&MapKey(map.Mode)&&map.Phase is "warmup" or "live" or "intermission" or "gameover";
    public static bool ValidDotaMatch(DotaMatchSample? m)=>m!=null&&m.MatchId is {Length:>0 and <=20}&&
        ulong.TryParse(m.MatchId,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var id)&&id>0&&
        id.ToString(System.Globalization.CultureInfo.InvariantCulture)==m.MatchId&&m.Phase is "draft" or "strategy" or "pregame" or "live" or "postgame";
    public static bool ValidName(string? n)=>n is {Length:>0 and <=80}&&n==n.Trim()&&!n.Any(c=>char.IsControl(c)||c is '/' or '\\' or ':');
    public static string? Game(string name)=>Games.GetValueOrDefault(name);
    public static bool Include(string name)=>ValidName(name)&&!NetworkRouting.IsTool(name)&&!name.StartsWith("F5.",StringComparison.OrdinalIgnoreCase)&&!new[]{"explorer","dwm","winlogon","logonui","lockapp","shellexperiencehost","startmenuexperiencehost","searchhost","textinputhost","taskmgr","applicationframehost","systemsettings","system","idle","sihost","taskhostw","steamwebhelper","msedgewebview2"}.Contains(name,StringComparer.OrdinalIgnoreCase);
    public static bool Valid(UsageSample s)=>Guid.TryParseExact(s.RunId,"N",out _)&&s.Sequence>0&&s.Running is {Length:<=64}&&s.Running.All(ValidName)&&s.Running.Distinct(StringComparer.OrdinalIgnoreCase).Count()==s.Running.Length&&(s.Foreground==null||s.Running.Contains(s.Foreground,StringComparer.OrdinalIgnoreCase));
    public static string Key(string name)=>Game(name) is {} game?"game:"+game:"app:"+name.ToLowerInvariant();
}
