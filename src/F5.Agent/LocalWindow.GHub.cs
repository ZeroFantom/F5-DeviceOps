using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    GHubLightingStatus? hubStatus;
    DateTimeOffset checkHubAfter;

    void HubStatus(string? code,TimeSpan interval){
        var now=DateTimeOffset.UtcNow;
        checkHubAfter=now+interval;
        if(code==null&&hubStatus==null||code=="waiting"&&hubStatus?.State==code&&now-hubStatus.At<TimeSpan.FromMinutes(5))return;
        if(hubStatus?.State!=code&&code!=null)WriteLog("G HUB lighting · "+code);
        hubStatus=code==null?null:new(code,now);
        // Do not advance the timestamp of old process readings.
        if(rgbWatch!=null){rgbWatch=rgbWatch with{GhubSettings=hubStatus};rgbSent=default;}
    }

    DateTimeOffset checkVendorsAfter;
    DateTimeOffset retryMsiAfter;
    async Task CheckLightingApps(PollResponse? data){
        bool Allowed()=>RemoteReady&&!exiting&&active==null&&serviceJob==null&&!guest.HasGuestSession&&!guest.ActionRunning&&
            !testing&&!desktopJobPending&&!remoteJobPending&&transfers?.Working!=true&&work==null&&replay is not {IsCompleted:false};
        if(data is not {Job:null,Inspection:null,Recording:null,ServiceJob:null}||localBusy||!Allowed()||
           DateTimeOffset.UtcNow<checkVendorsAfter||rgbRecovery.Armed)return;
        checkVendorsAfter=DateTimeOffset.UtcNow.AddSeconds(45);
        if(DateTimeOffset.UtcNow<retryMsiAfter||!DesktopShell.Idle()||!GuestUiAutomation.GuestDesktop())return;
        localBusy=true;
        try{
            if(LightingSetup.Running("msi"))return;
            retryMsiAfter=DateTimeOffset.UtcNow.AddMinutes(10);
            await Task.Run(()=>LightingSetup.StartMissing("msi",Allowed,lifetime.Token));
        }catch(Exception e) when(e is not OutOfMemoryException){if(!exiting)WriteLog("RGB · msi · "+e.GetType().Name);}
        finally{localBusy=false;}
    }

    async Task ApplyGHubDefaults(PollResponse? data){
        if(data is not {Job:null,Inspection:null,Recording:null,ServiceJob:null}||!RemoteReady||
           localBusy||replay is {IsCompleted:false}||active!=null||work!=null||testing||desktopJobPending||transfers?.Working==true||
           DateTimeOffset.UtcNow<checkHubAfter)return;
        var running=rgbWatch?.Processes.Any(p=>p.Key=="ghub"&&p.State=="observed")==true;
        if(!running&&!File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"LGHUB","lghub.exe"))){
            HubStatus(null,TimeSpan.FromSeconds(30));return;
        }
        // Keep the UIA helper separate from command execution. A successful heartbeat
        // and an idle, unlocked interactive session are required for every change.
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        cancel.CancelAfter(TimeSpan.FromSeconds(25));
        bool Allowed()=>!cancel.IsCancellationRequested&&RemoteReady&&active==null&&serviceJob==null&&
            !guest.HasGuestSession&&!guest.ActionRunning&&!testing&&!desktopJobPending&&!remoteJobPending;
        localBusy=true;
        try{
            if(!Allowed()||!DesktopShell.Idle()){HubStatus("waiting",TimeSpan.FromSeconds(30));return;}
            if(!GuestUiAutomation.GuestDesktop()){HubStatus("blocked",TimeSpan.FromMinutes(2));return;}
            var state=await Task.Run(()=>GHubPreferences.Check(()=>Allowed()&&DesktopShell.Idle()),cancel.Token);
            if(!Allowed())return;
            string result;
            if(state==GHubPreferences.State.Matches)result="ready";
            else if(state==GHubPreferences.State.Applied)result="applied";
            else if(!running)result="not-running";
            // The tray process can outlive the UI. Even --background can activate G HUB.
            // Keep the periodic check independent of the window and of the interactive workflow.
            else result=state==GHubPreferences.State.Different?"waiting":"hidden";
            if(result=="applied"){
                Lighting.ReleaseMouse();
                checkColorsAfter=default;
            }
            HubStatus(result,result switch{
                "ready" or "applied"=>TimeSpan.FromMinutes(10),
                "blocked" or "not-running"=>TimeSpan.FromMinutes(1),
                _=>TimeSpan.FromMinutes(5)
            });
        }catch(Exception e)when(e is not OutOfMemoryException){
            if(!exiting)HubStatus("uncertain",TimeSpan.FromMinutes(5));
        }finally{localBusy=false;}
    }
}
