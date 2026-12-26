using Microsoft.Win32;
using System.Diagnostics;
using System.Text.RegularExpressions;
using F5.Shared;

// Read-only bounded discovery; no launcher is started, no game is updated.
static class LauncherInventory {
    record Entry(string Name,string? Location,string? Icon);
    static string? Short(string? s)=>string.IsNullOrWhiteSpace(s)?null:s.Trim()[..Math.Min(s.Trim().Length,256)];
    static bool Local(string? p)=>p!=null&&Regex.IsMatch(p,@"\A[A-Z]:\\",RegexOptions.IgnoreCase);
    static bool SafeFile(string p)=>LauncherLocation.ClientPath(p)&&SoftwareInventory.LocalPath(p,false)&&
        string.Equals(Path.GetFullPath(p),p,StringComparison.OrdinalIgnoreCase);
    static bool ObservedFile(string p)=>LauncherLocation.ObservationClientPath(p)&&SoftwareInventory.InventoryPath(p,false)&&
        string.Equals(Path.GetFullPath(p),p,StringComparison.OrdinalIgnoreCase);
    internal static readonly string[] Roots=[
        @"C:\",@"D:\",@"C:\Program Files",@"C:\Program Files (x86)",@"D:\Program Files",@"D:\Program Files (x86)",
        @"C:\Games",@"D:\Games",@"C:\Игры",@"D:\Игры",@"D:\Game",@"D:\Programs",@"D:\Программы",
        @"C:\Launchers",@"D:\Launchers",@"D:\Лаунчеры",@"D:\Games\Launchers",@"D:\Игры\Лаунчеры"
    ];
    // Keep Roots unchanged: DesktopApplications uses it for its C/D-only open fallback.
    internal static string[] ObservationRoots(IEnumerable<string> fixedDrives)=>fixedDrives
        .Where(d=>d.Length==3&&d[2]=='\\'&&LauncherLocation.ObservedDrive(d[..2].ToUpperInvariant()))
        .Distinct(StringComparer.OrdinalIgnoreCase).Take(12)
        .SelectMany(d=>new[]{d,d+"Program Files",d+"Program Files (x86)",d+"Games",d+"Игры",d+"Game",d+"Programs",
            d+"Программы",d+"Launchers",d+"Лаунчеры",d+@"Games\Launchers",d+@"Игры\Лаунчеры"}).ToArray();
    static IEnumerable<string> RootCandidates(IEnumerable<string> roots,IEnumerable<string> relatives)=>
        roots.SelectMany(r=>relatives.Select(p=>Path.Combine(r,p)));
    static List<Entry> Entries(){
        var entries=new List<Entry>();
        bool Unavailable(Exception ex)=>ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;
        void Read(RegistryKey hive,string prefix,int limit){
            try{
                using var uninstall=hive.OpenSubKey(prefix+@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                if(uninstall==null)return;
                foreach(var n in uninstall.GetSubKeyNames().Take(limit)){
                    try{
                        using var x=uninstall.OpenSubKey(n);
                        if(x?.GetValue("DisplayName") is string name)
                            entries.Add(new(name,x.GetValue("InstallLocation") as string,x.GetValue("DisplayIcon") as string));
                    }catch(Exception e) when(Unavailable(e)){}
                }
            }catch(Exception e) when(Unavailable(e)){}
        }
        foreach(var view in new[]{RegistryView.Registry32,RegistryView.Registry64}){
            using var h=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view);
            Read(h,"",10000);
        }
        try{
            using var users=RegistryKey.OpenBaseKey(RegistryHive.Users,RegistryView.Registry64);
            foreach(var sid in users.GetSubKeyNames().Where(n=>Regex.IsMatch(n,@"\AS-1-5-21-(?:\d+-){3}\d+\z")).Take(64))
                Read(users,sid+"\\",1000);
        }catch(Exception e) when(Unavailable(e)){}
        return entries;
    }
    // A DisplayIcon may name a signed client even when InstallLocation is blank.
    // Accept one exact vendor executable and an optional icon index, never arguments.
    static string? IconPath(string key,string? icon){
        if(icon==null||icon.Length>280)return null;
        var path=Regex.Replace(icon.Trim(),@",\s*-?[0-9]{1,6}\z","").Trim();
        if(path.Length>1&&path[0]=='"'&&path[^1]=='"')path=path[1..^1];
        return LauncherLocation.ObservationClientPath(path)&&LauncherWorkflow.Find(key)!.ClientFiles.Contains(
            path[(path.LastIndexOf('\\')+1)..],StringComparer.OrdinalIgnoreCase)?path:null;
    }
    // Vendor setup may register only an executable under App Paths, particularly
    // after a library has been moved off the system drive.
    static IEnumerable<string> RegisteredFiles(string key){
        if(!OperatingSystem.IsWindows())yield break;
        var product=LauncherWorkflow.Find(key)!;
        foreach(var view in new[]{RegistryView.Registry32,RegistryView.Registry64}){
            foreach(var exe in product.ClientFiles){
                string? path=null;
                try{
                    using var hive=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view);
                    using var app=hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\"+exe);
                    path=(app?.GetValue(null) as string)?.Trim().Trim('"');
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
                if(LauncherLocation.ObservationClientPath(path)&&exe.Equals(Path.GetFileName(path),StringComparison.OrdinalIgnoreCase))
                    yield return path!;
            }
        }
    }
    // Paths are local observations, never commands or authorization. Multiple distinct executables are ambiguous.
    internal static string ObservedDrive(string[] paths,bool truncated=false){
        if(truncated||paths.Length>1)return "ambiguous";
        if(paths.Length==0)return "unknown";
        return Local(paths[0])?paths[0][..2].ToUpperInvariant():"unknown";
    }
    internal static void SelfTest(){
        if(IconPath("epic","\"D:\\Games\\EpicGamesLauncher.exe\",0")!=@"D:\Games\EpicGamesLauncher.exe"||
           IconPath("steam",@"D:\Games\steam.exe -silent")!=null||IconPath("steam",@"C:\Games\other.exe")!=null||
           IconPath("steam",@"\\nas\share\steam.exe")!=null)throw new Exception("Launcher icon evidence");
        if(ObservedDrive([@"C:\Steam\steam.exe"])!="C:"||ObservedDrive([@"D:\Steam\steam.exe"])!="D:"||
            ObservedDrive([])!="unknown"||ObservedDrive([@"C:\Steam\steam.exe",@"D:\Steam\steam.exe"])!="ambiguous"||
            ObservedDrive([@"C:\Steam\steam.exe",@"C:\Other\steam.exe"])!="ambiguous"||ObservedDrive([@"C:\Steam\steam.exe"],true)!="ambiguous"||
            ObservedDrive([@"\\nas\share\steam.exe"])!="unknown")throw new Exception("Launcher location classification");
        if(ObservedDrive([@"E:\Games\Steam\steam.exe"])!="E:"||!LauncherLocation.Valid("E:")||
            !LauncherLocation.ObservationClientPath(@"E:\Games\Steam\steam.exe")||
            LauncherLocation.ClientPath(@"E:\Games\Steam\steam.exe")||LauncherLocation.PublicPath("E:",@"E:\Games\Steam\steam.exe")||
            IconPath("steam",@"E:\Games\Steam\steam.exe")!=@"E:\Games\Steam\steam.exe"||
            LauncherLocation.ObservationClientPath(@"\\nas\share\steam.exe")||
            !ObservationRoots([@"E:\"]).Contains(@"E:\Games\Launchers")||Roots.Any(r=>r.StartsWith("E:",StringComparison.Ordinal)))
            throw new Exception("Read-only E drive observation widened executable admission");
        if(!LauncherLocation.Candidate(new("steam","installed","123",null,null,null,"C:"))||
            !LauncherLocation.Candidate(new("steam","installed","123",null,null,null,"D:",@"D:\Launchers\Steam\steam.exe"))||
            LauncherLocation.Candidate(new("steam","installed","123",null,null,null,"D:",@"C:\Steam\steam.exe"))||
            LauncherLocation.Candidate(new("steam","installed","123",null,null,null,"ambiguous"))||
            LauncherLocation.Candidate(new("steam","installed","123",null,null,null,"E:"))||
            LauncherLocation.PublicPath("D:",@"D:\Users\Guest\steam.exe")||
            LauncherLocation.Candidate(new("steam","installed","123",null,null,null))||
            LauncherLocation.Candidate(new("steam","installed",null,null,null,null,"C:")))throw new Exception("Launcher location eligibility");
    }
    public static InstalledComponent[] Collect(LauncherWorkflow.Profile? profile=null,Action<string,string>? resolved=null){var entries=Entries();var result=new List<InstalledComponent>();
        var roots=ObservationRoots(SoftwareInventory.FixedRoots()).Where(root=>SoftwareInventory.InventoryPath(root,true)).ToArray();
        void Find(string key,string[] names,string[] relative,string[] localFiles){
            var matches=entries.Where(x=>names.Contains(x.Name,StringComparer.OrdinalIgnoreCase)).ToArray();
            // The approved profile can identify a custom installation outside the usual roots.
            // A second independent installation still makes the choice ambiguous.
            var candidates=RootCandidates(roots,relative).Concat(RegisteredFiles(key))
                .Concat(matches.Select(x=>IconPath(key,x.Icon)).OfType<string>())
                .Concat(matches.Where(x=>Local(x.Location)).SelectMany(x=>localFiles.Select(p=>Path.Combine(x.Location!,p))));
            if(profile?.Key==key&&LauncherWorkflow.Valid(profile))candidates=candidates.Append(profile.ClientPath);
            var paths=candidates.Distinct(StringComparer.OrdinalIgnoreCase).Where(p=>ObservedFile(p)||
                profile?.Key==key&&LauncherWorkflow.Valid(profile)&&string.Equals(p,profile.ClientPath,StringComparison.OrdinalIgnoreCase)&&SafeFile(p)).Take(21).ToArray();
            // Registry install path for Steam, including custom C/D installations.
            if(key=="steam")foreach(var view in new[]{RegistryView.Registry32,RegistryView.Registry64}){try{using var h=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view);using var s=h.OpenSubKey(@"SOFTWARE\Valve\Steam");if(s?.GetValue("InstallPath") is string root&&Local(root)){var p=Path.Combine(root,"steam.exe");if(ObservedFile(p))paths=paths.Append(p).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();}}catch{}}
            // Modern Epic distributions can carry both architectures under one
            // Launcher root. Keep unrelated copies on other drives ambiguous.
            if(key=="epic"){
                var known=paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
                paths=paths.Where(x=>!x.EndsWith(@"\Win32\EpicGamesLauncher.exe",StringComparison.OrdinalIgnoreCase)||
                    !known.Contains(x.Replace(@"\Win32\",@"\Win64\",StringComparison.OrdinalIgnoreCase))).ToArray();
            }
            var drive=ObservedDrive(paths,paths.Length>20);
            if(profile?.Key==key&&(paths.Length!=1||!string.Equals(paths[0],profile.ClientPath,StringComparison.OrdinalIgnoreCase)))drive="ambiguous";
            var f=paths.Length==1?paths[0]:null;
            if(f!=null&&LauncherLocation.Supported(drive)&&SafeFile(f))resolved?.Invoke(key,f);
            // Do not attribute a registry version to an unrelated executable. Registry-only evidence is not a verified installation.
            string? version=null;
            string evidence=drive=="ambiguous"?"Несколько исполняемых файлов; расположение и версия неоднозначны":f!=null?"Исполняемый файл":matches.Length>0?"Реестр Windows; файл не подтверждён":"Известные места на фиксированных дисках; пользовательские установки могут отсутствовать в отчёте";
            if(f!=null){try{var v=FileVersionInfo.GetVersionInfo(f);version=Short(v.ProductVersion);}catch{}}
            if(key=="steam"&&f!=null){
                // The bootstrap executable has its own unrelated version.
                version=null;
                if(LauncherLocation.Supported(drive)){
                    try{version=LauncherWorkflow.SteamBuild(f);}
                    catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or RegexMatchTimeoutException){}
                    evidence=version==null?"Сборка клиента Steam не определена":"Steam client manifest";
                }else evidence="Исполняемый файл Steam; сборка не проверялась вне C: и D:";
            }
            // Preview and Java installers need separate version semantics. Do not treat them as comparable client versions.
            if(key=="epic"&&matches.Any(x=>x.Name.Equals("Epic Games Launcher Preview",StringComparison.OrdinalIgnoreCase))){version=null;evidence+="; обнаружен Epic Preview, версия не подтверждена";}
            if(key=="tlauncher"){version=null;evidence+="; версия Java-клиента не подтверждена";}
            if(LauncherLocation.ObservedDrive(drive)&&!LauncherLocation.Supported(drive))
                evidence+="; опись, запуск и обслуживание F5 на этом диске не подтверждены";
            result.Add(new(key,matches.Length>0||paths.Length>0?"installed":"not-detected",version,null,null,evidence,drive,LauncherLocation.PublicPath(drive,f)?f:null));}
        Find("steam",["Steam"],[@"Steam\steam.exe",@"SteamLibrary\steam.exe"],["steam.exe"]);
        Find("epic",["Epic Games Launcher","Epic Games Launcher Preview"],[@"Epic Games Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe",@"Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe",@"Epic Games\Launcher\Portal\Binaries\Win32\EpicGamesLauncher.exe"],[@"Portal\Binaries\Win64\EpicGamesLauncher.exe",@"Portal\Binaries\Win32\EpicGamesLauncher.exe",@"Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe",@"Launcher\Portal\Binaries\Win32\EpicGamesLauncher.exe"]);
        Find("riot",["Riot Client"],[@"Riot Games\Riot Client\RiotClientServices.exe"],["RiotClientServices.exe"]);
        Find("battlenet",["Battle.net","Battle.net Desktop App"],[@"Battle.net\Battle.net.exe"],["Battle.net.exe"]);
        Find("tlauncher",["TLauncher"],[@"TLauncher\TLauncher.exe"],["TLauncher.exe"]);
        Find("ea-app",["EA app"],[@"Electronic Arts\EA Desktop\EA Desktop\EADesktop.exe",@"Electronic Arts\EA Desktop\EADesktop.exe",@"EA Desktop\EA Desktop\EADesktop.exe"],["EADesktop.exe",@"EA Desktop\EADesktop.exe"]);
        Find("ubisoft",["Ubisoft Connect","Uplay"],[@"Ubisoft\Ubisoft Game Launcher\UbisoftConnect.exe"],["UbisoftConnect.exe"]);
        Find("gog",["GOG GALAXY","GOG Galaxy 2.0"],[@"GOG Galaxy\GalaxyClient.exe"],["GalaxyClient.exe"]);
        return result.ToArray();
    }
}
