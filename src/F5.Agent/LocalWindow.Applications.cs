using F5.Shared;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    bool CanOpenClient()=>desktopAvailable&&!exiting&&active==null&&!localBusy&&!guest.ActionRunning&&!GuestResources.GameRunning();
    // A publisher website or signed launcher can be handed to the logged-in
    // Explorer shell. Upgrades and media commands still require an ordinary Agent.
    string DesktopAppStatus(){
        if(!desktopAvailable||!Automation.Program.DesktopReady())return "locked";
        if(exiting||active!=null||localBusy||guest.ActionRunning||automationOpen||InteractionOpen)return "busy";
        if(GuestResources.GameRunning())return DesktopShell.Available?"shell":"game";
        if(GuestUiAutomation.GuestDesktop())return "ready";
        return GuestWindowExplorer.RecorderDesktop()&&DesktopShell.Available?"shell":"unavailable";
    }
    bool AppAvailable(Job job)=>DesktopAppStatus() switch{
        "ready"=>true,"shell"=>DesktopApps.OpenOnly(job.Kind),_=>false
    };
    string? appRequested,lastApp;
    volatile AppReceipt? appReceipt;
    Task? appTask;

    // Credentials and consent remain in the publisher's application. Our embedded
    // sheet only lets the operator request a second version check.
    async Task<bool> WaitForVendor(Job job,CancellationToken stop){
        async Task<bool> Present(){
            bool Current()=>!stop.IsCancellationRequested&&RemoteReady&&CanUseAutomation()&&
                appRequested==job.Id&&serviceJob is {CancelRequested:false} current&&current.Id==job.Id;
            if(!Current()||InteractionOpen||automationOpen||DesktopApps.Product(job.Kind) is not {} product)return false;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            var check=GuestPortalUi.Button("Проверить версию снова",primary:true);
            var close=GuestPortalUi.Button("Завершить без проверки");
            var panel=new StackPanel{Spacing=12,Children={
                Label("Завершите обновление в окне издателя. Логин, пароль и код подтверждения вводите только там.",14,Ink),
                check,close}};
            check.Click+=(_,_)=>FinishInteraction(panel,Current());
            close.Click+=(_,_)=>FinishInteraction(panel,false);
            bool returnToTray=!IsVisible||WindowState==WindowState.Minimized;
            if(Unlocked||checkingPin)LockAdmin();
            Reveal();
            var poll=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
            poll.Tick+=(_,_)=>{if(!Current())FinishInteraction(panel,false);};
            poll.Start();
            try{
                return await ShowInteractionAsync("Обновление · "+product.Name,panel,check,timeout.Token,dismissOnDeactivate:false)
                    &&Current()&&!timeout.IsCancellationRequested;
            }finally{
                poll.Stop();FinishInteraction(panel,false);
                if(returnToTray&&!InteractionOpen&&!Unlocked&&!exiting&&IsVisible)MinimizeToTray();
            }
        }
        return await Dispatcher.UIThread.InvokeAsync(Present);
    }

    void LaunchRequestedApplication(PollResponse? data){
        if(appRequested is not {} id||id==lastApp||appTask is {IsCompleted:false}||
           data?.ServiceJob is not {State:"delivered"} job||job.Id!=id||!DesktopApps.Allowed(job)||job.Kind==DesktopApps.Stop)return;
        lastApp=id;
        if(AgentJobControl.Matches(job,data)){appReceipt=new(id,"cancelled-before-start");return;}
        if(automationOpen||InteractionOpen||!AppAvailable(job)||data.Recording!=null){
            appReceipt=new(id,"declined");return;
        }
        var stop=lifetime.Token;
        bool Guard(){
            if(stop.IsCancellationRequested)return false;
            var t=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.UIThread.Post(()=>t.TrySetResult(!automationOpen&&!InteractionOpen&&RemoteReady&&serviceJob?.Id==id&&!serviceJob.CancelRequested&&appRequested==id&&AppAvailable(job)));
            try{return t.Task.WaitAsync(TimeSpan.FromSeconds(2),stop).GetAwaiter().GetResult()&&Automation.Program.DesktopReady();}
            catch{return false;}
        }
        appTask=Task.Run(async()=>{
            var code="failed";
            try{code=await Automation.Program.RunDesktopApp(job,Guard,()=>WaitForVendor(job,stop),stop);}
            catch(OperationCanceledException){code="declined";}
            catch(Exception e){WriteLog("Applications "+e.GetType().Name);}
            finally{appReceipt=new(id,code);}
        });
    }
}
