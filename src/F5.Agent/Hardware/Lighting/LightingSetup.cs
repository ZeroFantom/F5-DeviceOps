using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace F5.AgentInternal;

internal static class LightingSetup {
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd,int command);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    // Only the vendor's exact Store family in this user's Start menu is eligible.
    static async Task<string?> MsiAppId(CancellationToken ct){
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,WorkingDirectory=Environment.SystemDirectory
        };
        foreach(var arg in new[]{"-NoProfile","-NonInteractive","-Command","$a=@(Get-StartApps | Where-Object { $_.AppID -like '9426MICRO-STARINTERNATION.MSICenter_kzh8wxbdkxb8p!*' } | Select-Object -ExpandProperty AppID -Unique); if($a.Count -eq 1){$a[0]}elseif(!$a.Count -and (Get-AppxPackage -Name '9426MICRO-STARINTERNATION.MSICenter' | Where-Object PackageFamilyName -eq '9426MICRO-STARINTERNATION.MSICenter_kzh8wxbdkxb8p')){'9426MICRO-STARINTERNATION.MSICenter_kzh8wxbdkxb8p!App'}"})info.ArgumentList.Add(arg);
        using var p=Process.Start(info)??throw new IOException();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try{
            var output=await p.StandardOutput.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            var id=output.Trim();
            return p.ExitCode==0&&ValidAppId(id)?id:null;
        }catch(Exception e){
            try{if(!p.HasExited)p.Kill();}catch{}
            if(e is OperationCanceledException&&!ct.IsCancellationRequested&&timeout.IsCancellationRequested)
                throw new TimeoutException("Время поиска MSI Center истекло.");
            throw;
        }
    }
    internal static bool ValidAppId(string id)=>Regex.IsMatch(id,@"\A9426MICRO-STARINTERNATION\.MSICenter_kzh8wxbdkxb8p![A-Za-z0-9.\-]{1,64}\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    // Only explicit settings commands use this path. The mouse SDK never requests focus.
    internal static bool Interactive()=>Automation.Program.DesktopReady();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    internal static void Activate(IntPtr hwnd,Func<bool> verified){
        if(GetForegroundWindow()!=hwnd&&Interactive()&&verified())SetForegroundWindow(hwnd);
    }
    /// <summary>Возвращает проверенное окно из трея по явной команде открытия.</summary>
    internal static void Reveal(IntPtr hwnd,Func<bool> verified){
        if(!verified()||!Interactive())return;
        if(!IsWindowVisible(hwnd)||IsIconic(hwnd))ShowWindowAsync(hwnd,9);
        Activate(hwnd,verified);
    }
    internal static bool Visible(IntPtr hwnd)=>hwnd!=IntPtr.Zero&&IsWindowVisible(hwnd)&&!IsIconic(hwnd);
    internal static string? InstalledExecutable(bool hub)=>InstalledExecutable(hub?"ghub":"msi");

    /// <summary>Находит фиксированный путь к поддерживаемому клиенту, исключая произвольные аргументы.</summary>
    internal static string? InstalledExecutable(string key)=>
        new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86}
            .Select(root=>ManagedClientIdentity.UtilityPath(key,Environment.GetFolderPath(root))).OfType<string>()
            .FirstOrDefault(path=>Path.IsPathFullyQualified(path)&&File.Exists(path));
    internal static async Task<bool> Launch(string key,Func<bool> allowed,CancellationToken ct){
        var file=InstalledExecutable(key);
        var appId=file==null&&key=="msi"?await MsiAppId(ct):null;
        if(file==null&&appId==null)return false;
        if(file!=null)LauncherWorkflow.RequireOrdinaryFile(file);
        using var locked=file==null?null:File.OpenRead(file);
        if(file!=null&&!GuestAppPilot.Signed(file,key))return false;
        ct.ThrowIfCancellationRequested();
        if(!allowed()||!Interactive())return false;
        if(!GuestUiAutomation.GuestDesktop())
            return DesktopShell.OpenAsDesktopUser(file??(@"shell:AppsFolder\"+appId),allowed);
        var start=new ProcessStartInfo(file??(@"shell:AppsFolder\"+appId)){
            UseShellExecute=file==null,WorkingDirectory=file==null?Environment.SystemDirectory:Path.GetDirectoryName(file)!,
            WindowStyle=ProcessWindowStyle.Normal
        };

        using var child=Process.Start(start);
        return file==null||child!=null;
    }

    // A vendor UI belongs to the interactive user, never to the elevated installer.
    internal static async Task StartHubForUpdate(Func<bool> allowed,CancellationToken ct){
        bool Ready()=>allowed()&&Automation.Program.DesktopReady();
        if(!Ready())return;
        using var owner=Process.GetCurrentProcess();
        var window=GHubSettings.LocateWindow(owner.SessionId);
        if(!window.Ready&&!window.Blocked)await Launch("ghub",Ready,ct);
    }

    const string ElevatedMsi="MSI Center запущен с правами администратора. Для управления подсветкой нужен обычный сеанс Windows без повышения прав.";
    static async Task<string> MsiSession(Func<bool> allowed,CancellationToken ct,string? color=null,string? targetKind=null){
        if(!allowed())return "blocked";
        bool opened=false;
        async Task<bool> Start(){
            opened=true;
            return await Launch("msi",allowed,ct);
        }
        var window=await VendorWindow.Wait(GuestAppPilot.FindMsi,Start,allowed,ct);
        if(window.Elevated)return "elevated";
        if(window.Blocked)return "windows";
        var (pid,hwnd,_)=window;
        if(hwnd==IntPtr.Zero||!allowed())return "missing";
        using var app=Process.GetProcessById(pid);
        if(!GuestAppPilot.TrustedMsiLighting(app))return "missing";
        bool hidden=!IsWindowVisible(hwnd),minimized=IsIconic(hwnd);
        var previous=GetForegroundWindow();
        var cursor=FlaUI.Core.Input.Mouse.Position;
        bool Same()=>!app.HasExited&&GuestAppPilot.MsiWindow(hwnd,pid);
        try{
            if(hidden||minimized){
                if(!Same()||!allowed()||!ShowWindowAsync(hwnd,9))return "hidden";
                for(int i=0;i<40&&(!IsWindowVisible(hwnd)||IsIconic(hwnd));i++)await Task.Delay(150,ct);
                if(!IsWindowVisible(hwnd)||IsIconic(hwnd))return "hidden";
            }
            Activate(hwnd,()=>allowed()&&Same());
            return await GuestUiaIsolation.ConfigureLighting(app,hwnd,allowed,ct,msi:true,color:color,
                targetKind:color==null?null:targetKind??MaintenanceJobs.MsiBoth);
        }finally{
            if((hidden||minimized)&&Same()&&(GetForegroundWindow()!=hwnd||
                previous!=hwnd&&color!=null&&FlaUI.Core.Input.Mouse.Position==cursor))ShowWindowAsync(hwnd,hidden?0:7);
            else if(opened&&allowed()&&Same()){
                ShowWindowAsync(hwnd,7);
            }
        }
    }

    internal static async Task<string> BoardColor(string color,Func<bool> permitted,string targetKind,CancellationToken token){
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(120));
        var ct=limit.Token;
        // The verified device click updates Windows' last-input clock itself.
        // Retain the live session and permission checks.
        bool Allowed()=>!ct.IsCancellationRequested&&permitted()&&Automation.Program.DesktopReady();
        if(!Allowed())throw new OperationCanceledException("Нужен доступный сеанс Windows.");
        RgbLocal.CheckControllers("msi");
        string result;
        try{
            result=await MsiSession(Allowed,ct,color,targetKind);
            ct.ThrowIfCancellationRequested();
        }catch(OperationCanceledException)when(!token.IsCancellationRequested&&limit.IsCancellationRequested&&permitted()&&Interactive()){
            throw new TimeoutException("Время ожидания MSI Center истекло.");
        }
        if(!Allowed())throw new OperationCanceledException("Сеанс управления подсветкой завершён.");
        return ConfirmColor(targetKind,color,result);
    }
    internal sealed class LinkedZones():InvalidOperationException(
        "В Mystic Light плата и память синхронизированы. Отключите синхронизацию для изменения одной зоны.");

    internal static string ConfirmColor(string targetKind,string color,string result){
        if(result=="zone-linked")throw new LinkedZones();
        if(result=="zone-unknown")throw new InvalidOperationException("MSI Center не подтвердил раздельное управление платой и памятью.");
        if(targetKind==MaintenanceJobs.MsiBoard&&result=="board")return $"MSI Center · MB · {color}. Поля проверены.";
        if(targetKind==MaintenanceJobs.MsiRam&&result=="memory")return $"MSI Center · DRAM · {color}. Поля проверены.";
        if(targetKind==MaintenanceJobs.MsiBoth&&result=="board-memory")return $"MSI Center · MB и DRAM · {color}. Поля проверены после применения.";
        if(result is "board-incomplete" or "board-only" or "board-absent")
            throw new InvalidOperationException($"MSI Center · MB · {color} подтверждён в интерфейсе. Память DRAM не подтверждена.");
        string? navigation=result switch{
            "elevated"=>throw new InvalidOperationException(ElevatedMsi),
            "empty-tree" or "navigation"=>"В окне MSI Center не найдены элементы навигации.",
            "features" or "module"=>"Не удалось открыть «Функции → Mystic Light». Проверьте установку модуля.",
            "tabs"=>"В Mystic Light после выбора профиля не появились кнопки устройств.",
            _=>null
        };
        if(navigation!=null)throw new InvalidOperationException(navigation);
        throw new InvalidOperationException("MSI Center."+(result switch{
            "missing" or "hidden"=>" После запроса запуска MSI Center главное окно не появилось. Проверьте установку приложения в текущем профиле Windows.",
            "windows"=>" Обнаружено несколько активных окон MSI Center. Закройте лишнее окно или диалог.",
            "board-locked"=>" Плата исключена настройками.",
            "memory-locked"=>" Память исключена настройками или занята FURY CTRL.",
            "absent"=>" Вкладка DRAM отсутствует.",
            "main"=>" Включите Mystic Light в MSI Center.",
            "selector"=>" Кнопка устройства перекрыта или окно неактивно. Откройте Mystic Light и освободите мышь.",
            "profile"=>" Не подтверждена страница устройства в Mystic Light. Для платы нужен SELECT ALL.",
            "style"=>" Выберите «Постоянное свечение» в Mystic Light.",
            "fields"=>" В MSI Center недоступны поля R, G, B или кнопка «Применить».",
            _=>" MSI Center не подтвердил применение цвета. Проверьте профиль Mystic Light."
        }));
    }

    internal static async Task<JobResult> Run(string kind,Func<bool> permitted,CancellationToken token){
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(120));
        var ct=timeout.Token;
        bool Allowed()=>!ct.IsCancellationRequested&&permitted();
        try{
            if(!MaintenanceJobs.LightingSetup(kind)||!Allowed()||!Interactive())
                return new("declined","Нужен доступный рабочий стол Windows.");
            var key=kind==CommandId.RgbSetupGhub?"ghub":"msi";
            if(key=="ghub")await PcLighting.PreparePeripheral(Allowed,ct);
            RgbLocal.CheckControllers(key);
            if(key=="ghub"){
                var result=await GHubSettings.ApplyAsync(Allowed,ct,true);
                if(result.Ok)Lighting.ReleaseMouse();
                return new(result.Ok?"completed":"failed",result.Message);
            }
            var code=await MsiSession(()=>Allowed()&&Interactive(),ct);
            return code switch{
                    "elevated"=>new("failed",ElevatedMsi),
                    "ready" or "applied"=>new("completed","Mystic Light включён, перезапись стороннего RGB выключена. Проверьте цвет отдельной командой."),
                    "main"=>new("failed","Не подтверждён главный переключатель Mystic Light. Проверьте модуль в MSI Center."),
                    "overwrite"=>new("failed","Не подтверждена настройка перезаписи стороннего RGB. Проверьте «Настройка Mystic Light»."),
                    _=>new("failed","MSI Center не подтвердил настройки через FlaUI. Проверьте открытый раздел и доступность переключателей.")
                };
        }catch(OperationCanceledException) when(token.IsCancellationRequested){return AgentJobControl.Cancelled("Настройка остановлена. Проверьте уже выполненные изменения.");}
        catch(OperationCanceledException){return new("failed","Время настройки истекло. Проверьте приложение.");}
        catch(InvalidOperationException e){return new("failed",e.Message.StartsWith("Проверьте и закройте")?e.Message:"Не удалось проверить состояние приложения.");}
        catch(Exception e) when(e is not OutOfMemoryException){return new("failed","Ошибка настройки подсветки · "+e.GetType().Name);}
    }
}
