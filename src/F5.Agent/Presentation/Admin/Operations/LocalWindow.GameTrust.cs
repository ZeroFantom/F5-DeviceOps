using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    // Keep the poll contract compatible with older servers without scanning
    // or accepting club game references. Launches verify their own files.
    string? ReportGameBuild(Settings? station)=>null;

    void ObserveClubGame(Settings? sender,PollResponse response){
        ClubGameTrust.Observe(null);
    }
}
