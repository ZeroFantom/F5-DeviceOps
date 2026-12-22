using F5.Shared;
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
    readonly string marker=Path.Combine(root,"managed-ssh.json");

    static string Read(string path,int limit){
        var info=new FileInfo(path);
        if(!info.Exists||info.Length>limit||info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Invalid update marker");
        return File.ReadAllText(path);
    }

    internal bool Observe(){
        if(File.Exists(marker))return false;
        if(File.Exists(transaction)){
            var tx=JsonSerializer.Deserialize<Transition>(Read(transaction,65536),JsonSerializerOptions.Web);
            if(tx==null||tx.Restored||tx.Version!=version||!ReleaseVersion.UpdateCompatible(tx.Previous)||
                Version.Parse(tx.Previous)>=Version.Parse(version))return false;
            InstallerProtocol.Write(pending,new Intent(station,version));
            return true;
        }
        return File.Exists(pending)&&JsonSerializer.Deserialize<Intent>(Read(pending,1024))==new Intent(station,version);
    }

    // Called with operation.lock held. Keep the intent across a restart during commit.
    internal bool Claim(){
        if(File.Exists(transaction)||!File.Exists(pending)||Read(installed,128).Trim()!=version||
           JsonSerializer.Deserialize<Intent>(Read(pending,1024))!=new Intent(station,version))return false;
        File.Delete(pending);
        return !File.Exists(marker);
    }

    static bool SeparateAccounts(string admin){
        try{
            dynamic scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
            scheduler.Connect();
            dynamic def=scheduler.GetFolder(@"\").GetTask("F5DeviceOpsAgent").Definition;
            if((int)def.Actions.Count!=1||(int)def.Principal.LogonType!=3||(int)def.Principal.RunLevel!=0)return false;
            dynamic action=def.Actions.Item(1);
            var expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent","F5.Agent.exe");
            if((int)action.Type!=0||!expected.Equals((string)action.Path,StringComparison.OrdinalIgnoreCase)||
               (string)action.Arguments!="--tray --managed")return false;
            string user=def.Principal.UserId;
            var agentSid=user.StartsWith("S-1-",StringComparison.OrdinalIgnoreCase)?new SecurityIdentifier(user):
                (SecurityIdentifier)new NTAccount(user).Translate(typeof(SecurityIdentifier));
            var adminSid=(SecurityIdentifier)new NTAccount(Environment.MachineName,admin).Translate(typeof(SecurityIdentifier));
            return adminSid.AccountDomainSid!=null&&agentSid.AccountDomainSid!=null&&!agentSid.Equals(adminSid);
        }catch{return false;}
    }

    async Task<string> Install(Uri origin,ServiceSettings cfg,CancellationToken ct){
        Task<ManagementAddress?> Policy()=>SshManagement.ResolveManagement(origin,station,cfg.Token,ct,cfg.TlsPin,true);
        var target=await Policy();
        if(target?.Address==null||target.Ssh==null)return "ssh-repair-policy";
        var profile=SshManagement.Validate(target.Ssh);
        if(!SeparateAccounts(profile.AdminUser))return "ssh-repair-account";
        if(await Policy()!=target||ServiceTransport.Load(Path.Combine(root,"settings.json")).Settings!=cfg||
           File.Exists(Path.Combine(root,"migration.json"))||File.Exists(transaction)||File.Exists(marker))
            return "ssh-repair-policy";
        await ManagedSsh.Run(root,"install",target.Address,profile,ct);
        var evidence=await StationPreparation.CaptureRecheck(root,station,ct);
        return evidence.SshService=="running"&&evidence.SshHost is {} host&&host.AdminUser==profile.AdminUser&&
            host.ServerPublicKey==profile.PublicKey&&string.Equals(host.Machine,Environment.MachineName,StringComparison.OrdinalIgnoreCase)
            ?"ssh-repair-completed":"ssh-repair-failed";
    }

    internal async Task Run(Uri origin,ServiceSettings cfg,EventJournal journal,ILogger log,CancellationToken ct){
        string result;
        try{result=await Install(origin,cfg,ct);}
        catch(OperationCanceledException) when(ct.IsCancellationRequested){return;}
        catch(SshSetupException e){
            result=e.Issue switch{"conflict"=>"ssh-repair-conflict","account"=>"ssh-repair-account",_=>"ssh-repair-failed"};
            log.LogWarning("SSH setup after update: {Issue}",e.Issue);
        }
        catch(Exception e){log.LogWarning("SSH setup after update: {Type}",e.GetType().Name);result="ssh-repair-failed";}
        journal.Add(result);
    }

    internal static void SelfTest(){
        var root=Directory.CreateTempSubdirectory("f5-ssh-update-").FullName;
        try{
            var up=Directory.CreateDirectory(Path.Combine(root,"updater")).FullName;
            var check=new UpdateSshRepair(root,"station","1.1.27");
            void Tx(string previous,bool restored=false)=>InstallerProtocol.Write(check.transaction,new{version="1.1.27",previous,restored});
            if(check.Observe()||check.Claim())throw new Exception("Clean install scheduled an update repair");
            Tx("1.1.26",true);if(check.Observe())throw new Exception("Rollback scheduled a repair");
            Tx("1.1.27");if(check.Observe())throw new Exception("Same version scheduled a repair");
            Tx("1.1.26");if(!check.Observe()||check.Claim())throw new Exception("Repair before commit");
            File.WriteAllText(check.installed,"1.1.26");File.Delete(check.transaction);
            if(check.Claim()||new UpdateSshRepair(root,"other","1.1.27").Observe())throw new Exception("Wrong version or registration");
            File.WriteAllText(check.installed,"1.1.27");
            if(!check.Observe()||!check.Claim()||check.Claim()||check.Observe())throw new Exception("Repair not claimed exactly once");
            Tx("1.1.26");File.WriteAllText(check.marker,"{}");
            if(check.Observe())throw new Exception("Managed SSH would be overwritten");
            Console.WriteLine("PASS: SSH retry only after remote version commit, once, preserving registration and managed SSH");
        }finally{Directory.Delete(root,true);}
    }
}
