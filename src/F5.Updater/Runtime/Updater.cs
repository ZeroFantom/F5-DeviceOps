using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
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

/// <summary>Оркестратор обновления: локальное восстановление, получение релиза и замена компонентов.</summary>
sealed partial class Updater {
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Service");
    static readonly string Agent=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent");
    static readonly string Up=Path.Combine(Root,"updater"), Stage=Path.Combine(Up,"stage"), Backup=Path.Combine(Up,"backup"), Tx=Path.Combine(Up,"transaction.json"), Current=Path.Combine(Up,"version.txt"), Result=Path.Combine(Up,"result.json");
    static readonly (string Name,string Live)[] Parts=[("service",Path.Combine(Root,"bin")),("agent",Agent)];
    static bool StillAssigned(Target requested,Target current)=>
        current.State=="downloading"&&current.Version==requested.Version&&current.RepairId==requested.RepairId&&current.AttemptId==requested.AttemptId;

    // The local journal describes an actual restored transaction. Only the authenticated
    // HTTPS production channel can transport that extra proof to the failure ledger.
    // Explicit loopback lab mode still reports the ordinary terminal outcome.
    static bool VerifiedRollbackChannel(Uri origin,bool insecureLab)=>origin.Scheme==Uri.UriSchemeHttps&&!insecureLab;
    static Report ReportForTransport(Report report,bool verifiedChannel)=>
        report.RollbackVerified&&!verifiedChannel?report with{RollbackVerified=false}:report;

