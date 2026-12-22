using F5.Shared;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace F5.AgentInternal;

internal static class LightingSetup {
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd,int command);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
    static readonly string[] MsiNames=["MSI Center","MSICenter","DCv2"];
    internal static bool Running(string key){
        using var owner=Process.GetCurrentProcess();
        foreach(var name in key=="ghub"?new[]{"lghub"}:MsiNames){
            var all=Process.GetProcessesByName(name);
            try{if(all.Any(p=>p.SessionId==owner.SessionId&&!p.HasExited))return true;}
            finally{foreach(var p in all)p.Dispose();}
        }
        return false;
    }

    // Only the vendor's exact Store family in this user's Start menu is eligible.
    static async Task<string?> MsiAppId(CancellationToken ct){
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,WorkingDirectory=Environment.SystemDirectory
        };
        foreach(var arg in new[]{"-NoProfile","-NonInteractive","-Command","Get-StartApps | Where-Object Name -eq 'MSI Center' | Select-Object -ExpandProperty AppID"})info.ArgumentList.Add(arg);
        using var p=Process.Start(info)??throw new IOException();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try{
            var output=await p.StandardOutput.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            var id=output.Trim();
            return p.ExitCode==0&&ValidAppId(id)?id:null;
        }catch{try{if(!p.HasExited)p.Kill();}catch{}throw;}
    }
    internal static bool ValidAppId(string id)=>Regex.IsMatch(id,@"\A9426MICRO-STARINTERNATION\.MSICenter_kzh8wxbdkxb8p![A-Za-z0-9.\-]{1,64}\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    static bool Idle()=>GuestUiAutomation.GuestDesktop()&&DesktopShell.Idle();
    static async Task<bool> Launch(string key,bool background,Func<bool> allowed,CancellationToken ct){
        var hub=key=="ghub";
        var file=new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86}
            .Select(root=>Path.Combine(Environment.GetFolderPath(root),hub?@"LGHUB\lghub.exe":@"MSI\MSI Center\MSI Center.exe"))
            .FirstOrDefault(path=>Path.IsPathFullyQualified(path)&&File.Exists(path));
        var appId=file==null&&!hub?await MsiAppId(ct):null;
        if(file==null&&appId==null)return false;
        if(file!=null)LauncherWorkflow.RequireOrdinaryFile(file);
        using var locked=file==null?null:File.OpenRead(file);
        if(file!=null&&!GuestAppPilot.Signed(file,key))return false;
        ct.ThrowIfCancellationRequested();
        if(!allowed()||!Idle())return false;
        RgbLocal.CheckControllers(key);
        if(background&&Running(key))return true;
        var start=new ProcessStartInfo(file??(@"shell:AppsFolder\"+appId)){
            UseShellExecute=file==null,WorkingDirectory=file==null?Environment.SystemDirectory:Path.GetDirectoryName(file)!,
            WindowStyle=background?ProcessWindowStyle.Minimized:ProcessWindowStyle.Normal
        };
        if(hub&&background)start.ArgumentList.Add("--background");
        using var child=Process.Start(start);
        return file==null||child!=null;
    }

    // Only use Close for our own new window after reading back the vendor's tray option.
    static async Task ParkMsi(Process app,IntPtr hwnd,Func<bool> allowed,CancellationToken ct){
        var pid=app.Id;
        if(!allowed()||!Idle())return;
        var tray=false;
        try{
            tray=await GuestUiaIsolation.ConfigureLighting(app,hwnd,()=>allowed()&&Idle(),ct,true,true)=="ready";
        }catch(Exception e) when(e is not OutOfMemoryException){ /* Minimize when UIA is unavailable. */ }
        if(!allowed()||app.HasExited)return;
        if(!Idle()||GuestAppPilot.Active("msi",out var current)!=hwnd||current!=pid)return;
        var frame=GetForegroundWindow();
        if(frame!=IntPtr.Zero&&GuestAppPilot.Active("msi",out current)==hwnd&&current==pid)
        {
            const uint Close=0x0010;
            if(!tray||!PostMessageW(frame,Close,IntPtr.Zero,IntPtr.Zero))ShowWindowAsync(frame,7);
        }
    }

    internal static async Task StartMissing(string key,Func<bool> allowed,CancellationToken ct){
        if(!allowed()||Running(key)||!Idle())return;
        if(!await Launch(key,true,allowed,ct)||key=="ghub")return;
        for(var i=0;i<32&&allowed();i++){
            await Task.Delay(250,ct);
            var hwnd=GuestAppPilot.Active("msi",out var pid);
            if(hwnd==IntPtr.Zero)continue;
            using var app=Process.GetProcessById(pid);
            if(GuestAppPilot.Trusted(app,"msi",true))await ParkMsi(app,hwnd,allowed,ct);
            return;
        }
    }

    // Only an explicit remote colour command may bring up the vendor interface.
    // Background recovery, guest actions and local PIN maintenance stay SDK-only.
    internal static async Task<string> BoardColor(string color,Func<bool> permitted,string reason){
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var ct=limit.Token;
        bool Allowed()=>!ct.IsCancellationRequested&&permitted()&&Idle();
        if(!Allowed())throw new InvalidOperationException(reason+" Для MSI Center нужен свободный сеанс без гостя и две минуты без ввода.");
        RgbLocal.CheckControllers("msi");
        bool opened=GuestAppPilot.Active("msi",out _)==IntPtr.Zero;
        if(opened&&!await Launch("msi",false,Allowed,ct))
            throw new InvalidOperationException(reason+" Откройте MSI Center → Mystic Light → MB.");
        using var app=await GuestAppPilot.WaitForTarget("msi",ct);
        var hwnd=GuestAppPilot.Active("msi",out var pid);
        if(app==null||hwnd==IntPtr.Zero||pid!=app.Id||!GuestAppPilot.Trusted(app,"msi",true))
            throw new InvalidOperationException(reason+" Окно MSI Center не подтверждено.");
        try{
            var result=await GuestUiaIsolation.ConfigureLighting(app,hwnd,Allowed,ct,msi:true,color:color);
            if(result=="board-memory")return $"MSI Center · MB и DRAM · {color}. Поля проверены после применения.";
            if(result=="board-only")return $"MSI Center · MB · {color}. Память исключена настройками или зарезервирована для FURY CTRL.";
            if(result=="board-absent")return $"MSI Center · MB · {color}. Вкладка DRAM отсутствует.";
            if(result=="board-incomplete")throw new InvalidOperationException($"MSI Center · MB · {color} применён. Память DRAM не подтверждена.");
            throw new InvalidOperationException(reason+(result switch{
                "main"=>" Включите Mystic Light в MSI Center.",
                "profile"=>" В Mystic Light выберите профиль, MB и SELECT ALL.",
                "style"=>" Выберите «Постоянное свечение» в Mystic Light → MB.",
                "fields"=>" В MSI Center недоступны поля R, G, B или кнопка «Применить».",
                _=>" MSI Center не подтвердил применение цвета. Проверьте профиль платы."
            }));
        }finally{
            var frame=GetForegroundWindow();
            if(opened&&frame!=IntPtr.Zero&&Allowed()&&GuestAppPilot.Active("msi",out var current)==hwnd&&current==pid&&GetForegroundWindow()==frame)
                ShowWindowAsync(frame,7);
        }
    }

    internal static async Task<JobResult> Run(string kind,Func<bool> permitted,CancellationToken token){
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var ct=timeout.Token;
        bool Allowed()=>!ct.IsCancellationRequested&&permitted();
        try{
            if(!MaintenanceJobs.LightingSetup(kind)||!Allowed()||!Idle())
                return new("declined","Нужен свободный рабочий стол Windows без гостя и игры после двух минут бездействия.");
            var key=kind=="rgb-setup-ghub"?"ghub":"msi";
            RgbLocal.CheckControllers(key);
            var running=Running(key);
            if(key=="ghub"){
                var state=GHubPreferences.Check(()=>Allowed()&&Idle());
                if(!running){
                    if(!await Launch(key,true,Allowed,ct))return new("failed","Не найден подписанный G HUB.");
                    for(int i=0;i<40&&!Running(key);i++)await Task.Delay(250,ct);
                    if(!Running(key))return new("failed","Запуск G HUB не подтверждён.");
                }
                if(state is GHubPreferences.State.Applied or GHubPreferences.State.Matches){
                    Lighting.ReleaseMouse();
                    return new("completed","G HUB работает. Управление подсветкой включено, постоянный профиль отключён.");
                }
                var result=await GHubSettings.ApplyAsync(Allowed,ct,true);
                if(result.Ok)Lighting.ReleaseMouse();
                return new(result.Ok?"completed":"failed",result.Message);
            }
            if(GuestAppPilot.Active("msi",out _)==IntPtr.Zero&&!await Launch(key,false,Allowed,ct))
                return new("failed","Не найден MSI Center в меню «Пуск» или стандартной папке MSI.");
            using var app=await GuestAppPilot.WaitForTarget("msi",ct);
            var hwnd=GuestAppPilot.Active("msi",out var pid);
            if(app==null||hwnd==IntPtr.Zero||pid!=app.Id||!GuestAppPilot.Trusted(app,key,true))
                return new("failed","Не удалось подтвердить окно MSI Center. Откройте Mystic Light и повторите.");
            try{
                var code=await GuestUiaIsolation.ConfigureLighting(app,hwnd,()=>Allowed()&&Idle(),ct,true);
                return code switch{
                    "ready" or "applied"=>new("completed","Mystic Light включён, перезапись стороннего RGB выключена. Проверьте цвет отдельной командой."),
                    "main"=>new("failed","Не подтверждён главный переключатель Mystic Light. Проверьте модуль в MSI Center."),
                    "overwrite"=>new("failed","Не подтверждена настройка перезаписи стороннего RGB. Проверьте «Настройка Mystic Light»."),
                    _=>new("failed","MSI Center не подтвердил настройки через FlaUI. Проверьте открытый раздел и доступность переключателей.")
                };
            }finally{if(!running)await ParkMsi(app,hwnd,Allowed,ct);}
        }catch(OperationCanceledException) when(token.IsCancellationRequested){return AgentJobControl.Cancelled("Настройка остановлена. Проверьте уже выполненные изменения.");}
        catch(OperationCanceledException){return new("failed","Время настройки истекло. Проверьте приложение.");}
        catch(InvalidOperationException e){return new("failed",e.Message.StartsWith("Проверьте и закройте")?e.Message:"Не удалось проверить состояние приложения.");}
        catch(Exception e) when(e is not OutOfMemoryException){return new("failed","Ошибка настройки подсветки · "+e.GetType().Name);}
    }
}
