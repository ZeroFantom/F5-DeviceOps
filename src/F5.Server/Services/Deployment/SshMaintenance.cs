using F5.Shared;
using Microsoft.Data.Sqlite;

// An authenticated service can ask for one fixed remedy for its own report.
// A previous pin, an address collision or missing evidence forbids fresh enrollment.
internal static class SshMaintenance {
    internal record Observation(DateTimeOffset At,string Service,string Decision,DateTimeOffset[] Attempts,DateTimeOffset ReportAt,string? Ip=null,string? ServerKey=null,string? Admin=null);
    static string Key(string id)=>"ssh-maintenance:"+id;
    internal static Observation? Read(SqliteConnection c,SqliteTransaction t,string id)=>
        EquipmentHistory.Read<Observation>(c,t,Key(id));

    internal static SshMaintenanceOrder? Plan(SqliteConnection c,SqliteTransaction t,string id,string ip,
        StationPreparationReport report,SshProfile policy,DateTimeOffset now,bool free){
        if(report.StationId!=id||report.SshPolicy!="unknown"||!StationPreparation.Valid(report)||
           !SshManagement.PrivateIp(ip)||report.At>now.AddMinutes(2)||report.At<now.AddMinutes(-2))return null;
        var last=Read(c,t,id);
        if(last!=null&&last.ReportAt>=report.At)return null;
        var pin=EquipmentHistory.Read<StationSshTrust.Candidate>(c,t,StationSshTrust.Key(id));
        var attempts=last?.Attempts.Where(x=>x>now.AddHours(-24)).ToArray()??[];
        var conflict=pin!=null&&(pin.State!="candidate"||pin.Conflict!=null||pin.Ip!=ip||
            pin.ServerPublicKey!=policy.PublicKey||pin.AdminUser!=policy.AdminUser||pin.ObservedAt>report.At||
            pin.LastEvidenceAt>report.At);
        var decision=report.SshService switch{
            _ when conflict=>"review",
            "running" when report.SshHost!=null&&pin!=null&&pin.HostPublicKey==report.SshHost.HostPublicKey&&
                pin.ObservedAt==report.At=>"observed",
            "running"=>"unmanaged",
            "not-detected" when pin!=null||StationSshTrust.BlocksFreshInstall(c,t,ip,null)=>"review",
            "stopped" when pin==null&&StationSshTrust.BlocksFreshInstall(c,t,ip,null)=>"review",
            "stopped" or "not-detected" when !free=>"busy",
            "stopped" or "not-detected" when attempts.Length>=3||attempts.Any(x=>x>now.AddMinutes(-30))=>"cooldown",
            "stopped"=>"resume",
            "not-detected"=>"provision",
            _=>"unknown"
        };
        SshMaintenanceOrder? order=null;
        if(decision is "resume" or "provision"){
            attempts=[..attempts,now];
            order=new(id,report.At,decision);
        }
        Database.Put(c,t,"settings",Key(id),Database.Json(new Observation(now,report.SshService,decision,attempts,report.At,ip,policy.PublicKey,policy.AdminUser)));
        return order;
    }

    // Consume a successful report for the exact recent, automatically authorized provisioning order.
    // The local service must have confirmed the managed host marker; the pinned read-only login remains mandatory.
    internal static bool AcceptProvisionReceipt(SqliteConnection c,SqliteTransaction t,string id,string ip,
        StationPreparationReport report,SshProfile policy,DateTimeOffset orderAt,DateTimeOffset now){
        var last=Read(c,t,id);
        if(last is not {Decision:"provision"}||last.ReportAt!=orderAt||last.Ip!=ip||
            last.ServerKey!=policy.PublicKey||last.Admin!=policy.AdminUser||last.At>now||
            now-last.At>TimeSpan.FromMinutes(15)||report.At<=orderAt||report.At>now.AddMinutes(2)||
            report.At<now.AddMinutes(-2)||report.SshService!="running"||report.SshHost is not {} host||
            host.ServerPublicKey!=policy.PublicKey||host.AdminUser!=policy.AdminUser)return false;
        Database.Put(c,t,"settings",Key(id),Database.Json(last with{Decision="receipt",At=now}));
        return true;
    }

    internal static void SelfTest(SqliteConnection c,SqliteTransaction t,StationPreparationReport report,SshProfile policy){
        var id=new string('8',32);const string ip="192.168.10.20";
        SshMaintenanceOrder? Step(int minutes,string service="not-detected",bool free=true){
            var now=report.At.AddMinutes(minutes);
            var r=report with{At=now,StationId=id,SshPolicy="unknown",SshService=service,SshHost=null};
            var order=Plan(c,t,id,ip,r,policy,now,free);
            if(order!=null&&(!order.Matches(r,now)||order.Matches(r with{StationId=report.StationId},now)||
                order.Matches(r,now.AddMinutes(3))))throw new Exception("SSH order binding");
            return order;
        }
        if(Step(0,free:false)!=null||Step(1)?.Action!="provision"||Step(1)!=null||Step(2)!=null||
           Step(32,"stopped")?.Action!="resume"||Step(63)?.Action!="provision"||Step(100)!=null||
           Step(1500)?.Action!="provision"||Step(1540,"unknown")!=null||Step(1600,"running")!=null)
            throw new Exception("SSH maintenance cooldown");
        // An existing exact, one-time order can authorize a new pinned probe, not any arbitrary observation.
        var receiptAt=report.At.AddMinutes(3100);
        if(Step(3100)?.Action!="provision")throw new Exception("Provision receipt test setup");
        var fresh=report with{StationId=id,At=receiptAt.AddMinutes(1),SshPolicy="unknown",SshService="running"};
        var received=fresh.At;
        if(AcceptProvisionReceipt(c,t,id,"192.168.10.21",fresh,policy,receiptAt,received)||
           AcceptProvisionReceipt(c,t,id,ip,fresh,policy,receiptAt.AddSeconds(1),received)||
           AcceptProvisionReceipt(c,t,id,ip,fresh,policy,receiptAt,received.AddMinutes(16))||
           !AcceptProvisionReceipt(c,t,id,ip,fresh,policy,receiptAt,received)||
           AcceptProvisionReceipt(c,t,id,ip,fresh,policy,receiptAt,received))
            throw new Exception("SSH provision receipt binding or replay");
        var pin=new StationSshTrust.Candidate(id,ip,"PC-01",report.SshHost!.HostPublicKey,policy.PublicKey,policy.AdminUser,report.At,"conflict");
        Database.Put(c,t,"settings",StationSshTrust.Key(id),Database.Json(pin));
        if(Step(3200,"stopped")!=null||Step(3300)!=null)throw new Exception("Conflicting SSH pin");
        Database.Put(c,t,"settings",StationSshTrust.Key(id),Database.Json(pin with{State="candidate"}));
        if(Step(3400)!=null)throw new Exception("Provision over a pin");
        Database.Execute(c,t,"DELETE FROM settings WHERE id=$id OR id=$key",("$id",StationSshTrust.Key(id)),("$key",Key(id)));
    }
}
