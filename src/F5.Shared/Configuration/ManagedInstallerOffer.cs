using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
namespace F5.Shared;

// Written by the service inside its protected installation queue. No file paths,
// command lines, credentials, user input or application profiles cross this boundary.
public sealed record ManagedInstallerOffer(string Id,string Kind,uint Client,DateTimeOffset Expires){
    public const string FileName="managed-installer.json";
    public static bool Vendor(string kind)=>kind is CommandId.UpdateNvidiaDriver or CommandId.UpdateNvidiaApp or CommandId.UpdateGhub;
    public static bool Approved(Job? job)=>job is {Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,State:"delivered",CancelRequested:false,Color:null}
        &&Guid.TryParseExact(job.Id,"N",out _)&&Vendor(job.Kind)&&
        (job.Kind!=CommandId.UpdateNvidiaApp||job.ConfirmNvidiaAppTerms);
    public bool Matches(WorkerDemand? demand,uint client,DateTimeOffset now)=>
        client!=0&&Client==client&&Vendor(Kind)&&Expires>now&&Expires<=now.AddSeconds(30)&&
        demand!=null&&demand.Kind==Kind&&demand.Matches(Id,now)&&Expires<=demand.Expires;
}
