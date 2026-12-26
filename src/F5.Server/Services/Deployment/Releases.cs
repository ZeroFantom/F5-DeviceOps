using System.IO.Compression;
using System.Security.Cryptography;
using F5.Shared;
using System.Text.Json;
using System.Text.RegularExpressions;

record ReleaseAssignment(string Version,string[] AgentIds);
record ReleaseReport(string Version,string State,string Detail,string? RepairId=null,RolloutIdleCheck? IdleCheck=null,string? AttemptId=null,string? Milestone=null,bool RollbackVerified=false);
record ReleaseRepairRequest(string Version,bool Confirm,bool AcceptOriginalRollback,bool AllowOffline=false);
record ReleaseTarget(string Id,string Version,string State,string Detail,DateTimeOffset Updated,string? RepairId=null,DateTimeOffset? RepairExpires=null,string? AttemptId=null,bool AttemptConfirmed=false,bool RequireAttempt=false,string? Milestone=null,bool RollbackVerified=false);
record ReleaseRetryItem(string Id,string Version,string State,DateTimeOffset Updated,string AttemptId);
record ReleaseRetryRequest(bool Confirm,ReleaseRetryItem[] Targets);
sealed partial class Releases {
    // Read once at startup, before the first station can poll. Invalid configuration holds distribution.
    internal static string? ReadPilot(){
        var path=Path.Combine(AppContext.BaseDirectory,"update-pilot.txt");
        try{return File.ReadAllText(path).Trim();}
        catch(FileNotFoundException){return Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.UpdatePilotStationId);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return "";}
    }
    internal static bool Allowed(string? pilot,string id)=>pilot==null ||
        (Guid.TryParseExact(pilot,"N",out var parsed)&&parsed!=Guid.Empty&&string.Equals(pilot,id,StringComparison.OrdinalIgnoreCase));
    readonly string root, statePath; readonly object gate=new(); List<ReleaseTarget> targets;
    static readonly JsonSerializerOptions json=new(JsonSerializerDefaults.Web);
    internal static bool ValidVersion(string? v)=>v!=null&&Regex.IsMatch(v,@"\A[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z")&&Version.TryParse(v,out _);
    public Releases(string data){root=Path.Combine(data,"releases");Directory.CreateDirectory(root);statePath=Path.Combine(data,"rollout.json");targets=File.Exists(statePath)?JsonSerializer.Deserialize<List<ReleaseTarget>>(File.ReadAllText(statePath),json)??throw new InvalidDataException("Invalid rollout"):[];}
    string Dir(string version)=>ValidVersion(version)?Path.Combine(root,version):throw new InvalidDataException("Invalid version");
    public bool Exists(string version)=>ValidVersion(version)&&new[]{"manifest.json","manifest.sig","bundle.zip"}.All(f=>File.Exists(Path.Combine(Dir(version),f)));
    public string[] List()=>Directory.EnumerateDirectories(root).Select(Path.GetFileName).OfType<string>().Where(Exists).OrderByDescending(v=>Version.Parse(v)).ToArray();
    public string? FilePath(string version,string name)=>Exists(version)&&name is ("manifest.json" or "manifest.sig" or "bundle.zip")?Path.Combine(Dir(version),name):null;
    /// <summary>Публикует новое состояние в памяти только после подтверждённой записи файла.</summary>
    void Commit(List<ReleaseTarget> next){
        var tmp=statePath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                JsonSerializer.Serialize(output,next,json);output.Flush(true);
            }
            File.Move(tmp,statePath,true);
            targets=next;
        }finally{
            try{File.Delete(tmp);}catch{/* Cleanup must not mask the original failure. */}
        }
    }
    internal record ExecutableReference(string Version,string AgentSha256,string ServiceSha256);
    sealed record SignedReferenceManifest(int Schema,string Version,string Architecture,long Size,string Sha256,string[] Components);
    static FileStream OpenReference(string path,long max){
        for(string? p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked release path");
        var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length<1||stream.Length>max){stream.Dispose();throw new InvalidDataException("Invalid release file size");}
        return stream;
    }
    static byte[] ReferenceBytes(string path,int max){
        using var input=OpenReference(path,max);var bytes=new byte[(int)input.Length];input.ReadExactly(bytes);return bytes;
    }
    // Read the same archive handle for the signed digest and ZIP entries. Never extract or execute.
    internal ExecutableReference? ReadExecutableReference(string? version,string? publicKey,CancellationToken ct=default){
        if(!ValidVersion(version)||!ReleaseVersion.UpdateCompatible(version)||string.IsNullOrEmpty(publicKey))return null;
        try{
            var folder=Dir(version!);
            var manifest=ReferenceBytes(Path.Combine(folder,"manifest.json"),16384);
            var sig=ReferenceBytes(Path.Combine(folder,"manifest.sig"),1024);
            using var rsa=RSA.Create();rsa.FromXmlString(ReleaseTrust.PublicKey(publicKey));
            if(!rsa.VerifyData(manifest,sig,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))return null;
            var m=JsonSerializer.Deserialize<SignedReferenceManifest>(manifest,json);
            if(m==null||m.Schema!=1||m.Version!=version||m.Architecture!="win-x64"||m.Size is <=0 or >1073741824||
               m.Sha256 is not {Length:64}||!m.Sha256.All(Uri.IsHexDigit)||m.Components==null||!m.Components.SequenceEqual(new[]{"agent","service"}))return null;
            using var archive=OpenReference(Path.Combine(folder,"bundle.zip"),1073741824);
            if(archive.Length!=m.Size||!Digest(archive,1073741824,ct).Equals(m.Sha256,StringComparison.OrdinalIgnoreCase))return null;
            archive.Position=0;using var zip=new ZipArchive(archive,ZipArchiveMode.Read,true);
            if(zip.Entries.Count>30000)return null;
            string Entry(string expected){
                var entries=zip.Entries.Where(e=>string.Equals(e.FullName.Replace('\\','/'),expected,StringComparison.OrdinalIgnoreCase)).ToArray();
                if(entries.Length!=1||entries[0].FullName!=expected||entries[0].Length is <=0 or >268435456||
                   ((entries[0].ExternalAttributes>>16)&0xF000)==0xA000||(entries[0].ExternalAttributes&0x400)!=0)
                    throw new InvalidDataException("Missing, ambiguous or linked executable");
                using var input=entries[0].Open();return Digest(input,268435456,ct);
            }
            return new(version!,Entry("agent/F5.Agent.exe"),Entry("service/F5.Service.exe"));
        }catch(OperationCanceledException){throw;}catch{return null;}
    }
    internal record UpdaterReference(int Schema,string Purpose,string Version,string Architecture,string Sha256);
    internal UpdaterReference? ReadUpdaterReference(string? version,string? publicKey){
        if(!ValidVersion(version)||!ReleaseVersion.UpdateCompatible(version)||string.IsNullOrEmpty(publicKey))return null;
        try{
            var folder=Dir(version!);
            var manifest=ReferenceBytes(Path.Combine(folder,"updater-reference.json"),16384);
            var sig=ReferenceBytes(Path.Combine(folder,"updater-reference.sig"),1024);
            using var rsa=RSA.Create();rsa.FromXmlString(ReleaseTrust.PublicKey(publicKey));
            if(!rsa.VerifyData(manifest,sig,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))return null;
            var m=JsonSerializer.Deserialize<UpdaterReference>(manifest,json);
            return m is {Schema:1,Purpose:"f5-updater-exe-reference",Architecture:"win-x64",Sha256:{Length:64}}&&m.Version==version&&
                Regex.IsMatch(m.Sha256,@"\A[A-F0-9]{64}\z")?m:null;
        }catch{return null;}
    }
    static string Digest(Stream input,long max,CancellationToken ct){
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[65536];long length=0;int n;
        while((n=input.Read(buffer,0,buffer.Length))>0){
            ct.ThrowIfCancellationRequested();length+=n;if(length>max)throw new InvalidDataException("Digest input exceeds limit");hash.AppendData(buffer,0,n);
        }
        ct.ThrowIfCancellationRequested();return Convert.ToHexString(hash.GetHashAndReset());
    }
    internal static string CompareExecutable(string? observed,string? expected){
        if(observed is "missing" or "unsafe" or "unavailable")return observed;
        if(observed==null||expected==null||!Regex.IsMatch(observed,@"\A[A-F0-9]{64}\z")||!Regex.IsMatch(expected,@"\A[A-F0-9]{64}\z"))return "unknown";
        return string.Equals(observed,expected,StringComparison.Ordinal)?"match":"mismatch";
    }
    internal static bool RepairAdmission(string version,bool agentOnline,bool serviceOnline,string? agentVersion,string? serviceVersion,bool allowOffline)=>
        ReleaseVersion.UpdateCompatible(version)&&serviceVersion==version&&
        (!agentOnline&&allowOffline?(agentVersion==null||agentVersion==version):agentVersion==version)&&
        (agentOnline&&serviceOnline||allowOffline);
    static bool RepairExpired(ReleaseTarget t,DateTimeOffset now)=>t.RepairId!=null&&
        t.State is ("queued" or "waiting" or "downloading")&&(t.RepairExpires==null||t.RepairExpires<=now);
    void ExpireRepairs(){
        var now=DateTimeOffset.UtcNow;
        if(targets.Any(t=>RepairExpired(t,now)))Commit(targets.Select(t=>RepairExpired(t,now)?
            t with{State="failed",Detail="Repair authorization expired before application",Updated=now}:t).ToList());
    }
    // Read-only snapshot for Telegram. Expired repair grants are reported as failed without persisting or assigning work.
    internal string WidgetSummary(IEnumerable<string> clubIds){
        var ids=clubIds.ToHashSet(StringComparer.Ordinal);string[] states;
        lock(gate){var now=DateTimeOffset.UtcNow;states=targets.Where(t=>ids.Contains(t.Id)).Select(t=>RepairExpired(t,now)?"failed":t.State).ToArray();}
        return TelegramWidgets.ReleaseReply(F5.Shared.ReleaseVersion.Current,List(),states);
    }
    public ReleaseTarget[] Views(){lock(gate){ExpireRepairs();return targets.ToArray();}}
    public void Assign(string version,string[] ids){lock(gate){ExpireRepairs();if(!F5.Shared.ReleaseVersion.UpdateCompatible(version)||!F5.Shared.ReleaseVersion.ServiceCompatible(version))throw new InvalidDataException("Сервер не поддерживает протокол или рабочие API выбранного выпуска. Сначала обновите Server.");if(!Exists(version))throw new InvalidDataException("Пакет не опубликован на сервере");if(ids.Any(id=>targets.Any(x=>x.Id==id&&(x.State=="applying"||x.RepairId!=null&&x.State is ("queued" or "waiting" or "downloading")))))throw new InvalidDataException("Один из ПК уже обновляется");var next=targets.ToList();foreach(var id in ids){next.RemoveAll(x=>x.Id==id);next.Add(new(id,version,"queued","",DateTimeOffset.UtcNow,AttemptId:Guid.NewGuid().ToString("N")));}Commit(next);}}
    internal void QueueAutomatic(string id){
        lock(gate){
            var current=targets.Find(t=>t.Id==id);
            if(current!=null && (Version.Parse(current.Version)>=Version.Parse(ReleaseVersion.Current) ||
                current.State is "queued" or "waiting" or "downloading" or "applying"))return;
            Assign(ReleaseVersion.Current,[id]);
        }
    }
    internal ReleaseTarget AssignRepair(string id,string version){
        lock(gate){
            ExpireRepairs();
            if(!Guid.TryParseExact(id,"N",out _)||!ReleaseVersion.UpdateCompatible(version)||!Exists(version))throw new InvalidDataException("Нет совместимого опубликованного выпуска.");
            if(targets.Any(x=>x.Id==id&&x.State is ("queued" or "waiting" or "downloading" or "applying")))throw new InvalidDataException("У станции уже есть активное назначение.");
            var next=targets.Where(x=>x.Id!=id).ToList();
            var now=DateTimeOffset.UtcNow;
            var target=new ReleaseTarget(id,version,"queued","Explicit same-version repair",now,Guid.NewGuid().ToString("N"),now.AddMinutes(30));
            next.Add(target);Commit(next);return target;
        }
    }
    // Observation only: do not expire, change or replay assignments while reading compatibility evidence.
    internal ReleaseTarget? ObservedTarget(string id){lock(gate)return targets.Find(x=>x.Id==id);}
    public ReleaseTarget? Target(string id){lock(gate){ExpireRepairs();return targets.Find(x=>x.Id==id && x.State!="cancelled");}}
    public bool Cancel(string id){lock(gate){var t=Target(id);if(t==null||t.State=="applying")return false;var next=targets.ToList();next[next.IndexOf(t)]=t with{State="cancelled",Detail="",Updated=DateTimeOffset.UtcNow};Commit(next);return true;}}
    // Milestones are explicitly emitted by compatible Updater at existing safe reporting
    // boundaries. They describe historical evidence, not current process health.
    static int MilestoneRank(string? stage)=>stage switch{null=>0,"received"=>1,"verified"=>2,"started"=>3,_=>-1};
    static bool MilestoneValid(ReleaseReport r)=>r.Milestone switch{
        null=>true,
        "received"=>r.State is "waiting" or "downloading" or "failed",
        "verified"=>r.State is "waiting" or "applying" or "failed" or "rolled-back",
        "started"=>r.State=="completed",
        _=>false
    };
    public bool Report(string id,ReleaseReport report){
        lock(gate){
            ExpireRepairs();var i=targets.FindIndex(x=>x.Id==id&&x.Version==report.Version);
            if(i<0||report.State is not ("waiting" or "downloading" or "applying" or "completed" or "failed" or "rolled-back")||report.Detail==null||report.Detail.Length>1000||!MilestoneValid(report))return false;
            var old=targets[i];
            if(old.State=="cancelled"||old.RepairId!=report.RepairId||
               report.AttemptId!=null&&(!Guid.TryParseExact(report.AttemptId,"N",out _)||old.AttemptId!=report.AttemptId)||
               (old.RequireAttempt||old.AttemptConfirmed)&&report.AttemptId==null)return false;
            if(old.State is "completed" or "failed" or "rolled-back")return old.State==report.State&&(!report.RollbackVerified||old.RollbackVerified);
            if(report.RollbackVerified&&(report.State!="rolled-back"||report.Milestone!="verified"||old.State!="applying"||
               old.RepairId!=null||!old.AttemptConfirmed||report.AttemptId==null||old.AttemptId!=report.AttemptId))return false;
            if(report.AttemptId!=null&&report.State=="completed"&&old.State is not ("downloading" or "applying"))return false;
            if(old.RepairId!=null&&report.State is ("completed" or "rolled-back")&&old.State!="applying")return false;
            if(old.State=="applying"&&report.State is ("waiting" or "downloading"))return false;
            var next=targets.ToList();
            next[i]=old with{ State=report.State,Detail=report.Detail,Updated=DateTimeOffset.UtcNow,
                AttemptConfirmed=old.AttemptConfirmed||report.AttemptId!=null,RollbackVerified=report.RollbackVerified,
                Milestone=MilestoneRank(report.Milestone)>MilestoneRank(old.Milestone)?report.Milestone:old.Milestone };
            Commit(next);return true;
        }
    }

    /// <summary>Atomically requeues only the exact failed attempts explicitly selected. Legacy reports without correlation require manual review.</summary>
    internal bool Retry(ReleaseRetryItem[] items){
        lock(gate){
            ExpireRepairs();
            if(items is not {Length:>=1 and <=100}||items.Any(x=>x==null)||items.Select(x=>x.Id).Distinct(StringComparer.Ordinal).Count()!=items.Length)return false;
            foreach(var item in items){
                var old=targets.Find(t=>t.Id==item.Id);
                if(old==null||old.RepairId!=null||old.State is not ("failed" or "rolled-back")||
                    !old.AttemptConfirmed||old.AttemptId==null||old.AttemptId!=item.AttemptId||old.Updated!=item.Updated||
                    old.Version!=item.Version||old.State!=item.State||
                    !ReleaseVersion.UpdateCompatible(old.Version)||!ReleaseVersion.ServiceCompatible(old.Version)||!Exists(old.Version))return false;
            }
            var next=targets.ToList();var now=DateTimeOffset.UtcNow;
            foreach(var item in items){
                var index=next.FindIndex(t=>t.Id==item.Id);
                next[index]=new(item.Id,item.Version,"queued","",now,AttemptId:Guid.NewGuid().ToString("N"),RequireAttempt:true);
            }
            Commit(next);return true;
        }
    }


    /// <summary>Проверяет устойчивость назначений к ошибке записи и повторное чтение с диска.</summary>
    internal static void SelfTest(){
        var pilot=Guid.NewGuid().ToString("N");
        if(!Allowed(null,pilot)||!Allowed(pilot.ToUpperInvariant(),pilot)||Allowed("",pilot)||
           Allowed("bad",pilot)||Allowed(pilot,Guid.NewGuid().ToString("N")))
            throw new InvalidOperationException("Single-station rollout scope");
        var data=Path.Combine(Path.GetTempPath(),"f5-rollout-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        try{
            var version=F5.Shared.ReleaseVersion.Current;
            var folder=Path.Combine(data,"releases",version);Directory.CreateDirectory(folder);
            // File presence fixture only. No package is downloaded, signed or executed.
            foreach(var name in new[]{"manifest.json","manifest.sig","bundle.zip"})File.WriteAllText(Path.Combine(folder,name),"fixture");
            var rollout=new Releases(data);var id=Guid.NewGuid().ToString("N");var other=Guid.NewGuid().ToString("N");
            ReconciliationSelfTest(data,version);
            rollout.Assign(version,[id]);
            rollout.QueueAutomatic(id);
            if(!rollout.Cancel(id))throw new Exception("Cannot cancel automatic assignment");
            rollout.QueueAutomatic(id);
            if(rollout.Target(id)!=null || rollout.Report(id,new(version,"waiting","late")))throw new Exception("Cancelled assignment replayed");
            rollout.Assign(version,[id]);
            var before=rollout.Views();
            var state=Path.Combine(data,"rollout.json");var backup=state+".test-backup";
            File.Move(state,backup);Directory.CreateDirectory(state);
            try{
                void Rejected(Action operation){
                    bool failed=false;
                    try{operation();}catch(Exception e) when(e is IOException or UnauthorizedAccessException){failed=true;}
                    if(!failed||!rollout.Views().SequenceEqual(before))
                        throw new InvalidOperationException("Failed rollout write changed in-memory state");
                }
                Rejected(()=>rollout.Assign(version,[other]));
                Rejected(()=>rollout.Cancel(id));
                Rejected(()=>rollout.Report(id,new(version,"downloading","fixture")));
                if(Directory.GetFiles(data,"rollout.json.*.tmp").Length!=0)
                    throw new InvalidOperationException("Rollout temporary file leaked");
            }finally{Directory.Delete(state);File.Move(backup,state);}
            if(!new Releases(data).Views().SequenceEqual(before))throw new InvalidOperationException("Rollout persisted state changed");
            if(!rollout.Report(id,new(version,"applying","fixture"))||rollout.Cancel(id)||
               rollout.Report(id,new(version,"downloading","stale"))||
               !rollout.Report(id,new(version,"completed","fixture"))||
               !new Releases(data).Views().SequenceEqual(rollout.Views()))
                throw new InvalidOperationException("Rollout transition or persistence failed");
            if(!RepairAdmission(version,true,true,version,version,false)||
               RepairAdmission(version,false,true,version,version,false)||
               !RepairAdmission(version,false,false,null,version,true)||
               RepairAdmission(version,true,false,null,version,true)||
               RepairAdmission(version,false,false,version,null,true)||
               RepairAdmission(version,false,false,"0.1.0",version,true))
                throw new Exception("Offline repair admission");
            var repair=rollout.AssignRepair(id,version);
            if(repair.RepairExpires==null||!RepairExpired(repair,repair.RepairExpires.Value)||
               RepairExpired(repair with{State="applying"},repair.RepairExpires.Value)||RepairExpired(repair,repair.Updated))
                throw new Exception("Repair expiration policy");
            if(repair.RepairId==null||rollout.Report(id,new(version,"completed","premature",repair.RepairId))||rollout.Report(id,new(version,"completed","stale"))||
               rollout.Report(id,new(version,"completed","wrong",Guid.NewGuid().ToString("N")))||
               !rollout.Report(id,new(version,"downloading","repair",repair.RepairId))||
               !rollout.Report(id,new(version,"applying","repair",repair.RepairId))||rollout.Cancel(id)||
               !rollout.Report(id,new(version,"rolled-back","originals restored",repair.RepairId)))
                throw new Exception("Repair assignment correlation failed");
            // Retry only terminal ordinary attempts with explicit identity; stale and legacy reports cannot settle a new attempt.
            rollout.Assign(version,[other]);
            var attempt=rollout.Target(other)!;
            if(attempt.AttemptId==null||!rollout.Report(other,new(version,"downloading","fixture",AttemptId:attempt.AttemptId,Milestone:"received"))||
               !rollout.Report(other,new(version,"waiting","fixture",AttemptId:attempt.AttemptId,Milestone:"verified"))||
               !rollout.Report(other,new(version,"downloading","fixture",AttemptId:attempt.AttemptId,Milestone:"received"))||
               rollout.Target(other)?.Milestone!="verified"||
               rollout.Report(other,new(version,"applying","fixture",AttemptId:attempt.AttemptId,Milestone:"started"))||
               !rollout.Report(other,new(version,"failed","fixture",AttemptId:attempt.AttemptId,Milestone:"verified")))throw new Exception("Rollout milestone correlation");
            var terminal=rollout.Target(other)!;
            var retry=new ReleaseRetryItem(other,version,"failed",terminal.Updated,terminal.AttemptId!);
            if(rollout.Retry([retry with{Updated=retry.Updated.AddSeconds(-1)}])||
               rollout.Retry([retry,retry])||!rollout.Retry([retry])||rollout.Retry([retry]))throw new Exception("Failed attempt retry identity");
            var fresh=rollout.Target(other)!;
            if(!fresh.RequireAttempt||fresh.AttemptId==terminal.AttemptId||fresh.Milestone!=null||fresh.State!="queued"||
               rollout.Report(other,new(version,"completed","premature",AttemptId:fresh.AttemptId,Milestone:"started"))||
               rollout.Report(other,new(version,"completed","stale",AttemptId:terminal.AttemptId))||
               rollout.Report(other,new(version,"downloading","legacy"))||
               !rollout.Report(other,new(version,"downloading","fixture",AttemptId:fresh.AttemptId,Milestone:"received"))||
               !rollout.Report(other,new(version,"completed","fixture",AttemptId:fresh.AttemptId,Milestone:"started"))||
               new Releases(data).Target(other)!=rollout.Target(other))throw new Exception("Attempt replay or persisted stage mismatch");
            // New capability: only a correlated report after applying, never a
            // pre-write failure, old report, repair or replay can become verified.
            var https=Guid.NewGuid().ToString("N");rollout.Assign(version,[https]);
            var exact=rollout.Target(https)!;
            var marked=new ReleaseReport(version,"rolled-back","fixture",AttemptId:exact.AttemptId,Milestone:"verified",RollbackVerified:true);
            if(rollout.Report(https,marked)||rollout.Report(https,marked with{AttemptId=null})||
               !rollout.Report(https,new(version,"applying","fixture",AttemptId:exact.AttemptId,Milestone:"verified"))||
               rollout.Report(https,marked with{AttemptId=Guid.NewGuid().ToString("N")})||
               !rollout.Report(https,marked)||!rollout.Report(https,marked)||rollout.Target(https)?.RollbackVerified!=true||
               new Releases(data).Target(https)?.RollbackVerified!=true)
                throw new Exception("Verified rollback correlation");
            var rolled=rollout.Target(https)!;
            if(!rollout.Retry([new(https,version,"rolled-back",rolled.Updated,rolled.AttemptId!)])||
               rollout.Target(https)?.RollbackVerified!=false||rollout.Report(https,marked))
                throw new Exception("Verified rollback retry replay");
            var newer=rollout.Target(https)!;
            if(!rollout.Report(https,new(version,"applying","fixture",AttemptId:newer.AttemptId,Milestone:"verified"))||
               !rollout.Report(https,new(version,"rolled-back","old unverified report",AttemptId:newer.AttemptId))||
               rollout.Report(https,marked with{AttemptId=newer.AttemptId})||rollout.Target(https)?.RollbackVerified!=false)
                throw new Exception("Unmarked rollback promoted by replay");
            // A signed synthetic archive: no real program is executed.
            var bundle=Path.Combine(folder,"bundle.zip");File.Delete(bundle);
            var agentBytes=new byte[]{1,2,3};var serviceBytes=new byte[]{4,5,6};
            using(var zip=ZipFile.Open(bundle,ZipArchiveMode.Create)){
                using(var entry=zip.CreateEntry("agent/F5.Agent.exe").Open())entry.Write(agentBytes);
                using(var entry=zip.CreateEntry("service/F5.Service.exe").Open())entry.Write(serviceBytes);
            }
            using var signer=RSA.Create(3072);
            var key=signer.ToXmlString(false);var archiveBytes=File.ReadAllBytes(bundle);
            var signed=JsonSerializer.SerializeToUtf8Bytes(new SignedReferenceManifest(1,version,"win-x64",archiveBytes.Length,Convert.ToHexString(SHA256.HashData(archiveBytes)),["agent","service"]),json);
            File.WriteAllBytes(Path.Combine(folder,"manifest.json"),signed);
            File.WriteAllBytes(Path.Combine(folder,"manifest.sig"),signer.SignData(signed,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1));
            var reference=rollout.ReadExecutableReference(version,key);
            if(reference==null||reference.AgentSha256!=Convert.ToHexString(SHA256.HashData(agentBytes))||
               reference.ServiceSha256!=Convert.ToHexString(SHA256.HashData(serviceBytes))||
               CompareExecutable(reference.AgentSha256,reference.AgentSha256)!="match"||
               CompareExecutable(reference.AgentSha256,reference.ServiceSha256)!="mismatch"||
               CompareExecutable(reference.AgentSha256,null)!="unknown"||CompareExecutable("missing",null)!="missing")
                throw new Exception("Signed executable reference failed");
            var updater=new UpdaterReference(1,"f5-updater-exe-reference",version,"win-x64",Convert.ToHexString(SHA256.HashData(new byte[]{7,8,9})));
            var updaterManifest=JsonSerializer.SerializeToUtf8Bytes(updater,json);
            File.WriteAllBytes(Path.Combine(folder,"updater-reference.json"),updaterManifest);
            var updaterSig=signer.SignData(updaterManifest,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            File.WriteAllBytes(Path.Combine(folder,"updater-reference.sig"),updaterSig);
            if(rollout.ReadUpdaterReference(version,key)!=updater||rollout.ReadUpdaterReference(version,null)!=null)throw new Exception("Updater reference verification failed");
            updaterSig[0]^=1;File.WriteAllBytes(Path.Combine(folder,"updater-reference.sig"),updaterSig);
            if(rollout.ReadUpdaterReference(version,key)!=null)throw new Exception("Tampered updater reference accepted");
            archiveBytes[0]^=1;File.WriteAllBytes(bundle,archiveBytes);
            if(rollout.ReadExecutableReference(version,key)!=null)throw new Exception("Tampered archive accepted");
            Console.WriteLine("PASS: rollout write failure isolation and durable state transitions; signed executable reference");
        }finally{Directory.Delete(data,true);}
    }
}
