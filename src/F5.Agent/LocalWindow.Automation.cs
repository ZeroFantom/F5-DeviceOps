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
            job.Id==id&&!AgentJobControl.Matches(job,data)&&Guid.TryParseExact(id,"N",out _)&&MaintenanceJobs.NeedsAutomation(job.Kind)){
            lastWorker=id;
            StartAutomatic(id,false);
        }
        if(data.Recording is {} capture&&capture.Id!=lastRecorder&&RecordingProtocol.ValidOrder(capture)&&
           capture.Command is "start" or "play"&&data.ServiceJob==null&&data.Job==null){
            lastRecorder=capture.Id;
            if(capture.Command=="play"){
                if(!CanReplay())recordingDeclined=capture.Id;
                else replay=Replay(capture);
            }else StartAutomatic(capture.Id,true);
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
                    detail.Text=e switch{
                        System.ComponentModel.Win32Exception {NativeErrorCode:1223}=>"Запрос Windows на запуск FlaUI отменён.",
                        IOException=>"FlaUI не подтвердил запуск. Проверьте локальный сеанс и другие задания.",
                        InvalidOperationException=>"Запускайте автоматизацию из установленного Agent.",
                        _=>"Windows не удалось запустить FlaUI."
                    };
                    WriteLog("FlaUI · "+e.GetType().Name);
                    if(!exiting)_=Tick();
                });
            }
        });
    }
}
