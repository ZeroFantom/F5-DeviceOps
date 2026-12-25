using F5.Shared;
using System.Diagnostics;

namespace F5.AgentInternal;

// Start in the tray. Only the signed two-option workflow can open the settings
// when they differ or cannot be verified, under interactive maintenance permission.
internal static partial class GHubMouse {
    internal const int Attempts=3;
    const int PreferenceAttempts=3;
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

    internal static Task<string> Apply(string hex,Func<bool>? permitted,bool restoring,CancellationToken ct,Func<bool>? allowSettingsUi,string? jobId=null){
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
        GHubPreferences.State ReadPreferences()=>GHubPreferences.Check(()=>{Check();return true;});
        bool CanConfigure()=>!ct.IsCancellationRequested&&permitted?.Invoke()==true&&allowSettingsUi?.Invoke()==true&&
            GuestUiAutomation.GuestDesktop()&&DesktopShell.CommandReady();
        async Task<GHubSettings.Result> Configure(){
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(35));
            try{
                RgbLocal.CheckControllers("ghub");
                // An SDK write does not require the settings window. Repair rights only if UIA is needed.
                if(jobId!=null)await ClientPreparation.Before(jobId,"ghub",CanConfigure,limit.Token);
                var result=await GHubSettings.ApplyAsync(CanConfigure,limit.Token,allowOpen:true);
                Check();
                // ApplyMouse already holds MouseGate. Reconnect after enabling LED support.
                if(result.Ok&&result.Code=="applied")Lighting.ResetMouseSession();
                return result;
            }catch(OperationCanceledException) when(!ct.IsCancellationRequested&&limit.IsCancellationRequested){
                return new(false,"timeout","Истекло время настройки G HUB.");
            }
        }
        return Run(restoring,Check,Running,Start,AgentStarted,ReadPreferences,Write,ms=>Task.Delay(ms,ct),
            new Correction(CanConfigure,Configure));
    }

    sealed record Correction(Func<bool> Allowed,Func<Task<GHubSettings.Result>> Apply);
    // Never update the vendor database here. One verified UI workflow at most,
    // even if SQLite reports an old snapshot again or the SDK needs retries.
    static async Task<string> InspectPreferences(Action check,Func<GHubPreferences.State> read,Func<int,Task> delay,Correction? correction){
        var state=GHubPreferences.State.Unknown;
        GHubSettings.Result? adjusted=null;
        for(int i=1;i<=PreferenceAttempts;i++){
            check();
            state=read();
            check();
            if(state==GHubPreferences.State.Matches){
                var status=adjusted?.Code=="applied"?"исправлены и проверены":"проверены";
                return $"Настройки G HUB {status} (попытка {i}/{PreferenceAttempts}). Игровая подсветка включена, постоянный профиль не задан.";
            }
            // Let a cold database recover once before requesting the UI. Only
            // the verified client can determine the state of an omitted field.
            if((state!=GHubPreferences.State.Unknown||i>1)&&adjusted==null&&correction!=null){
                try{
                    adjusted=correction.Allowed()?await correction.Apply():
                        new(false,"blocked","Для автонастройки нужны разблокированный рабочий стол и разрешение на обслуживание.");
                }catch(Exception e) when(e is not (OperationCanceledException or OutOfMemoryException)){
                    adjusted=new(false,"uncertain","Не удалось подтвердить автонастройку G HUB.");
                }
                check();
                if(adjusted.Ok&&i==PreferenceAttempts)return "Настройки проверены в окне G HUB. "+adjusted.Message;
            }
            // A verified readback from the live client is meaningful when SQLite
            // omits the profile, but never override explicitly conflicting values.
            if(adjusted is {Ok:true}&&state is GHubPreferences.State.LedOnProfileUnknown or GHubPreferences.State.Unknown)
                return "Настройки проверены в окне G HUB. "+adjusted.Message;
            if(i<PreferenceAttempts)await delay(500);
        }
        var detail=adjusted is {Ok:false}?adjusted.Message+" ":"";
        if(state==GHubPreferences.State.LedOnProfileUnknown)
            return $"Предупреждение · {detail}Игровая подсветка включена. Постоянный профиль G HUB не подтверждён.";
        return state is GHubPreferences.State.Different or GHubPreferences.State.LedOffProfileUnknown
            ?$"Предупреждение · {detail}Настройки G HUB отличаются после {PreferenceAttempts} проверок. Запустите «G HUB · настройки по умолчанию»."
            :$"Предупреждение · {detail}За {PreferenceAttempts} проверки настройки G HUB не подтверждены. Проверьте доступ к базе настроек в текущем сеансе Windows.";
    }

    // LightingRestore persists its own budget across agent restarts. A boot
    // restore consumes exactly one attempt here, never three nested retries.
    static async Task<string> Run(bool restoring,Action check,Func<bool> running,Action start,
        Func<bool> agentStarted,Func<GHubPreferences.State> readPreferences,Func<Task<string>> write,Func<int,Task> delay,
        Correction? correction=null){
        var budget=restoring?1:Attempts;
        string? preferences=null;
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
                // Wait for the tray startup before reading the user's database. An SDK
                // retry must not restart the independent three-read preference budget.
                preferences??=await InspectPreferences(check,readPreferences,delay,correction);
                check();
                var result=await write();
                var retry=attempt==1?"":$" Попытка SDK {attempt}/{budget}.";
                return $"{result}{retry} {preferences}";
            }catch(NotReady e){
                if(attempt>=budget){
                    var details=preferences==null?e.Message:e.Message+" "+preferences;
                    if(restoring)throw new NotReady(details);
                    throw new InvalidOperationException($"Не удалось изменить цвет мыши за {budget} попытки. {details}",e);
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
