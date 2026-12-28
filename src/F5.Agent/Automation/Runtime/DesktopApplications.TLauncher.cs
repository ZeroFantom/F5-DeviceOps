using System.Runtime.InteropServices;
using F5.Shared;
using Microsoft.Win32.SafeHandles;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    /// <summary>Проверяет доступ текущего гостя к starter. Не создаёт файлы, не меняет права и не раскрывает путь профиля.</summary>
    internal static string TLauncherStarterStatus(){
        if(!GuestUiAutomation.GuestDesktop())return "starter-unconfirmed";
        try{
            var roaming=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if(!SoftwareInventory.LocalPath(roaming,true))return "starter-unconfirmed";
            var app=Path.Combine(roaming,".tlauncher");
            if(!SoftwareInventory.LocalPath(app,true))return TLauncherDirectoryIssue(app);
            var starter=Path.Combine(app,"starter");
            if(!SoftwareInventory.LocalPath(starter,true))return TLauncherDirectoryIssue(starter);
            const uint listDirectory=1,addFile=2,addDirectory=4,openExisting=3;
            const uint directoryHandle=0x02000000,openReparsePoint=0x00200000;
            using var handle=OpenStarter(starter,listDirectory|addFile|addDirectory,
                FileShare.ReadWrite|FileShare.Delete,IntPtr.Zero,openExisting,directoryHandle|openReparsePoint,IntPtr.Zero);
            if(handle.IsInvalid)return StarterError(Marshal.GetLastWin32Error());
            return GuestUiAutomation.GuestDesktop()&&SoftwareInventory.LocalPath(starter,true)
                ?"starter-ready":"starter-unconfirmed";
        }catch(UnauthorizedAccessException){return "starter-access-denied";}
        catch(Exception e) when(e is IOException or ArgumentException or System.Security.SecurityException){
            return "starter-unconfirmed";
        }
    }

    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern SafeFileHandle OpenStarter(string path,uint access,FileShare share,IntPtr security,uint mode,uint flags,IntPtr template);

    // Check only the immediate child of an already verified local directory. Never traverse a link.
    static string TLauncherDirectoryIssue(string child){
        try{
            _=File.GetAttributes(child);
            return "starter-unconfirmed";
        }catch(FileNotFoundException){return "starter-missing";}
        catch(DirectoryNotFoundException){return "starter-missing";}
    }

    static string StarterError(int code)=>code switch{
        2 or 3=>"starter-missing",
        5=>"starter-access-denied",
        _=>"starter-unconfirmed"
    };

    static (string? Client,string? Issue) TLauncherLocation(string? known,string? drive,string? local){
        if(drive=="ambiguous"||known!=null&&local!=null&&!string.Equals(known,local,StringComparison.OrdinalIgnoreCase))
            return (null,"tlauncher-ambiguous");
        if(known!=null)return (known,null);
        if(drive=="unknown"&&local!=null)return (local,null);
        return (null,"missing");
    }

    /// <summary>Проверяет подпись и доступ к starter непосредственно перед запуском. Проверка не доказывает готовность Java.</summary>
    static string OpenTLauncher(string? client,string? drive,string[] publishers,Func<bool> guard){
        if(!GuestUiAutomation.GuestDesktop())return "starter-unconfirmed";
        var location=TLauncherLocation(client,drive,OpenLocation("tlauncher"));
        if(location.Client==null)return location.Issue!;
        CheckApp(guard);
        return OpenClient(location.Client,publishers,guard,TLauncherStarterStatus);
    }

    static void TLauncherSelfTest(){
        const string wrapper=@"D:\TLauncher\TLauncher.exe";
        if(TLauncherLocation(wrapper,"D:",wrapper.ToLowerInvariant()).Client!=wrapper||
           TLauncherLocation(wrapper,"D:",@"C:\Games\TLauncher.exe").Issue!="tlauncher-ambiguous"||
           TLauncherLocation(null,"ambiguous",wrapper).Client!=null||
           TLauncherLocation(null,"unknown",wrapper).Client!=wrapper||
           TLauncherLocation(null,"E:",wrapper).Client!=null||
           TLauncherLocation(null,"unknown",null).Issue!="missing"||
           StarterError(5)!="starter-access-denied"||StarterError(3)!="starter-missing"||StarterError(32)!="starter-unconfirmed"||
           InstallerUrl("tlauncher")!=null)
            throw new Exception("TLauncher client ambiguity, guest access or site-only maintenance");
    }
}
