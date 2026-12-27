using F5.Shared;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace F5.AgentInternal;

/// <summary>Configures mouse lighting and the persistent profile in a verified Logitech window on the unlocked desktop.</summary>
internal static partial class GHubSettings
{
    internal sealed record Result(bool Ok, string Code, string Message);
    static Result Report(string? code) => code switch {
        "ready" => new(true, code, "G HUB настроен."),
        "applied" => new(true, code, "Управление подсветкой включено. Постоянный профиль отключён."),
        "navigation" => new(false, code, "Окно G HUB найдено. Не удалось перейти в общие настройки."),
        "lighting-missing" => new(false, code, "В общих настройках G HUB не найден переключатель игровой подсветки."),
        "wdl-uncertain" => new(false, code, "Не удалось подтвердить отключение динамического освещения Windows. Откройте «Устройства» в G HUB, уберите курсор с кнопки на карточке мыши и проверьте её состояние."),
        "lighting-disabled" => new(false, code, "G HUB заблокировал переключатель игровой подсветки. Проверьте «Динамическое освещение для Windows» на карточке мыши в G HUB."),
        "profile-missing" => new(false, code, "G HUB не показал однозначный список постоянных профилей."),
        "lighting-uncertain" => new(false, code, "G HUB не подтвердил включение игровой подсветки."),
        "profile-uncertain" => new(false, code, "G HUB не подтвердил выбор «Нет» для постоянного профиля."),
        "unverified" => new(false, code, "Не удалось подтвердить программу или подпись Logitech."),
        "hub-session" => new(false,code,"После запуска G HUB не подтверждены владелец, сеанс или права процесса."),
        "hidden" => new(false, code, "После запроса запуска G HUB главное окно не появилось. Проверьте установку клиента."),
        "windows" => new(false, code, "G HUB показывает дополнительное окно или диалог. Проверьте его на станции."),
        {} when InstallerProtocol.GHubNoticeFailure(code) is {} message => new(false, code, message),
        "unsupported" => new(false, code, "Интерфейс этой версии G HUB не поддерживает запрошенное действие FlaUI."),
        "blocked" => new(false, code, "Нужен разблокированный рабочий стол Windows."),
        _ => new(false, "uncertain", "Результат не подтверждён. Проверьте параметры G HUB.")
    };

