using F5.Shared;

sealed partial class Updater {
    internal static int SessionEvidenceExitCode()=>UpdateSessionGuard.SessionEvidenceExitCode();
    static bool RepairSessionClear()=>SessionEvidenceExitCode()==0;
    static void RequireRepairSessionClear(){
        if(!RepairSessionClear())throw new IOException("Repair requires no observed interactive users; WTS present or unknown");
    }
    static void SessionEvidenceSelfTest()=>UpdateSessionGuard.SelfTest();
}
