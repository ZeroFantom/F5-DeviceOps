using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.Security.Principal;
using System.Security.Cryptography;
using F5.Shared;

sealed partial class Updater {
    const string HandoffTaskName="F5DeviceOpsUpdaterHandoff";
    static string SelfRoot=>Path.Combine(Up,"self-stage");
    static string SelfPending=>Path.Combine(SelfRoot,"pending");
    static string SelfResult=>Path.Combine(SelfPending,"handoff-result.json");
    static string SelfLastResult=>Path.Combine(SelfRoot,"last-result.json");
    sealed record HandoffResult(int Schema,string Version,string State);
    static string HandoffAgent=>Path.Combine(SelfPending,"kit","agent",StationFiles.AgentExecutable);
    static dynamic HandoffScheduler(){
        var type=Type.GetTypeFromProgID("Schedule.Service")??throw new IOException("Task Scheduler unavailable");
        dynamic scheduler=Activator.CreateInstance(type)!;scheduler.Connect();return scheduler;
    }
    static bool IsSystemPrincipal(string user){
        if(string.IsNullOrWhiteSpace(user))return false;
        if(user=="S-1-5-18")return true;
        try{
            var sid=(SecurityIdentifier)new NTAccount(user).Translate(typeof(SecurityIdentifier));
            return sid.IsWellKnown(WellKnownSidType.LocalSystemSid);
        }catch(IdentityNotMappedException){return false;}
    }
    static dynamic? ExistingHandoff(dynamic folder){
        foreach(dynamic t in folder.GetTasks(1))
            if(string.Equals((string)t.Name,HandoffTaskName,StringComparison.OrdinalIgnoreCase)){
                dynamic def=t.Definition;
                if((int)def.Actions.Count!=1||(int)def.Principal.LogonType!=5||
                    !IsSystemPrincipal((string)def.Principal.UserId)||(int)def.Principal.RunLevel!=1)
                    throw new IOException("Unrecognized handoff task principal");
                dynamic action=def.Actions.Item(1);
                if((int)action.Type!=0||!string.Equals((string)action.Path,HandoffAgent,StringComparison.OrdinalIgnoreCase)||
                    (string)action.Arguments!="--managed-updater-handoff"||
                    !string.Equals((string)action.WorkingDirectory,Path.GetDirectoryName(HandoffAgent),StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Unrecognized handoff task action");
                return t;
            }
        return null;
    }
    static bool TerminalValid(HandoffResult r,string current)=>r.Schema==1&&ReleaseVersion.UpdateCompatible(r.Version)&&
        (r.State=="completed"&&r.Version==current||
         r.State=="rolled-back"&&NewerSelfVersion(r.Version,current));
    // Called with run.lock held; the separate task may exist after a restart.
    // Never let an Agent/Service rollout race an armed handoff.
    static bool HandoffBlocksRollout(){
        if(!Directory.Exists(SelfRoot))return false;
        CheckTree(SelfRoot);
        dynamic scheduler=HandoffScheduler();dynamic folder=scheduler.GetFolder("\\");
        dynamic? existing=ExistingHandoff(folder);
        if(!File.Exists(SelfResult))return existing is not null||File.Exists(Path.Combine(SelfPending,"attempt.json"));
        var result=Package.Read<HandoffResult>(SelfResult);
        if(!TerminalValid(result,ReleaseVersion.Current))throw new InvalidDataException("Self-update result not confirmed");
        var receipt=Package.Read<SelfStage>(Path.Combine(SelfPending,"verified.json"));
        if(receipt.Schema!=1||receipt.Version!=result.Version)throw new InvalidDataException("Self-update result mismatch");
        if(existing is not null){
            // Do not stop a running recovery process. Disable future triggers
            // and wait for the next ordinary poll before deleting its files.
            existing.Enabled=false;
            existing=ExistingHandoff(folder);
            if(existing is not null&&((int)existing.GetInstances(0).Count!=0||(int)existing.State is 2 or 4))return true;
            if(existing is not null)folder.DeleteTask(HandoffTaskName,0);
            if(ExistingHandoff(folder)!=null)throw new IOException("Handoff task cleanup not confirmed");
        }
        Save(SelfLastResult,result);DeleteTree(SelfPending);
        ComponentEventSpool.Add(Root,"updater","updater-self-result-retained");
        return false;
    }
    static void ArmHandoff(SelfStage receipt,string key){
        using var id=WindowsIdentity.GetCurrent();
        if(!id.IsSystem)throw new IOException("Automatic handoff requires SYSTEM");
        if(!UpdateSessionGuard.SelfUpdateAllowed()||AutomationBusy()||File.Exists(Tx)||
           File.Exists(Path.Combine(Root,"migration.json"))||File.Exists(Path.Combine(Up,"self-repair.json")))return;
        if(receipt.Schema!=1||!NewerSelfVersion(receipt.Version,ReleaseVersion.Current))throw new InvalidDataException("Self-update receipt");
        var manifest=Path.Combine(SelfPending,"transition.json");var sig=Path.Combine(SelfPending,"transition.sig");
        byte[] Bytes(string path,int limit){using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(stream.Length<1||stream.Length>limit)throw new InvalidDataException("Handoff metadata size");
            var bytes=new byte[(int)stream.Length];stream.ReadExactly(bytes);return bytes;}
        CheckTree(SelfPending);
        var m=UpdaterTransitionKit.VerifyManifest(Bytes(manifest,16384),Bytes(sig,1024),key,receipt.Version);
        if(m.Sha256!=receipt.Sha256||m.UpdaterHash!=receipt.UpdaterHash)throw new InvalidDataException("Handoff receipt changed");
        using(var archive=new FileStream(Path.Combine(SelfPending,"transition.zip"),FileMode.Open,FileAccess.Read,FileShare.Read))
            UpdaterTransitionKit.VerifyExtracted(archive,m,Path.Combine(SelfPending,"kit"));
        dynamic scheduler=HandoffScheduler();dynamic folder=scheduler.GetFolder("\\");
        if(ExistingHandoff(folder)!=null)throw new IOException("Handoff task already exists");
        // No arbitrary arguments, executable paths, shell or credentials.
        // First trigger is delayed to let the current updater exit.
        dynamic def=scheduler.NewTask(0);
        def.RegistrationInfo.Description="F5 DeviceOps signed Updater handoff / restart recovery";
        def.Principal.UserId="S-1-5-18";def.Principal.LogonType=5;def.Principal.RunLevel=1;
        def.Settings.Enabled=true;def.Settings.MultipleInstances=2;
        def.Settings.ExecutionTimeLimit="PT15M";def.Settings.StartWhenAvailable=true;
        def.Settings.DisallowStartIfOnBatteries=false;def.Settings.StopIfGoingOnBatteries=false;
        dynamic boot=def.Triggers.Create(8);boot.Enabled=true;boot.Delay="PT1M";
        dynamic daily=def.Triggers.Create(2);daily.Enabled=true;daily.DaysInterval=1;
        daily.StartBoundary=DateTime.Now.AddMinutes(2).ToString("yyyy-MM-dd'T'HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture);
        daily.Repetition.Interval="PT5M";daily.Repetition.Duration="P1D";
        dynamic action=def.Actions.Create(0);action.Path=HandoffAgent;action.Arguments="--managed-updater-handoff";action.WorkingDirectory=Path.GetDirectoryName(HandoffAgent);
        folder.RegisterTaskDefinition(HandoffTaskName,def,2,"S-1-5-18",null,5,null);
        dynamic? registered=ExistingHandoff(folder);
        if(registered is null||!(bool)registered.Enabled)throw new IOException("Handoff task registration not confirmed");
        ComponentEventSpool.Add(Root,"updater","updater-self-handoff-armed");
    }
}
