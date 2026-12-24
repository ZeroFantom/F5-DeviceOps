using System.Diagnostics;
using System.Security.Principal;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
namespace F5.AgentInternal;

/// <summary>Experimental single-game update request; no download completion claim.</summary>
internal static class SteamUpdatePilot {
    internal const string Kind="phasmophobia";
    internal static bool Supports(string? kind)=>kind is "pubg" or "phasmophobia";
    static bool Title(string kind,string? title)=>string.Equals(title,kind=="pubg"?"PUBG: BATTLEGROUNDS":"Phasmophobia",StringComparison.Ordinal);
    static bool Button(string? name)=>name is "Update" or "Обновить";
    internal static SteamGameVerification.Outcome TryInvoke(string kind,CancellationToken ct,Func<bool> allowed){
        if(!Supports(kind))return new(false,"Игра не поддерживается.");
        using var identity=WindowsIdentity.GetCurrent();
        if(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)||!Automation.Program.DesktopReady())
            return new(false,"Требуется обычный разблокированный локальный сеанс.");
        using var self=Process.GetCurrentProcess();var session=self.SessionId;
        bool InUse()=>SteamGameVerification.InUse("game-recovery-"+kind,session);
        if(InUse())return new(false,"Выбранная игра запущена. Закройте её перед обновлением.");
        var candidates=new Dictionary<int,DateTime>();
        foreach(var name in new[]{"steam","steamwebhelper"}){
            var processes=Process.GetProcessesByName(name);
            try{foreach(var p in processes)if(p.SessionId==session)candidates[p.Id]=p.StartTime.ToUniversalTime();}
            finally{foreach(var p in processes)p.Dispose();}
        }
        ct.ThrowIfCancellationRequested();
        using var automation=new UIA3Automation();
        var windows=automation.GetDesktop().FindAllChildren(cf=>cf.ByControlType(ControlType.Window))
            .Where(w=>candidates.ContainsKey(w.Properties.ProcessId.ValueOrDefault)&&!w.IsOffscreen&&Title(kind,w.Name)).ToArray();
        if(windows.Length!=1)return new(false,"Отдельное окно выбранной игры не распознано. Используйте штатный интерфейс Steam вручную.");
        var window=windows[0];var pid=window.Properties.ProcessId.ValueOrDefault;
        var buttons=window.FindAllDescendants(cf=>cf.ByControlType(ControlType.Button))
            .Where(b=>b.Properties.ProcessId.ValueOrDefault==pid&&!b.IsOffscreen&&b.IsEnabled&&Button(b.Name)&&b.Patterns.Invoke.IsSupported).ToArray();
        if(buttons.Length!=1)return new(false,"Не найдена единственная кнопка обновления этой игры.");
        using var target=Process.GetProcessById(pid);
        bool Ready()=>!ct.IsCancellationRequested&&!target.HasExited&&target.SessionId==session&&target.StartTime.ToUniversalTime()==candidates[pid]&&
            Automation.Program.DesktopReady()&&!InUse()&&!window.IsOffscreen&&Title(kind,window.Name)&&
            buttons[0].Properties.ProcessId.ValueOrDefault==pid&&buttons[0].IsEnabled&&!buttons[0].IsOffscreen&&Button(buttons[0].Name);
        if(!Ready())return new(false,"Состояние окна изменилось; вызов не выполнен.");
        var invoke=buttons[0].Patterns.Invoke.Pattern;
        if(!allowed()||!Ready())return new(false,"Разрешение не получено либо состояние изменилось. Вызов не выполнен.");
        ct.ThrowIfCancellationRequested();invoke.Invoke();
        return new(true,"Кнопка обновления выбранной игры вызвана. Проверьте фактическую загрузку и завершение в Steam; повторного вызова нет.");
    }
    internal static void SelfTest(){
        if(!Title("phasmophobia","Phasmophobia")||!Title("pubg","PUBG: BATTLEGROUNDS")||Title("pubg","Phasmophobia")||Title("phasmophobia","Steam")||Title("phasmophobia","Phasmophobia - Properties")||!Button("Update")||!Button("Обновить")||Button("Install")||Button("Play")||Button("Update all")||Button("Resume"))
            throw new InvalidOperationException("Steam update pilot allowlist failed");
    }
}
