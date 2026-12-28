using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
using System.Text.Json.Serialization;

// A plan is an explicit snapshot of targets. Adding a new PC to a room later never grants
// permissions or silently replays the operator's last action.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
sealed record StationPolicyRequest(bool Confirm,string[] AgentIds,BrowserChange[]? Browsers=null,
    string? PcColor=null,string? MouseColor=null,bool InstallUcal=false,bool ConfirmInstallation=false,
    string? DramColor=null,string? KeyboardColor=null){
    internal PolicyStep[]? Steps(){
        if(!Confirm||AgentIds is not {Length:>0 and <=100}||AgentIds.Any(x=>!Guid.TryParseExact(x,"N",out _))||
           AgentIds.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=AgentIds.Length)return null;
        if(InstallUcal||ConfirmInstallation)
            return InstallUcal&&ConfirmInstallation&&Browsers==null&&PcColor==null&&MouseColor==null&&DramColor==null&&KeyboardColor==null
                ?[new(MaintenanceJobs.KeyboardInstall)]:null;
        var steps=new List<PolicyStep>();
        if(Browsers!=null){
            if(!BrowserModes.ValidChanges(Browsers)||Browsers.Any(b=>b.State is not ("normal" or "forced")))return null;
            static string Mode(string key,string state)=>"browser-"+key+(state=="forced"?"-force":"-normal");
            if(Browsers.Length==BrowserModes.Browsers.Length&&Browsers.All(b=>b.State==Browsers[0].State))
                steps.Add(new(Mode("all",Browsers[0].State)));
            else foreach(var b in Browsers)steps.Add(new(Mode(b.Key,b.State)));
        }
        if(PcColor!=null)steps.Add(new(CommandId.RgbPc,PcColor));
        if(DramColor!=null)steps.Add(new(MaintenanceJobs.MsiRam,DramColor));
        if(MouseColor!=null)steps.Add(new(CommandId.RgbMouse,MouseColor));
        if(KeyboardColor!=null)steps.Add(new(CommandId.RgbKeyboardPersist,KeyboardColor));
        return steps.Count>0&&steps.All(x=>x.Valid()&&MaintenanceCommandCatalog.Find(x.Kind)!.MaxTargets>=AgentIds.Length)
            ?steps.ToArray():null;
    }
}

sealed record CancelStationPolicy(string Id,string PlanId,bool Confirm);
sealed record PolicyReceipt(string Id,string Status,string? PlanId=null);
sealed record PolicyStep(string Kind,string? Color=null,string State="waiting",string? JobId=null){
    internal bool Valid()=>(BrowserModes.Command(Kind)||Kind is CommandId.RgbPc or CommandId.RgbMouse or MaintenanceJobs.MsiRam or CommandId.RgbKeyboardPersist or MaintenanceJobs.KeyboardInstall)&&MaintenanceJobs.Valid(Kind,Color);
}
sealed record StationPolicyPlan(string PlanId,DateTimeOffset Created,string Actor,PolicyStep[] Steps,bool Telegram=false){
    internal PolicyStep[] Status(AgentRecord station,DateTimeOffset now){
        var expired=now-Created>=TimeSpan.FromHours(24);
        return Steps.Select(step=>{
            if(step.State=="waiting"&&expired)return step with{State="expired"};
            if(step.JobId==null||step.State is not ("queued" or "delivered"))return step;
            var job=station.Jobs.Find(j=>j.Id==step.JobId);
            // Never resubmit a dispatch even if its history has since been pruned.
            return step with{State=job?.State??"expired"};
        }).ToArray();
    }
}

sealed partial class Store {
    // Expose last known policy capabilities separately from the live service report. A
    // pending assignment is still rechecked against the next authenticated heartbeat.
    static bool LinuxStation(AgentRecord a)=>a.Snapshot?.Os?.Contains(" · Linux ",StringComparison.Ordinal)==true;
    static string[] PolicyBrowserKeys(AgentRecord a)=>!LinuxStation(a)&&BrowserModes.Valid(a.BrowserModes)
        ? a.BrowserModes!.Where(b=>b.State!="unknown").Select(b=>b.Key).ToArray():[];
    // Linux announces just two colour commands. Never grant general maintenance or PIN privileges for RGB.
    static bool PolicyRgbReady(AgentRecord a)=>LinuxStation(a)
        ? a.Snapshot is {LinuxLightingCommands:true,AgentVersion:{} v}&&ReleaseVersion.StableV1(v)&&
          Version.TryParse(v,out var version)&&version>=new Version(1,1,24)
        : (a.RemoteCommands||a.Snapshot?.MaintenanceAllowed==true)&&
          (a.Snapshot?.AgentVersion=="0.3.0"||DeviceTests.Supports(a.Snapshot?.AgentVersion));
    static string? InstallKeyboard(AgentRecord a) =>
        a.Snapshot?.Devices?.Where(d => d.Class == "Keyboard").Take(2).ToArray() is [{Status:"OK",Name:var name}] ? name : null;

