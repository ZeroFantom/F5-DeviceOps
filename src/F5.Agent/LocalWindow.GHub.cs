using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    GHubLightingStatus? hubStatus;
    DateTimeOffset checkHubAfter,openHubAfter;

    void HubStatus(string? code,TimeSpan interval){
        var now=DateTimeOffset.UtcNow;
        checkHubAfter=now+interval;
        if(code==null&&hubStatus==null||code=="waiting"&&hubStatus?.State==code&&now-hubStatus.At<TimeSpan.FromMinutes(5))return;
        if(hubStatus?.State!=code&&code!=null)WriteLog("G HUB lighting · "+code);
        hubStatus=code==null?null:new(code,now);
        // Do not advance the timestamp of old process readings.
        if(rgbWatch!=null){rgbWatch=rgbWatch with{GhubSettings=hubStatus};rgbSent=default;}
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
            else{
                // Only bring up a tray-only window on a confirmed mismatch, at most
                // once per hour. Never compete with a running G HUB for settings.db.
                bool open=state==GHubPreferences.State.Different&&DateTimeOffset.UtcNow>=openHubAfter;
                if(open)openHubAfter=DateTimeOffset.UtcNow.AddHours(1);
                var outcome=await GHubSettings.ApplyAsync(Allowed,cancel.Token,open);
                result=outcome.Code;
            }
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
