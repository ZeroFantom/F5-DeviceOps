using F5.Shared;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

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
    const uint QueryLimitedInformation=0x1000,Synchronize=0x100000;
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool QueryFullProcessImageNameW(SafeProcessHandle process,uint flags,StringBuilder path,ref uint size);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool OpenProcessToken(SafeProcessHandle process,uint access,out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool GetTokenInformation(SafeAccessTokenHandle token,int info,out int value,int size,out int returned);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]
    static extern bool PostMessageW(IntPtr window,uint message,IntPtr wParam,IntPtr lParam);

    static bool Exited(SafeProcessHandle process)=>WaitForSingleObject(process,0) switch{
        0=>true,258=>false,_=>throw new Win32Exception()
    };
    static string ImagePath(SafeProcessHandle process){
        var path=new StringBuilder(32768);uint length=(uint)path.Capacity;
        if(!QueryFullProcessImageNameW(process,0,path,ref length))throw new Win32Exception();
        return path.ToString();
    }
    static void RequireOwner(string key,bool elevated,bool sameUser,int session,int current){
        if(elevated)throw new InvalidOperationException($"{key} запущено с повышенными правами. Закройте его в сеансе Windows.");
        if(!sameUser||current==0||session!=current)throw new InvalidOperationException($"Не подтверждён пользователь или сеанс {key}.");
    }
    static void CheckToken(SafeProcessHandle process,string key,int session){
        const int TokenElevation=20,TokenSessionId=12;
        const uint TokenQuery=8;
        if(!OpenProcessToken(process,TokenQuery,out var token))throw new Win32Exception();
        using(token){
            int Read(int info){
                if(!GetTokenInformation(token,info,out var value,sizeof(int),out var size))throw new Win32Exception();
                if(size!=sizeof(int))throw new InvalidOperationException($"Не удалось проверить токен {key}.");
                return value;
            }
            using var owner=new WindowsIdentity(token.DangerousGetHandle());
            using var me=WindowsIdentity.GetCurrent();
            RequireOwner(key,Read(TokenElevation)!=0,me.User!=null&&me.User==owner.User,Read(TokenSessionId),session);
        }
    }
    // Process.CloseMainWindow does not expose the WM_CLOSE error. A rejected
    // window message must stop the handoff, never select the tray fallback.
    static bool RequestClose(Process p){
        var window=p.MainWindowHandle;
        if(window==IntPtr.Zero)return false;
        if(GetWindowThreadProcessId(window,out var pid)==0||pid!=p.Id||!IsWindowEnabled(window))
            throw new InvalidOperationException("Окно контроллера изменилось или заблокировано диалогом.");
        if(!PostMessageW(window,0x0010,IntPtr.Zero,IntPtr.Zero))throw new Win32Exception();
        return true;
    }
    static bool Denied(Exception e)=>e is Win32Exception{NativeErrorCode:5} or UnauthorizedAccessException;
    static Exception Denial(string key,string stage,Exception e)=>
        new InvalidOperationException($"Windows отказала в доступе к {key} на этапе «{stage}». Закройте приложение в Windows и повторите попытку.",e);
    static async Task CloseVerified(string key,Func<bool> exited,Func<string> verify,Func<bool> request,Action stop,Func<int,Task> wait){
        string stage="проверка процесса";
        try{
            if(exited())return;
            var path=verify();
            if(exited())return;
            stage="штатное закрытие окна";
            if(request())await wait(2000);
            if(exited())return;
            stage="повторная проверка процесса";
            if(!StringComparer.OrdinalIgnoreCase.Equals(path,verify()))throw new InvalidOperationException("Во время переключения изменился процесс подсветки.");
            if(exited())return;
            stage="завершение фонового приложения";
            stop();
            await wait(4000);
            if(!exited())throw new TimeoutException($"Не удалось дождаться завершения {key}.");
        }catch(Exception e)when(Denied(e)){throw Denial(key,stage,e);}
    }
    static async Task Close(string key,Func<bool> permitted,CancellationToken ct){
        using var self=Process.GetCurrentProcess();
        var all=Process.GetProcessesByName(key);
        string stage="проверка сеанса";
        try{
            foreach(var p in all){
                stage="проверка сеанса";
                if(p.SessionId!=self.SessionId)continue;
                // Keep a read-only pin for the complete handoff, including tray-only applications.
                stage="открытие процесса для чтения";
                using var pin=OpenProcess(QueryLimitedInformation|Synchronize,false,p.Id);
                if(pin.IsInvalid){
                    var error=Marshal.GetLastWin32Error();
                    if(error==87&&p.Id>0)continue; // Process exited after enumeration.
                    throw new Win32Exception(error);
                }
                string Verify(){
                    try{
                        stage="проверка пользователя и прав";
                        CheckToken(pin,key,self.SessionId);
                        stage="проверка пути приложения";
                        var path=ImagePath(pin);
                        if(!KnownApp(path,key)&&!(MsiApps.Contains(key)&&GuestAppPilot.Trusted(p,"msi",true)))
                            throw new InvalidOperationException($"Не подтверждено приложение {key}. Закройте его вручную.");
                        Check(permitted,ct);
                        return path;
                    }catch(Exception e)when(Denied(e)){throw Denial(key,stage,e);}
                }
                async Task Wait(int ms){
                    var timer=Stopwatch.StartNew();
                    while(!Exited(pin)&&timer.ElapsedMilliseconds<ms)await Task.Delay(100,ct);
                }
                await CloseVerified(key,()=>Exited(pin),Verify,()=>RequestClose(p),()=>{
                    p.Refresh();
                    if(p.MainWindowHandle!=IntPtr.Zero)throw new InvalidOperationException($"Окно {key} осталось открытым. Проверьте запросы приложения.");
                    Check(permitted,ct);
                    if(!Exited(pin))p.Kill(entireProcessTree:false);
                },Wait);
            }
        }catch(Exception e)when(Denied(e)){throw Denial(key,stage,e);}
        finally{foreach(var p in all)p.Dispose();}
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