    // Existing UCAL policies are never allowed to install a different product.
    static bool UcalReady(AgentRecord a)=>KeyboardReady(a,null);
    /// <summary>Проверяет формат отметки текущего подключения, не раскрывая исходный PnP-путь.</summary>
    internal static bool ValidElfInstance(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);

    static bool KeyboardReady(AgentRecord a,string? approved,string? instance = null){
        if(LinuxStation(a)||a.ServerHost||!a.RemoteCommands||a.AppsStatus!="ready"||
           !ServiceOnline(a)||a.ServiceVersion!=ReleaseVersion.Current||
           a.LastSeen is not {} last||DateTimeOffset.UtcNow-last>=TimeSpan.FromSeconds(45)||
           a.Snapshot is not {InventoryError:null,Devices:{} devices}||a.Snapshot.AgentVersion!=ReleaseVersion.Current)return false;
        var model=InstallKeyboard(a);
        if(approved!=null&&approved!=model)return false;
        if (approved is PeripheralNames.ElfCandidate or PeripheralNames.ElfModel)
            return ValidElfInstance(instance) && instance == a.Snapshot.ElfInstance;
        return instance == null && model is "Redragon Ucal Pro · K673RGB-PRO" or "Redragon Ucal Pro · K673RGB-PRO-MAX";
    }
    static bool BoardZonesAvailable(AgentRecord a)=>a.Snapshot is {AgentVersion:{} v,Rgb.SetupAvailable:true}&&
        ReleaseVersion.StableV1(v)&&Version.TryParse(v,out var version)&&version>=new Version(1,1,26);
    static bool PolicyReady(AgentRecord a,PolicyStep step){
        if(!step.Valid())return false;
        if(step.Kind==MaintenanceJobs.KeyboardInstall)return !LinuxStation(a)&&!a.ServerHost;
        if(BrowserModes.Command(step.Kind))return !LinuxStation(a)&&BrowserModes.ReadyForCommand(step.Kind,a.BrowserModes);
        if(!PolicyRgbReady(a))return false;
        return step.Kind switch{
            CommandId.RgbKeyboardPersist=>!LinuxStation(a)&&a.Snapshot?.AgentVersion==ReleaseVersion.Current,
            CommandId.RgbPc=>LinuxStation(a)||BoardZonesAvailable(a),
            MaintenanceJobs.MsiRam=>!LinuxStation(a)&&BoardZonesAvailable(a),
            _=>true
        };
    }

    static bool PolicyPending(AgentRecord station,Func<string,bool>? filter=null)=>
        station.Policy?.Status(station,DateTimeOffset.UtcNow).Any(s=>
            s.State is "waiting" or "queued" or "delivered" && (filter==null||filter(s.Kind)))==true;

    static bool PendingConflict(AgentRecord station,string kind)=>MaintenanceJobs.KeyboardLight(kind)
        ? PolicyPending(station,k=>MaintenanceJobs.KeyboardLight(k)||k==MaintenanceJobs.KeyboardInstall)
        : kind==CommandId.RgbMouse?PolicyPending(station,k=>k==kind)
        : kind==CommandId.RgbPc||MaintenanceJobs.MsiColor(kind)||OpenRgbMachine.ColorJob(kind)
        ? PolicyPending(station,k=>k is CommandId.RgbPc or MaintenanceJobs.MsiRam)
        : (BrowserModes.Command(kind)||kind is CommandId.BrowserNormal or CommandId.BrowserPrivate or CommandId.BrowserNoPrivate or
            CommandId.FixBrowserPrivacy or MaintenanceJobs.BrowserRollback)&&PolicyPending(station,BrowserModes.Command);

