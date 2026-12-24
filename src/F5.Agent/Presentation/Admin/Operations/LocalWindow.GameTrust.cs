using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    Task<string?>? gameScan;
    ClubGameTrust.Inventory gameInventory=new();
    long gameScanStarted;
    string? reportedBuild;
    Settings? gameStation;

    // Inventory is a hint for the owner, never the authority for a launch.
    // A launch always hashes the open files again. Don't block the UI or
    // keep a file open for the entire time between heartbeats.
    static bool GameChannel(Settings? station)=>station!=null&&Valid(station)&&
        Uri.TryCreate(station.Server,UriKind.Absolute,out var uri)&&uri.Scheme==Uri.UriSchemeHttps;

    string? ReportGameBuild(Settings? station){
        if(gameStation!=station||!GameChannel(station)){
            ClubGameTrust.Observe(null);
            gameScan=null;reportedBuild=null;gameScanStarted=0;gameStation=station;
            gameInventory=new();
        }
        if(!GameChannel(station))return null;
        long now=Environment.TickCount64;
        if(gameScan is {IsCompleted:true} finished){
            reportedBuild=finished.IsCompletedSuccessfully?finished.Result:null;
            if(finished.IsFaulted)_=finished.Exception;
            gameScan=null;
        }
        if(gameScanStarted!=0&&now-gameScanStarted>120_000)reportedBuild=null;
        if(gameScan==null&&(gameScanStarted==0||now-gameScanStarted>=30_000)&&
            !localBusy&&work is not {IsCompleted:false}&&GameHeartbeat()==null){
            gameScanStarted=now;
            gameScan=Task.Run(gameInventory.Report,lifetime.Token);
        }
        return reportedBuild;
    }

    void ObserveClubGame(Settings? sender,PollResponse response){
        ClubGameTrust.Observe(sender==cfg&&GameChannel(sender)?response.ClubGameDigest:null);
    }
}
