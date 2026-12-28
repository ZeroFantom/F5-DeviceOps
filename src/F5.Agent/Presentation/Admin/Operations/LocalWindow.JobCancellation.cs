using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;

// A cancellation request belongs to exactly one delivery. Shutdown, a lost session and
// an operator declining a test must not be reported as a successful server cancellation.
internal sealed class AgentJobControl : IDisposable {
    readonly string id;
    readonly CancellationToken shutdown;
    readonly CancellationTokenSource stop;
    internal AgentJobControl(Job job,CancellationToken shutdown){
        id=job.Id;this.shutdown=shutdown;
        stop=CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        if(job.CancelRequested)stop.Cancel();
    }
    internal CancellationToken Token=>stop.Token;
    internal bool Requested=>stop.IsCancellationRequested&&!shutdown.IsCancellationRequested;
    internal static bool Matches(Job job,PollResponse poll)=>job.CancelRequested||poll.CancelJobId==job.Id;
    internal void Observe(PollResponse poll){
        if(!stop.IsCancellationRequested&&(poll.CancelJobId==id||poll.Job is {CancelRequested:true} j&&j.Id==id))stop.Cancel();
    }
    internal static string OutcomeEvent(string kind,string state)=>
        kind==CommandId.RgbMouse&&state=="failed"?EventCodes.MouseLightingFailed:
        MaintenanceJobs.KeyboardLight(kind)&&state=="failed"?"rgb-keyboard-failed":
        (OpenRgbMachine.ColorJob(kind)||MaintenanceJobs.MsiColor(kind)||kind==CommandId.RgbPc)&&state=="failed"?"rgb-switch-failed":"job-"+state;
    internal static JobResult Cancelled(string message="Задание отменено до запуска.")=>new("cancelled",message);
    public void Dispose()=>stop.Dispose();
}

internal sealed partial class LocalWindow {
    AgentJobControl? jobControl;

    void FinishActive(){
        // Only reached once work has stopped and its result is accepted or expired.
        jobControl?.Dispose();jobControl=null;
        active=null;pending=null;testing=false;
    }

    // Maintenance and UIA callbacks run on worker threads. Read the current
    // permission on the UI thread, including after a dialog opens or a job ends.
    bool LightingPermission(Func<bool> check)=>ReadPermission(check,lifetime.Token);
    static bool ReadPermission(Func<bool> check,CancellationToken stop)=>!stop.IsCancellationRequested&&
        Dispatcher.UIThread.Invoke(check,DispatcherPriority.Send,stop);

    internal static void LightingPermissionSelfTest(){
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var layer=new InteractionLayer();
        bool Allowed()=>ReadPermission(()=>!layer.IsVisible,limit.Token);
        bool OnWorker(){
            var read=Task.Run(Allowed);
            while(!read.IsCompleted){
                limit.Token.ThrowIfCancellationRequested();
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(1);
            }
            return read.GetAwaiter().GetResult();
        }
        if(!OnWorker())throw new Exception("Unexpected initial interaction");
        layer.IsVisible=true;
        if(OnWorker())throw new Exception("Stale interaction permission");
        limit.Cancel();
        if(Allowed())throw new Exception("Shutdown accepted");
        Console.WriteLine("PASS: lighting permission from worker follows Avalonia visibility and shutdown");
    }

