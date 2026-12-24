using System.Diagnostics;
using System.Security.Principal;
using FlaUI.Core.AutomationElements;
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
    // A file operation conflicts only with the title whose files it changes.
    internal static bool InUse(string kind,int session){
        if(Get(kind) is not {} rule)return true;
        var games=Process.GetProcessesByName(rule.Process);
        try{return games.Any(p=>p.SessionId==session);}finally{foreach(var p in games)p.Dispose();}
    }
    static bool Title(Rule r,string title)=>new[]{r.Game,r.Game+" - Properties","Properties - "+r.Game,r.Game+" – Properties","Properties – "+r.Game,r.Game+" — Свойства","Свойства — "+r.Game,r.Game+" - Свойства","Свойства - "+r.Game}.Contains(title,StringComparer.OrdinalIgnoreCase);
    static bool Button(string name)=>new[]{"Verify integrity of game files","Verify integrity of game files…","Verify integrity of game files...","Проверить целостность файлов игры","Проверить целостность файлов игры…","Проверить целостность файлов игры...","Проверить целостность файлов"}.Contains(name.Trim(),StringComparer.OrdinalIgnoreCase);
    // Experimental exact names. Never interpret a generic download bar or a previous success message.
    static bool VerificationProgressName(string? name)=>name!=null&&new[]{
        "Verifying integrity of game files","Verifying integrity of game files…","Verifying integrity of game files...",
        "Проверка целостности файлов игры","Проверка целостности файлов игры…","Проверка целостности файлов игры..."
    }.Contains(name.Trim(),StringComparer.OrdinalIgnoreCase);
    internal static int? Percent(double min,double max,double value){
        if(!double.IsFinite(min)||!double.IsFinite(max)||!double.IsFinite(value)||max<=min||value<min||value>max)return null;
        var span=max-min;if(!double.IsFinite(span))return null;
        var fraction=(value-min)/span;
        return double.IsFinite(fraction)&&fraction is >=0 and <=1?(int)Math.Floor(100*fraction):null;
    }
    static AutomationElement[] VerificationBars(AutomationElement window,int pid)=>window.FindAllDescendants(cf=>cf.ByControlType(ControlType.ProgressBar))
        .Where(e=>e.Properties.ProcessId.ValueOrDefault==pid&&!e.IsOffscreen&&VerificationProgressName(e.Name)).ToArray();
    // One bounded observation after Invoke, inside the existing isolated worker watchdog.
    // 100% is not success; the launcher may still need to replace files.
    static string ReadProgress(AutomationElement window,int pid,Rule rule,Process current,int session,DateTime started,CancellationToken ct){
        const string unknown="FlaUI: кнопка проверки вызвана; прогресс Steam не подтверждён. Проверьте завершение и запуск вручную.";
        try{
            if(ct.IsCancellationRequested||!Automation.Program.DesktopReady()||current.HasExited||current.SessionId!=session||current.StartTime.ToUniversalTime()!=started||window.IsOffscreen||window.Properties.ProcessId.ValueOrDefault!=pid||!Title(rule,window.Name))return unknown;
            var bars=VerificationBars(window,pid);
            if(bars.Length!=1)return unknown;
            if(!bars[0].Patterns.RangeValue.IsSupported)return "FlaUI: Steam показал именованный индикатор проверки; процент неизвестен. Итог не подтверждён.";
            var range=bars[0].Patterns.RangeValue.Pattern;
            var percent=Percent(range.Minimum.Value,range.Maximum.Value,range.Value.Value);
            return percent is {} p?$"FlaUI: наблюдение индикатора проверки Steam — {p}%. Это снимок, не подтверждение завершения.":"FlaUI: Steam показал индикатор проверки; числовой диапазон недостоверен. Итог не подтверждён.";
        }catch{return unknown;}
    }
    /// <summary>Вызывает только фиксированную кнопку проверки после повторного согласия родителя.</summary>
    internal static Outcome TryInvoke(string kind,CancellationToken ct,Func<bool> allowed){
        var rule=Get(kind);if(rule==null)return new(false,"Игра не поддерживается.");
        using var identity=WindowsIdentity.GetCurrent();
        if(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)||!Automation.Program.DesktopReady())return new(false,"Требуется обычный разблокированный локальный сеанс.");
        using var self=Process.GetCurrentProcess();int session=self.SessionId;
        if(InUse(kind,session))return new(false,"Выбранная игра запущена. Закройте её перед проверкой файлов.");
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
        if(current.SessionId!=session||current.StartTime.ToUniversalTime()!=candidates[pid]||!Automation.Program.DesktopReady()||InUse(kind,session)||!Title(rule,window.Name)||!Button(buttons[0].Name)||!buttons[0].IsEnabled||buttons[0].IsOffscreen)return new(false,"Состояние окна или сеанса изменилось. Нажатие не выполнено.");
        ct.ThrowIfCancellationRequested();
        if(VerificationBars(window,pid).Length!=0)return new(false,"Уже отображается индикатор проверки Steam. Не запускайте повторно; проверьте состояние вручную.");
        var pattern=buttons[0].Patterns.Invoke.Pattern;
        if(!Automation.Program.DesktopReady()||InUse(kind,session)||!allowed())return new(false,"Разрешение отозвано. Нажатие не выполнено.");
        ct.ThrowIfCancellationRequested();pattern.Invoke();
        return new(true,ReadProgress(window,pid,rule,current,session,candidates[pid],ct));
    }
    internal static void SelfTest(){
        var pubg=Get("game-recovery-pubg")!;
        if(pubg.Process!="TslGame"||Get("game-recovery-phasmophobia")?.Process!="Phasmophobia"||
           !InUse("unknown",0))throw new InvalidOperationException("Steam file conflict scope");
        if(!Title(pubg,"PUBG: BATTLEGROUNDS - Properties")||Title(pubg,"Steam")||Title(pubg,"Phasmophobia")||Title(pubg,"PUBG: BATTLEGROUNDS - Store")||!Button("Verify integrity of game files")||!Button("Проверить целостность файлов игры")||Button("Uninstall")||Supports("game-recovery-warzone")||Supports("game-recovery-roblox"))throw new InvalidOperationException("Steam verification allowlist failed");
        if(!VerificationProgressName("Verifying integrity of game files")||!VerificationProgressName("Проверка целостности файлов игры")||
            VerificationProgressName("Download")||VerificationProgressName("All files successfully validated")||
            Percent(0,100,42)!=42||Percent(10,30,20)!=50||Percent(0,100,100)!=100||
            Percent(0,0,0)!=null||Percent(0,100,101)!=null||Percent(0,100,double.NaN)!=null||Percent(-double.MaxValue,double.MaxValue,0)!=null)
            throw new InvalidOperationException("Steam verification readback selector or range policy failed");
        Console.WriteLine("PASS: fixed Steam verification game and selector policy; experimental progress observation");
    }
}
