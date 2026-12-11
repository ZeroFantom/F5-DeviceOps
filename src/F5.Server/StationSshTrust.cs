using System.Security.Cryptography;
using F5.Shared;
using Microsoft.Data.Sqlite;

// Authenticated, local HTTPS enrollment evidence only. Not a deployment pin and not a
// successful SSH login. Never mutate external known_hosts or replace an existing binding.
internal static class StationSshTrust {
    internal record Candidate(string Id,string Ip,string Machine,string HostPublicKey,string ServerPublicKey,string AdminUser,DateTimeOffset ObservedAt,string State,string? ProbeState=null,DateTimeOffset? LastProbe=null);
    static readonly SemaphoreSlim Probes=new(1,1);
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
            else Database.Put(c,t,"settings",Key(id),Database.Json(old with{ObservedAt=report.At}));
            return;
        }
        // Reject reuse of an address or key from a different registered station.
        bool collision=Collision(c,t,id,ip,h.HostPublicKey);
        var candidate=new Candidate(id,ip,h.Machine,h.HostPublicKey,h.ServerPublicKey,h.AdminUser,report.At,collision?"conflict":"candidate");
        Database.Put(c,t,"settings",Key(id),Database.Json(candidate));
    }
    static bool Collision(SqliteConnection c,SqliteTransaction? t,string id,string ip,string hostKey){
        using var cmd=Database.Command(c,t,"SELECT payload FROM settings WHERE id LIKE 'station-ssh-candidate:%'");
        using var reader=cmd.ExecuteReader();
        while(reader.Read()){
            var other=Database.Decode<Candidate>(reader.GetString(0));
            if(other.Id!=id&&(other.Ip==ip||other.HostPublicKey==hostKey))return true;
        }
        return false;
    }
    internal static bool Eligible(Candidate? row,SshProfile? policy,DateTimeOffset now)=>row is {State:"candidate"}&&policy!=null&&
        row.ServerPublicKey==policy.PublicKey&&row.AdminUser==policy.AdminUser&&row.ObservedAt<=now.AddMinutes(2)&&now-row.ObservedAt<=TimeSpan.FromMinutes(10)&&
        (row.LastProbe==null||now-row.LastProbe>=TimeSpan.FromSeconds(30));
    internal static async Task<IResult> Check(Database db,string dataDir,string id,SshProfile? policy,CancellationToken ct){
        if(!await Probes.WaitAsync(0,ct))return Results.Conflict(new{error="Другая проверка SSH выполняется."});
        try{
            Candidate row;var now=DateTimeOffset.UtcNow;
            using(var c=db.Open())using(var t=c.BeginTransaction()){
                var candidate=EquipmentHistory.Read<Candidate>(c,t,Key(id));
                if(!Eligible(candidate,policy,now)||candidate==null||Collision(c,t,id,candidate.Ip,candidate.HostPublicKey))
                    return Results.Conflict(new{error="Нет свежей однозначной привязки и действующей политики SSH. Перепроверьте конфигурацию станции."});
                row=candidate with{ProbeState="checking",LastProbe=now};
                Database.Put(c,t,"settings",Key(id),Database.Json(row));t.Commit();
            }
            var outcome=await SshDeployment.ProbeCandidate(dataDir,row,ct);
            using(var c=db.Open())using(var t=c.BeginTransaction()){
                var current=EquipmentHistory.Read<Candidate>(c,t,Key(id));
                if(current==null||current.State!="candidate"||current.LastProbe!=row.LastProbe||current.HostPublicKey!=row.HostPublicKey||
                   current.Ip!=row.Ip||Collision(c,t,id,row.Ip,row.HostPublicKey))
                    return Results.Conflict(new{error="Привязка изменилась во время проверки; результат не принят."});
                Database.Put(c,t,"settings",Key(id),Database.Json(current with{ProbeState=outcome}));t.Commit();
            }
            return Results.Ok(View(db,id));
        }finally{Probes.Release();}
    }
    internal static object View(Database db,string id){
        using var c=db.Open();var row=EquipmentHistory.Read<Candidate>(c,null,Key(id));
        var state=row==null?"not-observed":Collision(c,null,id,row.Ip,row.HostPublicKey)?"conflict":row.State;
        return new{state,ip=row?.Ip,machine=row?.Machine,fingerprint=row==null?null:Fingerprint(row.HostPublicKey),at=row?.ObservedAt,probeState=row?.ProbeState,lastProbe=row?.LastProbe};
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
            if(!Eligible(Read(id),policy,now)||Eligible(Read(id),null,now)||Eligible(Read(id),policy,now.AddMinutes(11))||
               Eligible(Read(id)! with{LastProbe=now},policy,now))throw new Exception("SSH probe eligibility");
            Put(id,"192.168.10.2",report with{At=now.AddSeconds(1)},policy);
            if(Read(id)?.ObservedAt!=now.AddSeconds(1))throw new Exception("SSH recheck freshness");
            Put(other,"192.168.10.4",report with{StationId=other},policy);if(Read(other)?.State!="conflict")throw new Exception("Duplicate host key accepted");
            Put(id,"192.168.10.3",report with{At=now.AddSeconds(2)},policy);
            Put(id,"192.168.10.2",report with{At=now.AddSeconds(3)},policy);
            if(Read(id) is not {State:"conflict",Ip:"192.168.10.2"}||Read(id)?.HostPublicKey!=host.HostPublicKey)throw new Exception("SSH conflict replaced original");
            t.Commit();Console.WriteLine("PASS: SSH candidate identity, freshness, collision and immutable conflict (no network)");
        }finally{SqliteConnection.ClearAllPools();try{Directory.Delete(root,true);}catch{}}
    }
}