    async Task<JobResult> RunRemoteJob(Job job,AgentJobControl control){
        try{
            if(control.Requested){
                // If this is a retry of an already committed RGB job the journal wins.
                if(job.Kind is CommandId.RgbPc or CommandId.RgbMouse||OpenRgbMachine.ColorJob(job.Kind)||MaintenanceJobs.MsiColor(job.Kind)||MaintenanceJobs.SignalRgb(job.Kind)||KeyboardLighting.Command(job.Kind))
                    return await Maintenance.Run(job,()=>false,()=>control.Requested);
                return AgentJobControl.Cancelled();
            }
            if(job.Origin=="telegram")return new("declined","Источник задания больше не поддерживается.");
            if(job.Kind=="inventory")return await RemoteInventory(control.Token);
            if(!RemoteJob(job))return new("declined","Рабочий стол Windows недоступен или станция занята.");
            if(KeyboardLighting.Command(job.Kind)){
                var keyboard=CurrentKeyboardProfile();
                bool Allowed()=>ReadPermission(()=>keyboard!=null&&cfg?.Id==keyboard.Station&&RemoteJob(job)&&!localBusy&&!testing&&
                    !desktopJobPending&&!InteractionOpen&&!automationOpen&&!transferPending,control.Token)&&
                    Automation.Program.DesktopReady();
                var result=await Task.Run(()=>Maintenance.Run(job,Allowed,()=>control.Requested,ct:control.Token,keyboard:keyboard));
                if(result.State=="completed"){keyboardAttempts=0;nextKeyboardRestore=default;}
                return result;
            }
            if(BrowserAutomation.Command(job.Kind)){
                if(job.Origin!=F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin||job.Color!=null||AgentElevated())return new("declined","Для проверки требуется обычный агент Windows и команда администратора.");
                bool Allowed()=>ReadPermission(()=>RemoteJob(job)&&DateTimeOffset.UtcNow<job.Created.AddMinutes(2),control.Token);
                return await Task.Run(()=>GuestBrowserPilot.Diagnose(job.Kind,Allowed,control.Token),control.Token);
            }
            if(MaintenanceJobs.LightingSetup(job.Kind)){
                if(job.Origin!=F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin||job.Color!=null)return new("declined","Настройка доступна только администратору.");
                bool Allowed()=>LightingPermission(()=>RemoteJob(job)&&!localBusy&&!testing&&!desktopJobPending&&!InteractionOpen&&!automationOpen&&
                    DateTimeOffset.UtcNow<job.Created.AddMinutes(3));
                var outcome=await Task.Run(async()=>{
                    try{
                        await ClientPreparation.Before(job.Id,ManagedClientIdentity.ForLighting(job.Kind)!,Allowed,control.Token);
                        return job.Kind==CommandId.RgbSetupMsi?await PcLighting.MsiSettings(Allowed,control.Token):
                            await LightingSetup.Run(job.Kind,Allowed,control.Token);
                    }catch(ClientPreparation.Failure e){return new JobResult("failed",e.Message);}
                    catch(OperationCanceledException){return AgentJobControl.Cancelled("Подготовка приложения отменена.");}
                });
                if(outcome.State=="completed"){
                    if(job.Kind==CommandId.RgbSetupGhub)HubStatus("ready",TimeSpan.FromMinutes(10));
                    checkColorsAfter=default;
                }
                return outcome;
            }
            if(job.Kind==CommandId.DeviceTestLocal)return await RunPeripheralHealth(job,control.Token);
            if(job.Kind==CommandId.DeviceTest)return await RemoteWebTests(job,control.Token);
            if(job.Kind==CommandId.AgentFullscreen){
                Full();
                return new("completed","Окно переведено в полноэкранный режим. Фокус зависит от Windows.");
            }
            if(job.Kind==OpenRgbCommand.Kind)return await RemoteOpenRgb(job);
            if(GameRecovery.Guide(job.Kind) is {} guide)return await GuideRecovery(job,guide,control);
            if(LauncherReview.Url(job.Kind) is {} url){
                Open(url);return new("completed","Открыт официальный источник. Установка не выполнялась.");
            }
            var applied=await Task.Run(()=>Maintenance.Run(job,()=>RemoteJob(job),()=>control.Requested,
                ()=>LightingPermission(()=>RemoteJob(job)&&job.Origin==F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin&&
                    !localBusy&&!testing&&!desktopJobPending&&!InteractionOpen&&!automationOpen),control.Token));
            if(applied.State=="completed"&&(MaintenanceJobs.MsiColor(job.Kind)||OpenRgbMachine.ColorJob(job.Kind)||job.Kind is CommandId.RgbPc or CommandId.RgbMouse)){
                refreshRgb=true;
                if(applied.Summary.StartsWith("OpenRGB ·",StringComparison.Ordinal))journal.Add("rgb-openrgb-fallback",job.Id);
                try{SavedLights().Remember(job,applied.Summary);}
                catch(Exception e){WriteLog("RGB · "+e.Message);journal.Add("rgb-storage-failed",job.Id);}
            }
            return applied;
        }
        catch(OperationCanceledException e) when(control.Requested&&e.CancellationToken==control.Token&&
            (BrowserAutomation.Command(job.Kind)||job.Kind is CommandId.DeviceTest or CommandId.DeviceTestLocal or "inventory")){
            if(BrowserAutomation.Command(job.Kind))return AgentJobControl.Cancelled();
            return AgentJobControl.Cancelled(job.Kind switch{
                "inventory"=>"Запрос инвентаризации отменён.",
                CommandId.DeviceTest=>"Проверка отменена. Уже открытые вкладки браузера оставлены открытыми.",
                _=>"Локальная проверка устройств отменена."
            });
        }
        finally{
            // The assignment to work and panel cleanup must be complete before result delivery.
            Dispatcher.UIThread.Post(()=>{if(!exiting&&ReferenceEquals(jobControl,control))_=Tick();});
        }
    }

    async Task<JobResult> RemoteInventory(CancellationToken token){
        // A periodic read belongs to the agent. Cancel only this job's wait for it.
        // A job-specific scan cooperates between read-only probes.
        StartRgbProbe();
        var shared=scanWork;
        var report=shared==null?await Task.Run(()=>Inventory.Read(token),token):await shared.WaitAsync(token);
        if(shared==null||ReferenceEquals(scanWork,shared)){
            scanWork=null;StoreInventory(report);
        }
        return new(report.InventoryError==null?"completed":"failed",report.InventoryError??$"Устройств: {report.Devices.Length}");
    }
}
