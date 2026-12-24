using F5.Shared;
using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace F5.AgentInternal;

// Optional, bounded catalogue for the desktop editor. Read local application registrations
// and shared Start menu links only. Never enumerate private documents or desktop folders.
internal static class DesktopPrograms {
    const int Limit=500;
    static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
    static void Add(Dictionary<string,DesktopProgram> items,string name,string path,Func<string,bool> available){
        path=path.Trim().Trim('"');
        var entry=new DesktopProgram(name.Trim(),path);
        if(items.Count>=Limit||items.ContainsKey(path)||!DesktopAppearance.ValidProgram(entry))return;
        var file=path[(path.LastIndexOf('\\')+1)..];
        if(file.StartsWith("unins",StringComparison.OrdinalIgnoreCase)||file.Equals("setup.exe",StringComparison.OrdinalIgnoreCase)||
           !available(path))return;
        items.Add(path,entry);
    }
    static bool Available(string path)=>DesktopShortcutRepair.Local(path)&&Same.Equals(Path.GetFullPath(path),path)&&
        DesktopShortcutRepair.NoLinks(path)&&File.Exists(path)&&
        (File.GetAttributes(path)&(FileAttributes.Hidden|FileAttributes.System|FileAttributes.Offline))==0;
    internal static DesktopProgram[] Collect(){
        if(!OperatingSystem.IsWindows())return [];
        var items=new Dictionary<string,DesktopProgram>(Same);
        var timer=Stopwatch.StartNew();
        bool Full()=>items.Count>=Limit||timer.ElapsedMilliseconds>3500;
        // The common Start menu supplies readable names, including localized names.
        object? shell=null;
        try{
            var folder=Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
            if(DesktopShortcutRepair.Local(folder)&&DesktopShortcutRepair.NoLinks(folder)){
                shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
                var options=new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=4,IgnoreInaccessible=true,
                    AttributesToSkip=FileAttributes.System|FileAttributes.Hidden|FileAttributes.ReparsePoint|FileAttributes.Offline};
                foreach(var file in Directory.EnumerateFiles(folder,"*.lnk",options).Take(1000)){
                    if(Full())break;
                    object? shortcut=null;
                    try{
                        if(!DesktopShortcutRepair.NoLinks(file)||new FileInfo(file).Length>1024*1024)continue;
                        shortcut=((dynamic)shell).CreateShortcut(file);
                        dynamic link=shortcut!;
                        if(!string.IsNullOrWhiteSpace((string?)link.Arguments))continue;
                        if(link.TargetPath is string path)Add(items,Path.GetFileNameWithoutExtension(file),Environment.ExpandEnvironmentVariables(path),Available);
                    }catch(Exception e)when(Recoverable(e)){ /* Skip unreadable or broken links. */ }
                    finally{if(shortcut!=null&&Marshal.IsComObject(shortcut))Marshal.ReleaseComObject(shortcut);}
                }
            }
        }catch(Exception e)when(Recoverable(e)){ /* App Paths remains available without the shell. */ }
        finally{if(shell!=null&&Marshal.IsComObject(shell))Marshal.ReleaseComObject(shell);}
        foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32}){
            if(Full())break;
            try{
                using var hive=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view);
                using var apps=hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
                if(apps==null)continue;
                foreach(var file in apps.GetSubKeyNames().Take(1000)){
                    if(Full())break;
                    if(!file.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))continue;
                    try{
                        using var key=apps.OpenSubKey(file);
                        if(key?.GetValue(null) is string value){
                            var path=Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
                            if(Same.Equals(Path.GetFileName(path),file))Add(items,Path.GetFileNameWithoutExtension(file),path,Available);
                        }
                    }catch(Exception e)when(Recoverable(e)){ /* One unavailable registration must not break capture. */ }
                }
            }catch(Exception e)when(Recoverable(e)){ /* Check the other registry view. */ }
        }
        return items.Values.OrderBy(e=>e.Name,Same).ToArray();
    }
    static bool Recoverable(Exception e)=>e is IOException or UnauthorizedAccessException or ExternalException or
        ArgumentException or NotSupportedException or System.Security.SecurityException or TypeLoadException or
        InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException;

    internal static void SelfTest(){
        var items=new Dictionary<string,DesktopProgram>(Same);
        void Check(string path)=>Add(items,"Steam",path,p=>!p.Contains("Missing"));
        Check(@"""D:\Games\Steam\steam.exe""");
        Check(@"D:\Games\STEAM\Steam.exe");
        Check(@"D:\Games\Steam\steam.exe -silent");
        Check(@"C:\Program Files\Missing\Missing.exe");
        Check(@"D:\Games\Steam\unins001.exe");
        Check(@"\\NAS\Games\Steam\steam.exe");
        Check(@"C:\Users\Guest\Downloads\Demo.exe");
        if(items.Count!=1||items.Values.Single().Target!=@"D:\Games\Steam\steam.exe")
            throw new Exception("Invalid desktop program suggestion");
        Console.WriteLine("PASS: local desktop program catalogue, duplicate and unavailable targets");
    }
}
