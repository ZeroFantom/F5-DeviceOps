using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal.Setup;
sealed partial class SetupForm {
    static string UpdaterRepairMarker=>Path.Combine(UpdaterRoot,"self-repair.json");
    sealed record UpdaterRepairPlan(string Id,string Previous,string Target,string PreviousHash,string TargetHash,bool Enabled,bool PreviousIncomplete=false,bool PreviousAbsent=false,bool? TargetEnabled=null);
    static string UpdaterHash(string directory){
        CheckTree(directory);using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var files=Directory.EnumerateFiles(directory,"*",SearchOption.AllDirectories).Take(30001).OrderBy(x=>Path.GetRelativePath(directory,x),StringComparer.Ordinal).ToArray();
        if(files.Length>30000)throw new IOException("Слишком много файлов Updater");long total=0;
        foreach(var file in files){
            sha.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetRelativePath(directory,file).Replace('\\','/')+"\0"));
            using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);checked{total+=stream.Length;}if(total>2147483648L)throw new IOException("Слишком большой каталог Updater");sha.AppendData(SHA256.HashData(stream));
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }
    static string UpdaterBuild(string dir){
        CheckTree(dir);var version=VersionAt(dir);
        foreach(var file in new[]{StationFiles.UpdaterExecutable,"F5.Updater.dll","F5.Updater.deps.json","F5.Updater.runtimeconfig.json","coreclr.dll","hostfxr.dll","hostpolicy.dll"})if(!File.Exists(Path.Combine(dir,file)))throw new IOException("Неполный комплект Updater: "+file);
        if(AssemblyName.GetAssemblyName(Path.Combine(dir,"F5.Updater.dll")).Version?.ToString(3)!=version)throw new IOException("Несогласованная версия Updater");
        return version;
    }
    static async Task TestUpdater(string directory){
        var info=new ProcessStartInfo(Path.Combine(directory,StationFiles.UpdaterExecutable)){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=directory};info.ArgumentList.Add("--self-test");
        using var child=Process.Start(info)??throw new IOException("Не запущен самотест Updater");using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var consoleWatch=F5.AgentInternal.Automation.ServiceConsoleGuard.Watch(child,stop.Token);
        try{await child.WaitForExitAsync(stop.Token);}catch(OperationCanceledException){try{child.Kill(true);}catch{}throw new TimeoutException("Самотест Updater не завершился.");}
        finally{stop.Cancel();await consoleWatch;}
        if(child.ExitCode!=0)throw new IOException("Самотест Updater: "+child.ExitCode);
    }
    // Resolve localized Windows account names without weakening SYSTEM identity checks.
    static bool IsSystemTaskPrincipal(string? principal){
        if(string.IsNullOrWhiteSpace(principal))return false;
        if(principal=="S-1-5-18")return true;
        if(!OperatingSystem.IsWindows())return false;
        try{
            var sid=(System.Security.Principal.SecurityIdentifier)new System.Security.Principal.NTAccount(principal).Translate(typeof(System.Security.Principal.SecurityIdentifier));
            return sid.IsWellKnown(System.Security.Principal.WellKnownSidType.LocalSystemSid);
        }catch(System.Security.Principal.IdentityNotMappedException){return false;}
    }
    static bool VerifiedUpdaterTask(bool normalized=false){
        dynamic? task=ExistingTask(UpdaterTask);if(task==null)throw new InstallationFailure("Задача Updater не найдена.");
        dynamic def=task.Definition;if((int)def.Actions.Count!=1||(int)def.Principal.LogonType!=5)throw new InstallationFailure("Не подтверждена задача SYSTEM Updater.");
        var principal=(string)def.Principal.UserId;var sid=IsSystemTaskPrincipal(principal);
        dynamic action=def.Actions.Item(1);
        if((int)action.Type!=0)throw new InstallationFailure("Ожидался запуск приложения F5.Updater.exe.");
        var raw=(string?)action.Path??"";
        var path=raw.Length>1&&raw[0]=='"'&&raw[^1]=='"'?raw[1..^1]:raw;
        if(normalized&&(path!=raw||!string.Equals((string?)action.WorkingDirectory,Path.Combine(UpdaterRoot,"bin"),StringComparison.OrdinalIgnoreCase)))
            throw new InstallationFailure("Планировщик не сохранил путь или рабочий каталог Updater.");
        if(!sid||!path.Equals(Path.Combine(UpdaterRoot,"bin",StationFiles.UpdaterExecutable),StringComparison.OrdinalIgnoreCase)||!string.IsNullOrWhiteSpace((string)action.Arguments))throw new InstallationFailure("Задача Updater изменена, требуется ручная проверка.");
        return (bool)task.Enabled;
    }
    static bool SupportedUpdaterVersion(string v)=>SupportedPrevious(v)||ReleaseVersion.UpdateCompatible(v)&&Version.Parse(v).Major==1&&Version.Parse(v)<=Version.Parse(ReleaseVersion.Current);
    static bool UpdaterPathAbsent(string path){
        try{_ = File.GetAttributes(path);return false;}
        catch(FileNotFoundException){return true;}catch(DirectoryNotFoundException){return true;}
    }
    static (string Version,string Hash,bool Incomplete,bool Absent) ObserveUpdaterOriginal(string live){
        if(UpdaterPathAbsent(live))return ("unknown",new string('0',64),true,true);
        CheckTree(live);
        // Reject recognizable newer/unsupported components even when the kit is incomplete.
        foreach(var name in new[]{"F5.Updater.dll","F5.Shared.dll"}){
            var file=Path.Combine(live,name);if(!File.Exists(file))continue;
            Version? observed;
            try{observed=AssemblyName.GetAssemblyName(file).Version;}
            catch(Exception e) when(e is IOException or BadImageFormatException){continue;}
            if(observed==null||observed.Build<0||!SupportedUpdaterVersion(observed.ToString(3))||Version.Parse(observed.ToString(3))>Version.Parse(ReleaseVersion.Current))
                throw new IOException("Не поддерживается обнаруженная версия Updater");
        }
        string version;
        try{version=UpdaterBuild(live);}
        catch(Exception e) when(e is IOException or BadImageFormatException or InvalidDataException){return ("unknown",UpdaterHash(live),true,false);}
        if(!SupportedUpdaterVersion(version)||Version.Parse(version)>Version.Parse(ReleaseVersion.Current))throw new IOException("Версия Updater не поддерживается");
        return (version,UpdaterHash(live),false,false);
    }
    static void CheckUpdaterOriginal(string path,UpdaterRepairPlan plan){
        if(plan.PreviousAbsent){
            if(!UpdaterPathAbsent(path))throw new IOException("Исходный отсутствующий каталог изменился");
        }else if(plan.PreviousIncomplete){
            if(UpdaterHash(path)!=plan.PreviousHash)throw new IOException("Исходные неполные файлы Updater изменились");
        }else CheckUpdaterHash(path,plan.Previous,plan.PreviousHash);
    }
    static void RestoreUpdaterOriginal(string live,string old,string failed,UpdaterRepairPlan plan,Action<string> verifyReplacement){
        if(!UpdaterPathAbsent(failed))verifyReplacement(failed);
        if(plan.PreviousAbsent){
            if(!UpdaterPathAbsent(old))throw new IOException("Неожиданная резервная копия отсутствовавшего Updater");
            if(!UpdaterPathAbsent(live)){
                if(!UpdaterPathAbsent(failed))throw new IOException("Конфликт замен Updater");
                verifyReplacement(live);Directory.Move(live,failed);
            }
        }else{
            bool backed=!UpdaterPathAbsent(old);
            CheckUpdaterOriginal(backed?old:live,plan);
            if(backed&&!UpdaterPathAbsent(live)){
                if(!UpdaterPathAbsent(failed))throw new IOException("Конфликт замен Updater");
                verifyReplacement(live);
            }
            DirectorySwap.Restore(live,old,failed);
        }
        CheckUpdaterOriginal(live,plan);
    }
    static string RepairFolder(UpdaterRepairPlan plan){
        if(!Guid.TryParseExact(plan.Id,"N",out _)||(!plan.PreviousIncomplete&&!SupportedUpdaterVersion(plan.Previous)||plan.PreviousIncomplete&&plan.Previous!="unknown")||plan.PreviousAbsent&&(!plan.PreviousIncomplete||plan.PreviousHash!=new string('0',64))||!SupportedUpdaterVersion(plan.Target)||plan.PreviousHash is not {Length:64}||plan.TargetHash is not {Length:64}||!plan.PreviousHash.All(Uri.IsHexDigit)||!plan.TargetHash.All(Uri.IsHexDigit))throw new InvalidDataException("Недопустимый журнал восстановления Updater.");
        return Path.Combine(UpdaterRoot,"repair-"+plan.Id);
    }
    static void CheckUpdaterHash(string dir,string version,string hash){if(UpdaterBuild(dir)!=version||UpdaterHash(dir)!=hash)throw new IOException("Файлы Updater не соответствуют журналу.");}
    async Task RepairUpdater(){
        RequireAdmin();RequireExternalKit();CheckNoMigration();CheckUpdaterIdle();
        if(ExistingTask("F5DeviceOpsUpdaterHandoff")!=null)throw new IOException("Сначала завершите автоматическое самообновление Updater.");
        if(File.Exists(UpdaterRepairMarker))throw new IOException("Сначала восстановите прерванную замену Updater.");
        CheckTree(UpdaterRoot);var live=Path.Combine(UpdaterRoot,"bin");var source=Path.Combine(Kit,"updater");
        _=ReleaseTrust.PublicKey(ReadMigrationText(Path.Combine(UpdaterRoot,"release-public.xml"),16384));
        var original=ObserveUpdaterOriginal(live);var target=UpdaterBuild(source);if(target!=ReleaseVersion.Current||!original.Incomplete&&Version.Parse(target)<Version.Parse(original.Version))throw new IOException("Версия комплекта не подходит.");
        var enabled=VerifiedUpdaterTask();
        var description=original.Absent?"отсутствует":original.Incomplete?"неполный, версия не подтверждена":original.Version;
        if(!await Confirm("Восстановить/обновить только Updater ("+description+" → "+target+") из проверенного локального комплекта? Служба, агент, настройки и ключ выпуска останутся без изменений. При откате неполный оригинал не будет запущен."))return;
        var targetEnabled=enabled||await Confirm("После успешного самотеста включить ранее отключённую задачу Updater?");
        var plan=await ApplyUpdaterReplacement(source,original,target,enabled,targetEnabled,UpdaterHash(source),false);
        Say("Updater заменён; самотест пройден. Прежние файлы и журнал обслуживания: "+RepairFolder(plan));
    }
    // SSH's explicit administrative transition promises a strictly empty WTS session.
    // Do not use the HTTPS self-update rule, which permits one eligible active console.
    static void RequireManagedUpdaterWindow(Func<bool> workerBusy,Func<int> sessionEvidence){
        if(workerBusy()||sessionEvidence()!=0)throw new IOException("Station is no longer idle");
    }
    // A prior ordinary-disk declaration is not enough: recheck persistence under the
    // operation lock and then WTS again, since login can change during the read-only request.
    static void RequireManagedUpdaterAdmission(Func<bool> workerBusy,Func<int> sessionEvidence,Action verifyPersistence){
        RequireManagedUpdaterWindow(workerBusy,sessionEvidence);
        verifyPersistence();
        RequireManagedUpdaterWindow(workerBusy,sessionEvidence);
    }
    // Shared local and managed maintenance transaction. Neither path writes registration,
    // component version marker, service binaries, release key or task definition.
    static async Task<UpdaterRepairPlan> ApplyUpdaterReplacement(string source,(string Version,string Hash,bool Incomplete,bool Absent) original,
        string target,bool enabled,bool targetEnabled,string expectedHash,bool rollbackOnFailure,Action? beginHandoff=null,bool managedSsh=false){
        using var migration=OpenMaintenanceLock(Path.Combine(Root,"migration.lock"));
        using var gate=OpenMaintenanceLock(Path.Combine(UpdaterRoot,"run.lock"));CheckUpdaterIdle();
        if(beginHandoff==null&&ExistingTask("F5DeviceOpsUpdaterHandoff")!=null)throw new IOException("Automatic updater handoff pending");
        if(File.Exists(UpdaterRepairMarker)||File.Exists(MigrationMarker))throw new IOException("Есть незавершённое обслуживание.");
        var live=Path.Combine(UpdaterRoot,"bin");
        if(ObserveUpdaterOriginal(live)!=original||VerifiedUpdaterTask()!=enabled)throw new IOException("Исходное состояние изменилось");
        CheckUpdaterHash(source,target,expectedHash);
        var plan=new UpdaterRepairPlan(Guid.NewGuid().ToString("N"),original.Version,target,original.Hash,expectedHash,enabled,original.Incomplete,original.Absent,targetEnabled);
        var dir=RepairFolder(plan);Directory.CreateDirectory(dir);Protect(dir);var stage=Path.Combine(dir,"stage");
        await Task.Run(()=>CopyTree(source,stage));CheckUpdaterHash(stage,target,plan.TargetHash);await TestUpdater(stage);
        // The slow work is done. Recheck under the service operation lock immediately
        // before writing the attempt marker. A busy station can retry on the next trigger.
        using var operation=beginHandoff!=null||managedSsh?AcquireWindow():null;
        FileStream AcquireWindow(){
            FileStream? handle=null;
            try{
                handle=OpenMaintenanceLock(Path.Combine(Root,StationFiles.OperationLock));
                CheckUpdaterIdle();
                if(managedSsh)RequireManagedUpdaterAdmission(WorkerBusy,UpdateSessionGuard.SessionEvidenceExitCode,()=>RequireManagedPersistence(target).GetAwaiter().GetResult());
                else if(WorkerBusy()||!UpdateSessionGuard.SelfUpdateAllowed())throw new IOException("Station is no longer idle");
                return handle;
            }catch{
                handle?.Dispose();
                Directory.Delete(dir,true);
                throw;
            }
        }
        try{beginHandoff?.Invoke();}catch{Directory.Delete(dir,true);throw;}
        WriteMigration(UpdaterRepairMarker,plan);
        try{
            SetTask(UpdaterTask,false);CheckUpdaterIdle();CheckUpdaterOriginal(live,plan);
            if(plan.PreviousAbsent)Directory.Move(stage,live);
            else DirectorySwap.Apply(live,stage,Path.Combine(dir,"backup"));
            CheckUpdaterHash(live,target,plan.TargetHash);await TestUpdater(live);
            NormalizeUpdaterTask();SetTask(UpdaterTask,plan.TargetEnabled??plan.Enabled);File.Delete(UpdaterRepairMarker);
            return plan;
        }catch{
            if(rollbackOnFailure&&!plan.PreviousIncomplete){
                // If recovery cannot be confirmed, keep the journal and task disabled.
                SetTask(UpdaterTask,false);CheckUpdaterIdle();
                RestoreUpdaterOriginal(live,Path.Combine(dir,"backup"),Path.Combine(dir,"failed"),plan,path=>CheckUpdaterHash(path,plan.Target,plan.TargetHash));
                await TestUpdater(live);SetTask(UpdaterTask,plan.Enabled);File.Delete(UpdaterRepairMarker);
            }
            throw;
        }
    }
    sealed record ManagedUpdaterIdentity(string Id);
    static bool ManagedUpdaterRequestValid(string id,string previous,string keyFingerprint,string kitHash)=>
        Guid.TryParseExact(id,"N",out var guid)&&guid.ToString("N")==id&&ReleaseVersion.UpdateCompatible(previous)&&
        Version.Parse(previous)<Version.Parse(ReleaseVersion.Current)&&keyFingerprint.Length==64&&keyFingerprint.All(Uri.IsHexDigit)&&kitHash.Length==64&&kitHash.All(Uri.IsHexDigit);
    // This is an administrative, headless entry point for a separately authenticated and
    // verified external kit. It deliberately does not download, enroll, or accept a path.
    internal static async Task<int> ManagedUpdaterReplace(string id,string previous,string keyFingerprint,string kitHash){
        try{
            RequireAdmin();RequireExternalKit();
            if(ExistingTask("F5DeviceOpsUpdaterHandoff")!=null)throw new IOException("Automatic handoff is pending");
            if(!ManagedUpdaterRequestValid(id,previous,keyFingerprint,kitHash))throw new InvalidDataException("Invalid managed updater request");
            CheckTree(Root);CheckTree(Agent);CheckNoMigration();CheckUpdaterIdle();
            if(File.Exists(UpdaterRepairMarker))throw new IOException("Updater recovery required");
            var identity=JsonSerializer.Deserialize<ManagedUpdaterIdentity>(ReadMigrationText(Path.Combine(Root,AgentDefaults.Files.Settings),16384),Json);
            if(identity?.Id!=id)throw new InvalidDataException("Station identity mismatch");
            var key=ReadMigrationText(Path.Combine(UpdaterRoot,"release-public.xml"),16384);
            if(!ReleaseTrust.Fingerprint(key).Equals(keyFingerprint,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Release trust mismatch");
            var source=Path.Combine(Kit,"updater");var live=Path.Combine(UpdaterRoot,"bin");
            var original=ObserveUpdaterOriginal(live);var target=UpdaterBuild(source);var enabled=VerifiedUpdaterTask();
            if(original.Incomplete||original.Absent||original.Version!=previous||target!=ReleaseVersion.Current||!enabled)
                throw new IOException("Original updater or enabled task not confirmed");
            // Existing healthy installation only. No repair of incomplete components or implicit task enable.
            var installed=ReadMigrationText(UpdaterVersion,256).Trim();
            if(!ReleaseVersion.UpdateCompatible(installed)||VersionAt(Path.Combine(Root,"bin"))!=installed||VersionAt(Agent)!=installed)
                throw new IOException("Installed component versions disagree");
            await RequireManagedPersistence(target);
            await ApplyUpdaterReplacement(source,original,target,enabled,enabled,kitHash.ToUpperInvariant(),true,managedSsh:true);
            Console.WriteLine("F5:UPDATER-REPLACED|"+target);return 0;
        }catch(Exception e){
            Console.Error.WriteLine("F5:UPDATER-NOT-CONFIRMED|"+e.GetType().Name);return 1;
        }
    }
    // The pending folder is created by the installed Updater only after checking
    // the pinned release signature. The external process uses fixed paths and
    // rechecks the entire signed kit before any mutation or rollback.
    sealed record SelfHandoffReceipt(int Schema,string Version,string Sha256,string UpdaterHash);
    sealed record SelfHandoffAttempt(int Schema,string Station,string Previous,string Target,string PreviousHash,string TargetHash);
    sealed record SelfHandoffResult(int Schema,string Version,string State);
    internal static async Task<int> ManagedUpdaterHandoff(){
        var pending=Path.Combine(UpdaterRoot,"self-stage","pending");
        var expectedKit=Path.Combine(pending,"kit");
        var attempted=Path.Combine(pending,"attempt.json");
        var result=Path.Combine(pending,"handoff-result.json");
        try{
            RequireAdmin();RequireExternalKit();
            using(var identity=System.Security.Principal.WindowsIdentity.GetCurrent())
                if(!identity.IsSystem)throw new InvalidOperationException("SYSTEM required for self-update handoff");
            if(!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Kit)),Path.TrimEndingDirectorySeparator(Path.GetFullPath(expectedKit)),StringComparison.OrdinalIgnoreCase))
                throw new IOException("Unexpected handoff location");
            CheckTree(Root);CheckTree(Agent);CheckNoMigration();CheckUpdaterIdle();
            using var handoff=OpenMaintenanceLock(Path.Combine(pending,"handoff.lock"));
            if(File.Exists(result))return 0; // terminal result is never retried automatically
            var receipt=JsonSerializer.Deserialize<SelfHandoffReceipt>(ReadMigrationText(Path.Combine(pending,"verified.json"),8192),new JsonSerializerOptions(JsonSerializerDefaults.Web))??throw new InvalidDataException("Handoff receipt missing");
            var key=ReadMigrationText(Path.Combine(UpdaterRoot,"release-public.xml"),16384);
            if(receipt.Schema!=1||receipt.Version!=ReleaseVersion.Current)throw new InvalidDataException("Handoff receipt version");
            byte[] Bytes(string path,int max){
                NoLink(path);using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(f.Length<1||f.Length>max)throw new InvalidDataException("Handoff metadata size");
                var bytes=new byte[(int)f.Length];f.ReadExactly(bytes);return bytes;
            }
            var m=UpdaterTransitionKit.VerifyManifest(Bytes(Path.Combine(pending,"transition.json"),16384),Bytes(Path.Combine(pending,"transition.sig"),1024),key,receipt.Version);
            if(!m.Sha256.Equals(receipt.Sha256,StringComparison.OrdinalIgnoreCase)||!m.UpdaterHash.Equals(receipt.UpdaterHash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Handoff receipt mismatch");
            using(var zip=new FileStream(Path.Combine(pending,"transition.zip"),FileMode.Open,FileAccess.Read,FileShare.Read))
                UpdaterTransitionKit.VerifyExtracted(zip,m,expectedKit);
            var station=JsonSerializer.Deserialize<ManagedUpdaterIdentity>(ReadMigrationText(Path.Combine(Root,AgentDefaults.Files.Settings),16384),Json);
            if(station==null||!Guid.TryParseExact(station.Id,"N",out _))throw new InvalidDataException("Station identity missing");
            var live=Path.Combine(UpdaterRoot,"bin");var source=Path.Combine(expectedKit,"updater");
            void Finish(string state){
                WriteMigration(result,new SelfHandoffResult(1,m.Version,state));
                ComponentEventSpool.Add(Root,"updater","updater-self-"+state);
            }
            if(File.Exists(attempted)){
                // A restart never repeats a destructive attempt. If the journal
                // still exists, recover only the exact recorded transaction.
                var a=ReadMigration<SelfHandoffAttempt>(attempted);
                if(a.Schema!=1||a.Station!=station.Id||a.Target!=m.Version||a.TargetHash!=m.UpdaterHash||
                    !ReleaseVersion.UpdateCompatible(a.Previous)||Version.Parse(a.Previous)>=Version.Parse(a.Target)||
                    a.PreviousHash is not {Length:64}||!a.PreviousHash.All(Uri.IsHexDigit))throw new InvalidDataException("Handoff attempt mismatch");
                using var migration=OpenMaintenanceLock(Path.Combine(Root,"migration.lock"));
                using var run=OpenMaintenanceLock(Path.Combine(UpdaterRoot,"run.lock"));CheckUpdaterIdle();CheckNoMigration();
                if(File.Exists(UpdaterRepairMarker)){
                    var plan=ReadMigration<UpdaterRepairPlan>(UpdaterRepairMarker);
                    if(plan.Previous!=a.Previous||plan.Target!=a.Target||plan.PreviousHash!=a.PreviousHash||plan.TargetHash!=a.TargetHash||
                        plan.PreviousAbsent||plan.PreviousIncomplete||!plan.Enabled||plan.TargetEnabled!=true)
                        throw new IOException("Unrelated updater repair journal");
                    var dir=RepairFolder(plan);CheckTree(dir);
                    _=VerifiedUpdaterTask();SetTask(UpdaterTask,false);
                    RestoreUpdaterOriginal(live,Path.Combine(dir,"backup"),Path.Combine(dir,"failed"),plan,p=>CheckUpdaterHash(p,plan.Target,plan.TargetHash));
                    await TestUpdater(live);SetTask(UpdaterTask,plan.Enabled);File.Delete(UpdaterRepairMarker);
                    Finish("rolled-back");return 0;
                }
                var existing=ObserveUpdaterOriginal(live);
                if(existing is {Incomplete:false,Absent:false}&&existing.Version==a.Target&&existing.Hash==a.TargetHash&&VerifiedUpdaterTask()){
                    await TestUpdater(live);Finish("completed");return 0;
                }
                if(existing is {Incomplete:false,Absent:false}&&existing.Version==a.Previous&&existing.Hash==a.PreviousHash&&VerifiedUpdaterTask()){
                    await TestUpdater(live);Finish("rolled-back");return 0;
                }
                throw new IOException("Handoff outcome requires recovery");
            }
            if(File.Exists(UpdaterRepairMarker))throw new IOException("Unrelated updater maintenance");
            // The updater is an isolated binary tree. The Agent and Service keep running.
            // Standard component repair still requires all Windows users to sign out.
            if(WorkerBusy()||!UpdateSessionGuard.SelfUpdateAllowed())return 1;
            var original=ObserveUpdaterOriginal(live);
            if(original.Incomplete||original.Absent||!VerifiedUpdaterTask()||!ManagedUpdaterRequestValid(station.Id,original.Version,ReleaseTrust.Fingerprint(key),m.UpdaterHash))
                throw new IOException("Healthy original updater not confirmed");
            var installed=ReadMigrationText(UpdaterVersion,256).Trim();
            if(!ReleaseVersion.UpdateCompatible(installed)||VersionAt(Path.Combine(Root,"bin"))!=installed||VersionAt(Agent)!=installed)
                throw new IOException("Installed component versions disagree");
            await RequireManagedPersistence(m.Version);
            // Attempt marker precedes the shared repair transaction. A restart
            // between markers leaves the original intact and is not retried.
            await ApplyUpdaterReplacement(source,original,m.Version,true,true,m.UpdaterHash,true,
                ()=>{RequireManagedPersistence(m.Version).GetAwaiter().GetResult();WriteMigration(attempted,new SelfHandoffAttempt(1,station.Id,original.Version,m.Version,original.Hash,m.UpdaterHash));});
            Finish("completed");return 0;
        }catch(Exception e){
            Console.Error.WriteLine("F5:UPDATER-HANDOFF-NOT-CONFIRMED|"+e.GetType().Name);return 1;
        }
    }
    static void UpdaterRepairMetadataSelfTest(string root){
        // A pre-transfer idle report is not admission to replace files later.
        int finalWts=0;bool finalWorker=false;
        RequireManagedUpdaterWindow(()=>finalWorker,()=>finalWts);
        void BlockedAtFinalApply(){
            bool refused=false;
            try{RequireManagedUpdaterWindow(()=>finalWorker,()=>finalWts);}catch(IOException){refused=true;}
            if(!refused)throw new Exception("Managed SSH updater did not recheck final station evidence");
        }
        finalWts=4;BlockedAtFinalApply(); // a guest logged in (including eligible physical console)
        finalWts=5;BlockedAtFinalApply(); // unknown WTS
        finalWts=0;finalWorker=true;BlockedAtFinalApply();
        finalWorker=false;RequireManagedUpdaterWindow(()=>finalWorker,()=>finalWts);
        // A successful pre-transfer report cannot authorize a frozen/changed disk or
        // a new user session appearing during the final server persistence request.
        void BlockedAdmission(Action persistence){
            bool refused=false;
            try{RequireManagedUpdaterAdmission(()=>finalWorker,()=>finalWts,persistence);}catch(IOException){refused=true;}
            if(!refused)throw new Exception("Managed SSH updater final persistence/WTS race not blocked");
        }
        RequireManagedUpdaterAdmission(()=>finalWorker,()=>finalWts,()=>{});
        BlockedAdmission(()=>throw new IOException("Persistence revoked"));
        BlockedAdmission(()=>finalWts=4);finalWts=0;
        BlockedAdmission(()=>finalWorker=true);finalWorker=false;
        var requestId=Guid.NewGuid().ToString("N");var hash=new string('A',64);
        if(!ManagedUpdaterRequestValid(requestId,"1.1.2",hash,hash)||
            ManagedUpdaterRequestValid("other","1.1.2",hash,hash)||
            ManagedUpdaterRequestValid(requestId,ReleaseVersion.Current,hash,hash)||
            ManagedUpdaterRequestValid(requestId,"1.1.2","invalid",hash)||
            ManagedUpdaterRequestValid(requestId,"1.1.2",hash,"invalid"))
            throw new Exception("Managed updater replacement admission");
        var fixture=Path.Combine(root,"updater-repair");Directory.CreateDirectory(fixture);
        var live=Path.Combine(fixture,"live");var old=Path.Combine(fixture,"old");var failed=Path.Combine(fixture,"failed");
        var original=ObserveUpdaterOriginal(live);
        if(!original.Absent||!original.Incomplete)throw new Exception("Absent Updater evidence");
        Directory.CreateDirectory(live);File.WriteAllText(Path.Combine(live,"fixture"),"replacement");
        var targetHash=UpdaterHash(live);
        var plan=new UpdaterRepairPlan(Guid.NewGuid().ToString("N"),original.Version,ReleaseVersion.Current,original.Hash,targetHash,true,true,true,true);
        _=RepairFolder(plan);
        void Verify(string path){if(UpdaterHash(path)!=targetHash)throw new IOException("Replacement mismatch");}
        File.WriteAllText(Path.Combine(live,"fixture"),"unexpected");
        bool rejected=false;try{RestoreUpdaterOriginal(live,old,failed,plan,Verify);}catch(IOException){rejected=true;}
        if(!rejected||!Directory.Exists(live))throw new Exception("Unexpected Updater replacement removed");
        File.WriteAllText(Path.Combine(live,"fixture"),"replacement");
        RestoreUpdaterOriginal(live,old,failed,plan,Verify);RestoreUpdaterOriginal(live,old,failed,plan,Verify);
        if(!UpdaterPathAbsent(live)||!Directory.Exists(failed))throw new Exception("Absent Updater not restored");
        Directory.Delete(failed,true);Directory.CreateDirectory(live);File.WriteAllText(Path.Combine(live,"partial"),"original");
        original=ObserveUpdaterOriginal(live);if(!original.Incomplete||original.Absent)throw new Exception("Incomplete Updater evidence");
        plan=plan with{PreviousHash=original.Hash,PreviousAbsent=false};
        Directory.Move(live,old);Directory.CreateDirectory(live);File.WriteAllText(Path.Combine(live,"fixture"),"replacement");
        RestoreUpdaterOriginal(live,old,failed,plan,Verify);RestoreUpdaterOriginal(live,old,failed,plan,Verify);
        if(File.ReadAllText(Path.Combine(live,"partial"))!="original")throw new Exception("Incomplete Updater bytes lost");
    }
    async Task RecoverUpdaterRepair(){
        RequireAdmin();RequireExternalKit();CheckNoMigration();if(!File.Exists(UpdaterRepairMarker)){Say("Нет незавершённой замены Updater.");return;}
        var plan=ReadMigration<UpdaterRepairPlan>(UpdaterRepairMarker);var dir=RepairFolder(plan);
        if(!await Confirm(plan.PreviousIncomplete?"Вернуть прежнее неполное или отсутствующее состояние Updater? Задача останется отключённой.":"Восстановить предыдущие файлы Updater?"))return;
        using var gate=OpenMaintenanceLock(Path.Combine(UpdaterRoot,"run.lock"));CheckUpdaterIdle();_=VerifiedUpdaterTask();SetTask(UpdaterTask,false);CheckTree(dir);
        var live=Path.Combine(UpdaterRoot,"bin");var old=Path.Combine(dir,"backup");
        RestoreUpdaterOriginal(live,old,Path.Combine(dir,"failed"),plan,path=>CheckUpdaterHash(path,plan.Target,plan.TargetHash));
        if(!plan.PreviousIncomplete){await TestUpdater(live);SetTask(UpdaterTask,plan.Enabled);}
        File.Delete(UpdaterRepairMarker);
        Say(plan.PreviousIncomplete?"Исходное неполное состояние возвращено; задача отключена. Для работы нужен проверенный комплект.":"Предыдущий Updater восстановлен.");
    }
}
