using F5.Shared;
using System.Diagnostics;

namespace F5.AgentInternal;

// This path never binds a window or uses the settings/update UI. A second
// invocation of lghub.exe can reveal a client which is already in the tray.
internal static partial class GHubMouse {
    internal const int Attempts=3;
    internal const string BackgroundArgument="--background";
    internal sealed class NotReady(string message):InvalidOperationException(message);

    static bool Running(){
        var status=RgbLocal.CheckControllers("ghub").Processes.Single(p=>p.Key=="ghub").State;
        return status switch{
            "observed"=>true,
            "not-observed"=>false,
            _=>throw new NotReady("Не удалось проверить процессы G HUB в текущем сеансе Windows.")
        };
    }

    static bool AgentStarted(){
        using var owner=Process.GetCurrentProcess();
        var agents=Process.GetProcessesByName("lghub_agent");
        try{return agents.Any(p=>p.SessionId==owner.SessionId);}
        catch(InvalidOperationException){return false;} // Startup can replace the agent.
        finally{foreach(var p in agents)p.Dispose();}
    }

    internal static ProcessStartInfo TrayStart(string exe){
        var info=new ProcessStartInfo(exe){
            UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
            WorkingDirectory=Path.GetDirectoryName(exe)!
        };
        info.ArgumentList.Add(BackgroundArgument);
        return info;
    }

    static void Launch(Action check){
        var exe=LightingSetup.InstalledExecutable(hub:true);
        if(exe==null)throw new FileNotFoundException("G HUB не найден в Program Files. Установите Logitech G HUB.");
        LauncherWorkflow.RequireOrdinaryFile(exe);
        using var locked=File.OpenRead(exe);
        if(!GuestAppPilot.Signed(exe,"ghub"))
            throw new InvalidOperationException("Не подтверждена подпись Logitech. Запуск G HUB отменён.");
        if(Running())return; // Windows autostart raced signature verification.
        check();
        if(!GuestUiAutomation.GuestDesktop()){
            // An elevated agent must launch through the user's Explorer.
            if(!LightingSetup.Interactive())
                throw new InvalidOperationException("Для запуска G HUB в трее нужен разблокированный сеанс Windows.");
            bool Allowed(){check();return !Running();}
            if(DesktopShell.OpenAsDesktopUser(exe,Allowed,ghubTray:true))return;
            check();
            if(Running())return;
            throw new NotReady("Не удалось запустить G HUB через Проводник текущего пользователя.");
        }
        try{
            using var child=Process.Start(TrayStart(exe))??throw new NotReady("G HUB не запустился в трее.");
        }catch(System.ComponentModel.Win32Exception e){
            throw new NotReady($"Не удалось запустить G HUB в трее. Код Windows {e.NativeErrorCode}.");
        }
    }

    internal static Task<string> Apply(string hex,Func<bool>? permitted,bool restoring,CancellationToken ct){
        void Check(){
            ct.ThrowIfCancellationRequested();
            if(permitted?.Invoke()==false)throw new OperationCanceledException("Доступ к подсветке мыши отозван.");
        }
        void Start(){
            Lighting.ResetMouseSession();
            Launch(Check);
        }
        Task<string> Write(){
            RgbLocal.CheckControllers("ghub");
            return Lighting.Mouse(hex,()=>!ct.IsCancellationRequested&&permitted?.Invoke()!=false);
        }
        return Run(restoring,Check,Running,Start,AgentStarted,Write,ms=>Task.Delay(ms,ct));
    }

    // LightingRestore persists its own budget across agent restarts. A boot
    // restore consumes exactly one attempt here, never three nested retries.
    static async Task<string> Run(bool restoring,Action check,Func<bool> running,Action start,
        Func<bool> agentStarted,Func<Task<string>> write,Func<int,Task> delay){
        var budget=restoring?1:Attempts;
        for(int attempt=1;;attempt++){
            check();
            try{
                if(!running()){
                    start();
                    // The launcher can exit before the SDK host is running.
                    // Older builds can service the SDK without a separate agent.
                    for(int i=0;i<20&&!agentStarted();i++){
                        await delay(500);
                        check();
                    }
                    if(!running())throw new NotReady("После запуска процессы G HUB не появились в текущем сеансе.");
                }
                check();
                var result=await write();
                return attempt==1?result:$"{result} Попытка {attempt}/{budget}.";
            }catch(NotReady e){
                if(attempt>=budget){
                    if(restoring)throw;
                    throw new InvalidOperationException($"Не удалось изменить цвет мыши за {budget} попытки. {e.Message}",e);
                }
                // Retry a cold or restarting SDK without raising any existing UI.
                for(int i=0;i<(attempt==1?6:14);i++){
                    await delay(500);
                    check();
                }
            }
        }
    }
}
