using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.Net.Http.Json;
using F5.Shared;

sealed partial class Updater {
    static bool CanCheckInterrupted(Target target,string previous)=>
        target is {State:"applying",RepairId:null,ApplyingSince:not null}&&
        ReleaseVersion.StableV1(previous)&&ReleaseVersion.StableV1(target.Version)&&
        Version.Parse(previous)<Version.Parse(target.Version);

    static bool JournalsClear(string root,string agent){
        var updater=Path.Combine(root,"updater");
        return PathAbsent(Path.Combine(updater,"transaction.json"))&&PathAbsent(Path.Combine(updater,"result.json"))&&
            PathAbsent(Path.Combine(updater,"self-repair.json"))&&PathAbsent(Path.Combine(updater,"self-stage","pending"))&&
            PathAbsent(Path.Combine(root,"migration.json"))&&PathAbsent(Path.Combine(root,ManagedInstallChannel.PendingFile))&&
            PathAbsent(Path.Combine(agent,UpdatePause.FileName));
    }

    // The caller holds run.lock. Also exclude station operations while checking
    // the live version and posting this one observation. Never retry the POST.
    static async Task CheckInterrupted(HttpClient http,Target target,string previous){
        using var gate=Lock(Path.Combine(Root,StationFiles.OperationLock));
        if(!JournalsClear(Root,Agent)||Package.ReadText(Current,256).Trim()!=previous)return;
        foreach(var p in Parts)Package.RequireComponent(p.Live,p.Name,previous);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response=await http.PostAsJsonAsync("report",new{
            target.Version,state="idle-check",detail="",
            idleCheck=new{installed=previous,updater=ReleaseVersion.Current,target.ApplyingSince,runId=Guid.NewGuid().ToString("N")}
        },Package.Json,timeout.Token);
        response.EnsureSuccessStatusCode();
    }
}