    internal object[] StationPolicies(){
        lock(gate){
            var now=DateTimeOffset.UtcNow;
            return records.Where(a=>a.Policy!=null).ToArray().Select(x=>{
                var a=ExpiredCopy(x);
                var plan=a.Policy!;
                return (object)new {a.Id,plan.PlanId,plan.Created,steps=plan.Status(a,now)};
            }).ToArray();
        }
    }

    // One transaction for the whole accepted subset. The in-memory records are replaced only
    // after commit, and the same gate protects dispatch, cancellation and result processing.
    internal PolicyReceipt[] AssignPolicies(string[] ids,PolicyStep[] steps,string actor,bool telegram=false){
        lock(gate){
            var now=DateTimeOffset.UtcNow;
            var updates=new Dictionary<string,AgentRecord>();
            var receipts=ids.Select(id=>{
                var current=records.Find(x=>x.Id==id);
                if(current==null)return new PolicyReceipt(id,"not-found");
                var a=ExpiredCopy(current);
                if(steps.Any(s=>s.Kind==MaintenanceJobs.KeyboardInstall)&&(telegram||steps.Length!=1))
                    return new PolicyReceipt(id,"not-ready");
                if(PolicyPending(a))return new PolicyReceipt(id,"busy");
                if(!steps.All(x=>PolicyReady(a,x)))return new PolicyReceipt(id,"not-ready");
                var plan=new StationPolicyPlan(Guid.NewGuid().ToString("N"),now,actor,steps,telegram);
                updates.Add(id,a with{Policy=plan});
                return new PolicyReceipt(id,"accepted",plan.PlanId);
            }).ToArray();
            if(updates.Count>0){
                SaveMany(updates.Values);
                for(int i=0;i<records.Count;i++)if(updates.TryGetValue(records[i].Id,out var updated))records[i]=updated;
                Changed?.Invoke();
                foreach(var id in updates.Keys)
                    foreach(var service in steps.Select(x=>MaintenanceJobs.Privileged(x.Kind)).Distinct())
                        Queued?.Invoke(id,service);
            }
            return receipts;
        }
    }

    internal bool CancelPolicy(CancelStationPolicy req){
        lock(gate){
            var a=records.Find(x=>x.Id==req.Id);
            if(a?.Policy is not {} plan||plan.PlanId!=req.PlanId)return false;
            var steps=plan.Status(a,DateTimeOffset.UtcNow);
            if(!steps.Any(s=>s.State=="waiting"))return false;
            Save(a with{Policy=plan with{Steps=steps.Select(s=>s.State=="waiting"?s with{State="cancelled"}:s).ToArray()}});
            Changed?.Invoke();
            return true;
        }
    }

    // Materialize at most one ordinary job at a time, on the matching authenticated poll.
    // Poll has already copied Jobs, updated the live capabilities and checked maintenance pause.
    AgentRecord DispatchPolicy(AgentRecord a,bool service){
        if(a.Policy is not {} plan||!plan.Steps.Any(s=>s.State=="waiting")||
            a.Jobs.Any(j=>j.State is "queued" or "delivered")||RecordingActive?.Invoke(a.Id)==true)return a;
        var now=DateTimeOffset.UtcNow;
        var steps=plan.Status(a,now);
        int index=Array.FindIndex(steps,s=>s.State=="waiting"&&MaintenanceJobs.Privileged(s.Kind)==service);
        if(index<0)return a with{Policy=plan with{Steps=steps}};
        var step=steps[index];
        if(step.Kind==MaintenanceJobs.KeyboardInstall){
            if(plan.Telegram||steps.Length!=1||!step.Valid()){
                steps[index]=step with{State="declined"};
                return a with{Policy=plan with{Steps=steps}};
            }
            // The service verifies the hardware independently at execution time.
            if(!service||!UcalReady(a))return a;
        }
        if(!PolicyReady(a,step))steps[index]=step with{State="declined"};
        else{
            // A policy targets the board, never the independent DRAM zone.
            var kind=step.Kind==CommandId.RgbPc&&!LinuxStation(a)?
                MaintenanceJobs.MsiBoard:step.Kind;
            var job=new Job(Guid.NewGuid().ToString("N"),kind,now,Color:step.Color,Origin:plan.Telegram?"telegram":F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,Actor:plan.Actor);
            a.Jobs.Add(job);
            TrimJobs(a.Jobs);
            steps[index]=step with{State="queued",JobId=job.Id};
        }
        Changed?.Invoke();
        return a with{Policy=plan with{Steps=steps}};
    }
}