    static string App => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"LGHUB","lghub.exe");
    static bool Same(string? a,string b) => string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    static bool Title(string? name) {
        var normalized=BannerText(name);
        return Same(normalized,"Logitech G HUB")||Same(normalized,"G HUB");
    }


    [DllImport("user32.dll")] static extern bool EnumWindows(WindowCallback callback,IntPtr parameter);
    delegate bool WindowCallback(IntPtr hwnd,IntPtr parameter);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle,out uint pid);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr handle,uint command);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr handle,out Rect bounds);
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr handle,StringBuilder text,int count);
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr handle,int index);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr handle);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr handle,int command);

    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,StringBuilder buffer,int length);
    static bool ClientFrame(IntPtr hwnd){
        if((GetWindowLongW(hwnd,-16)&0x40000)!=0)return true;
        // Frameless G HUB builds have no WS_THICKFRAME.
        var name=new StringBuilder(80);
        return GetClassName(hwnd,name,name.Capacity)>0&&name.ToString()=="Chrome_WidgetWin_1";
    }
    static bool MainWindow(IntPtr hwnd,int pid)
    {
        const uint Owner=4;
        const int ExtendedStyle=-20, ToolWindow=0x80;
        if(hwnd==IntPtr.Zero || GetWindowThreadProcessId(hwnd,out var actual)==0 || actual!=pid ||
           GetWindow(hwnd,Owner)!=IntPtr.Zero || IsIconic(hwnd) || !IsWindowEnabled(hwnd) ||
           !ClientFrame(hwnd) || (GetWindowLongW(hwnd,ExtendedStyle)&ToolWindow)!=0 ||
           !GetClientRect(hwnd,out var rect) || rect.Right<600 || rect.Bottom<360)return false;
        var title=new StringBuilder(80);
        return GetWindowText(hwnd,title,title.Capacity)>0 && Title(title.ToString());
    }

    // Only check the predetermined executable. Retain the file handle through UIA readback.
    static async Task<bool> Signed(CancellationToken ct)
    {
        const string verify="""
            $ErrorActionPreference='Stop'
            $s=Get-AuthenticodeSignature -LiteralPath $env:F5_GHUB_EXE
            if($s.Status -ne 'Valid' -or -not $s.SignerCertificate){exit 1}
            $n=$s.SignerCertificate.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName,$false)
            if($n -notin @('Logitech Inc','Logitech Inc.','Logitech, Inc.','Logitech Europe S.A.')){exit 1}
            exit 0
            """;
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory
        };
        start.Environment["F5_GHUB_EXE"]=App;
        // A launcher running PowerShell Core can export its own incompatible
        // module paths. Use the inbox Windows PowerShell modules for Authenticode.
        start.Environment["PSModulePath"]=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","Modules");
        foreach(var arg in new[]{"-NoProfile","-NonInteractive","-Command",verify})start.ArgumentList.Add(arg);
        using var verifier=Process.Start(start);
        if(verifier==null)return false;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        try { await verifier.WaitForExitAsync(timeout.Token).ConfigureAwait(false);return verifier.ExitCode==0; }
        catch(OperationCanceledException){
            try { if(!verifier.HasExited)verifier.Kill(); } catch { }
            ct.ThrowIfCancellationRequested();
            return false;
        }
    }

    static bool ProcessMatches(Process p,int session) =>
        !p.HasExited && p.SessionId==session && Same(p.MainModule?.FileName,App);

    internal static VendorWindow LocateWindow(int session){
        var clients=Process.GetProcessesByName("lghub");
        try{
            var verified=new Dictionary<int,Process>();
            foreach(var p in clients){
                try{if(ProcessMatches(p,session))verified[p.Id]=p;}
                catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
            }
            if(verified.Count==0)return default;
            var (owner,hwnd,blocked)=UpdateWindow(verified);
            return new(owner?.Id??0,hwnd,blocked);
        }finally{foreach(var p in clients)p.Dispose();}
    }

    internal static async Task<Result> ApplyAsync(Func<bool> authorized,CancellationToken ct,bool allowOpen=false){
        if(!OperatingSystem.IsWindows())return Report("unsupported");
        try{
            bool Allowed()=>!ct.IsCancellationRequested&&authorized()&&LightingSetup.Interactive();
            if(!Allowed())return Report("blocked");
            using var owner=Process.GetCurrentProcess();
            LauncherWorkflow.RequireOrdinaryFile(App);
            using var file=File.OpenRead(App);
            if(!await Signed(ct).ConfigureAwait(false))return Report("unverified");
            bool requested=false;
            async Task<bool> Start(){
                requested=true;
                return allowOpen&&await LightingSetup.Launch("ghub",Allowed,ct);
            }
            var window=await VendorWindow.Wait(()=>LocateWindow(owner.SessionId),Start,Allowed,ct);
            if(window.Blocked)return Report("windows");
            if(!window.Ready)return Report("hidden");
            using var app=Process.GetProcessById(window.Pid);
            var hwnd=window.Handle;
            bool SameWindow()=>ProcessMatches(app,owner.SessionId)&&GetWindowThreadProcessId(hwnd,out var id)!=0&&
                id==app.Id&&(MainWindow(hwnd,app.Id)||MinimizedMain(hwnd));
            bool Guard()=>Allowed()&&SameWindow()&&IsWindowVisible(hwnd);
            if(!Allowed()||!SameWindow())return Report("blocked");
            if(!GuestAppPilot.Trusted(app,"ghub",false)&&!UnsplitConsole.Matches(app))return Report("hub-session");
            bool minimized=IsIconic(hwnd),reveal=!IsWindowVisible(hwnd)||minimized;
            if(reveal&&(!allowOpen||!ShowWindowAsync(hwnd,9)))return Report("hidden");
            try{
                for(int i=0;i<50&&(!IsWindowVisible(hwnd)||IsIconic(hwnd));i++)await Task.Delay(200,ct).ConfigureAwait(false);
                if(!Guard()||!MainWindow(hwnd,app.Id))return Report("blocked");
                LightingSetup.Activate(hwnd,Guard);
                return Report(await GuestUiaIsolation.ConfigureLighting(app,hwnd,Guard,ct).ConfigureAwait(false));
            }finally{
                if((reveal||requested)&&SameWindow()&&IsWindowVisible(hwnd)&&LightingSetup.Interactive()&&GuestUiAutomation.ForegroundPid()!=app.Id)
                    ShowWindowAsync(hwnd,minimized?7:0);
            }
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(OperationCanceledException){return Report("blocked");}
        catch{return Report("uncertain");}
    }
}
