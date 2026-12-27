using F5.Shared;
namespace F5.AgentInternal;
internal sealed partial class GuestExperience {
    // Telemetry only; no permission or scheduling decision changes.
    bool ReportModelProgress=>enabled&&!poolEnabled&&AiLeaseAvailable&&!manualPaused&&!maintenanceActive;
    internal AiModelProgress? ModelProgress=>ReportModelProgress&&model.Progress is {} current&&AiRuntimePolicy.ValidProgress(current,DateTimeOffset.UtcNow)?current:null;
}
