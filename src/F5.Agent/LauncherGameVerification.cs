using System.Diagnostics;
using System.Security.Principal;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
namespace F5.AgentInternal;
internal static class LauncherGameVerification {
    sealed record Rule(string[] Launchers,string[] Games,string[] Titles,string[] Scopes,string[] Actions,bool Menu);
    static Rule? Get(string kind)=>kind switch{
        "game-recovery-fortnite"=>new(["EpicGamesLauncher","EpicWebHelper"],["FortniteClient-Win64-Shipping","FortniteClient-Win64-Shipping_EAC_EOS","FortniteClient-Win64-Shipping_BE","FortniteLauncher"],["Epic Games Launcher"],["Fortnite","Manage Fortnite","Fortnite - Manage","Управление Fortnite","Fortnite — Управление"],["Verify","Проверить"],false),
        "game-recovery-warzone"=>new(["Battle.net"],["cod","cod22","cod23","cod24","ModernWarfare","ModernWarfareLauncher"],["Battle.net","Blizzard Battle.net"],["Call of Duty","Call of Duty®","Call of Duty: Warzone","Call of Duty®: Warzone™","Warzone"],["Scan and Repair","Scan and Repair…","Scan and Repair...","Проверка и восстановление","Проверить и восстановить"],true),
        _=>null};
    internal static bool Supports(string kind)=>Get(kind)!=null;
    internal static string Instructions(string kind)=>kind=="game-recovery-fortnite"?"FlaUI (экспериментально): заранее откройте Epic Games Launcher → Библиотека → Fortnite → Управление.":"FlaUI (экспериментально): заранее откройте меню шестерёнки Call of Duty/Warzone в Battle.net. Подтверждение Begin Scan выполняется вручную.";
    static bool Exact(string[] allowed,string? name)=>name!=null&&allowed.Contains(name.Trim(),StringComparer.OrdinalIgnoreCase);
    static bool GameRunning(Rule r,int session){
        foreach(var name in r.Games){var ps=Process.GetProcessesByName(name);try{if(ps.Any(p=>p.SessionId==session))return true;}finally{foreach(var p in ps)p.Dispose();}}return false;
    }
    static bool Scope(Rule r,AutomationElement e,int pid)=>e.Properties.ProcessId.ValueOrDefault==pid&&!e.IsOffscreen&&Exact(r.Scopes,e.Name);
    static bool Action(Rule r,AutomationElement e,int pid)=>e.Properties.ProcessId.ValueOrDefault==pid&&!e.IsOffscreen&&e.IsEnabled&&Exact(r.Actions,e.Name)&&e.Patterns.Invoke.IsSupported;
    static AutomationElement[] Scopes(Rule r,AutomationElement w,int pid){
        if(Scope(r,w,pid))return [w];
        if(!Exact(r.Titles,w.Name))return [];
        return w.FindAllDescendants(cf=>cf.ByControlType(ControlType.Group)).Concat(w.FindAllDescendants(cf=>cf.ByControlType(ControlType.Pane))).Where(e=>Scope(r,e,pid)).ToArray();
    }
    static AutomationElement[] Actions(Rule r,AutomationElement scope,int pid){
        var buttons=scope.FindAllDescendants(cf=>cf.ByControlType(ControlType.Button)).AsEnumerable();
        if(r.Menu)buttons=buttons.Concat(scope.FindAllDescendants(cf=>cf.ByControlType(ControlType.MenuItem)));
        return buttons.Where(e=>Action(r,e,pid)).ToArray();
    }
    /// <summary>Запускает только разрешённую проверку файлов с повторной проверкой согласия.</summary>
    internal static SteamGameVerification.Outcome TryInvoke(string kind,CancellationToken ct,Func<bool> allowed){
        var rule=Get(kind);if(rule==null)return new(false,"Лаунчер не поддерживается.");
        using var identity=WindowsIdentity.GetCurrent();if(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)||!Automation.Program.DesktopReady())return new(false,"Требуется обычный разблокированный локальный сеанс.");
        using var self=Process.GetCurrentProcess();int session=self.SessionId;
        if(GameRunning(rule,session)||GuestResources.GameRunning())return new(false,"Обнаружен известный игровой процесс. Закройте игру штатно.");
        var candidates=new Dictionary<int,DateTime>();
        foreach(var name in rule.Launchers){var ps=Process.GetProcessesByName(name);try{foreach(var p in ps)if(p.SessionId==session)candidates[p.Id]=p.StartTime.ToUniversalTime();}finally{foreach(var p in ps)p.Dispose();}}
        ct.ThrowIfCancellationRequested();using var automation=new UIA3Automation();
        var windows=automation.GetDesktop().FindAllChildren(cf=>cf.ByControlType(ControlType.Window)).Where(w=>candidates.ContainsKey(w.Properties.ProcessId.ValueOrDefault)&&!w.IsOffscreen&&(Exact(rule.Titles,w.Name)||Exact(rule.Scopes,w.Name))).ToArray();
        if(windows.Length!=1)return new(false,"Не найдено единственное окно нужного лаунчера. Продолжите вручную.");
        var window=windows[0];var pid=window.Properties.ProcessId.ValueOrDefault;var scopes=Scopes(rule,window,pid);
        if(scopes.Length!=1)return new(false,"Не подтверждена единственная именованная область нужной игры. Продолжите вручную.");
        var scope=scopes[0];var actions=Actions(rule,scope,pid);
        if(actions.Length!=1)return new(false,"Элемент проверки не распознан однозначно. Продолжите вручную.");
        ct.ThrowIfCancellationRequested();using var current=Process.GetProcessById(pid);
        if(current.SessionId!=session||current.StartTime.ToUniversalTime()!=candidates[pid]||!Automation.Program.DesktopReady()||GameRunning(rule,session)||GuestResources.GameRunning()||window.IsOffscreen||!(Exact(rule.Titles,window.Name)||Exact(rule.Scopes,window.Name))||!Scope(rule,scope,pid)||!Action(rule,actions[0],pid))return new(false,"Окно, игра или сеанс изменились. Вызов отменён.");
        ct.ThrowIfCancellationRequested();var pattern=actions[0].Patterns.Invoke.Pattern;
        if(!Automation.Program.DesktopReady()||GameRunning(rule,session)||GuestResources.GameRunning()||!allowed())return new(false,"Разрешение отозвано. Нажатие не выполнено.");
        ct.ThrowIfCancellationRequested();pattern.Invoke();
        return new(true,rule.Menu?"FlaUI: вызван Scan and Repair. Проверьте окно Battle.net и подтвердите начало проверки вручную.":"FlaUI: вызвана кнопка Verify. Дождитесь окончания в Epic Games Launcher и проверьте запуск вручную.");
    }
    internal static void SelfTest(){
        var e=Get("game-recovery-fortnite")!;var b=Get("game-recovery-warzone")!;
        if(!Exact(e.Scopes,"Fortnite")||Exact(e.Scopes,"Library")||Exact(e.Scopes,"Fortnite Store")||!Exact(e.Actions,"Verify")||Exact(e.Actions,"Uninstall")||Exact(e.Actions,"Install")||!Exact(b.Scopes,"Call of Duty")||Exact(b.Scopes,"World of Warcraft")||!Exact(b.Actions,"Scan and Repair")||Exact(b.Actions,"Begin Scan")||Exact(b.Actions,"Update")||Supports("game-recovery-roblox")||Supports("game-recovery-pubg"))throw new Exception("Launcher verification allowlist");
        Console.WriteLine("PASS: fixed Epic/Battle.net game scopes and verification action policy");
    }
}
