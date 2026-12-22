using F5.Shared;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace F5.AgentInternal;

/// <summary>Two fixed G HUB options, restricted to an unlocked interactive station and a verified Logitech window.</summary>
internal static partial class GHubSettings
{
    internal sealed record Result(bool Ok, string Code, string Message);
    static Result Report(string? code) => code switch {
        "ready" => new(true, code, "G HUB настроен."),
        "applied" => new(true, code, "Управление подсветкой включено. Постоянный профиль отключён."),
        "not-running" => new(false, code, "G HUB не запущен."),
        "unverified" => new(false, code, "Не удалось подтвердить программу или подпись Logitech."),
        "hidden" => new(false, code, "Откройте главное окно G HUB."),
        "unsupported" => new(false, code, "G HUB не предоставил доступ к обоим параметрам. Проверьте настройки приложения."),
        "blocked" => new(false, code, "Нужен свободный рабочий стол Windows без игры."),
        _ => new(false, "uncertain", "Результат не подтверждён. Проверьте параметры G HUB.")
    };

    static string App => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"LGHUB","lghub.exe");
    static bool Same(string? a,string b) => string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    static bool Title(string? name) {
        var normalized=name?.Replace('\u00a0',' ').Replace('\u202f',' ');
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

    static List<(Process Process,IntPtr Handle)> Windows(Dictionary<int,Process> verified,out bool visible)
    {
        var windows=new List<(Process,IntPtr)>();
        bool active=false;
        if(!EnumWindows((h,_)=>{
            if(GetWindowThreadProcessId(h,out var pid)!=0 && verified.TryGetValue((int)pid,out var p)){
                if(IsWindowVisible(h)&&GetWindow(h,4)==IntPtr.Zero)active=true;
                if(MainWindow(h,(int)pid)||MinimizedMain(h))windows.Add((p,h));
            }
            return true;
        },IntPtr.Zero))throw new IOException("Cannot inspect G HUB window");
        visible=active;
        return windows;
    }

    internal static bool HasMainWindow(){
        using var owner=Process.GetCurrentProcess();
        var clients=Process.GetProcessesByName("lghub");
        try{
            var verified=clients.Where(p=>ProcessMatches(p,owner.SessionId)).ToDictionary(p=>p.Id);
            return Windows(verified,out var visible).Count>0||visible;
        }finally{foreach(var p in clients)p.Dispose();}
    }

    internal static Task<Result> ApplyAsync(Func<bool> authorized,CancellationToken ct,bool allowOpen=false) =>
        Task.Run(async () => {
            if(!OperatingSystem.IsWindows())return Report("unsupported");
            try {
                if(!authorized()||!LightingSetup.Interactive())return Report("blocked");
                using var owner=Process.GetCurrentProcess();
                var processes=Process.GetProcessesByName("lghub");
                try{
                    var candidates=processes.Where(p=>!p.HasExited&&p.SessionId==owner.SessionId).ToArray();
                    if(candidates.Length==0)return Report("not-running");
                    var verified=candidates.Where(p=>ProcessMatches(p,owner.SessionId)).ToDictionary(p=>p.Id);
                    if(verified.Count==0||verified.Count!=candidates.Length)return Report("unverified");
                    LauncherWorkflow.RequireOrdinaryFile(App);
                    using var file=File.OpenRead(App);
                    if(!await Signed(ct).ConfigureAwait(false))return Report("unverified");
                    var windows=Windows(verified,out var visible);
                    bool requested=false;
                    // Request the running instance's normal UI once. Never act on a newly
                    // spawned process or dismiss a prompt. The application owns the window.
                    if(allowOpen&&windows.Count==0&&!visible){
                        ct.ThrowIfCancellationRequested();
                        if(!authorized()||!LightingSetup.Interactive()||!verified.Values.Any(p=>ProcessMatches(p,owner.SessionId)))return Report("blocked");
                        LauncherWorkflow.RequireOrdinaryFile(App);
                        if(GuestUiAutomation.GuestDesktop()){
                            using var request=Process.Start(new ProcessStartInfo(App){
                                UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(App)!
                            });
                            if(request==null)return Report("hidden");
                        }else if(!DesktopShell.OpenAsDesktopUser(App,authorized))return Report("hidden");
                        requested=true;
                        for(int i=0;i<80&&windows.Count==0;i++){
                            await Task.Delay(180,ct).ConfigureAwait(false);
                            windows=Windows(verified,out _);
                        }
                    }
                    if(windows.Count!=1)return Report("hidden");
                    var (app,hwnd)=windows[0];
                    bool SameWindow()=>ProcessMatches(app,owner.SessionId)&&GetWindowThreadProcessId(hwnd,out var id)!=0&&id==app.Id&&(MainWindow(hwnd,app.Id)||MinimizedMain(hwnd));
                    bool Guard()=>!ct.IsCancellationRequested&&authorized()&&SameWindow()&&IsWindowVisible(hwnd)&&LightingSetup.Interactive();
                    ct.ThrowIfCancellationRequested();
                    if(!authorized()||!SameWindow()||!LightingSetup.Interactive())return Report("blocked");

                    // Keep the visibility lease outside the worker. A stalled provider can
                    // time out without leaving a tray window open or hiding a user's window.
                    const int ShowNoActivate=4,Hide=0;
                    bool minimized=IsIconic(hwnd),reveal=!IsWindowVisible(hwnd)||minimized;
                    if(reveal&&(!allowOpen||!ShowWindowAsync(hwnd,ShowNoActivate)))return Report("hidden");
                    try{
                        for(int i=0;i<50&&(!IsWindowVisible(hwnd)||IsIconic(hwnd));i++)await Task.Delay(200,ct).ConfigureAwait(false);
                        if(!IsWindowVisible(hwnd))return Report("hidden");
                        if(!Guard()||!MainWindow(hwnd,app.Id))return Report("blocked");
                        LightingSetup.Activate(hwnd,Guard);
                        var code=await GuestUiaIsolation.ConfigureLighting(app,hwnd,Guard,ct).ConfigureAwait(false);
                        return Report(code);
                    }finally{
                        if((reveal||requested)&&SameWindow()&&IsWindowVisible(hwnd)&&LightingSetup.Interactive()&&GuestUiAutomation.ForegroundPid()!=app.Id)ShowWindowAsync(hwnd,minimized?7:Hide);
                    }
                }finally{foreach(var p in processes)p.Dispose();}
            }catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
            catch{return Report("uncertain");}
        },ct);
}
