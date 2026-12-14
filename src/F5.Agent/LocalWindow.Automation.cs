using F5.Shared;
using Avalonia.Threading;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    string? workerRequested,workerDeclined,lastWorker,lastRecorder,recordingDeclined;
    bool CanUseAutomation()=>desktopAvailable&&!exiting&&active==null&&!localBusy&&!guest.HasGuestSession&&
        !guest.ActionRunning&&!GuestResources.GameRunning();

    void LaunchRequestedAutomation(PollResponse? data){
        if(data==null)return;
        // The local service hint and the authenticated server job must agree.
        if(workerRequested is {} id&&id!=lastWorker&&data.ServiceJob is {State:"delivered"} job&&
            job.Id==id&&Guid.TryParseExact(id,"N",out _)&&MaintenanceJobs.NeedsAutomation(job.Kind)){
            lastWorker=id;
            StartAutomatic(id,false);
        }
        if(data.Recording is {} capture&&capture.Id!=lastRecorder&&RecordingProtocol.ValidOrder(capture)&&
           capture.Command=="start"&&data.ServiceJob==null&&data.Job==null){
            lastRecorder=capture.Id;
            StartAutomatic(capture.Id,true);
        }
    }
    void StartAutomatic(string id,bool record){
        if(!CanUseAutomation()||!Automation.Program.DesktopReady()){
            if(record)recordingDeclined=id;else workerDeclined=id;
            return;
        }
        // ShellExecute can wait for UAC. Keep heartbeat, cancellation and status responsive.
        _=Task.Run(()=>{
            try{Automation.Program.Launch(id,true,record);}
            catch(Exception e){
                Dispatcher.UIThread.Post(()=>{
                    if(record)recordingDeclined=id;else workerDeclined=id;
                    detail.Text="Запуск FlaUI отменён или отклонён Windows.";
                    WriteLog("FlaUI · "+e.GetType().Name);
                    if(!exiting)_=Tick();
                });
            }
        });
    }
}
