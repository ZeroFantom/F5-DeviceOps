using System.Diagnostics;
using System.Security.Principal;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
namespace F5.AgentInternal;

internal static class SteamGameVerification {
    internal record Outcome(bool Invoked,string Message);
    sealed record Rule(string Game,string Process);
    static Rule? Get(string kind)=>kind switch{
        "game-recovery-pubg"=>new("PUBG: BATTLEGROUNDS","TslGame"),
        "game-recovery-phasmophobia"=>new("Phasmophobia","Phasmophobia"),
        _=>null};
    internal static bool Supports(string kind)=>Get(kind)!=null;
    static bool Title(Rule r,string title)=>new[]{r.Game,r.Game+" - Properties","Properties - "+r.Game,r.Game+" – Properties","Properties – "+r.Game,r.Game+" — Свойства","Свойства — "+r.Game,r.Game+" - Свойства","Свойства - "+r.Game}.Contains(title,StringComparer.OrdinalIgnoreCase);
    static bool Button(string name)=>new[]{"Verify integrity of game files","Verify integrity of game files…","Verify integrity of game files...","Проверить целостность файлов игры","Проверить целостность файлов игры…","Проверить целостность файлов игры...","Проверить целостность файлов"}.Contains(name.Trim(),StringComparer.OrdinalIgnoreCase);
    /// <summary>Вызывает только фиксированную кнопку проверки после повторного согласия родителя.</summary>
    internal static Outcome TryInvoke(string kind,CancellationToken ct,Func<bool> allowed){
        var rule=Get(kind);if(rule==null)return new(false,"Игра не поддерживается.");
        using var identity=WindowsIdentity.GetCurrent();
        if(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)||!Automation.Program.DesktopReady())return new(false,"Требуется обычный разблокированный локальный сеанс.");
        using var self=Process.GetCurrentProcess();int session=self.SessionId;
        bool GameRunning(){
            var games=Process.GetProcessesByName(rule.Process);
            try{return games.Any(p=>p.SessionId==session);}finally{foreach(var p in games)p.Dispose();}
        }
        if(GameRunning())return new(false,"Обнаружен процесс игры. Закройте её штатно.");
        var candidates=new Dictionary<int,DateTime>();
        foreach(var name in new[]{"steam","steamwebhelper"}){
            var processes=Process.GetProcessesByName(name);
            try{foreach(var p in processes)if(p.SessionId==session)candidates[p.Id]=p.StartTime.ToUniversalTime();}
            finally{foreach(var p in processes)p.Dispose();}
        }
        ct.ThrowIfCancellationRequested();
        using var automation=new UIA3Automation();
        var windows=automation.GetDesktop().FindAllChildren(cf=>cf.ByControlType(ControlType.Window)).Where(w=>candidates.ContainsKey(w.Properties.ProcessId.ValueOrDefault)&&!w.IsOffscreen&&Title(rule,w.Name)).ToArray();
        if(windows.Length!=1)return new(false,"Не найдено единственное окно свойств нужной игры. Проверьте вручную.");
        var window=windows[0];var pid=window.Properties.ProcessId.ValueOrDefault;
        var buttons=window.FindAllDescendants(cf=>cf.ByControlType(ControlType.Button)).Where(b=>b.Properties.ProcessId.ValueOrDefault==pid&&b.IsEnabled&&!b.IsOffscreen&&Button(b.Name)&&b.Patterns.Invoke.IsSupported).ToArray();
        if(buttons.Length!=1)return new(false,"Кнопка проверки не распознана однозначно. Продолжите вручную.");
        using var current=Process.GetProcessById(pid);
        if(current.SessionId!=session||current.StartTime.ToUniversalTime()!=candidates[pid]||!Automation.Program.DesktopReady()||GameRunning()||!Title(rule,window.Name)||!Button(buttons[0].Name)||!buttons[0].IsEnabled||buttons[0].IsOffscreen)return new(false,"Состояние окна или сеанса изменилось. Нажатие не выполнено.");
        ct.ThrowIfCancellationRequested();
        var pattern=buttons[0].Patterns.Invoke.Pattern;
        if(!Automation.Program.DesktopReady()||GameRunning()||!allowed())return new(false,"Разрешение отозвано. Нажатие не выполнено.");
        ct.ThrowIfCancellationRequested();pattern.Invoke();
        return new(true,"FlaUI: кнопка проверки вызвана. Дождитесь окончания в Steam и вручную проверьте запуск.");
    }
    internal static void SelfTest(){
        var pubg=Get("game-recovery-pubg")!;
        if(!Title(pubg,"PUBG: BATTLEGROUNDS - Properties")||Title(pubg,"Steam")||Title(pubg,"Phasmophobia")||Title(pubg,"PUBG: BATTLEGROUNDS - Store")||!Button("Verify integrity of game files")||!Button("Проверить целостность файлов игры")||Button("Uninstall")||Supports("game-recovery-warzone")||Supports("game-recovery-roblox"))throw new InvalidOperationException("Steam verification allowlist failed");
        Console.WriteLine("PASS: fixed Steam verification game and selector policy");
    }
}
