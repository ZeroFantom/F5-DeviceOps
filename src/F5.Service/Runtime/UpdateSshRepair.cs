using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using F5.Shared;
using System.Net.Http.Json;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Extensions.Logging;

// Older Updaters start the replacement service before confirming its heartbeat.
// Record that transition, but do not touch SSH until the updater commits it.
internal sealed class UpdateSshRepair(string root,string station,string version){
    sealed record Transition(string Version,string Previous,bool Restored);
    sealed record Intent(string Station,string Version);
    readonly string transaction=Path.Combine(root,"updater","transaction.json");
    readonly string installed=Path.Combine(root,"updater","version.txt");
    readonly string pending=Path.Combine(root,"ssh-after-update.json");
    readonly string setup=Path.Combine(root,"ssh-after-setup.json");

    static string Read(string path,int limit){
        var info=new FileInfo(path);
        if(!info.Exists||info.Length>limit||info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Invalid update marker");
        return File.ReadAllText(path);
    }

    internal bool Observe(){
        if(SetupCommitted())return true;
        if(File.Exists(transaction)){
            var tx=JsonSerializer.Deserialize<Transition>(Read(transaction,65536),JsonSerializerOptions.Web);
            if(tx==null||tx.Restored||tx.Version!=version||!ReleaseVersion.UpdateCompatible(tx.Previous)||
                Version.Parse(tx.Previous)>=Version.Parse(version))return false;
            InstallerProtocol.Write(pending,new Intent(station,version));
            return true;
        }
        return File.Exists(pending)&&JsonSerializer.Deserialize<Intent>(Read(pending,1024))==new Intent(station,version);
    }

    internal bool SetupCommitted()=>File.Exists(setup)&&
        JsonSerializer.Deserialize<Intent>(Read(setup,1024),JsonSerializerOptions.Web)==new Intent(station,version);

    // Called with operation.lock held. Keep the intent across a restart during commit.
    internal bool Claim(){
        if(File.Exists(transaction)||File.Exists(Path.Combine(root,"migration.json")))return false;
        if(SetupCommitted()){
            File.Delete(setup);
            if(File.Exists(pending))File.Delete(pending);
            return true;
        }
        if(!File.Exists(pending)||Read(installed,128).Trim()!=version||
           JsonSerializer.Deserialize<Intent>(Read(pending,1024))!=new Intent(station,version))return false;
        File.Delete(pending);
        return true;
    }

    static bool SeparateAccounts(string admin){
        try{
            dynamic scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
            scheduler.Connect();
            dynamic def=scheduler.GetFolder(@"\").GetTask("F5DeviceOpsAgent").Definition;
            if((int)def.Actions.Count!=1||(int)def.Principal.LogonType!=3||(int)def.Principal.RunLevel!=0)return false;
            dynamic action=def.Actions.Item(1);
            var expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent",StationFiles.AgentExecutable);
            if((int)action.Type!=0||!expected.Equals((string)action.Path,StringComparison.OrdinalIgnoreCase)||
               (string)action.Arguments!="--tray --managed")return false;
            string user=def.Principal.UserId;
            var agentSid=user.StartsWith("S-1-",StringComparison.OrdinalIgnoreCase)?new SecurityIdentifier(user):
                (SecurityIdentifier)new NTAccount(user).Translate(typeof(SecurityIdentifier));
            var adminSid=(SecurityIdentifier)new NTAccount(Environment.MachineName,admin).Translate(typeof(SecurityIdentifier));
            return adminSid.AccountDomainSid!=null&&agentSid.AccountDomainSid!=null&&!agentSid.Equals(adminSid);
        }catch{return false;}
    }

    async Task<string> Install(Uri origin,ServiceSettings cfg,CancellationToken ct,string? action=null){
        Task<ManagementAddress?> Policy()=>SshManagement.ResolveManagement(origin,station,cfg.Token,ct,cfg.TlsPin,true);
        var target=await Policy();
        if(target?.Address==null||target.Ssh==null)return "ssh-repair-policy";
        var profile=SshManagement.Validate(target.Ssh);
        if(!SeparateAccounts(profile.AdminUser))return "ssh-repair-account";
        if(await Policy()!=target||ServiceTransport.Load(Path.Combine(root,"settings.json")).Settings!=cfg||
           File.Exists(Path.Combine(root,"migration.json"))||File.Exists(transaction))
            return "ssh-repair-policy";
        if(action!=null){
            var current=await StationPreparation.ObserveSsh(station,ct);
            var owned=File.Exists(Path.Combine(root,"managed-ssh.json"));
            if(!MayRepair(action,current.SshService,owned,WorkerLaunch.Status())||await Policy()!=target||
               ServiceTransport.Load(Path.Combine(root,"settings.json")).Settings!=cfg||
               File.Exists(transaction)||File.Exists(Path.Combine(root,"migration.json")))return "ssh-repair-policy";
        }
        var result=await ManagedSsh.Run(root,action=="resume"?"refresh":"install",target.Address,profile,ct,missingOnly:action=="provision");
        var evidence=await StationPreparation.CaptureRecheck(root,station,ct);
        if(result==SshResult.Stopped)return "ssh-repair-stopped";
        if(result==SshResult.External)return evidence.SshService=="running"?"ssh-repair-external":"ssh-repair-evidence";
        return evidence.SshService=="running"&&evidence.SshHost is {} host&&host.AdminUser==profile.AdminUser&&
            host.ServerPublicKey==profile.PublicKey&&string.Equals(host.Machine,Environment.MachineName,StringComparison.OrdinalIgnoreCase)
            ?"ssh-repair-completed":"ssh-repair-evidence";
    }

    static bool MayRepair(string action,string state,bool owned,string desktop)=>
        (desktop is "ready" or "on-demand")&&
        (action=="resume"&&state=="stopped"&&owned||action=="provision"&&state=="not-detected"&&!owned);

    // Uses the existing operation lock, deployment policy, account isolation and
    // bounded setup script. Never replay an order or infer permission from a timeout.
    internal async Task Inspect(Uri origin,ServiceSettings cfg,Func<string,object,Task<HttpResponseMessage>> post,
        EventJournal journal,ILogger log,CancellationToken ct){
        try{
            if(origin.Scheme!="https"||cfg.AllowInsecureLab||File.Exists(transaction)||File.Exists(Path.Combine(root,"migration.json")))return;
            var report=await StationPreparation.ObserveSsh(station,ct);
            using var response=await post("ssh-observation?maintenance=1",report);
            if(response.StatusCode!=System.Net.HttpStatusCode.OK)return;
            var order=await response.Content.ReadFromJsonAsync<SshMaintenanceOrder>(cancellationToken:ct);
            if(order==null||!order.Matches(report,DateTimeOffset.UtcNow))return;
            var result=await Run(origin,cfg,journal,log,ct,order.Action);
            var fresh=await StationPreparation.ObserveSsh(station,ct);
            var receipt=result=="ssh-repair-completed"&&order.Action=="provision"? "&provisionedAt="+Uri.EscapeDataString(order.ObservedAt.ToString("O",System.Globalization.CultureInfo.InvariantCulture)):"";
            using var confirmed=await post("ssh-observation?maintenance=1"+receipt,fresh);
            confirmed.EnsureSuccessStatusCode();
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch(Exception e){log.LogWarning("Scheduled SSH recheck: {Type}",e.GetType().Name);journal.Add("ssh-repair-evidence");}
    }

    internal async Task<string?> Run(Uri origin,ServiceSettings cfg,EventJournal journal,ILogger log,CancellationToken ct,string? action=null){
        string result;
        try{result=await Install(origin,cfg,ct,action);}
        catch(OperationCanceledException) when(ct.IsCancellationRequested){return null;}
        catch(OperationCanceledException){result="ssh-repair-timeout";}
        catch(SshSetupException e){
            result=RepairEvent(e.Issue);
            log.LogWarning("SSH setup after update: {Issue}",e.Issue);
        }
        catch(Exception e){log.LogWarning("SSH setup after update: {Type}",e.GetType().Name);result="ssh-repair-failed";}
        journal.Add(result);return result;
    }

    static string RepairEvent(string issue){
        var code="ssh-repair-"+issue;
        return EventCodes.Valid(code)?code:"ssh-repair-failed";
    }

    internal static void SelfTest(){
        if(!MayRepair("resume","stopped",true,"on-demand")||!MayRepair("provision","not-detected",false,"ready")||
           MayRepair("resume","stopped",false,"ready")||MayRepair("resume","stopped",true,"occupied")||
           MayRepair("provision","running",false,"ready")||MayRepair("provision","not-detected",true,"ready")||
           MayRepair("other","not-detected",false,"ready"))throw new Exception("Unsafe SSH repair");
        foreach(int stage in new[]{27,28,31,32,33,34,35,36,37,39,43,44}){
            var issue=new SshSetupException(stage).Issue;
            if(RepairEvent(issue)!="ssh-repair-"+issue||InstallationStatus.SshIssueText(issue)==null)
                throw new Exception("Missing SSH retry diagnostic");
        }
        if(RepairEvent("other")!="ssh-repair-failed")throw new Exception("Unknown SSH stage");
        var root=Directory.CreateTempSubdirectory("f5-ssh-update-").FullName;
        try{
            var up=Directory.CreateDirectory(Path.Combine(root,"updater")).FullName;
            var check=new UpdateSshRepair(root,"station","1.1.28");
            void Tx(string previous,bool restored=false)=>InstallerProtocol.Write(check.transaction,new{version="1.1.28",previous,restored});
            if(check.Observe()||check.Claim())throw new Exception("Clean install scheduled an update repair");
            Tx("1.1.27",true);if(check.Observe())throw new Exception("Rollback scheduled a repair");
            Tx("1.1.28");if(check.Observe())throw new Exception("Same version scheduled a repair");
            Tx("1.1.27");if(!check.Observe()||check.Claim())throw new Exception("Repair before commit");
            File.WriteAllText(check.installed,"1.1.27");File.Delete(check.transaction);
            if(check.Claim()||new UpdateSshRepair(root,"other","1.1.28").Observe())throw new Exception("Wrong version or registration");
            File.WriteAllText(check.installed,"1.1.28");
            if(!check.Observe()||!check.Claim()||check.Claim()||check.Observe())throw new Exception("Repair not claimed exactly once");
            File.WriteAllText(Path.Combine(root,"managed-ssh.json"),"{}");
            Tx("1.1.27");if(!check.Observe()||check.Claim())throw new Exception("Version check not staged");
            File.Delete(check.transaction);
            if(!check.Claim()||check.Claim())throw new Exception("Existing SSH skipped or repeated");
            InstallerProtocol.Write(check.setup,new {station="station",version="1.1.28"});
            if(new UpdateSshRepair(root,"other","1.1.28").SetupCommitted()||!check.Claim()||check.Claim())throw new Exception("Reinstallation check");
            Console.WriteLine("PASS: SSH version check once per upgrade or reinstallation, after commit only");
        }finally{Directory.Delete(root,true);}
    }
}
