using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

// Локальные самотесты восстановления и целостности; не запускают реальную службу.
sealed partial class Updater {
    sealed class DownloadFixture(params HttpResponseMessage[] responses):HttpMessageHandler {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>
            Task.FromResult(responses[Calls++]);
    }
    // A real local rollback remains a terminal outcome in the explicitly permitted
    // loopback HTTP lab, but it must never be submitted as countable HTTPS evidence.
    static void RollbackTransportSelfTest(){
        var marked=new Report(ReleaseVersion.Current,"rolled-back","Previous bytes restored",AttemptId:Guid.NewGuid().ToString("N"),Milestone:"verified",RollbackVerified:true);
        var labOrigin=new Uri("http://127.0.0.1:5275");
        var httpsOrigin=new Uri("https://127.0.0.1:5275");
        if(VerifiedRollbackChannel(labOrigin,true)||VerifiedRollbackChannel(httpsOrigin,true)||
           !VerifiedRollbackChannel(httpsOrigin,false)||
           ReportForTransport(marked,false)!=(marked with{RollbackVerified=false})||
           ReportForTransport(marked,true)!=marked||
           ReportForTransport(marked with{RollbackVerified=false},true).RollbackVerified||
           !marked.RollbackVerified)
            throw new Exception("Rollback transport must preserve correlated terminal outcome and only count HTTPS evidence");
    }
    static void WaitingSelfTest(){
        var folder=Directory.CreateTempSubdirectory("f5-wait-test-");
        try{
            string? Observe()=>AutomationWait(false,folder.FullName);
            foreach(var name in new[]{"ready.json","private.reply.json","private.request.json.expired","private.studio.claim"})
                File.WriteAllText(Path.Combine(folder.FullName,name),"");
            if(Observe()!=null||RepairWait(0)!=null)throw new Exception("Unexpected rollout blocker");
            var details=new HashSet<string>();
            void Expect(string? detail,string text){
                if(detail==null||!detail.Contains(text)||detail.Length>1000||detail.Contains("private")||
                    detail.Contains(folder.Name)||!details.Add(detail))
                    throw new Exception("Missing, duplicate or unsafe rollout waiting detail");
                var report=new Report("1.1.34","waiting",detail);
                if(JsonSerializer.Deserialize<Report>(JsonSerializer.Serialize(report,Package.Json),Package.Json)!=report)
                    throw new Exception("Waiting reason was lost in the release report");
            }
            Expect(BeforeDownloadWait(true),"На сервере");
            Expect(RepairWait(4),"пользовательский сеанс");
            Expect(RepairWait(5),"WTS");
            Expect(UnverifiedAgentTask,"F5DeviceOpsAgent");
            Expect(AutomationWait(true,folder.FullName),"F5.Automation");
            foreach(var (name,text) in new[]{("private.request.json","приёма"),("private.claimed.json","принял"),("studio.claim","Studio")}){
                var path=Path.Combine(folder.FullName,name);
                File.WriteAllText(path,"");
                Expect(Observe(),text);
                if(!File.Exists(path))throw new Exception("A waiting check consumed a marker");
                File.Delete(path);
                if(Observe()!=null)throw new Exception("Stale automation blocker");
            }
            Expect(AgentTimeout(1,true,false,false),"вне каталога");
            Expect(AgentTimeout(2,false,false,false),"несколько экземпляров");
            Expect(AgentTimeout(1,false,true,false),"консольного сеанса");
            Expect(AgentTimeout(1,false,false,true),"игровой процесс");
            Expect(AgentTimeout(1,false,false,false),"блокировку");
            Expect(AgentTimeout(0,false,false,false),"не удалось");
        }finally{folder.Delete(true);}
    }
    internal static async Task DownloadSelfTest(){
        WaitingSelfTest();
        await AgentResumeSelfTest();
        var requested=new Target("1.1.4","queued",false);
        var current=requested with{State="downloading"};
        if(!StillAssigned(requested,current)||StillAssigned(requested,requested)||
           StillAssigned(requested,current with{Version="1.1.2"})||
           StillAssigned(requested,current with{RepairId=Guid.NewGuid().ToString("N")})||
           StillAssigned(requested,current with{AttemptId=Guid.NewGuid().ToString("N")}))
            throw new Exception("Stale deployment assignment");
        var dir=Directory.CreateTempSubdirectory("f5-fetch-");
        try{
            var path=Path.Combine(dir.FullName,"bundle");
            var shortBody=new ByteArrayContent([1]);
            shortBody.Headers.ContentLength=3;
            var handler=new DownloadFixture(new(HttpStatusCode.OK){Content=shortBody},
                new(HttpStatusCode.OK){Content=new ByteArrayContent([2,3,4])},
                new(HttpStatusCode.Forbidden),new(HttpStatusCode.OK){Content=new ByteArrayContent([1,2,3,4])});
            using var http=new HttpClient(handler){BaseAddress=new Uri("https://fixture.invalid/")};
            Task<bool> Fetch()=>ReleaseDownload.Fetch(http,"bundle",path,3,CancellationToken.None);
            if(!await Fetch()||!File.ReadAllBytes(path).SequenceEqual(new byte[]{2,3,4})||handler.Calls!=2)
                throw new Exception("Truncated release download");
            File.Delete(path);
            try{await Fetch();throw new Exception("Denied release accepted");}
            catch(HttpRequestException e) when(e.StatusCode==HttpStatusCode.Forbidden){}
            try{await Fetch();throw new Exception("Oversized release accepted");}
            catch(InvalidDataException){}
            if(handler.Calls!=4||dir.EnumerateFiles().Any())throw new Exception("Unexpected retry or partial release");
        }finally{dir.Delete(true);}
        Console.WriteLine("PASS: release retry, size, access and assignment checks");
    }
    internal static void RecoverySelfTest(){
        RollbackTransportSelfTest();
        SessionEvidenceSelfTest();
        var root=Path.Combine(Path.GetTempPath(),"f5-updater-recovery-"+Guid.NewGuid().ToString("N"));
        const string previous="1.1.4",target="1.1.5";
        var parts=new[]{("service",Path.Combine(root,"live-service")),("agent",Path.Combine(root,"live-agent"))};
        var backup=Path.Combine(root,"backup");var settings=Path.Combine(root,"settings.json");
        void Fixture(string path,string version){Directory.CreateDirectory(path);File.WriteAllText(Path.Combine(path,"version.fixture"),version);}
        void Verify(string path,string part,string version){if(!Directory.Exists(path)||!File.Exists(Path.Combine(path,"version.fixture"))||File.ReadAllText(Path.Combine(path,"version.fixture"))!=version)throw new InvalidDataException("Missing original "+part);}
        try{
            Directory.CreateDirectory(root);File.WriteAllText(settings,"unchanged");
            // Interrupted after moving only the service's original into backup.
            Fixture(Path.Combine(backup,"service"),previous);Fixture(parts[1].Item2,previous);
            RestoreComponents(parts,backup,previous,Verify);
            // Interrupted after replacing both components; recovery must be repeatable.
            foreach(var p in parts){Directory.Move(p.Item2,Path.Combine(backup,p.Item1));Fixture(p.Item2,target);}
            RestoreComponents(parts,backup,previous,Verify);RestoreComponents(parts,backup,previous,Verify);
            // One invalid backup must block the whole operation before any live deletion.
            Directory.Move(parts[0].Item2,Path.Combine(backup,"service"));Fixture(parts[0].Item2,target);
            File.WriteAllText(Path.Combine(parts[1].Item2,"version.fixture"),target);
            bool rejected=false;try{RestoreComponents(parts,backup,previous,Verify);}catch(InvalidDataException){rejected=true;}
            if(!rejected||File.ReadAllText(Path.Combine(parts[0].Item2,"version.fixture"))!=target||!Directory.Exists(Path.Combine(backup,"service"))||File.ReadAllText(settings)!="unchanged")throw new Exception("Recovery preflight or configuration isolation failed");
            // Metadata/version checks alone cannot detect corruption in another original file.
            var integrity=Path.Combine(root,"integrity");var intactParts=new[]{("service",Path.Combine(integrity,"live-service")),("agent",Path.Combine(integrity,"live-agent"))};
            var intactBackup=Path.Combine(integrity,"backup");Directory.CreateDirectory(intactBackup);
            foreach(var p in intactParts){Fixture(p.Item2,previous);File.WriteAllText(Path.Combine(p.Item2,"payload.bin"),"original");}
            var originals=intactParts.Select(p=>Fingerprint(p.Item2,p.Item1)).ToArray();
            foreach(var p in intactParts){Directory.Move(p.Item2,Path.Combine(intactBackup,p.Item1));Fixture(p.Item2,target);}
            var corrupt=Path.Combine(intactBackup,"agent","payload.bin");File.WriteAllText(corrupt,"modified");
            rejected=false;try{RestoreComponents(intactParts,intactBackup,previous,Verify,originals);}catch(InvalidDataException){rejected=true;}
            if(!rejected||File.ReadAllText(Path.Combine(intactParts[0].Item2,"version.fixture"))!=target||
                !Directory.Exists(Path.Combine(intactBackup,"service")))throw new Exception("Corrupt original permitted live replacement");
            File.WriteAllText(corrupt,"original");RestoreComponents(intactParts,intactBackup,previous,Verify,originals);
            RestoreComponents(intactParts,intactBackup,previous,Verify,originals);
            // A pause marker can be removed between a local rollback and its server
            // heartbeat confirmation. The original executable fingerprint must stay valid.
            var agentPath=intactParts[1].Item2;
            var pause=Path.Combine(agentPath,UpdatePause.FileName);
            File.WriteAllText(pause,"synthetic pause");
            var legacy=Fingerprint(agentPath,"agent",true);
            RequireFingerprint(agentPath,"agent",[legacy]);
            if(Fingerprint(agentPath,"agent")!=originals[1])throw new Exception("Transient pause changed component fingerprint");
            File.Delete(pause);
            RequireFingerprint(agentPath,"agent",originals);
            var nested=Path.Combine(agentPath,"nested");Directory.CreateDirectory(nested);
            File.WriteAllText(Path.Combine(nested,UpdatePause.FileName),"nested file");
            rejected=false;try{RequireFingerprint(agentPath,"agent",originals);}catch(InvalidDataException){rejected=true;}
            if(!rejected)throw new Exception("Nested pause-named file escaped verification");
            Directory.Delete(nested,true);
            var tx=Path.Combine(root,"transaction.json");Save(tx,new Transaction(target,previous,true,originals));
            var repairId=Guid.NewGuid().ToString("N");
            ValidateTransaction(new Transaction(previous,previous,Originals:originals,RepairId:repairId));
            rejected=false;try{ValidateTransaction(new Transaction(previous,previous,Originals:originals));}catch(IOException){rejected=true;}
            if(!rejected)throw new Exception("Unapproved same-version transaction accepted");
            var persisted=Package.Read<Transaction>(tx);ValidateTransaction(persisted);
            if(!persisted.Restored||persisted.Originals==null||!persisted.Originals.SequenceEqual(originals))throw new Exception("Recovery phase or integrity metadata lost");
            Atomic(tx,JsonSerializer.Serialize(new{version=target,previous},Package.Json));if(Package.Read<Transaction>(tx).Restored)throw new Exception("Legacy transaction incorrectly restored");
            // The staged replacement must match its fingerprint before commit.
            var expected=intactParts.Select(p=>Fingerprint(p.Item2,p.Item1)).ToArray();
            RequireReplacement(intactParts,previous,expected,Verify);
            File.WriteAllText(Path.Combine(intactParts[0].Item2,"payload.bin"),"changed after swap");
            rejected=false;try{RequireReplacement(intactParts,previous,expected,Verify);}catch(InvalidDataException){rejected=true;}
            if(!rejected)throw new Exception("Changed replacement accepted");
            File.WriteAllText(Path.Combine(intactParts[0].Item2,"payload.bin"),"original");
            // Ordinary upgrades must also journal the replacement hashes. An unknown
            // live replacement blocks the entire rollback before either directory is moved.
            var upgradeRoot=Path.Combine(root,"verified-upgrade");Directory.CreateDirectory(upgradeRoot);
            var upgradeParts=new[]{("service",Path.Combine(upgradeRoot,"service")),("agent",Path.Combine(upgradeRoot,"agent"))};
            var upgradeBackup=Path.Combine(upgradeRoot,"backup");Directory.CreateDirectory(upgradeBackup);
            foreach(var p in upgradeParts)Fixture(p.Item2,previous);
            var upgradeOriginals=upgradeParts.Select(p=>Fingerprint(p.Item2,p.Item1)).ToArray();
            foreach(var p in upgradeParts){Directory.Move(p.Item2,Path.Combine(upgradeBackup,p.Item1));Fixture(p.Item2,target);}
            var upgradeReplacements=upgradeParts.Select(p=>Fingerprint(p.Item2,p.Item1)).ToArray();
            var upgradeTx=new Transaction(target,previous,Originals:upgradeOriginals,Replacements:upgradeReplacements);
            var realAttempt=upgradeTx with{AttemptId=Guid.NewGuid().ToString("N"),AppliedWrites=true};
            if(!VerifiedRollback(realAttempt,true)||VerifiedRollback(realAttempt,false)||
               VerifiedRollback(realAttempt with{AppliedWrites=false},true)||VerifiedRollback(realAttempt with{AttemptId=null},true)||
               VerifiedRollback(realAttempt with{OriginalServiceRunning=false},true)||VerifiedRollback(realAttempt with{RepairId=Guid.NewGuid().ToString("N")},true))
                throw new Exception("Verified rollback must require real component write, restored Service and exact non-repair attempt");
            ValidateTransaction(upgradeTx);
            Save(tx,upgradeTx);ValidateTransaction(Package.Read<Transaction>(tx));
            if(!Package.Read<Transaction>(tx).Replacements!.SequenceEqual(upgradeReplacements))
                throw new Exception("Upgrade replacement fingerprints not persisted");
            rejected=false;try{ValidateTransaction(upgradeTx with{Originals=null});}catch(InvalidDataException){rejected=true;}
            if(!rejected)throw new Exception("Replacement fingerprints accepted without originals");
            var unexpected=Path.Combine(upgradeParts[1].Item2,"unexpected.bin");File.WriteAllText(unexpected,"unknown");
            rejected=false;try{RestoreComponents(upgradeParts,upgradeBackup,previous,Verify,upgradeOriginals,upgradeReplacements,strictUpgrade:true);}catch(InvalidDataException){rejected=true;}
            if(!rejected||!File.Exists(unexpected)||!Directory.Exists(Path.Combine(upgradeBackup,"service"))||
                Directory.Exists(Path.Combine(upgradeBackup,"replacement-service")))
                throw new Exception("Ordinary rollback touched unknown live contents");
            File.Delete(unexpected);
            // Simulate interruption after the first verified replacement was moved aside.
            Directory.Move(upgradeParts[0].Item2,Path.Combine(upgradeBackup,"replacement-service"));
            RestoreComponents(upgradeParts,upgradeBackup,previous,Verify,upgradeOriginals,upgradeReplacements,strictUpgrade:true);
            RestoreComponents(upgradeParts,upgradeBackup,previous,Verify,upgradeOriginals,upgradeReplacements,strictUpgrade:true);
            foreach(var p in upgradeParts){
                RequireFingerprint(p.Item2,p.Item1,upgradeOriginals);
                RequireFingerprint(Path.Combine(upgradeBackup,"replacement-"+p.Item1),p.Item1,upgradeReplacements);
            }
            // Incomplete or absent Agent may be repaired, but rollback must preserve
            // the exact original state and never remove an unrecognized replacement.
            var missingRoot=Path.Combine(root,"missing-agent");Directory.CreateDirectory(missingRoot);
            var missingParts=new[]{("service",Path.Combine(missingRoot,"service")),("agent",Path.Combine(missingRoot,"agent"))};
            var missingBackup=Path.Combine(missingRoot,"backup");Directory.CreateDirectory(missingBackup);
            Fixture(missingParts[0].Item2,previous);
            var missingOriginals=missingParts.Select(p=>RepairOriginal(p.Item2,p.Item1)).ToArray();
            Directory.CreateDirectory(missingParts[1].Item2);
            var empty=RepairOriginal(missingParts[1].Item2,"agent");
            if(empty.Absent||empty.Files!=0)throw new Exception("Empty and absent originals conflated");
            Directory.Delete(missingParts[1].Item2);
            Fixture(missingParts[1].Item2,previous);
            var replacement=missingParts.Select(p=>Fingerprint(p.Item2,p.Item1)).ToArray();
            var missingTx=new Transaction(previous,previous,Originals:missingOriginals,RepairId:repairId,Replacements:replacement);
            ValidateTransaction(missingTx);
            Directory.Move(missingParts[0].Item2,Path.Combine(missingBackup,"service"));Fixture(missingParts[0].Item2,previous);
            File.WriteAllText(Path.Combine(missingParts[1].Item2,"unknown.bin"),"unrecognized");
            rejected=false;try{RestoreComponents(missingParts,missingBackup,previous,Verify,missingOriginals,replacement);}catch(InvalidDataException){rejected=true;}
            if(!rejected||!Directory.Exists(Path.Combine(missingBackup,"service")))throw new Exception("Unexpected replacement permitted rollback");
            File.Delete(Path.Combine(missingParts[1].Item2,"unknown.bin"));
            RestoreComponents(missingParts,missingBackup,previous,Verify,missingOriginals,replacement);
            RestoreComponents(missingParts,missingBackup,previous,Verify,missingOriginals,replacement);
            if(!PathAbsent(missingParts[1].Item2))throw new Exception("Absent original not restored");
            DeleteTree(missingBackup);Directory.CreateDirectory(missingBackup);
            Directory.CreateDirectory(missingParts[1].Item2);
            var emptyOriginals=missingParts.Select(p=>RepairOriginal(p.Item2,p.Item1)).ToArray();
            Directory.Move(missingParts[1].Item2,Path.Combine(missingBackup,"agent"));Fixture(missingParts[1].Item2,previous);
            RestoreComponents(missingParts,missingBackup,previous,Verify,emptyOriginals,replacement);
            if(RepairOriginal(missingParts[1].Item2,"agent")!=empty)throw new Exception("Empty original not restored");
            var serviceMissingRoot=Path.Combine(root,"missing-service");Directory.CreateDirectory(serviceMissingRoot);
            var serviceMissingParts=new[]{("service",Path.Combine(serviceMissingRoot,"service")),("agent",Path.Combine(serviceMissingRoot,"agent"))};
            var serviceMissingBackup=Path.Combine(serviceMissingRoot,"backup");Directory.CreateDirectory(serviceMissingBackup);
            Fixture(serviceMissingParts[1].Item2,previous);
            var serviceMissingOriginals=serviceMissingParts.Select(p=>RepairOriginal(p.Item2,p.Item1)).ToArray();
            Fixture(serviceMissingParts[0].Item2,previous);
            var serviceReplacement=serviceMissingParts.Select(p=>Fingerprint(p.Item2,p.Item1)).ToArray();
            var serviceTx=new Transaction(previous,previous,Originals:serviceMissingOriginals,RepairId:repairId,Replacements:serviceReplacement,OriginalServiceRunning:false);
            ValidateTransaction(serviceTx);
            if(!NeedsRestoreMoves(serviceMissingParts,serviceMissingBackup,serviceTx))
                throw new Exception("Rollback ignored new service without backup");
            rejected=false;try{ValidateTransaction(serviceTx with{OriginalServiceRunning=null});}catch(InvalidDataException){rejected=true;}
            if(!rejected)throw new Exception("Missing service allowed without original SCM state");
            RestoreComponents(serviceMissingParts,serviceMissingBackup,previous,Verify,serviceMissingOriginals,serviceReplacement,true);
            if(NeedsRestoreMoves(serviceMissingParts,serviceMissingBackup,serviceTx))
                throw new Exception("Restored originals still require file replacement");
            RestoreComponents(serviceMissingParts,serviceMissingBackup,previous,Verify,serviceMissingOriginals,serviceReplacement,true);
            if(!PathAbsent(serviceMissingParts[0].Item2)||!Directory.Exists(Path.Combine(serviceMissingBackup,"replacement-service")))
                throw new Exception("Absent service rollback or quarantine failed");
            var marker=Path.Combine(root,"health.json");var now=DateTimeOffset.UtcNow;
            Save(marker,new{version=previous,utc=now});if(!HealthMarker(previous,now,marker)||HealthMarker(target,now,marker))throw new Exception("Health marker version");
            Save(marker,new{version=previous,utc=now.AddSeconds(-1)});
            if(HealthMarker(previous,now,marker,now))throw new Exception("Pre-start heartbeat accepted");
            Save(marker,new{version=previous,utc=now});
            if(!HealthMarker(previous,now,marker,now))throw new Exception("Fresh heartbeat rejected");
            Save(marker,new{version=previous,utc=now.AddMinutes(2)});if(HealthMarker(previous,now,marker))throw new Exception("Future health marker accepted");
            Save(marker,new{version=previous});if(HealthMarker(previous,now,marker))throw new Exception("Incomplete health marker accepted");
            File.WriteAllText(marker,new string('x',8193));if(HealthMarker(previous,now,marker))throw new Exception("Oversized health marker accepted");
            var metadata=Path.Combine(root,"target.json");
            Atomic(metadata,"{\"version\":\""+target+"\",\"state\":\"queued\",\"busy\":false}");
            if(Package.ReadTarget(metadata)!=new Target(target,"queued",false))throw new Exception("Valid target rejected");
            var correlated=new Target(target,"queued",false,AttemptId:Guid.NewGuid().ToString("N"));
            Save(metadata,correlated);
            if(Package.ReadTarget(metadata)!=correlated)throw new Exception("Correlated target not retained");
            Save(metadata,correlated with{AttemptId="invalid"});bool badAttempt=false;
            try{Package.ReadTarget(metadata);}catch(InvalidDataException){badAttempt=true;}
            if(!badAttempt)throw new Exception("Invalid update attempt accepted");
            var interrupted=new Target(target,"applying",true,ApplyingSince:now.AddHours(-2));
            Save(metadata,interrupted);
            if(Package.ReadTarget(metadata)!=interrupted||!CanCheckInterrupted(interrupted,previous)||
               CanCheckInterrupted(interrupted,target)||CanCheckInterrupted(interrupted with{ApplyingSince=null},previous)||
               CanCheckInterrupted(interrupted with{RepairId=Guid.NewGuid().ToString("N")},previous)||
               CanCheckInterrupted(interrupted with{State="waiting"},previous))
                throw new Exception("Interrupted rollout generation or repair gate");
            var idleRoot=Path.Combine(root,"idle-station");var idleAgent=Path.Combine(root,"idle-agent");
            Directory.CreateDirectory(Path.Combine(idleRoot,"updater","self-stage"));Directory.CreateDirectory(idleAgent);
            foreach(var path in new[]{"updater/transaction.json","updater/result.json","updater/self-repair.json",
                       "updater/self-stage/pending","migration.json",ManagedInstallChannel.PendingFile}){
                var markerPath=Path.Combine(idleRoot,path);
                File.WriteAllText(markerPath,"pending");
                if(JournalsClear(idleRoot,idleAgent))throw new Exception("Pending maintenance accepted as idle");
                File.Delete(markerPath);
            }
            if(!JournalsClear(idleRoot,idleAgent))throw new Exception("Empty transaction directory rejected");
            File.WriteAllText(Path.Combine(idleAgent,UpdatePause.FileName),"paused");
            if(JournalsClear(idleRoot,idleAgent))throw new Exception("Paused agent accepted as idle");
            foreach(var bad in new[]{
                JsonSerializer.Serialize(interrupted with{State="queued"},Package.Json),
                JsonSerializer.Serialize(interrupted with{RepairId=Guid.NewGuid().ToString("N")},Package.Json),
                JsonSerializer.Serialize(interrupted with{ApplyingSince=DateTimeOffset.UnixEpoch},Package.Json),
                "{\"version\":\""+target+"\",\"state\":\"queued\"}",
                "{\"version\":\""+target+"\",\"state\":\"completed\",\"busy\":false}",
                "{\"version\":\""+target+"\",\"state\":\"queued\",\"busy\":false,\"Busy\":true}",
                "{\"version\":\""+target+"\",\"state\":\"queued\",\"busy\":\"false\"}",
                new string('x',8193)
            }){
                Atomic(metadata,bad);bool invalid=false;
                try{Package.ReadTarget(metadata);}catch(Exception e) when(e is InvalidDataException or JsonException){invalid=true;}
                if(!invalid)throw new Exception("Invalid target accepted");
            }
            Save(metadata,new Report(target,"completed","fixture"));
            if(Package.ReadTerminalReport(metadata).State!="completed")throw new Exception("Valid pending report rejected");
            var terminal=new Report(target,"completed","fixture",AttemptId:correlated.AttemptId,Milestone:"started");
            Save(metadata,terminal);
            if(Package.ReadTerminalReport(metadata)!=terminal)throw new Exception("Terminal attempt evidence not retained");
            Save(metadata,terminal with{State="failed"});rejected=false;
            try{Package.ReadTerminalReport(metadata);}catch(InvalidDataException){rejected=true;}
            if(!rejected)throw new Exception("Contradictory terminal milestone accepted");
            Save(metadata,new Report(target,"applying","fixture"));
            rejected=false;try{Package.ReadTerminalReport(metadata);}catch(InvalidDataException){rejected=true;}
            if(!rejected)throw new Exception("Nonterminal pending report accepted");
            Atomic(metadata,new string('x',65537));
            rejected=false;try{Package.Read<Report>(metadata);}catch(InvalidDataException){rejected=true;}
            if(!rejected)throw new Exception("Oversized metadata accepted");
            var destination=Path.Combine(root,"atomic-marker");Atomic(destination,"old");
            var unrelated=destination+".tmp";File.WriteAllText(unrelated,"unrelated");
            Atomic(destination,"new");
            if(File.ReadAllText(destination)!="new"||File.ReadAllText(unrelated)!="unrelated")
                throw new Exception("Atomic marker reused another temporary file");
            var blocked=Path.Combine(root,"blocked-marker");Directory.CreateDirectory(blocked);
            rejected=false;try{Atomic(blocked,"new");}catch(Exception e) when(e is IOException or UnauthorizedAccessException){rejected=true;}
            if(!rejected||!Directory.Exists(blocked)||Directory.GetFiles(root,"blocked-marker.*.tmp").Length!=0)
                throw new Exception("Atomic marker failure or cleanup regression");
            Console.WriteLine("PASS: interrupted swaps, durable rollback, bounded metadata, strict target and marker writes");
        }finally{DeleteTree(root);}
    }
}
