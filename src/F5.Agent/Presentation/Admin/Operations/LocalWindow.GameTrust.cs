using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    // Keep the poll contract compatible with older servers without scanning
    // or accepting club game references. Launches verify their own files.
    static bool GameChannel(Settings? station)=>station!=null&&Valid(station)&&
        Uri.TryCreate(station.Server,UriKind.Absolute,out var uri)&&uri.Scheme==Uri.UriSchemeHttps;

    string? ReportGameBuild(Settings? station)=>null;

    void ObserveClubGame(Settings? sender,PollResponse response){
        ClubGameTrust.Observe(null);
    }
}
