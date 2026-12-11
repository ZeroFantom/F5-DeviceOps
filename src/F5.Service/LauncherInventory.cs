using Microsoft.Win32;
using System.Diagnostics;
using System.Text.RegularExpressions;
using F5.Shared;

// Read-only bounded discovery; no launcher is started, no game is updated.
static class LauncherInventory {
    record Entry(string Name,string? Version,string? Location);
    static string? Short(string? s)=>string.IsNullOrWhiteSpace(s)?null:s.Trim()[..Math.Min(s.Trim().Length,256)];
    static bool Local(string? p)=>p!=null&&Regex.IsMatch(p,@"\A[CD]:\\",RegexOptions.IgnoreCase);
    static bool SafeFile(string p){try{if(!Local(p)||!File.Exists(p))return false;for(string? q=p;q!=null;q=Path.GetDirectoryName(q)){if((File.GetAttributes(q)&FileAttributes.ReparsePoint)!=0)return false;}return true;}catch{return false;}}
    static List<Entry> Entries(){var entries=new List<Entry>();foreach(var view in new[]{RegistryView.Registry32,RegistryView.Registry64}){try{using var h=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view);using var k=h.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");if(k==null)continue;foreach(var n in k.GetSubKeyNames().Take(10000)){using var x=k.OpenSubKey(n);if(x?.GetValue("DisplayName") is string name)entries.Add(new(name,Short(x.GetValue("DisplayVersion") as string),x.GetValue("InstallLocation") as string));}}catch{}}// Inspect loaded Windows user hives, not arbitrary profile files or private account data.
        try{using var users=RegistryKey.OpenBaseKey(RegistryHive.Users,RegistryView.Registry64);foreach(var sid in users.GetSubKeyNames().Where(n=>Regex.IsMatch(n,@"\AS-1-5-21-(?:\d+-){3}\d+\z")).Take(64)){using var uninstall=users.OpenSubKey(sid+@"\Software\Microsoft\Windows\CurrentVersion\Uninstall");if(uninstall==null)continue;foreach(var n in uninstall.GetSubKeyNames().Take(1000)){using var x=uninstall.OpenSubKey(n);if(x?.GetValue("DisplayName") is string name)entries.Add(new(name,Short(x.GetValue("DisplayVersion") as string),x.GetValue("InstallLocation") as string));}}}catch{}return entries;}
    public static InstalledComponent[] Collect(){var entries=Entries();var result=new List<InstalledComponent>();
        var roots=new[]{@"C:\",@"D:\",@"C:\Program Files",@"C:\Program Files (x86)",@"D:\Program Files",@"D:\Program Files (x86)",@"C:\Games",@"D:\Games",@"C:\Игры",@"D:\Игры"};
        void Find(string key,string[] names,string[] relative,string[] localFiles){var matches=entries.Where(x=>names.Contains(x.Name,StringComparer.OrdinalIgnoreCase)).ToArray();var paths=roots.SelectMany(r=>relative.Select(p=>Path.Combine(r,p))).Concat(matches.Where(x=>Local(x.Location)).SelectMany(x=>localFiles.Select(p=>Path.Combine(x.Location!,p)))).Distinct(StringComparer.OrdinalIgnoreCase).Where(SafeFile).Take(20).ToArray();
            // Registry install path for Steam, including custom C/D installations.
            if(key=="steam")foreach(var view in new[]{RegistryView.Registry32,RegistryView.Registry64}){try{using var h=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view);using var s=h.OpenSubKey(@"SOFTWARE\Valve\Steam");if(s?.GetValue("InstallPath") is string root&&Local(root)){var p=Path.Combine(root,"steam.exe");if(SafeFile(p))paths=paths.Append(p).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();}}catch{}}
            var f=paths.FirstOrDefault();var version=matches.Select(x=>x.Version).FirstOrDefault(v=>v!=null);string evidence=matches.Length>0?"Реестр Windows":f!=null?"Исполняемый файл":"Стандартные места C/D; пользовательские установки могут отсутствовать в отчёте";
            if(f!=null){try{var v=FileVersionInfo.GetVersionInfo(f);version=Short(v.ProductVersion)??version;}catch{} }
            if(key=="steam"&&f!=null){try{var manifest=Path.Combine(Path.GetDirectoryName(f)!,"package","steam_client_win32.installed");if(SafeFile(manifest)&&new FileInfo(manifest).Length<=1024*1024){var m=Regex.Match(File.ReadAllText(manifest),"\"version\"\\s+\"([0-9]{10})\"",RegexOptions.IgnoreCase);if(m.Success){version=m.Groups[1].Value;evidence="Steam client manifest";}}}catch{}}
            // Distinguish the new Epic client only when its registry display name explicitly identifies Preview.
            if(key=="epic"&&matches.Any(x=>x.Name.Equals("Epic Games Launcher Preview",StringComparison.OrdinalIgnoreCase))&&!matches.Any(x=>x.Name.Equals("Epic Games Launcher",StringComparison.OrdinalIgnoreCase))){version=matches.First(x=>x.Name.Equals("Epic Games Launcher Preview",StringComparison.OrdinalIgnoreCase)).Version;evidence="Epic Preview registry";}
            if(key=="tlauncher"&&matches.Length>0){version=matches.Select(x=>x.Version).FirstOrDefault(v=>v!=null);evidence="Реестр: версия установщика может отличаться от Java-лаунчера";}
            result.Add(new(key,matches.Length>0||f!=null?"installed":"not-detected",version,null,null,evidence));}
        Find("steam",["Steam"],[ @"Steam\steam.exe" ],["steam.exe"]);
        Find("epic",["Epic Games Launcher","Epic Games Launcher Preview"],[@"Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe",@"Epic Games\Launcher\Portal\Binaries\Win32\EpicGamesLauncher.exe"],[@"Portal\Binaries\Win64\EpicGamesLauncher.exe",@"Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe"]);
        Find("riot",["Riot Client"],[@"Riot Games\Riot Client\RiotClientServices.exe"],["RiotClientServices.exe"]);
        Find("battlenet",["Battle.net","Battle.net Desktop App"],[@"Battle.net\Battle.net.exe"],["Battle.net.exe"]);
        Find("tlauncher",["TLauncher"],[@"TLauncher\TLauncher.exe"],["TLauncher.exe"]);
        Find("ea-app",["EA app"],[@"Electronic Arts\EA Desktop\EA Desktop\EADesktop.exe"],["EADesktop.exe",@"EA Desktop\EADesktop.exe"]);
        Find("ubisoft",["Ubisoft Connect","Uplay"],[@"Ubisoft\Ubisoft Game Launcher\UbisoftConnect.exe"],["UbisoftConnect.exe"]);
        Find("gog",["GOG GALAXY","GOG Galaxy 2.0"],[@"GOG Galaxy\GalaxyClient.exe"],["GalaxyClient.exe"]);
        return result.ToArray();
    }
}