    internal async Task Run(){CheckTree(Root);CheckTree(Agent);using var run=Lock(Path.Combine(Up,"run.lock"));
        if(File.Exists(Path.Combine(Root,"migration.json"))||File.Exists(Path.Combine(Up,"self-repair.json")))return;
        // Recovery is local and must not depend on network availability.
        if(File.Exists(Tx)){
            var t=Package.Read<Transaction>(Tx);ValidateTransaction(t);
            if(!t.Restored&&await PauseAgent() is {} blocked){Console.Error.WriteLine(blocked);return;}
            await ConfirmRollback(t,"Recovered previous binaries");
        }
        if(HandoffBlocksRollout())return;
        if(File.Exists(ResumePath)||File.Exists(PausePath))await ResumeAgent();
        var cfg=Package.Read<Config>(Path.Combine(Root,"settings.json"));if(!Uri.TryCreate(cfg.Server,UriKind.Absolute,out var uri)||uri.Scheme is not ("https" or "http")||(uri.Scheme!="https"&&!(uri.IsLoopback&&cfg.AllowInsecureLab))||uri.AbsolutePath!="/"||uri.UserInfo.Length!=0||uri.Query.Length!=0||uri.Fragment.Length!=0||!Guid.TryParseExact(cfg.Id,"N",out _)||cfg.Token is not {Length:64}||!cfg.Token.All(Uri.IsHexDigit))throw new InvalidDataException("Invalid service settings");
        using var http=new HttpClient(LocalTls.Handler(uri,cfg.TlsPin)){BaseAddress=new Uri(uri.GetLeftPart(UriPartial.Authority)+"/api/v1/service/"+cfg.Id+"/release/"),Timeout=TimeSpan.FromMinutes(15)};http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",cfg.Token);http.DefaultRequestHeaders.Add("X-F5-Repair-Protocol","2");
        http.DefaultRequestHeaders.Add("X-F5-Rollout-Check","1");
        http.DefaultRequestHeaders.Add("X-F5-Update-Attempt","1");
        var verifiedRollbackChannel=VerifiedRollbackChannel(uri,cfg.AllowInsecureLab);
        if(verifiedRollbackChannel)http.DefaultRequestHeaders.Add("X-F5-Rollback-Verified","1");
        string? safetyAttempt=null;
        UpdatePersistenceDecision? permit=null;
        string? persistenceInterrupted=null;
        // An explicit ordinary declaration is required even for the optional SDK preparation.
        if(Environment.UserInteractive&&uri.Scheme=="https"&&!cfg.AllowInsecureLab&&
            (await ReleaseSafetyClient.Check(http,"updater",ReleaseVersion.Current,null)).Allowed){
            var sdk=await RgbSdkProvisioning.PrepareMachine(CancellationToken.None);
            Console.WriteLine(sdk.Summary);
        }
        async Task<bool> Fetch(string path,string file,long limit){
            ReleaseSafetyClient.Headers(http,safetyAttempt);
            var duration=TimeSpan.FromMinutes(15);
            var protectedTransfer=!path.StartsWith("..")&&permit?.EventCorroborated==true;
            if(protectedTransfer&&permit?.Until is {} until){
                duration=until-DateTimeOffset.UtcNow;
                if(duration<=TimeSpan.Zero){persistenceInterrupted="Истекло окно свежей сверки журнала UWF.";throw new OperationCanceledException(persistenceInterrupted);}
            }
            using var timeout=new CancellationTokenSource(duration);
            if(!protectedTransfer)return await ReleaseDownload.Fetch(http,path,file,limit,timeout.Token);
            // Separate authenticated client: never change headers of the active file transfer.
            using var observer=new HttpClient(LocalTls.Handler(uri,cfg.TlsPin)){BaseAddress=http.BaseAddress,Timeout=TimeSpan.FromSeconds(15)};
            observer.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",cfg.Token);
            using var stopped=new CancellationTokenSource();
            async Task Watch(){
                try{
                    while(!stopped.IsCancellationRequested){
                        await Task.Delay(TimeSpan.FromSeconds(15),stopped.Token);
                        var check=await ReleaseSafetyClient.Check(observer,"release",path.Split('/')[0],safetyAttempt,stopped.Token);
                        if(stopped.IsCancellationRequested)return;
                        if(!check.Allowed||!check.EventCorroborated){
                            persistenceInterrupted=check.Reason;timeout.Cancel();return;
                        }
                    }
                }catch(OperationCanceledException) when(stopped.IsCancellationRequested){}
            }
            var watching=Watch();
            try{return await ReleaseDownload.Fetch(http,path,file,limit,timeout.Token);}
            catch(OperationCanceledException) when(timeout.IsCancellationRequested){
                persistenceInterrupted??="Истекло ограниченное окно загрузки по свежей истории UWF.";throw;
            }finally{stopped.Cancel();await watching;}
        }
        async Task Send(Report r,bool terminal=false){ReleaseSafetyClient.Headers(http,r.AttemptId??r.RepairId);ComponentEventSpool.Add(Root,"updater","updater-"+r.State);using var response=await http.PostAsJsonAsync("report",ReportForTransport(r,verifiedRollbackChannel),Package.Json);if(terminal&&response.StatusCode==HttpStatusCode.Conflict)return;response.EnsureSuccessStatusCode();}
        async Task Flush(){if(!File.Exists(Result))return;await Send(Package.ReadTerminalReport(Result),true);File.Delete(Result);}
        await Flush();DeleteTree(Stage);Directory.CreateDirectory(Stage);var targetPath=Path.Combine(Stage,"target.json");if(!await Fetch("../release",targetPath,8192)){
            // Separate from the Agent/Service rollout. Old servers return 404.
            try{await StageSelfRelease(http);}catch(Exception e) when(e is IOException or HttpRequestException or InvalidDataException or UnauthorizedAccessException or CryptographicException or JsonException or OperationCanceledException){
                ComponentEventSpool.Add(Root,"updater","updater-self-package-not-staged");
                Console.Error.WriteLine("Self-update staging not confirmed: "+e.GetType().Name);
            }
            return;
        }var target=Package.ReadTarget(targetPath);var v=target.Version;safetyAttempt=target.AttemptId??target.RepairId;if(!Package.ValidVersion(v))throw new InvalidDataException("Invalid target version");var previous=Package.ReadText(Current,256).Trim();if(!Package.ValidVersion(previous))throw new InvalidDataException("Invalid installed version");
        // Never introduce new network waits during the transaction. Existing reports carry
        // evidence from the local boundaries already verified in this run.
        var milestone="received";
        async Task Finish(string state,string detail){Save(Result,new Report(v,state,detail.Length>1000?detail[..1000]:detail,target.RepairId,target.AttemptId,milestone));await Flush();}
        if(target.ApplyingSince!=null){
            // Only the first poll under run.lock reaches here, after journal recovery and Flush.
            if(!cfg.AllowInsecureLab&&uri.Scheme=="https"&&CanCheckInterrupted(target,previous))
                await CheckInterrupted(http,target,previous);
            return;
        }
        if(Version.Parse(v)<Version.Parse(previous)){await Finish("failed","Downgrades are not accepted");return;}var sameVersion=v==previous;var repair=target.RepairId!=null;if(repair&&!sameVersion){await Finish("failed","Repair requires the installed version");return;}if(target.State=="applying")throw new IOException("Interrupted rollout requires review");
        Task Wait(string detail)=>Send(new(v,"waiting",detail,target.RepairId,target.AttemptId,milestone));
        async Task<bool> PersistenceReady(){
            permit=await ReleaseSafetyClient.Check(http,"release",v,safetyAttempt);
            if(permit.Allowed)return true;
            await Wait(permit.Reason);return false;
        }
        if(!await PersistenceReady())return;
        if(repair&&RepairWait(SessionEvidenceExitCode()) is {} sessions){await Wait(sessions);return;}
        if((!sameVersion||repair)&&BeforeDownloadWait(target.Busy) is {} notReady){await Wait(notReady);return;}
        FileStream? gate=null;bool committed=false,pauseRequested=false;
        async Task ResumeOnce(){
            if(!pauseRequested)return;
            pauseRequested=false;
            await ResumeAgent();
        }
        try{
            await Send(new(v,"downloading","Downloading signed release",target.RepairId,target.AttemptId,milestone));var mp=Path.Combine(Stage,"manifest.json");var sp=Path.Combine(Stage,"manifest.sig");var zip=Path.Combine(Stage,"bundle.zip");if(!await Fetch(v+"/manifest.json",mp,16384))throw new IOException("Missing manifest");if(!await PersistenceReady())return;if(!await Fetch(v+"/manifest.sig",sp,1024))throw new IOException("Missing manifest");var m=Package.Verify(File.ReadAllBytes(mp),File.ReadAllBytes(sp),Package.ReadText(Path.Combine(Up,"release-public.xml"),16384),v);
            if(!await PersistenceReady())return;
            if(!await Fetch(v+"/bundle.zip",zip,m.Size)||new FileInfo(zip).Length!=m.Size)throw new IOException("Size mismatch");using(var f=File.OpenRead(zip))if(!Convert.ToHexString(SHA256.HashData(f)).Equals(m.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Hash mismatch");var files=Path.Combine(Stage,"files");Package.Extract(zip,files,v);milestone="verified";
            if(!await PersistenceReady())return;
            if(sameVersion&&!repair){
                // Verification only: never replace an installed version or pause a guest session.
                // Compare against the authenticated staging files, not a local version marker alone.
                foreach(var p in Parts){
                    Package.RequireComponent(p.Live,p.Name,previous);
                    if(!Package.CoreFilesMatch(p.Live,Path.Combine(files,p.Name),p.Name)){
                        await Finish("failed","Installed core files differ from signed release; manual repair review required");
                        DeleteTree(Stage);return;
                    }
                }
                if(!await Health(v))throw new IOException("Installed version heartbeat not confirmed");
                milestone="started";await Finish("completed","Already installed; signed core files and service heartbeat confirmed");
                DeleteTree(Stage);return;
            }
            // The assignment may have been withdrawn or changed during a long download.
            // Never pause the desktop for a stale target or report failure against its replacement.
            var latestPath=Path.Combine(Stage,"current-target.json");
            if(!await Fetch("../release",latestPath,8192))return;
            var latest=Package.ReadTarget(latestPath);
            if(!StillAssigned(target,latest))return;
            if(latest.Busy){await Wait("За время загрузки появилось задание F5. Дождитесь его завершения.");return;}
            if(repair&&RepairWait(SessionEvidenceExitCode()) is {} afterDownload){await Wait(afterDownload);return;}
            if(!await PersistenceReady())return;
            if(await PauseAgent(()=>pauseRequested=true) is {} reason){await Wait(reason);return;}
            try{gate=Lock(Path.Combine(Root,StationFiles.OperationLock));}
            catch(IOException){await Wait("Не удалось получить блокировку обслуживания Windows (operation.lock). Проверьте активные операции службы F5.");return;}
            if(InteractiveWait() is {} afterPause){await Wait(afterPause);return;}
            bool? originalServiceRunning=repair?RepairServiceRunning():null;
            if(!repair)foreach(var p in Parts)Package.RequireComponent(p.Live,p.Name,previous);
            var originals=Parts.Select(p=>repair?RepairOriginal(p.Live,p.Name):Fingerprint(p.Live,p.Name)).ToArray();
            var replacements=Parts.Select(p=>Fingerprint(Path.Combine(files,p.Name),p.Name)).ToArray();
            if(repair&&originalServiceRunning==true&&originals.SequenceEqual(replacements)){
                await Finish("failed","No component fingerprint mismatch confirmed; repair not applied");return;
            }
            if(repair&&RepairWait(SessionEvidenceExitCode()) is {} beforeSwap){await Wait(beforeSwap);return;}
            if(repair&&RepairServiceRunning()!=originalServiceRunning)throw new IOException("Service state changed during preparation");
            if(!await PersistenceReady())return;
            DeleteTree(Backup);Directory.CreateDirectory(Backup);var transaction=new Transaction(v,previous,Originals:originals,RepairId:target.RepairId,Replacements:replacements,OriginalServiceRunning:originalServiceRunning,AttemptId:target.AttemptId);Save(Tx,transaction);await Send(new(v,"applying","Replacing binaries",target.RepairId,target.AttemptId,milestone));
            if(repair||permit?.EventCorroborated==true)RequireRepairSessionClear();
            if(!ReleaseSafetyClient.LocalHistoryAllows(permit?.EventCorroborated==true))throw new IOException("UWF event history no longer supports persistence");
            Service(false);
            await WaitForStationFiles();
            CheckRecovery(Parts,Backup,previous,Package.RequireComponent,originals,replacements,repair,!repair);
            if(repair||permit?.EventCorroborated==true)RequireRepairSessionClear();
            if(!ReleaseSafetyClient.LocalHistoryAllows(permit?.EventCorroborated==true))throw new IOException("UWF event history no longer supports persistence");
            if(permit?.Until is {} expiry&&expiry<=DateTimeOffset.UtcNow)throw new IOException("Persistence window expired");
            // Only a successfully completed physical directory move qualifies as a
            // real installation attempt. Persist after the move; a crash before
            // this marker can undercount, never falsely count a pre-write wait.
            void Applied(){if(!transaction.AppliedWrites){transaction=transaction with{AppliedWrites=true};Save(Tx,transaction);}}
            foreach(var p in Parts){
                if(!originals.Single(x=>x.Name==p.Name).Absent){Directory.Move(p.Live,Path.Combine(Backup,p.Name));Applied();}
                else if(!PathAbsent(p.Live))throw new IOException("Absent original appeared during repair");
                Directory.Move(Path.Combine(files,p.Name),p.Live);Applied();
            }
            RequireReplacement(Parts,v,replacements,Package.RequireComponent);
            AgentAcl();File.Delete(Path.Combine(Root,StationFiles.ServiceHealth));
            var startBoundary=DateTimeOffset.UtcNow;
            gate.Dispose();gate=null;Service(true);
            if(!await Health(v,startBoundary))throw new IOException("New heartbeat not confirmed after service start");
            RequireReplacement(Parts,v,replacements,Package.RequireComponent);
            Atomic(Current,v);Save(Result,new Report(v,"completed","Service heartbeat and replacement fingerprints confirmed",target.RepairId,target.AttemptId,"started"));File.Delete(Tx);committed=true;
            await ResumeOnce();await Flush();DeleteTree(Stage);
        }catch(Exception e){
            gate?.Dispose();gate=null;
            if(committed||File.Exists(Result)&&!File.Exists(Tx))throw;
            if(File.Exists(Tx)){
                var t=Package.Read<Transaction>(Tx);
                await ConfirmRollback(t,"Previous binaries restored: "+e.GetType().Name);
                await ResumeOnce();await Flush();
            }else {
                if(persistenceInterrupted!=null){DeleteTree(Stage);await Wait(persistenceInterrupted);return;}
                var current=await ReleaseSafetyClient.Check(http,"release",v,safetyAttempt);
                if(!current.Allowed){await Wait(current.Reason);return;}
                await Finish("failed",e.GetType().Name+": update not applied");
            }
            throw;
        }finally{gate?.Dispose();await ResumeOnce();}
    }
}
