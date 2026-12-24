using System.Runtime.InteropServices;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal;
internal static class DesktopShortcutRepair {
    internal static bool Local(string p){
        try{
            return p.Length>=3&&char.IsAsciiLetter(p[0])&&p[1]==':'&&p[2]=='\\'&&p.IndexOf(':',2)<0&&
                string.Equals(Path.GetFullPath(p),p,StringComparison.OrdinalIgnoreCase)&&
                new DriveInfo(p[..3]) is {DriveType:DriveType.Fixed,IsReady:true};
        }catch(Exception e)when(e is IOException or ArgumentException or UnauthorizedAccessException){return false;}
    }
    internal static bool NoLinks(string p){
        try{
            // Check ancestors first. Opening a descendant through an unverified junction can touch a remote volume.
            if(!Local(p))return false;
            var chain=new Stack<string>();
            for(string? q=p;q!=null;q=Path.GetDirectoryName(q))chain.Push(q);
            while(chain.Count>0)if((File.GetAttributes(chain.Pop())&FileAttributes.ReparsePoint)!=0)return false;
            return true;
        }catch(Exception e)when(e is IOException or ArgumentException or UnauthorizedAccessException){return false;}
    }
    static IEnumerable<string> Roots(){
        foreach(var p in new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs")})if(Directory.Exists(p))yield return p;
        foreach(var d in DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed&&d.IsReady))foreach(var name in DesktopAppearance.ProgramRoots){var p=Path.Combine(d.RootDirectory.FullName,name);if(Directory.Exists(p))yield return p;}
    }
    static (string[] matches,bool complete) Find(string name){
        var stack=new Stack<string>(Roots().Distinct(StringComparer.OrdinalIgnoreCase));var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var matches=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stop=DateTime.UtcNow.AddSeconds(12);int visited=0;bool complete=true;
        while(stack.Count>0){
            if(++visited>20000||DateTime.UtcNow>=stop)return(matches.ToArray(),false);
            var p=stack.Pop();if(!seen.Add(p))continue;
            try{
                if(!NoLinks(p)){complete=false;continue;}
                foreach(var f in Directory.EnumerateFiles(p,name,SearchOption.TopDirectoryOnly))if(Path.GetFileName(f).Equals(name,StringComparison.OrdinalIgnoreCase)&&NoLinks(f))matches.Add(f);
                foreach(var d in Directory.EnumerateDirectories(p)){if((File.GetAttributes(d)&FileAttributes.ReparsePoint)==0&&!new[]{"WindowsApps","ModifiableWindowsApps","WpSystem"}.Contains(Path.GetFileName(d),StringComparer.OrdinalIgnoreCase))stack.Push(d);}
            }catch(UnauthorizedAccessException){complete=false;}catch(IOException){complete=false;}
        }
        return(matches.ToArray(),complete);
    }
    // Prefer a registered App Paths entry or installed product path. No guessing
    // when several equally plausible local executables are present.
    internal static string? Resolve(string name,string parent,(string[] matches,bool complete)? search=null)=>Resolve(name,parent,search,out _);
    internal static string? Resolve(string name,string parent,(string[] matches,bool complete)? search,out bool confirmedAbsent){
        confirmedAbsent=false;
        if(!DesktopContentRules.Segment(name)||!name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||!DesktopContentRules.Segment(parent))return null;
        var registry=new HashSet<string>(StringComparer.OrdinalIgnoreCase);bool registryComplete=true;
        foreach(var hive in new[]{Microsoft.Win32.RegistryHive.LocalMachine,Microsoft.Win32.RegistryHive.CurrentUser})
            foreach(var view in new[]{Microsoft.Win32.RegistryView.Registry64,Microsoft.Win32.RegistryView.Registry32})
                try{
                    using var root=Microsoft.Win32.RegistryKey.OpenBaseKey(hive,view);
                    using var key=root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\"+name);
                    if(key?.GetValue(null) is string value){
                        var p=Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
                        if(Local(p)&&File.Exists(p)&&NoLinks(p)&&Path.GetFileName(p).Equals(name,StringComparison.OrdinalIgnoreCase))registry.Add(p);
                    }
                }catch{registryComplete=false;}
        if(registry.Count==1)return registry.Single();
        if(registry.Count>1)return null;
        var found=search??Find(name);if(!found.complete)return null;
        confirmedAbsent=registryComplete&&found.matches.Length==0;
        var preferred=found.matches.Where(p=>string.Equals(Path.GetFileName(Path.GetDirectoryName(p)),parent,StringComparison.OrdinalIgnoreCase)).ToArray();
        return preferred.Length==1?preferred[0]:preferred.Length==0&&found.matches.Length==1?found.matches[0]:null;
    }
    internal static string Run(string folder,string jobId,bool quarantine=false){
        var desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);if(!Local(desktop)||!NoLinks(desktop))throw new IOException("Рабочий стол не является доступной локальной папкой.");
        var backup=Path.Combine(folder,"shortcut-backups",jobId);if(Directory.Exists(backup))throw new IOException("Предыдущая попытка уже сохранена.");Directory.CreateDirectory(backup);
        var shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;int repaired=0,removed=0,skipped=0,healthy=0;var report=new List<object>();var deadline=DateTime.UtcNow.AddSeconds(40);
        var cache=new Dictionary<string,(string[] matches,bool complete)>(StringComparer.OrdinalIgnoreCase);
        try{
            foreach(var link in Directory.EnumerateFiles(desktop,"*.lnk",SearchOption.TopDirectoryOnly).Take(500)){
                if(DateTime.UtcNow>=deadline||!DesktopShell.CommandReady()){skipped++;break;}
                if(!NoLinks(link)){skipped++;continue;}object? shortcut=null;
                try{
                    dynamic s=shortcut=((dynamic)shell).CreateShortcut(link);
                    string old=Environment.ExpandEnvironmentVariables((string)s.TargetPath);
                    if(!Local(old)||!Path.GetExtension(old).Equals(".exe",StringComparison.OrdinalIgnoreCase)){skipped++;continue;}
                    if(File.Exists(old)&&NoLinks(old)){healthy++;continue;}
                    var name=Path.GetFileName(old);if(!TransferSafeName(name)){skipped++;continue;}
                    if(!cache.TryGetValue(name,out var found))cache[name]=found=Find(name);
                    if(!DesktopShell.CommandReady()){skipped++;break;}
                    var parent=Path.GetFileName(Path.GetDirectoryName(old));
                    var dest=Path.Combine(backup,Path.GetFileName(link));
                    var resolved=Resolve(name,parent??"",found,out var confirmedAbsent);
                    if(!DesktopShell.CommandReady()){skipped++;break;}
                    if(resolved!=null){
                        File.Copy(link,dest,false);
                        try{string wd=(string)s.WorkingDirectory;s.TargetPath=resolved;if(string.Equals(Environment.ExpandEnvironmentVariables(wd),Path.GetDirectoryName(old),StringComparison.OrdinalIgnoreCase))s.WorkingDirectory=Path.GetDirectoryName(resolved);s.Save();if(!File.Exists(resolved))throw new IOException("Цель исчезла.");}
                        catch{File.Copy(dest,link,true);throw;}
                        repaired++;report.Add(new{name=Path.GetFileName(link),state="repaired",old,target=resolved});
                    }else if(quarantine&&confirmedAbsent){
                        // Move only the dead .lnk, never the application or any document.
                        File.Move(link,dest,false);removed++;report.Add(new{name=Path.GetFileName(link),state="quarantined",old});
                    }else skipped++;
                }catch{skipped++;}finally{if(shortcut!=null&&Marshal.IsComObject(shortcut))Marshal.ReleaseComObject(shortcut);}
            }
        }finally{if(Marshal.IsComObject(shell))Marshal.ReleaseComObject(shell);File.WriteAllText(Path.Combine(backup,"report.json"),JsonSerializer.Serialize(report));}
        return $"Исправлено: {repaired}; убрано в резервную папку: {removed}; исправных: {healthy}; пропущено: {skipped}. Общий рабочий стол, интернет-ссылки, MSI и неоднозначные цели не изменялись.";
    }
    internal static bool TransferSafeName(string s)=>s.Length is >4 and <=180&&s.IndexOfAny(Path.GetInvalidFileNameChars())<0&&!s.Contains('*')&&!s.Contains('?');
}
