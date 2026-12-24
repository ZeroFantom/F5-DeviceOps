namespace F5.Shared;
public record InstalledComponent(string Key,string State,string? Version,string? Available,string? Activity,string? Evidence,string? InstallDrive=null,string? InstallPath=null);
public static class LauncherLocation {
    public static bool Supported(string? drive)=>drive is "C:" or "D:";
    // Null is a legacy report; unknown/ambiguous never authorizes client maintenance.
    public static bool Valid(string? value)=>value is null or "C:" or "D:" or "ambiguous" or "unknown";
    // Display only. Never publish per-user directories or use this report as a command path.
    static readonly HashSet<string> SharedFolders=new(StringComparer.OrdinalIgnoreCase){
        "Program Files","Program Files (x86)","Programs","Программы","Games","Game","Игры","Launchers","Лаунчеры","SteamLibrary","Steam","Riot Games","Epic Games","Battle.net",
        "TLauncher","Electronic Arts","Ubisoft","GOG Galaxy"
    };
    // Syntax only, including when evaluated on a Linux server. The workstation
    // must independently check the live volume, every path component and publisher.
    public static bool ClientPath(string? path)=>
        path is {Length:>=8 and <=260}&&Supported(path[..2].ToUpperInvariant())&&path[2]=='\\'&&
        path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&
        path[3..].Split('\\').All(part=>DesktopContentRules.Segment(part)&&part.Trim()==part&&
            !part.Any(ch=>char.GetUnicodeCategory(ch)==System.Globalization.UnicodeCategory.Format));
    public static bool PublicPath(string? drive,string? path){
        if(!Supported(drive)||path==null||!ClientPath(path)||!path.StartsWith(drive+"\\",StringComparison.OrdinalIgnoreCase))return false;
        var parts=path[3..].Split('\\');
        return parts.Length>=2&&SharedFolders.Contains(parts[0]);
    }
    public static bool Candidate(InstalledComponent item)=>item.State=="installed"&&Supported(item.InstallDrive)&&
        !string.IsNullOrWhiteSpace(item.Version)&&(item.InstallPath==null||PublicPath(item.InstallDrive,item.InstallPath));
}
public record InstalledGame(string Name,string Launcher,string? Drive=null,string? ProductId=null,string? BuildVersion=null);
public static class GameManifestIdentity {
    public static bool Token(string? value,int max)=>value is {Length:>0}&&value.Length<=max&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.' or '+');
    public static bool SteamNumber(string? value)=>value is {Length:>0 and <=20}&&value.All(char.IsAsciiDigit)&&value[0]!='0'&&ulong.TryParse(value,out _);
    public static bool Product(string launcher,string? value)=>launcher switch{
        "Steam"=>SteamNumber(value),
        "Epic Games"=>value!=null&&value.Length<=256&&value.Split(':') is {Length:3} parts&&parts.All(p=>Token(p,84)),
        _=>false
    };
    public static bool Build(string launcher,string? value)=>launcher switch{
        "Steam"=>SteamNumber(value),"Epic Games"=>value is {Length:>0 and <=160}&&value==value.Trim()&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.' or '+' or ' '),_=>false
    };
    public static bool Valid(InstalledGame game)=>(game.ProductId==null||Product(game.Launcher,game.ProductId))&&
        (game.BuildVersion==null||game.ProductId!=null&&Build(game.Launcher,game.BuildVersion));
}
public record PcSoftware(DateTimeOffset At,InstalledComponent[] Components,InstalledGame[] Games,string[] Notes,InstalledComponent[]? Launchers=null,InstalledComponent[]? AdditionalLaunchers=null,AntiCheatObservation[]? AntiCheats=null,string? ScanJobId=null);
public record LiveProcess(int Pid,string Name,string StartedUtcTicks,long MemoryBytes,bool CanClose);
public record ProcessClose(string RequestId,int Pid,string StartedUtcTicks);
public record StudioControl(string Kind,string Name);
public record StudioWindow(string Dialog,int Pid,StudioControl[] Controls,string? Application=null){
    public bool Valid(){
        if(Pid<=0||Controls is not {Length:>0 and <=GuestScenarioCatalog.MaxCandidates})return false;
        if(Dialog=="application")return Application is {Length:>0 and <=128}&&!Application.Any(char.IsControl)&&
            Controls.All(c=>c is {Kind:"button" or "tab",Name.Length:>0 and <=80}&&!c.Name.Any(char.IsControl));
        return Application==null&&Controls.All(c=>c!=null&&GuestScenarioCatalog.Canonical(Dialog,c.Kind,c.Name)!=null);
    }
}
public record StartupItem(string Id,string Source,string Name,bool? Enabled,bool CanChange=false,string? Restriction=null){
    public static bool AllowedName(string source,string name)=>source switch{
        "run"=>name.ToUpperInvariant() is "STEAM" or "GOGGALAXY" or "EPIC GAMES LAUNCHER" or "RIOTCLIENT" or
            "LGHUB" or "LOGITECH G HUB" or "MSI CENTER",
        "machine-run"=>name.Equals("Logitech G HUB",StringComparison.OrdinalIgnoreCase),
        _=>false
    };
    public bool Editable()=>CanChange&&Restriction==null&&Enabled.HasValue&&AllowedName(Source,Name);
}
public record StartupChange(string RequestId,string Id,bool Enabled);
public record StartupRequest(string LeaseId,string Id,bool Enabled);
public record ProcessLease(string Id,ProcessClose? Close,string? StudioDialog=null,bool Startup=false,StartupChange? Change=null);
public record ProcessReport(string LeaseId,LiveProcess[] Processes,string? RequestId=null,string? Result=null,StudioWindow? Window=null,StartupItem[]? Startup=null);
public record LeaseRequest(string LeaseId,string? StudioDialog=null,bool Startup=false);
public record CloseRequest(string LeaseId,int Pid,string StartedUtcTicks);

public record AntiCheatObservation(string Key,string State);
public static class AntiCheatCatalog {
    public const int Count=7;
    public static bool IsKnownKey(string? key)=>key is "vanguard-service" or "vanguard-driver" or "eac-legacy" or "eac-eos" or "battleye-service" or "battleye-driver" or "ea-javelin-service";
    public static bool IsKnownState(string? state)=>state is "registered" or "not-detected" or "unknown";
    public static string Name(string key)=>key switch {
        "vanguard-service"=>"Riot Vanguard · служба",
        "vanguard-driver"=>"Riot Vanguard · драйвер",
        "eac-legacy"=>"Easy Anti-Cheat",
        "eac-eos"=>"Easy Anti-Cheat EOS",
        "battleye-service"=>"BattlEye · служба",
        "battleye-driver"=>"BattlEye · драйвер",
        "ea-javelin-service"=>"EA Javelin · служба",
        _=>"Неизвестный компонент защиты"
    };
    public static string Label(string state)=>state switch {
        "registered"=>"Запись регистрации обнаружена",
        "not-detected"=>"Известная запись не обнаружена",
        _=>"Не удалось проверить регистрацию"
    };
}
