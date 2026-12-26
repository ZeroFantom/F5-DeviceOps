using Microsoft.Win32;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

static partial class SoftwareInventory {
    static string? Short(string? s)=>string.IsNullOrWhiteSpace(s)?null:s.Trim()[..Math.Min(s.Trim().Length,256)];
    // Treat manifest and registry paths as untrusted input. Never walk UNC, device,
    // mapped network or redirected directories from the Windows service.
    internal static bool LocalPath(string? path,bool directory){
        if(string.IsNullOrWhiteSpace(path)||!Regex.IsMatch(path,@"\A[A-Za-z]:\\")||path.IndexOf(':',2)>=0)return false;
        try{
            var full=Path.GetFullPath(path);
            var root=Path.GetPathRoot(full);
            if(root==null||new DriveInfo(root).DriveType!=DriveType.Fixed)return false;
            return OrdinaryChain(full,directory);
        }catch{return false;}
    }
    // Keep the Windows drive admission rule separate from the filesystem walk.
    static bool OrdinaryChain(string full,bool directory){
        try{
            var chain=new Stack<string>();
            for(string? p=Path.TrimEndingDirectorySeparator(full);p!=null;p=Path.GetDirectoryName(p))chain.Push(p);
            while(chain.Count>0){
                var attributes=File.GetAttributes(chain.Pop());
                if((attributes&FileAttributes.ReparsePoint)!=0)return false;
                var isDirectory=(attributes&FileAttributes.Directory)!=0;
                if(chain.Count>0&&!isDirectory)return false;
                if(chain.Count==0&&isDirectory!=directory)return false;
            }
            return true;
        }catch{return false;}
    }
    static bool LocalDirectory(string path)=>LocalPath(path,true);
    static bool LocalFile(string path)=>LocalPath(path,false);
    static string? DriveLabel(string path){try{return Path.GetPathRoot(path)?.TrimEnd('\\');}catch{return null;}}
    static readonly HashSet<string> PrivateSegments=new(StringComparer.OrdinalIgnoreCase){
        "Users","Documents and Settings","AppData","Windows","WindowsApps","System Volume Information","$Recycle.Bin","Recovery"
    };
    internal static bool InventoryPath(string? path,bool directory){
        if(string.IsNullOrWhiteSpace(path))return false;
        try{return !Path.GetFullPath(path).Split('\\').Any(PrivateSegments.Contains)&&LocalPath(path,directory);}
        catch{return false;}
    }
    internal static string[] FixedRoots(){
        try{return DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed).Select(d=>d.RootDirectory.FullName)
            .Order(StringComparer.OrdinalIgnoreCase).Take(12).ToArray();}
        catch{return [];}
    }
    static IEnumerable<(string Path,string Source)> GameRoots(string[] drives){
        foreach(var drive in drives)
            foreach(var (name,source) in new (string,string)[]{
                ("Games","Локальная папка (кандидат)"),("Игры","Локальная папка (кандидат)"),("Game","Локальная папка (кандидат)"),
                ("Epic Games","Epic Games"),("Riot Games","Riot Games"),("Battle.net","Battle.net"),
                ("XboxGames","Xbox"),("GOG Games","GOG"),("Ubisoft Games","Ubisoft"),("EA Games","EA"),
                ("HoYoPlay\\games","HoYoPlay")
            })yield return (Path.Combine(drive,name),source);
        foreach(var drive in drives)
            foreach(var baseDir in new[]{Path.Combine(drive,"Program Files"),Path.Combine(drive,"Program Files (x86)")})
                foreach(var (name,source) in new (string,string)[]{
                    ("Epic Games","Epic Games"),("Riot Games","Riot Games"),("GOG Galaxy\\Games","GOG"),
                    ("EA Games","EA"),("Ubisoft\\Ubisoft Game Launcher\\games","Ubisoft"),
                    ("HoYoPlay\\games","HoYoPlay")
                })yield return (Path.Combine(baseDir,name),source);
    }
    // Use identical library discovery for the inventory and the guest's Steam actions.
    // Includes non-standard libraries registered in libraryfolders.vdf, e.g. fixed iSCSI D:.
    static IEnumerable<string> LibraryPaths(string vdf){
        foreach(Match m in Regex.Matches(vdf,@"""path""\s+""([^""]+)""",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1)).Take(128)){
            var path=m.Groups[1].Value.Replace(@"\\",@"\");
            if(Regex.IsMatch(path,@"\A[A-Za-z]:\\")&&path.IndexOf(':',2)<0&&
               !path.Split('\\').Any(part=>part=="."||part=="..")&&!path.Contains('/'))yield return path;
        }
    }
    static IEnumerable<string> SteamRoots(string? runningClient=null,bool publicInventory=false){
        var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? root){
            if(roots.Count<32&&!string.IsNullOrWhiteSpace(root)&&(publicInventory?InventoryPath(Path.Combine(root,"steamapps"),true):LocalDirectory(Path.Combine(root,"steamapps"))))
                roots.Add(Path.TrimEndingDirectorySeparator(root));
        }
        if(runningClient!=null&&LocalFile(runningClient))Add(Path.GetDirectoryName(runningClient));
        foreach(var view in new[]{RegistryView.Registry32,RegistryView.Registry64}){
            try{
                using var h=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view);
                using var k=h.OpenSubKey(@"SOFTWARE\Valve\Steam");
                Add(k?.GetValue("InstallPath") as string);
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        }
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam"));
        foreach(var root in (publicInventory?LauncherInventory.ObservationRoots(FixedRoots()):LauncherInventory.Roots)
            .Where(root=>publicInventory?InventoryPath(root,true):LocalDirectory(root))){
            if(publicInventory)Add(root);
            Add(Path.Combine(root,"Steam"));
            Add(Path.Combine(root,"SteamLibrary"));
        }
        foreach(var root in new[]{@"C:\Games",@"D:\Games",@"D:\Игры",@"D:\"})Add(root);
        if(publicInventory)foreach(var drive in FixedRoots()){
            Add(drive);Add(Path.Combine(drive,"SteamLibrary"));Add(Path.Combine(drive,"Steam"));
            Add(Path.Combine(drive,"Games","SteamLibrary"));Add(Path.Combine(drive,"Games","Steam"));
            Add(Path.Combine(drive,"Program Files (x86)","Steam"));
        }
        foreach(var root in roots.ToArray()){
            try{
                var f=Path.Combine(root,"steamapps","libraryfolders.vdf");
                if(!(publicInventory?InventoryPath(f,false):LocalFile(f))||new FileInfo(f).Length>1024*1024)continue;
                foreach(var library in LibraryPaths(File.ReadAllText(f))){
                    Add(library);
                    if(roots.Count>=32)break;
                }
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException or RegexMatchTimeoutException or System.Security.SecurityException){}
        }
        return roots;
    }
    internal static bool SteamGamePresent(int appId,string relativeExe,string? runningClient=null)=>
        SteamRoots(runningClient).Any(root=>LocalFile(Path.Combine(root,"steamapps",$"appmanifest_{appId}.acf"))&&
            LocalFile(Path.Combine(root,"steamapps","common",relativeExe)));
    static readonly HashSet<string> NotGames=new(StringComparer.OrdinalIgnoreCase){
        "Steam","SteamLibrary","steamapps","common","downloading","workshop","Steamworks Shared","Steamworks Common Redistributables",
        "redist","_CommonRedist","Launcher","Launchers","Epic Games","Epic Games Launcher","Riot Games","Riot Client",
        "Battle.net","Battle.net Launcher","XboxGames","GOG Games","GOG Galaxy","Ubisoft Games","Ubisoft Game Launcher",
        "EA Games","EA Desktop","HoYoPlay","Agent","LauncherData","shadercache","depotcache","temp","_Redist","Tools","Utilities","Utility","Installers","Setup","Drivers",
        "Windows","Users","Program Files","Program Files (x86)","ProgramData","$Recycle.Bin","System Volume Information",
        "Discord","Google Chrome","Mozilla Firefox","7-Zip","Microsoft","NVIDIA Corporation","Logitech","LGHUB"
    };
    // These are title aliases, not guessed product identifiers or launcher registration.
    static readonly (string Name,string Source,string[] Folders)[] DirectTitles=[
        ("VALORANT","Riot Games",["VALORANT"]),("League of Legends","Riot Games",["League of Legends"]),
        ("Overwatch","Battle.net",["Overwatch","Overwatch 2"]),("World of Warcraft","Battle.net",["World of Warcraft"]),
        ("Diablo III","Battle.net",["Diablo III"]),("Diablo IV","Battle.net",["Diablo IV"]),
        ("Hearthstone","Battle.net",["Hearthstone"]),("StarCraft II","Battle.net",["StarCraft II"]),
        ("StarCraft","Battle.net",["StarCraft"]),("Heroes of the Storm","Battle.net",["Heroes of the Storm"]),
        ("Genshin Impact","HoYoPlay",["Genshin Impact","Genshin Impact Game"]),("Honkai: Star Rail","HoYoPlay",["Honkai Star Rail","Star Rail Games","Honkai Star Rail Game"]),
        ("Zenless Zone Zero","HoYoPlay",["Zenless Zone Zero","ZenlessZoneZero Game"]),
        ("Fortnite","Epic Games",["Fortnite"]),("Rocket League","Локальная папка (кандидат)",["Rocket League"]),
        ("Counter-Strike 2","Локальная папка (кандидат)",["Counter-Strike 2"]),("Dota 2","Локальная папка (кандидат)",["Dota 2"]),
        ("Cyberpunk 2077","Локальная папка (кандидат)",["Cyberpunk 2077"]),("The Witcher 3","Локальная папка (кандидат)",["The Witcher 3"]),
        ("Grand Theft Auto V","Локальная папка (кандидат)",["Grand Theft Auto V","GTA V"]),
        ("Red Dead Redemption 2","Локальная папка (кандидат)",["Red Dead Redemption 2"]),
        ("Tom Clancy’s Rainbow Six Siege","Ubisoft",["Tom Clancy's Rainbow Six Siege","Rainbow Six Siege"]),
        ("For Honor","Ubisoft",["For Honor"]),("Assassin's Creed Valhalla","Ubisoft",["Assassin's Creed Valhalla"]),
        ("Minecraft","Локальная папка (кандидат)",["Minecraft"]),("Roblox","Локальная папка (кандидат)",["Roblox Player"]),
        ("Apex Legends","Локальная папка (кандидат)",["Apex Legends","Apex"]),("PUBG: BATTLEGROUNDS","Локальная папка (кандидат)",["PUBG","PUBG BATTLEGROUNDS"]),
        ("Phasmophobia","Локальная папка (кандидат)",["Phasmophobia"]),("Rust","Локальная папка (кандидат)",["Rust"]),
        ("Elden Ring","Локальная папка (кандидат)",["Elden Ring","ELDEN RING"]),("Dead by Daylight","Локальная папка (кандидат)",["Dead by Daylight"]),
        ("Call of Duty","Локальная папка (кандидат)",["Call of Duty","Call of Duty HQ"]),("Warframe","Локальная папка (кандидат)",["Warframe"]),
        ("Helldivers 2","Локальная папка (кандидат)",["Helldivers 2"]),("Marvel Rivals","Локальная папка (кандидат)",["Marvel Rivals"])

    ];
    static readonly HashSet<string> BinFolders=new(StringComparer.OrdinalIgnoreCase){
        "Bin","Binaries","Win64","Win32","x64","x86","Game","Games","live","_retail_","_classic_","_classic_era_",
        "ShooterGame","FortniteGame","client","GameData","gamefiles"
    };
    static readonly Regex NotGameExecutable=new(@"(?i)^(unins|uninstall|setup|install|vc_redist|vcredist|dxsetup|crash|launcher|steam|epicgameslauncher|riotclient|battle\.net|goggalaxy|easyanticheat|beservice|battleye|repair|updat|helper|report)",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static string? FolderTitle(string path){
        var name=Short(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)));
        return name==null||name is "." or ".."||name.Any(c=>char.IsControl(c)||c is '\\' or '/' or ':')||NotGames.Contains(name)||name.StartsWith("Battle.net.",StringComparison.OrdinalIgnoreCase)?null:name;
    }
    static bool SimpleFolder(string name)=>name.Length>0&&name.Length<=256&&name is not "." and not ".."&&
        Path.GetFileName(name)==name&&!name.Any(c=>char.IsControl(c)||c is '\\' or '/' or ':');
    static string Full(string path)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    internal static InstalledGame[] Games(bool requireComplete=false){
        var drives=FixedRoots();
        var direct=drives.SelectMany(d=>new[]{d,Path.Combine(d,"Program Files"),Path.Combine(d,"Program Files (x86)")});
        return ScanGames(SteamRoots(publicInventory:true),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"Epic","EpicGamesLauncher","Data","Manifests"),
            GameRoots(drives),direct,requireComplete,InventoryPath,DriveLabel);
    }
    // One bounded, read-only scan. Only manifest fields or directory names are reported;
    // paths remain local. The injected path admission is used by portable synthetic tests.
    static InstalledGame[] ScanGames(IEnumerable<string> steamRoots,string? epicDir,IEnumerable<(string Path,string Source)> roots,
        IEnumerable<string> directRoots,bool requireComplete,Func<string,bool,bool> local,Func<string,string?> driveLabel){
        var result=new List<InstalledGame>();
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var represented=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var libraries=new List<(string Path,string Source)>();
        int folderBudget=4000,fileBudget=16000,nestedBudget=6000;
        bool DirectoryOk(string path)=>local(path,true);
        bool FileOk(string path)=>local(path,false);
        void Add(InstalledGame game,string? path=null){
            if(result.Count>=1000)return;
            if(path!=null){
                var key=Full(path)+(game.Evidence is "manifest" or "partial" or "unknown"?
                    "\0"+game.Launcher+"\0"+(game.ProductId??game.Name):"");
                if(!paths.Add(key))return;
            }
            result.Add(game);
        }
        // Do not infer integrity from StateFlags. An incomplete/unknown manifest has
        // no usable build, even if it happens to contain a stale BuildID.
        foreach(var root in steamRoots.Distinct(StringComparer.OrdinalIgnoreCase).Take(32)){
            try{
                var dir=Path.Combine(root,"steamapps");if(!DirectoryOk(dir))continue;
                var common=Path.Combine(dir,"common");libraries.Add((common,"Steam"));
                foreach(var file in Directory.EnumerateFiles(dir,"appmanifest_*.acf").Take(1000)){
                    if(result.Count>=1000)break;
                    try{
                        if(!FileOk(file)||new FileInfo(file).Length>256*1024)continue;
                        var fields=GameManifestReader.SteamFields(File.ReadAllText(file));if(fields==null)continue;
                        var name=Short(fields.GetValueOrDefault("name"));var folder=fields.GetValueOrDefault("installdir")??"";
                        if(name==null||!SimpleFolder(folder))continue;
                        var installed=Path.Combine(common,folder);var exists=DirectoryOk(installed);
                        var state=fields.GetValueOrDefault("StateFlags");
                        var identity=GameManifestReader.SteamIdentity(fields,Path.GetFileName(file));
                        var downloading=identity.Id!=null&&DirectoryOk(Path.Combine(dir,"downloading",identity.Id));
                        var evidence=exists&&state=="4"?"manifest":
                            downloading||state!=null&&uint.TryParse(state,out var flags)&&flags!=4?"partial":"unknown";
                        if(requireComplete&&evidence!="manifest")continue;
                        if(exists)represented.Add(Full(installed));
                        Add(new(name,"Steam",driveLabel(root),identity.Id,evidence=="manifest"?identity.Build:null,evidence),exists?installed:null);
                    }catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException){}
                }
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException){}
        }
        try{
            if(epicDir!=null&&DirectoryOk(epicDir))foreach(var file in Directory.EnumerateFiles(epicDir,"*.item").Take(1000)){
                if(result.Count>=1000)break;
                try{
                    if(!FileOk(file)||new FileInfo(file).Length>1024*1024)continue;
                    using var j=JsonDocument.Parse(File.ReadAllText(file));var r=j.RootElement;
                    if(r.ValueKind!=JsonValueKind.Object)continue;
                    var name=Short(GameManifestReader.UniqueString(r,"DisplayName"));var path=GameManifestReader.UniqueString(r,"InstallLocation");
                    if(name==null||path==null||!Path.IsPathFullyQualified(path))continue;
                    var markers=r.EnumerateObject().Where(p=>p.NameEquals("bIsIncompleteInstall")).ToArray();
                    var incomplete=markers.Length==1&&markers[0].Value.ValueKind==JsonValueKind.True;
                    if(markers.Length>1||markers.Length==1&&markers[0].Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))continue;
                    var exists=DirectoryOk(path);
                    var parent=Path.GetDirectoryName(Full(path));
                    if(!exists&&(parent==null||!DirectoryOk(parent)))continue;
                    var evidence=incomplete?"partial":exists?"manifest":"unknown";
                    if(requireComplete&&evidence!="manifest")continue;
                    if(exists)represented.Add(Full(path));
                    var identity=GameManifestReader.EpicIdentity(r);
                    Add(new(name,"Epic Games",driveLabel(path),identity.Id,evidence=="manifest"?identity.Build:null,evidence),exists?path:null);
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException or ArgumentException){}
            }
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException){}
        bool HasFiles(string folder){
            var queue=new Queue<(string Path,int Depth)>();queue.Enqueue((folder,0));
            int visited=0;
            while(queue.TryDequeue(out var item)&&visited++<24&&fileBudget>0&&nestedBudget-- >0){
                try{
                    if(!DirectoryOk(item.Path))continue;
                    foreach(var f in Directory.EnumerateFiles(item.Path).Take(256)){
                        if(fileBudget--<=0)return false;
                        if(f.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&FileOk(f)&&!NotGameExecutable.IsMatch(Path.GetFileName(f)))return true;
                    }
                    if(requireComplete||item.Depth>=4)continue;
                    // Look only under conventional binary/game subdirectories, never recurse arbitrary names.
                    foreach(var child in Directory.EnumerateDirectories(item.Path).Take(32)){
                        if(BinFolders.Contains(Path.GetFileName(child))&&DirectoryOk(child))queue.Enqueue((child,item.Depth+1));
                    }
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or RegexMatchTimeoutException){}
            }
            return false;
        }
        void Candidate(string folder,string source,string? known=null){
            if(result.Count>=1000||folderBudget--<=0||!DirectoryOk(folder)||represented.Contains(Full(folder))||paths.Contains(Full(folder)))return;
            var name=known??FolderTitle(folder);if(name==null)return;
            var title=DirectTitles.FirstOrDefault(t=>t.Folders.Contains(name,StringComparer.OrdinalIgnoreCase));
            if(title.Name!=null){name=title.Name;if(source=="Локальная папка (кандидат)")source=title.Source;}
            var files=HasFiles(folder);
            if(requireComplete&&!files)return;
            // Keep historical guest/action semantics: unknown manual folders remain candidates.
            var launcher=requireComplete&&source!="Steam"?"Локальная папка (кандидат)":source;
            Add(new(name,launcher,driveLabel(folder),Evidence:files?"files":"folder"),folder);
        }
        foreach(var (directory,source) in libraries.Concat(roots).DistinctBy(x=>x.Path,StringComparer.OrdinalIgnoreCase).Take(160)){
            if(result.Count>=1000||folderBudget<=0)break;
            try{
                if(!DirectoryOk(directory))continue;
                foreach(var folder in Directory.EnumerateDirectories(directory).Take(250)){
                    Candidate(folder,source);
                    if(result.Count>=1000||folderBudget<=0)break;
                }
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException){}
        }
        // Do not enumerate drive roots or Program Files recursively. Check only a bounded
        // list of known title paths, with no arbitrary executable discovery in those locations.
        foreach(var direct in directRoots.Distinct(StringComparer.OrdinalIgnoreCase).Take(36)){
            if(result.Count>=1000||folderBudget<=0)break;
            if(!DirectoryOk(direct))continue;
            foreach(var title in DirectTitles){
                foreach(var alias in title.Folders){
                    Candidate(Path.Combine(direct,alias),title.Source,title.Name);
                    if(result.Count>=1000||folderBudget<=0)break;
                }
                if(result.Count>=1000||folderBudget<=0)break;
            }
        }
        return result.OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Launcher,StringComparer.Ordinal).ThenBy(x=>x.Drive,StringComparer.Ordinal).ToArray();
    }
}
