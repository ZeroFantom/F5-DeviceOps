using F5.Shared;
using Microsoft.Win32;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;

namespace F5.AgentInternal;

internal static partial class PcLighting {
    const string Settings=@"Software\F5-DeviceOps\Lighting";
    const string Run=@"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Approved=@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    static readonly string[] SignalApps=["SignalRgbLauncher","SignalRgb"];
    static readonly string[] FuryApps=["FURY CTRL","Kingston FURY CTRL","FURYCTRL"];
    static readonly string[] MsiApps=["MSI Center","MSICenter","DCv2","LEDKeeper2"];
    static bool Under(string path,Environment.SpecialFolder root,string folder){
        var dir=Environment.GetFolderPath(root);
        return dir.Length!=0&&path.StartsWith(Path.Combine(dir,folder),StringComparison.OrdinalIgnoreCase);
    }
    static bool KnownApp(string path,string key){
        if(!Path.IsPathFullyQualified(path)||!string.Equals(Path.GetFileName(path),key+".exe",StringComparison.OrdinalIgnoreCase))return false;
        try{if(!string.Equals(path,Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase))return false;}
        catch(Exception e) when(e is IOException or ArgumentException or NotSupportedException){return false;}
        bool Product(string prefix)=>Under(path,Environment.SpecialFolder.ProgramFiles,prefix)||Under(path,Environment.SpecialFolder.ProgramFilesX86,prefix);
        if(key.Equals("OpenRGB",StringComparison.OrdinalIgnoreCase))
            return string.Equals(path,OpenRgbMachine.Exe,StringComparison.OrdinalIgnoreCase)||Product(@"OpenRGB\");
        if(MsiApps.Contains(key,StringComparer.OrdinalIgnoreCase))
            return Product(@"MSI\MSI Center\")||Product(@"WindowsApps\9426MICRO-STARINTERNATION.MSICenter_");
        if(SignalApps.Contains(key,StringComparer.OrdinalIgnoreCase))
            return Product(@"SignalRGB\")||Product(@"WhirlwindFX\")||Under(path,Environment.SpecialFolder.LocalApplicationData,@"VortxEngine\");
        return FuryApps.Contains(key,StringComparer.OrdinalIgnoreCase)&&(Product(@"Kingston\")||Product(@"Kingston FURY CTRL\")||
            Product(@"WindowsApps\KingstonTechnology")||Product(@"WindowsApps\KingstonDigital"));
    }
    static async Task Close(string key,Func<bool> permitted,CancellationToken ct){
        using var self=Process.GetCurrentProcess();
        var all=Process.GetProcessesByName(key);
        try{
            foreach(var p in all){
                if(p.HasExited||p.SessionId!=self.SessionId)continue;
                // Pin the process handle before path validation, including a tray-only process.
                _=p.Handle;
                var path=p.MainModule?.FileName;
                if(path==null||!KnownApp(path,key)&&!(MsiApps.Contains(key)&&GuestAppPilot.Trusted(p,"msi",true)))
                    throw new InvalidOperationException($"Не подтверждено приложение {key}. Закройте его вручную.");
                Check(permitted,ct);
                if(p.CloseMainWindow()){
                    try{await p.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(2),ct);}
                    catch(TimeoutException){}
                }
                if(p.HasExited)continue;
                Check(permitted,ct);
                if(!string.Equals(p.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase)||p.SessionId!=self.SessionId)
                    throw new InvalidOperationException("Во время переключения изменился процесс подсветки.");
                p.Kill(entireProcessTree:false);
                await p.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(4),ct);
            }
        }catch(Exception e) when(e is System.ComponentModel.Win32Exception {NativeErrorCode:5} or UnauthorizedAccessException){
            throw new InvalidOperationException($"Windows отказала в доступе к {key}. Закройте приложение вручную и повторите попытку.",e);
        }finally{foreach(var p in all)p.Dispose();}
    }
    static async Task Services(bool open,CancellationToken ct){
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await using var pipe=new NamedPipeClientStream(".",LocalTransport.PipeName,PipeAccessRights.ReadWrite|PipeAccessRights.Synchronize,
            PipeOptions.Asynchronous,TokenImpersonationLevel.Identification,HandleInheritability.None);
        await pipe.ConnectAsync(2500,timeout.Token);
        await LocalTransport.Write(pipe,new LocalAgentRequest("","","RGB",open?"openrgb":"msi",null),timeout.Token);
        var reply=await LocalTransport.Read<LocalAgentReply>(pipe,timeout.Token);
        if(reply.Status!=200)throw new InvalidOperationException("Служба F5 не подтвердила переключение MSI Center. Проверьте версию службы и журнал.");
    }
    static bool PauseStartup(string key,bool open)=>open||SignalApps.Contains(key,StringComparer.OrdinalIgnoreCase)||
        key.Equals("OpenRGB",StringComparison.OrdinalIgnoreCase);
    // Agent already starts at logon. Let it sequence the server after MSI stops,
    // instead of adding a second competing Run command. Only pause recognised
    // startup entries, and only undo a pause we applied to the same entry.
    static void Startup(bool open){
        using var run=Registry.CurrentUser.OpenSubKey(Run);
        if(run==null)return;
        using var backup=Registry.CurrentUser.CreateSubKey(Settings+@"\Paused");
        using var approved=Registry.CurrentUser.CreateSubKey(Approved);
        foreach(var name in run.GetValueNames()){
            if(run.GetValue(name) is not string command||name.Length==0)continue;
            var text=command.Trim();
            var end=text.IndexOf(".exe",StringComparison.OrdinalIgnoreCase);
            if(end<0)continue;
            var path=text[..(end+4)].TrimStart('"');
            var key=Path.GetFileNameWithoutExtension(path);
            if(!KnownApp(path,key))continue;
            bool pause=PauseStartup(key,open);
            var enabled=StartupInspection.Enabled(approved.GetValue(name));
            string fingerprint=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(command)));
            if(pause&&enabled==true){
                backup.SetValue(name,fingerprint);
                approved.SetValue(name,StartupInspection.State(false),RegistryValueKind.Binary);
            }else if(!pause&&enabled==false&&backup.GetValue(name) as string==fingerprint){
                approved.SetValue(name,StartupInspection.State(true),RegistryValueKind.Binary);backup.DeleteValue(name,false);
            }
        }
    }
}
