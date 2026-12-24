using F5.Shared;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;

namespace F5.AgentInternal;

internal static partial class PcLighting {
    const string Settings=@"Software\F5-DeviceOps\Lighting";
    const string Run=@"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Approved=@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    static readonly string[] SignalApps=["SignalRgbLauncher","SignalRgb"];
    static readonly string[] FuryApps=["FURY CTRL","Kingston FURY CTRL","FURYCTRL","KingstonFURYCTRL"];
    static readonly string[] MsiApps=["MSI Center","MSICenter","DCv2","LEDKeeper2"];
    static bool Under(string path,Environment.SpecialFolder root,string folder){
        var dir=Environment.GetFolderPath(root);
        return dir.Length!=0&&path.StartsWith(Path.Combine(dir,folder),StringComparison.OrdinalIgnoreCase);
    }
    static bool StorePackage(string name,string app,string publisher){
        string[] fields=name.Split('_');
        return fields.Length==5&&fields[0].Equals(app,StringComparison.OrdinalIgnoreCase)&&
            Version.TryParse(fields[1],out var version)&&version.Revision>=0&&
            fields[2] is "x86" or "x64" or "arm64" or "neutral"&&fields[3]==""&&
            fields[4].Equals(publisher,StringComparison.OrdinalIgnoreCase);
    }
    static string? StoreRoot(string path,string app,string publisher){
        foreach(var folder in new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86}){
            const string apps=@"WindowsApps\";
            if(!Under(path,folder,apps))continue;
            string root=Path.Combine(Environment.GetFolderPath(folder),apps);
            var first=path[root.Length..].Split('\\',2)[0];
            if(StorePackage(first,app,publisher))return Path.Combine(root,first);
        }
        return null;
    }
    static bool MsiPath(string path)=>Under(path,Environment.SpecialFolder.ProgramFiles,@"MSI\MSI Center\")||
        Under(path,Environment.SpecialFolder.ProgramFilesX86,@"MSI\MSI Center\")||
        StoreRoot(path,"9426MICRO-STARINTERNATION.MSICenter","kzh8wxbdkxb8p")!=null;
    const string FuryName="KingstonTechnologyCompany.FURYCTRL",FuryPublisher="5myjd26we8sq4";
    static bool KnownApp(string path,string key){
        if(!Path.IsPathFullyQualified(path)||!string.Equals(Path.GetFileName(path),key+".exe",StringComparison.OrdinalIgnoreCase))return false;
        try{if(!string.Equals(path,Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase))return false;}
        catch(Exception e) when(e is IOException or ArgumentException or NotSupportedException){return false;}
        bool Product(string prefix)=>Under(path,Environment.SpecialFolder.ProgramFiles,prefix)||Under(path,Environment.SpecialFolder.ProgramFilesX86,prefix);
        if(key.Equals("OpenRGB",StringComparison.OrdinalIgnoreCase))
            return string.Equals(path,OpenRgbMachine.Exe,StringComparison.OrdinalIgnoreCase)||Product(@"OpenRGB\");
        if(MsiApps.Contains(key,StringComparer.OrdinalIgnoreCase))
            return MsiPath(path);
        if(SignalApps.Contains(key,StringComparer.OrdinalIgnoreCase))
            return Product(@"SignalRGB\")||Product(@"WhirlwindFX\")||Under(path,Environment.SpecialFolder.LocalApplicationData,@"VortxEngine\");
        return FuryApps.Contains(key,StringComparer.OrdinalIgnoreCase)&&(Product(@"Kingston\")||Product(@"Kingston FURY\")||Product(@"Kingston FURY CTRL\")||
            StoreRoot(path,FuryName,FuryPublisher)!=null);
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
    // These signed releases run at the console's native integrity level even on
    // a console without split tokens. Never widen the agent's Windows rights.
    static (string File,string Hash)? TrayRelease(string key)=>key switch{
        "OpenRGB"=>(OpenRgbMachine.Exe,OpenRgbMachine.ExeHash),
        "DCv2"=>(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            @"WindowsApps\9426MICRO-STARINTERNATION.MSICenter_2.0.74.0_x64__kzh8wxbdkxb8p\DCv2\DCv2.exe"),
            "73A6D51482360560B414B91E25B23F26F9F29F06FF69F9DE871E409F26B4FAC7"),
        "FURYCTRL"=>(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            @"WindowsApps\KingstonTechnologyCompany.FURYCTRL_2.0.66.0_neutral__5myjd26we8sq4\FURYCTRL.exe"),
            "FF3A673AB8E28790AE3348491E9FE820F70B351F1B6A4A62B53ABDCBCE4C85C0"),
        "LEDKeeper2"=>(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            @"MSI\MSI Center\Mystic Light\LEDKeeper2.exe"),
            "990C65F31038AA6DCA39ABBE33735E42424B37696FB56D5B58D6EEA05FBB8159"),
        _=>null
    };
    static bool KnownRelease(string key,string path,Func<string,string> digest)=>
        TrayRelease(key) is {} release&&Path.IsPathFullyQualified(release.File)&&
        string.Equals(release.File,path,StringComparison.OrdinalIgnoreCase)&&digest(path)==release.Hash;
    static string Digest(string path){
        LauncherWorkflow.RequireOrdinaryFile(path);
        using var file=File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file));
    }
    static bool NativeTray(bool same,int actual,int session,int elevationType,object? lua)=>
        same&&actual==session&&session>0&&elevationType==1&&lua is 0;
    static void CheckToken(SafeProcessHandle process,string key,int session){
        const int TokenElevation=20,TokenSessionId=12,TokenElevationType=18;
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
            var raised=Read(TokenElevation)!=0;
            var sameUser=me.User!=null&&me.User==owner.User;
            var actual=Read(TokenSessionId);
            if(raised&&TrayRelease(key)!=null&&LightingSetup.Interactive()){
                using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
                using var policy=machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
                if(NativeTray(sameUser,actual,session,Read(TokenElevationType),policy?.GetValue("EnableLUA"))&&
                    KnownRelease(key,ImagePath(process),Digest))return;
            }
            RequireOwner(key,raised,sameUser,actual,session);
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
    // MSI Center loads different auxiliary processes with each module. Discover
    // them by the specific installed product, never by a generic helper name.
    static IEnumerable<Process> MsiHelpers(){
        var all=Process.GetProcesses();
        var image=new StringBuilder(32768);
        try{
            foreach(var p in all){
                if(p.Id==0)continue;
                using var pin=OpenProcess(QueryLimitedInformation,false,p.Id);
                if(pin.IsInvalid)continue;
                image.Clear();
                uint size=(uint)image.Capacity;
                if(QueryFullProcessImageNameW(pin,0,image,ref size)&&MsiPath(image.ToString()))yield return p;
            }
        }finally{foreach(var p in all)p.Dispose();}
    }
    static async Task CloseHelpers(Func<bool> allowed,CancellationToken ct){
        using var self=Process.GetCurrentProcess();
        foreach(var p in MsiHelpers()){
            if(p.SessionId!=self.SessionId)continue;
            await Close(p.ProcessName,allowed,ct,p);
        }
    }
    internal static void RequireMsiStopped(){
        if(MsiHelpers().Any())throw new InvalidOperationException("Остались процессы MSI Center. Переключение на OpenRGB остановлено.");
    }
    static async Task Close(string key,Func<bool> permitted,CancellationToken ct,Process? helper=null){
        using var self=Process.GetCurrentProcess();
        Process[] all=helper==null?Process.GetProcessesByName(key):[helper];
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
                        if(MsiPath(path)&&OpenRgbMachine.IsMsiMaintenance(path))
                            throw new InvalidOperationException("Идёт установка или обновление MSI Center. Переключение подсветки остановлено.");
                        if(helper!=null){
                            if(!MsiPath(path)||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException("Изменился путь процесса MSI Center.");
                            LauncherWorkflow.RequireOrdinaryFile(path);
                            var image=FileVersionInfo.GetVersionInfo(path);
                            if(OpenRgbMachine.IsMsiMaintenance(image.OriginalFilename??"")||OpenRgbMachine.IsMsiMaintenance(image.FileDescription??""))
                                throw new InvalidOperationException("Идёт обслуживание MSI Center. Переключение подсветки остановлено.");
                        }else if(!KnownApp(path,key)&&!(MsiApps.Contains(key)&&GuestAppPilot.Trusted(p,"msi",true)))
                            throw new InvalidOperationException($"Не подтверждено приложение {key}. Закройте его вручную.");
                        Check(permitted,ct);
                        if(FuryApps.Contains(key)&&StoreRoot(path,FuryName,FuryPublisher) is {} package)PauseFuryTasks(package);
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
        finally{if(helper==null)foreach(var p in all)p.Dispose();}
    }
    static async Task ServiceRequest(string action,CancellationToken ct){
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(action=="prepare"?300:90));
        await using var pipe=new NamedPipeClientStream(".",LocalTransport.PipeName,PipeAccessRights.ReadWrite|PipeAccessRights.Synchronize,
            PipeOptions.Asynchronous,TokenImpersonationLevel.Identification,HandleInheritability.None);
        try{
            await pipe.ConnectAsync(2500,timeout.Token);
            await LocalTransport.Write(pipe,new LocalAgentRequest("","","RGB",action,null),timeout.Token);
            var reply=await LocalTransport.Read<LocalAgentReply>(pipe,timeout.Token);
            if(reply.Status is 401 or 403)
                throw new OperationCanceledException("Служба F5 отклонила запрос управления подсветкой. Проверьте подключение агента.");
            if(reply.Status!=200)throw new InvalidOperationException(action switch{
                "prepare"=>"Служба F5 не подтвердила подготовку OpenRGB и PawnIO. Проверьте журнал службы.",
                "openrgb"=>"Служба F5 не подтвердила полное закрытие MSI Center. Запуск OpenRGB отменён.",
                _=>"Служба F5 не подтвердила переключение на MSI Center. Проверьте журнал службы."
            });
        }catch(OperationCanceledException)when(!ct.IsCancellationRequested&&timeout.IsCancellationRequested){
            throw new TimeoutException("Время ожидания службы подсветки F5 истекло.");
        }
    }
    static bool PauseStartup(string key,bool open)=>open&&MsiApps.Contains(key,StringComparer.OrdinalIgnoreCase)||
        SignalApps.Contains(key,StringComparer.OrdinalIgnoreCase)||FuryApps.Contains(key,StringComparer.OrdinalIgnoreCase)||
        key.Equals("OpenRGB",StringComparison.OrdinalIgnoreCase);
    static string? RunImage(string text){
        text=text.Trim();
        bool quoted=text.StartsWith('"');
        int end=quoted?text.IndexOf('"',1):text.IndexOf(".exe",StringComparison.OrdinalIgnoreCase);
        if(end<=0)return null;
        int next=end+(quoted?1:4);
        if(next<text.Length&&!char.IsWhiteSpace(text[next]))return null;
        string path=quoted?text[1..end]:text[..next];
        return path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?path:null;
    }
    // This exact Store family uses StartupTask instead of Run. Only touch a
    // manifest-declared task in the current user's package, never policy states.
    static void PauseFuryTasks(string package){
        const string data=@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\";
        using var family=Registry.CurrentUser.OpenSubKey(data+FuryName+"_"+FuryPublisher);
        if(family==null)return;
        var manifest=Path.Combine(package,"AppxManifest.xml");
        if(!File.Exists(manifest))return;
        LauncherWorkflow.RequireOrdinaryFile(manifest);
        var tasks=XDocument.Load(manifest).Descendants().Where(x=>x.Name.LocalName=="StartupTask"&&
            x.Parent?.Name.LocalName=="Extension"&&(string?)x.Parent.Attribute("Category")=="windows.startupTask");
        foreach(var task in tasks){
            if((string?)task.Attribute("TaskId") is not {Length:>0 and <=180} id||
                !id.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.'))continue;
            using var state=family.OpenSubKey(id);
            if(state?.GetValue("State") is not 2)continue;
            using var entry=family.OpenSubKey(id,true);
            if(entry?.GetValue("State") is 2)entry.SetValue("State",1,RegistryValueKind.DWord);
        }
    }
    // Agent already starts at logon. Let it sequence the server after MSI stops,
    // instead of adding a second competing Run command. Only pause recognised
    // startup entries, and only undo a pause we applied to the same entry.
    static void Startup(bool open,bool conflictsOnly=false,bool peripheral=false){
        using var run=Registry.CurrentUser.OpenSubKey(Run);
        if(run==null)return;
        using var backup=Registry.CurrentUser.CreateSubKey(Settings+@"\Paused");
        using var approved=Registry.CurrentUser.CreateSubKey(Approved);
        foreach(var name in run.GetValueNames()){
            if(run.GetValue(name) is not string command||name.Length==0)continue;
            if(RunImage(command) is not {} path)continue;
            var key=Path.GetFileNameWithoutExtension(path);
            if(!KnownApp(path,key)||conflictsOnly&&MsiApps.Contains(key,StringComparer.OrdinalIgnoreCase)||
                peripheral&&FuryApps.Contains(key,StringComparer.OrdinalIgnoreCase))continue;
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
