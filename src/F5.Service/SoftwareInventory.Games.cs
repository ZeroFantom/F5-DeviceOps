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
    static IEnumerable<string> GameRoots(){
        foreach(var drive in new[]{@"C:\",@"D:\"})
            foreach(var name in new[]{"Games","Игры","Game","SteamLibrary","Epic Games","Riot Games","Battle.net","XboxGames","GOG Games","Ubisoft Games"}){
                var p=Path.Combine(drive,name);
                if(LocalDirectory(p))yield return p;
            }
        foreach(var baseDir in new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),@"D:\Program Files",@"D:\Program Files (x86)"})
            foreach(var name in new[]{@"Epic Games",@"Riot Games",@"GOG Galaxy\Games",@"EA Games",@"Ubisoft\Ubisoft Game Launcher\games"}){
                var p=Path.Combine(baseDir,name);
                if(LocalDirectory(p))yield return p;
            }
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
    static IEnumerable<string> SteamRoots(string? runningClient=null){
        var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? root){
            if(roots.Count<32&&!string.IsNullOrWhiteSpace(root)&&LocalDirectory(Path.Combine(root,"steamapps")))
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
        foreach(var root in LauncherInventory.Roots.Where(LocalDirectory)){
            Add(Path.Combine(root,"Steam"));
            Add(Path.Combine(root,"SteamLibrary"));
        }
        foreach(var root in new[]{@"C:\Games",@"D:\Games",@"D:\Игры",@"D:\"})Add(root);
        foreach(var root in roots.ToArray()){
            try{
                var f=Path.Combine(root,"steamapps","libraryfolders.vdf");
                if(!LocalFile(f)||new FileInfo(f).Length>1024*1024)continue;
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
    internal static InstalledGame[] Games(bool requireComplete=false){var result=new List<InstalledGame>();var confirmedPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);foreach(var root in SteamRoots()){try{var dir=Path.Combine(root,"steamapps");if(!LocalDirectory(dir))continue;foreach(var f in Directory.EnumerateFiles(dir,"appmanifest_*.acf").Take(1000)){try{if(!LocalFile(f)||new FileInfo(f).Length>256*1024)continue;var fields=GameManifestReader.SteamFields(File.ReadAllText(f));if(fields==null||requireComplete&&fields.GetValueOrDefault("StateFlags")!="4")continue;string Get(string k)=>fields.GetValueOrDefault(k)??"";var name=Short(Get("name"));var folder=Get("installdir");if(name!=null&&folder.Length>0&&Path.GetFileName(folder)==folder&&LocalDirectory(Path.Combine(dir,"common",folder))){var installed=Path.Combine(dir,"common",folder);confirmedPaths.Add(installed.TrimEnd('\\'));var identity=GameManifestReader.SteamIdentity(fields,Path.GetFileName(f));result.Add(new(name,"Steam",DriveLabel(installed),identity.Id,identity.Build));}}catch{}}}catch{}}
        try{var dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"Epic","EpicGamesLauncher","Data","Manifests");if(LocalDirectory(dir))foreach(var f in Directory.EnumerateFiles(dir,"*.item").Take(1000)){try{if(!LocalFile(f)||new FileInfo(f).Length>1024*1024)continue;using var j=JsonDocument.Parse(File.ReadAllText(f));var r=j.RootElement;if(r.TryGetProperty("bIsIncompleteInstall",out var incomplete)&&incomplete.ValueKind==JsonValueKind.True)continue;var name=Short(GameManifestReader.UniqueString(r,"DisplayName"));var path=GameManifestReader.UniqueString(r,"InstallLocation");if(name!=null&&path!=null&&LocalDirectory(path)){confirmedPaths.Add(path.TrimEnd('\\'));var identity=GameManifestReader.EpicIdentity(r);result.Add(new(name,"Epic Games",DriveLabel(path),identity.Id,identity.Build));}}catch{}}}catch{}
        // Manually installed games: limited directory evidence, not proof of installation.
        foreach(var root in GameRoots().Distinct(StringComparer.OrdinalIgnoreCase).Take(40)){try{foreach(var folder in Directory.EnumerateDirectories(root).Take(250)){if(result.Count>=1000)break;if(!LocalDirectory(folder)||confirmedPaths.Contains(folder.TrimEnd('\\')))continue;var name=Short(Path.GetFileName(folder));if(name==null||new[]{"Steam","SteamLibrary","steamapps","common","redist","Launcher","Epic Games","Riot Games","Battle.net","XboxGames","GOG Games","Ubisoft Games"}.Contains(name,StringComparer.OrdinalIgnoreCase))continue;try{var exe=Directory.EnumerateFiles(folder,"*.exe",SearchOption.TopDirectoryOnly).Take(50).Any(f=>LocalFile(f)&&!Regex.IsMatch(Path.GetFileName(f),@"(?i)^(unins|uninstall|setup|install|vc_redist|vcredist|dxsetup|crashreport|launcher)"));if(exe)result.Add(new(name,"Локальная папка (кандидат)",DriveLabel(folder)));}catch{}}}catch{}}
        return result.Distinct().OrderBy(x=>x.Name).Take(1000).ToArray();}
}
