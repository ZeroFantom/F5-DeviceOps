using System.Security.Cryptography;
using F5.Shared;
using Microsoft.Data.Sqlite;

// Authenticated, local HTTPS enrollment evidence only. Not a deployment pin and not a
// successful SSH login. Never mutate external known_hosts or replace an existing binding.
internal static class StationSshTrust {
    internal record Candidate(string Id,string Ip,string Machine,string HostPublicKey,string ServerPublicKey,string AdminUser,DateTimeOffset ObservedAt,string State);
    internal static string Key(string id)=>"station-ssh-candidate:"+id;
    static string Fingerprint(string key)=>"SHA256:"+Convert.ToBase64String(SHA256.HashData(Convert.FromBase64String(key.Split(' ')[1]))).TrimEnd('=');
    internal static void Observe(SqliteConnection c,SqliteTransaction t,string id,string ip,StationPreparationReport? report,SshProfile? policy,DateTimeOffset now){
        if(report==null||report.StationId!=id||report.At>now.AddMinutes(2)||now-report.At>TimeSpan.FromMinutes(10)||report.SshHost is not {} h||
           policy==null||!SshManagement.PrivateIp(ip)||!StationPreparation.Valid(report)||h.ServerPublicKey!=policy.PublicKey||h.AdminUser!=policy.AdminUser)return;
        var old=EquipmentHistory.Read<Candidate>(c,t,Key(id));
        if(old!=null){
            if(old.State!="candidate"||report.At<=old.ObservedAt)return;
            if(old.Ip!=ip||old.Machine!=h.Machine||old.HostPublicKey!=h.HostPublicKey||old.ServerPublicKey!=h.ServerPublicKey||old.AdminUser!=h.AdminUser)
                Database.Put(c,t,"settings",Key(id),Database.Json(old with{State="conflict",ObservedAt=report.At}));
            return;
        }
        // Reject reuse of an address or key from a different registered station.
        bool collision=false;
        using(var cmd=Database.Command(c,t,"SELECT payload FROM settings WHERE id LIKE 'station-ssh-candidate:%'")){
            using var reader=cmd.ExecuteReader();while(reader.Read()){
                var other=Database.Decode<Candidate>(reader.GetString(0));
                if(other.Id!=id&&(other.Ip==ip||other.HostPublicKey==h.HostPublicKey)){collision=true;break;}
            }
        }
        var candidate=new Candidate(id,ip,h.Machine,h.HostPublicKey,h.ServerPublicKey,h.AdminUser,report.At,collision?"conflict":"candidate");
        Database.Put(c,t,"settings",Key(id),Database.Json(candidate));
    }
    internal static object View(Database db,string id){
        using var c=db.Open();var row=EquipmentHistory.Read<Candidate>(c,null,Key(id));
        return row==null?new{state="not-observed",ip=(string?)null,machine=(string?)null,fingerprint=(string?)null,at=(DateTimeOffset?)null}:
            new{state=row.State,ip=(string?)row.Ip,machine=(string?)row.Machine,fingerprint=(string?)Fingerprint(row.HostPublicKey),at=(DateTimeOffset?)row.ObservedAt};
    }
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-ssh-candidate-"+Guid.NewGuid().ToString("N"));
        try{
            var db=new Database(root);var now=DateTimeOffset.UtcNow;var id=new string('a',32);var other=new string('b',32);
            string KeyMaterial(byte tail){var b=new byte[51];System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b,11);System.Text.Encoding.ASCII.GetBytes("ssh-ed25519").CopyTo(b,4);System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(15),32);b[50]=tail;return "ssh-ed25519 "+Convert.ToBase64String(b);}
            var policy=new SshProfile("admin",KeyMaterial(1));var host=new SshHostObservation("PC-01",KeyMaterial(2),policy.PublicKey,policy.AdminUser);
            var report=new StationPreparationReport(1,id,now,"configured","running",null,null,"unknown","unknown",SshHost:host);
            using var c=db.Open();using var t=c.BeginTransaction();
            void Put(string station,string ip,StationPreparationReport r,SshProfile? p)=>Observe(c,t,station,ip,r,p,now);
            Candidate? Read(string station)=>EquipmentHistory.Read<Candidate>(c,t,Key(station));
            Put(id,"192.168.10.2",report,null);Put(id,"8.8.8.8",report,policy);Put(id,"192.168.10.2",report with{At=now.AddHours(-1)},policy);
            if(Read(id)!=null)throw new Exception("Untrusted SSH evidence accepted");
            Put(id,"192.168.10.2",report,policy);if(Read(id)?.State!="candidate")throw new Exception("SSH candidate missing");
            Put(id,"192.168.10.3",report,policy);if(Read(id)?.State!="candidate")throw new Exception("Repeated snapshot changed binding");
            Put(other,"192.168.10.4",report with{StationId=other},policy);if(Read(other)?.State!="conflict")throw new Exception("Duplicate host key accepted");
            Put(id,"192.168.10.3",report with{At=now.AddSeconds(1)},policy);
            Put(id,"192.168.10.2",report with{At=now.AddSeconds(2)},policy);
            if(Read(id) is not {State:"conflict",Ip:"192.168.10.2"}||Read(id)?.HostPublicKey!=host.HostPublicKey)throw new Exception("SSH conflict replaced original");
            t.Commit();Console.WriteLine("PASS: SSH candidate identity, freshness, collision and immutable conflict (no network)");
        }finally{SqliteConnection.ClearAllPools();try{Directory.Delete(root,true);}catch{}}
    }
}
