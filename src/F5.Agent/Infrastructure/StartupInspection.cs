using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
using Microsoft.Win32;
using System.Security.Cryptography;
using System.Text;

namespace F5.AgentInternal;

// Inspect existing entries. Only approved, signed Run products can be toggled.
// No executable, arguments, value names or filesystem paths are accepted from the network.
internal static class StartupInspection {
    const string Run=@"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Approved=@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    static string Section(string source)=>Approved+(source switch{
        "run" or "machine-run"=>"Run","machine-run32"=>"Run32",
        "folder" or "common-folder"=>"StartupFolder",_=>throw new InvalidDataException()
    });
    internal static bool? Enabled(object? value)=>value switch{
        null=>true,
        byte[] {Length:12} b when b[1]==0&&b[2]==0&&b[3]==0=>b[0] switch{2=>true,3=>false,_=>null},
        _=>null
    };
    internal static byte[] State(bool enabled){
        var bytes=new byte[12];
        bytes[0]=(byte)(enabled?2:3);
        if(!enabled)BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(bytes,4);
        return bytes;
    }
    internal static void SelfTest(){
        LightingRestore.SelfTest().GetAwaiter().GetResult();
        const string app="9426MICRO-STARINTERNATION.MSICenter_kzh8wxbdkxb8p!App";
        const string local=@"C:\Users\Pilot\AppData\Local", mirror=@"D:\metadata\C\Users\Pilot\AppData\Local\Epic Games\Launcher\EpicGamesLauncher.exe";
        bool Epic(string command,string profile=local)=>Verified("run","Epic Games Launcher",command,
            (path,kind,quoted)=>path==mirror&&kind=="epic"&&quoted==command.StartsWith('"'),profile);
        if(!Epic(mirror+" --autostart")||!Epic("\""+mirror+"\" --autostart")||
           Epic(mirror+" --autostart --extra")||Epic(mirror+" --autostart",local.Replace("Pilot","Another"))||
           Epic(mirror+" --autostart",@"\\server\share")||Epic(mirror+" --autostart",local+@"\..")||
           Verified("run","Epic Games Launcher",mirror+" --autostart",(_,_,_)=>false,local))
            throw new InvalidDataException("Epic startup must match this user's verified profile mirror");
        if(Enabled(State(true))!=true||Enabled(State(false))!=false||Enabled(null)!=true||
           Enabled(new byte[12])!=null||Enabled(new byte[]{3})!=null||Enabled("2")!=null||
           !LightingSetup.ValidAppId(app)||LightingSetup.ValidAppId(app+" /other")||
           !MaintenanceJobs.Valid(CommandId.RgbSetupMsi,null)||MaintenanceJobs.Valid(CommandId.RgbSetupGhub,"#112233"))
            throw new InvalidDataException("Startup and lighting scenario contract");
        const string command=@"""D:\Program Files (x86)\Steam\steam.exe"" -silent";
        bool Check(string name,string value,string product="steam",string source="run")=>
            Verified(source,name,value,(_,k,_)=>k==product);
        if(!Check("Steam",command)||Check("Steam",command,"wrong-publisher")||Check("Steam",command+" extra")||
           !Check("GogGalaxy",@"D:\Program Files (x86)\GOG Galaxy\GalaxyClient.exe /launchViaAutoStart","gog")||
           !Check("RiotClient",@"D:\Riot Games\Riot Client\RiotClientServices.exe --launch-background-mode","riot")||
           !Check("Epic Games Launcher",@"C:\Program Files (x86)\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe --autostart","epic")||
           !Check("Logitech G HUB",@"""C:\Program Files\LGHUB\lghub.exe"" --background","ghub","machine-run")||
           Check("Steam",command,"steam","machine-run")||Check("Steam",command.Replace(@"D:\",@"E:\"))||
           Check("Steam",command.Replace("Steam\\steam","Downloads\\steam"))||
           Check("GogGalaxy",@"D:\Games\GalaxyClient.exe /launchViaAutoStart","gog")||
           !Ambiguous(@"D:\Program Files\GOG Galaxy\GalaxyClient.exe",candidate=>candidate==@"D:\Program.exe")||
           Ambiguous(@"D:\Program Files\GOG Galaxy\GalaxyClient.exe",_=>false)||
           Limit("machine-run","Logitech G HUB","",true,true,false)!="access"||
           Check("F5.Agent",command)||Check("SecurityHealth",command)||Check("VPN",command)||
           Check("Steam","unknown.exe")||Section("machine-run32")!=Approved+"Run32"||
           Limit("machine-run","Steam",command,true,true,true)!="shared"||
           Limit("folder","Steam",command,true,true,true)!="folder"||
           Limit("run","Steam",command,null,true,true)!="unknown"||
           Limit("run","Steam",command,true,false,true)!="session"||
           Package("Example.App\tExample.App_1.0.0.0_neutral__publisher\tStartup") is not {Source:"msix",Enabled:null,CanChange:false}||
           Package("Example.App\tbad\t")!=null||
           Item("run","Steam",command,true,null).Id==Item("run","Steam",command,false,null).Id)
            throw new InvalidDataException("Startup source or protected entry policy");
        Console.WriteLine("PASS: StartupApproved, signed launcher scope, G HUB permissions, MSIX read-only, lighting scenarios");
    }
    static bool ValidName(string name)=>!string.IsNullOrWhiteSpace(name)&&name.Length<=160&&!name.Any(c=>
        char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format);
    static StartupItem Item(string source,string name,string identity,bool? enabled,string? restriction){
        var id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{source}\0{name}\0{identity}\0{enabled}")));
        return new(id,source,name,enabled,restriction==null,restriction);
    }
    // Match the whole existing command against fixed local products. Never parse an
    // arbitrary path from a Run value, follow shortcuts or accept extra arguments.
    static bool Verified(string source,string name,string command,Func<string,string,bool,bool> verify,string? local=null){
        if(!StartupItem.AllowedName(source,name))return false;
        (string kind,string[] files,string option) product=name.ToUpperInvariant() switch{
            "STEAM"=>("steam",[@"Steam\steam.exe"]," -silent"),
            "GOGGALAXY"=>("gog",[@"GOG Galaxy\GalaxyClient.exe"]," /launchViaAutoStart"),
            "RIOTCLIENT"=>("riot",[@"Riot Games\Riot Client\RiotClientServices.exe"]," --launch-background-mode"),
            "EPIC GAMES LAUNCHER"=>("epic",[@"Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe",
                @"Epic Games\Launcher\Portal\Binaries\Win32\EpicGamesLauncher.exe",@"Epic Games\Launcher\EpicGamesLauncher.exe"]," --autostart"),
            "MSI CENTER"=>("msi",[@"MSI\MSI Center\MSI Center.exe"],""),
            _=>("ghub",[@"LGHUB\lghub.exe"]," --background")
        };
        // The club image can mirror the active user's LocalAppData on D:. Build
        // both candidates locally, never take the profile or path from Run.
        if(source=="run"&&product.kind=="epic"){
            local??=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if(System.Text.RegularExpressions.Regex.IsMatch(local,@"\A[Cc]:\\Users\\[^\\/:*?""<>|\x00-\x1F]+\\AppData\\Local\z",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant)
                &&Path.GetFullPath(local).Equals(local,StringComparison.OrdinalIgnoreCase)){
                foreach(var root in new[]{local,@"D:\metadata\C"+local[2..]}){
                    var candidate=Path.Combine(root,@"Epic Games\Launcher\EpicGamesLauncher.exe");
                    if(command.Equals("\""+candidate+"\""+product.option,StringComparison.OrdinalIgnoreCase))
                        return verify(candidate,product.kind,true);
                    if(command.Equals(candidate+product.option,StringComparison.OrdinalIgnoreCase))
                        return verify(candidate,product.kind,false);
                }
            }
        }
        foreach(var drive in new[]{@"C:\",@"D:\"})
        foreach(var prefix in new[]{@"Program Files\",@"Program Files (x86)\",""})
        foreach(var file in product.files){
            if(prefix.Length==0&&product.kind is "ghub" or "msi")continue;
            var path=drive+prefix+file;
            var quoted="\""+path+"\"";
            if(command.Equals(quoted+product.option,StringComparison.OrdinalIgnoreCase)||
                source=="run"&&command.Equals(quoted,StringComparison.OrdinalIgnoreCase))
                return verify(path,product.kind,true);
            if(product.kind is "gog" or "riot" or "epic"&&command.Equals(path+product.option,StringComparison.OrdinalIgnoreCase))
                return verify(path,product.kind,false);
        }
        return false;
    }
    static bool Ambiguous(string path,Func<string,bool> exists){
        for(int i=path.IndexOf(' ');i>=0;i=path.IndexOf(' ',i+1))
            if(exists(path[..i]+".exe"))return true;
        return false;
    }
    static bool Signed(string path,string kind,bool quoted){
        static bool Exists(string candidate){
            try{_ = File.GetAttributes(candidate);return true;}
            catch(FileNotFoundException){return false;}
        }
        try{
            if(!SoftwareInventory.LocalPath(path,false)||!quoted&&Ambiguous(path,Exists))return false;
            LauncherWorkflow.RequireOrdinaryFile(path);
            return GuestAppPilot.Signed(path,kind);
        }
        catch(Exception e) when(e is not OutOfMemoryException){return false;}
    }
    static string? Limit(string source,string name,string command,bool? enabled,bool session,bool access){
        if(source=="msix")return "package";
        if(source=="folder")return "folder";
        if(source!="run"&&!StartupItem.AllowedName(source,name))return "shared";
        if(!enabled.HasValue)return "unknown";
        if(!StartupItem.AllowedName(source,name))return "protected";
        if(!session)return "session";
        if(!access)return "access";
        return Verified(source,name,command,Signed)?null:"unverified";
    }
    static RegistryKey? WriteKey(string source){
        using var hive=RegistryKey.OpenBaseKey(source switch{
            "run"=>RegistryHive.CurrentUser,"machine-run"=>RegistryHive.LocalMachine,_=>throw new InvalidDataException()
        },RegistryView.Registry64);
        return hive.OpenSubKey(Section(source),RegistryKeyPermissionCheck.ReadWriteSubTree,
            System.Security.AccessControl.RegistryRights.QueryValues|System.Security.AccessControl.RegistryRights.SetValue);
    }
    static bool Writable(string source){
        try{using var key=WriteKey(source);return key!=null;}
        catch(Exception e) when(e is not OutOfMemoryException){return false;}
    }

    // Read public package declarations only. The manifest's Enabled attribute is a
    // default, not the current user's choice. Never infer state from a running app.
    static StartupItem? Package(string line){
        var parts=line.Split('\t');
        if(parts.Length!=3||parts.Any(x=>x.Length==0||x.Length>180||x.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c is not ('.' or '-' or '_'))))return null;
        var name=parts[0]+" · "+parts[2];
        return ValidName(name)?Item("msix",name,line,null,"package"):null;
    }
    static StartupItem[] PackageTasks(){
        const string script="""
            $ErrorActionPreference='Stop'
            [Console]::OutputEncoding=[Text.Encoding]::UTF8
            Get-AppxPackage -PackageTypeFilter Main | Select-Object -First 512 | ForEach-Object {
              $p=$_
              try {
                $m=Get-AppxPackageManifest -Package $p.PackageFullName
                foreach($t in $m.SelectNodes("//*[local-name()='Extension' and @Category='windows.startupTask']/*[local-name()='StartupTask' and @TaskId]")){
                  [Console]::WriteLine($p.Name+"`t"+$p.PackageFullName+"`t"+$t.GetAttribute('TaskId'))
                }
              } catch {}
            }
            """;
        var info=new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,WorkingDirectory=Environment.SystemDirectory
        };
        info.Environment["PSModulePath"]=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\Modules");
        foreach(var arg in new[]{"-NoProfile","-NonInteractive","-Command",script})info.ArgumentList.Add(arg);
        using var p=System.Diagnostics.Process.Start(info)??throw new IOException();
        var output=p.StandardOutput.ReadToEndAsync();
        var errors=p.StandardError.ReadToEndAsync();
        if(!p.WaitForExit(12000)){p.Kill();return [];}
        if(p.ExitCode!=0||!Task.WaitAll([output,errors],1000))return [];
        return output.Result.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries).Select(Package).OfType<StartupItem>().Take(256).ToArray();
    }
    static readonly object packageLock=new();
    static DateTimeOffset refreshAfter;
    static Task<StartupItem[]>? scan;
    static StartupItem[] Packages(){
        lock(packageLock){
            if(scan==null||scan.IsCompleted&&DateTimeOffset.UtcNow>=refreshAfter){
                refreshAfter=DateTimeOffset.UtcNow.AddMinutes(2);
                scan=Task.Run(()=>{try{return PackageTasks();}catch(Exception e) when(e is not OutOfMemoryException){return Array.Empty<StartupItem>();}});
            }
            return scan.IsCompletedSuccessfully?scan.Result:[];
        }
    }
    static StartupItem[] List(bool session){
        var rows=new List<StartupItem>();
        void Source(string source,RegistryHive hive,RegistryView view=RegistryView.Registry64){
            try{
                var access=session&&source is ("run" or "machine-run")&&Writable(source);
                using var root=RegistryKey.OpenBaseKey(hive,view);
                using var native=RegistryKey.OpenBaseKey(hive,RegistryView.Registry64);
                using var approved=native.OpenSubKey(Section(source));
                void Add(string name,string value){
                    var enabled=Enabled(approved?.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames));
                    rows.Add(Item(source,name,value,enabled,Limit(source,name,value,enabled,session,access)));
                }
                if(source is "folder" or "common-folder"){
                    var folder=Environment.GetFolderPath(source=="folder"?Environment.SpecialFolder.Startup:Environment.SpecialFolder.CommonStartup);
                    if(!SoftwareInventory.LocalPath(folder,true))return;
                    foreach(var file in new DirectoryInfo(folder).EnumerateFiles().Take(1024)){
                        if(!ValidName(file.Name)||file.Name.Equals("desktop.ini",StringComparison.OrdinalIgnoreCase)||
                            (file.Attributes&FileAttributes.ReparsePoint)!=0)continue;
                        Add(file.Name,$"{file.Length}/{file.LastWriteTimeUtc.Ticks}");
                    }
                }else{
                    using var run=root.OpenSubKey(Run);
                    if(run==null)return;
                    foreach(var name in run.GetValueNames().Where(ValidName).Take(1024))
                        if(run.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) is string {Length:>0} value)
                            Add(name,value);
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        }
        Source("run",RegistryHive.CurrentUser);
        Source("folder",RegistryHive.CurrentUser);
        Source("machine-run",RegistryHive.LocalMachine);
        if(Environment.Is64BitOperatingSystem)Source("machine-run32",RegistryHive.LocalMachine,RegistryView.Registry32);
        Source("common-folder",RegistryHive.LocalMachine);
        rows.AddRange(Packages());
        return rows.DistinctBy(x=>x.Id).OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).Take(256).ToArray();
    }
    internal static ProcessReport Read(ProcessLease lease,Func<bool> permitted){
        var change=lease.Change;
        ProcessReport Report(StartupItem[]? items,string? message)=>new(lease.Id,[],change?.RequestId,message,Startup:items);
        bool Allowed()=>permitted()&&GuestUiAutomation.GuestDesktop();
        try{
            var rows=List(Allowed());
            if(change==null)return Report(rows,null);
            var row=rows.SingleOrDefault(x=>x.Id==change.Id);
            if(row==null||!row.Editable()||row.Enabled!=!change.Enabled)return Report(rows,"Запись изменилась или доступна только для чтения.");
            using var approval=WriteKey(row.Source);
            if(approval==null||!List(Allowed()).Contains(row)||!Allowed())return Report(List(false),"Состояние изменилось. Повторите проверку.");
            approval.SetValue(row.Name,State(change.Enabled),RegistryValueKind.Binary);
            rows=List(Allowed());
            var ok=rows.Any(x=>x.Source==row.Source&&x.Name==row.Name&&x.Enabled==change.Enabled&&x.Editable());
            return Report(rows,ok?"Изменение подтверждено. Вступит в силу при следующем входе.":"Изменение не подтверждено.");
        }catch(Exception e) when(e is not OutOfMemoryException){return Report(null,"Не удалось проверить автозагрузку Windows.");}
    }
}
