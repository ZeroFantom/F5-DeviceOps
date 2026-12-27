using F5.Shared;
namespace F5.AgentInternal;
internal sealed partial class GuestExperience {
    // Telemetry only; no permission or scheduling decision changes.
    bool ReportModelProgress=>ProgressVisible(enabled,poolEnabled,AiLeaseAvailable,manualPaused,maintenanceActive,unloading,
        active?.IsCancellationRequested==true||preparation?.IsCancellationRequested==true||extraCancel?.IsCancellationRequested==true);
    internal static bool ProgressVisible(bool enabled,bool pool,bool lease,bool paused,bool maintenance,bool unloading,bool cancelled)=>
        enabled&&!pool&&lease&&!paused&&!maintenance&&!unloading&&!cancelled;
    internal static void ProgressVisibilitySelfTest(){
        if(!ProgressVisible(true,false,true,false,false,false,false)||ProgressVisible(false,false,true,false,false,false,false)||
            ProgressVisible(true,true,true,false,false,false,false)||ProgressVisible(true,false,false,false,false,false,false)||
            ProgressVisible(true,false,true,true,false,false,false)||ProgressVisible(true,false,true,false,true,false,false)||
            ProgressVisible(true,false,true,false,false,true,false)||ProgressVisible(true,false,true,false,false,false,true))
            throw new InvalidOperationException("AI progress visibility gate");
    }
    internal AiModelProgress? ModelProgress=>ReportModelProgress&&model.Progress is {} current&&AiRuntimePolicy.ValidProgress(current,DateTimeOffset.UtcNow)?current:null;
}
