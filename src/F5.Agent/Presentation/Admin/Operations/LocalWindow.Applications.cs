using F5.Shared;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    bool CanOpenClient()=>desktopAvailable&&!exiting&&active==null&&!localBusy&&!guest.ActionRunning;
    // The shell can open fixed sites and verified applications, including Discord.
    // The updater needs the ordinary interactive Agent.
    string DesktopAppStatus(){
        if(!desktopAvailable||!Automation.Program.DesktopReady())return "locked";
        if(exiting||active!=null||localBusy||guest.ActionRunning||automationOpen||InteractionOpen)return "busy";
        if(GuestUiAutomation.GuestDesktop())return "ready";
        return GuestWindowExplorer.RecorderDesktop()&&DesktopShell.Available?"shell":"unavailable";
    }
    bool AppAvailable(Job job)=>DesktopAppStatus() switch{
        "ready"=>true,"shell"=>DesktopApps.OpenOnly(job.Kind),_=>false
    };
    string? appRequested,lastApp;
    volatile AppReceipt? appReceipt;
    Task? appTask;
    volatile GameProgress? currentGameProgress;
    bool gameCacheHit;
    long nextGameHeartbeat;
    partial void ShowGameProgress(GameProgress? value);

    // Only the UI thread owns the current application and its progress. The
    // heartbeat coalesces quick Cached -> Launching transitions without losing
    // the distinction between an existing cache and an actual warm-up.
    GameProgressReport? GameHeartbeat(){
        if(currentGameProgress is not {} value||appRequested is not {} id||lastApp!=id||
           serviceJob is not {Kind:DesktopApps.Gta6 or DesktopApps.Gta6Plus,State:"delivered",CancelRequested:false} job||job.Id!=id)return null;
        return new(id,value,gameCacheHit&&value.Stage==GameStage.Launching);
    }
    void SetGameProgress(GameProgress? value){
        if(currentGameProgress==value)return;
        var previous=currentGameProgress?.Stage;
        currentGameProgress=value;
        if(value==null){gameCacheHit=false;nextGameHeartbeat=0;}
        else if(value.Stage==GameStage.Cached)gameCacheHit=true;
        ShowGameProgress(value);
        var now=Environment.TickCount64;
        if(!exiting&&(value?.Stage!=previous||now>=nextGameHeartbeat)){
            nextGameHeartbeat=now+5000;
            _=Tick();
        }
    }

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
        appReceipt=null;
        SetGameProgress(null);
        if(AgentJobControl.Matches(job,data)){appReceipt=new(id,"cancelled-before-start");return;}
        var game=DesktopApps.IsGta(job.Kind);
        if(DesktopApps.LocalGame(job.Kind)&&GuestGtaLaunch.SessionCode((GtaSessionPhase)Volatile.Read(ref gtaSession)) is {} issueCode){
            appReceipt=new(id,"declined",issueCode);
            return;
        }
        if(automationOpen||InteractionOpen||!AppAvailable(job)||data.Recording!=null){
            appReceipt=new(id,"declined",game?(!desktopAvailable||!GuestUiAutomation.GuestDesktop()?"desktop":"occupied"):null);return;
        }
        var stop=lifetime.Token;
        GameProgress? lastUpdate=null;
        void Report(GameProgress value){
            if(stop.IsCancellationRequested||!value.Valid()||value==lastUpdate)return;
            lastUpdate=value;
            Dispatcher.UIThread.Post(()=>{
                if(!exiting&&lastApp==id&&appRequested==id&&appReceipt==null&&
                   serviceJob is {Kind:DesktopApps.Gta6 or DesktopApps.Gta6Plus,State:"delivered",CancelRequested:false} current&&current.Id==id)
                    SetGameProgress(value);
            });
        }
        string? issue=null;
        string? CheckSession(){
            if(!desktopAvailable||exiting)return "desktop";
            if(!RemoteReady)return "session";
            if(serviceJob?.Id!=id||serviceJob.CancelRequested||appRequested!=id)return "job";
            if(automationOpen||InteractionOpen)return "occupied";
            if(AppAvailable(job))return null;
            return GuestUiAutomation.GuestDesktop()?"occupied":"desktop";
        }
        bool Guard(){
            if(stop.IsCancellationRequested)return false;
            var t=new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.UIThread.Post(()=>{
                if(!t.Task.IsCompleted)t.TrySetResult(CheckSession());
            });
            // One fresh check per step. A slow UI during shader compilation can take
            // more than two seconds. Never retry a denial or launch on a late reply.
            try{
                issue=t.Task.WaitAsync(TimeSpan.FromSeconds(game?5:2),stop).GetAwaiter().GetResult();
                if(issue==null&&!Automation.Program.DesktopReady())issue="desktop";
                return issue==null&&!stop.IsCancellationRequested;
            }
            catch(TimeoutException){t.TrySetCanceled();issue="ui-timeout";return false;}
            catch{return false;}
        }
        appTask=Task.Run(async()=>{
            var code="failed";
            try{code=StationAppChecks.Includes(job.Kind)?await CheckApplication(job.Kind,Guard,stop):
                await Automation.Program.RunDesktopApp(job,Guard,()=>WaitForVendor(job,stop),stop,game?Report:null,
                game?GameHooks(job.Kind,()=>CheckSession()==null,stop):null);}
            catch(OperationCanceledException){code="declined";}
            catch(Exception e){WriteLog("Applications "+e.GetType().Name);}
            finally{
                // GuestDesktop can also reject the session before Guard is reached.
                var declined=game&&code=="declined"&&!stop.IsCancellationRequested;
                if(declined&&issue==null&&!GuestUiAutomation.GuestDesktop())issue="desktop";
                appReceipt=new(id,code,declined?issue:null);
                if(game)Dispatcher.UIThread.Post(()=>{if(lastApp==id)SetGameProgress(null);});
            }
        });
    }
}
