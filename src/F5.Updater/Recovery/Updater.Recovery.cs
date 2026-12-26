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

// Проверка исходных компонентов, восстановление и подтверждение отката.
sealed partial class Updater {
    /// <summary>Отпечаток имён, размеров и SHA-256 всех файлов исходного компонента.</summary>
    static ComponentFingerprint Fingerprint(string path,string name,bool includeLegacyPause=false,bool allowEmpty=false){
        if(!Directory.Exists(path))throw new IOException("Missing original component");
        CheckTree(path);
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var files=Directory.EnumerateFiles(path,"*",SearchOption.AllDirectories)
            .Select(f=>(File:f,Relative:Path.GetRelativePath(path,f).Replace('\\','/')))
            // The managed Agent pause marker is transient coordination state, not a binary.
            // Exclude only the exact root-level marker; nested files remain protected.
            .Where(f=>includeLegacyPause||name!="agent"||!f.Relative.Equals(UpdatePause.FileName,StringComparison.OrdinalIgnoreCase))
            .OrderBy(f=>f.Relative,StringComparer.Ordinal).Take(30001).ToArray();
        if((!allowEmpty&&files.Length==0)||files.Length>30000)throw new IOException("Invalid original file count");
        long total=0;
        foreach(var entry in files){
            var relative=System.Text.Encoding.UTF8.GetBytes(entry.Relative);
            using var input=new FileStream(entry.File,FileMode.Open,FileAccess.Read,FileShare.Read);
            var length=input.Length;checked{total+=length;}
            if(total>Package.MaxExpanded)throw new IOException("Original component exceeds size limit");
            var hash=SHA256.HashData(input);
            if(input.Length!=length)throw new IOException("Original file changed during verification");
            digest.AppendData(BitConverter.GetBytes(relative.Length));digest.AppendData(relative);
            digest.AppendData(BitConverter.GetBytes(length));digest.AppendData(hash);
        }
        return new(name,files.Length,total,Convert.ToHexString(digest.GetHashAndReset()));
    }
    // An absent original is a different state from an existing empty directory.
    static bool PathAbsent(string path){
        try{_ = File.GetAttributes(path);return false;}
        catch(FileNotFoundException){return true;}catch(DirectoryNotFoundException){return true;}
    }
    static ComponentFingerprint RepairOriginal(string path,string name){
        if(PathAbsent(path))return new(name,0,0,new string('0',64),true);
        return Fingerprint(path,name,allowEmpty:true);
    }
    static void RequireFingerprint(string path,string name,ComponentFingerprint[]? originals){
        // Legacy transactions did not contain fingerprints; retain their original validation path.
        if(originals==null)return;
        var expected=originals.Single(x=>x.Name==name);
        if(expected.Absent){if(PathAbsent(path))return;throw new InvalidDataException("Unexpected original component: "+name);}
        if(Fingerprint(path,name,allowEmpty:expected.Files==0)==expected)return;
        // Accept an exact legacy fingerprint which included the root pause marker.
        if(name=="agent"&&File.Exists(Path.Combine(path,UpdatePause.FileName))&&Fingerprint(path,name,includeLegacyPause:true,allowEmpty:expected.Files==0)==expected)return;
        throw new InvalidDataException("Original component integrity mismatch: "+name);
    }
    // Fingerprints are captured from authenticated staging before swapping directories.
    // Validate all installed replacements before accepting the new version marker.
    static void RequireReplacement((string Name,string Live)[] parts,string version,ComponentFingerprint[] expected,Action<string,string,string> verify){
        foreach(var p in parts){
            CheckTree(p.Live);verify(p.Live,p.Name,version);RequireFingerprint(p.Live,p.Name,expected);
        }
    }
    static void CheckRecovery((string Name,string Live)[] parts,string backup,string previous,Action<string,string,string> verify,ComponentFingerprint[]? originals=null,ComponentFingerprint[]? replacements=null,bool incompleteService=false,bool strictUpgrade=false){
        // Validate ALL original components before removing any live directory.
        foreach(var p in parts){
            var old=Path.Combine(backup,p.Name);
            var discarded=Path.Combine(backup,"replacement-"+p.Name);
            var expected=originals?.Single(x=>x.Name==p.Name);
            var oldExists=!PathAbsent(old);var liveExists=!PathAbsent(p.Live);
            var discardedExists=!PathAbsent(discarded);
            if(oldExists&&!Directory.Exists(old))throw new InvalidDataException("Unexpected original backup path");
            if(discardedExists){
                if(replacements==null)throw new InvalidDataException("Unexpected replacement backup");
                RequireFingerprint(discarded,p.Name,replacements);
            }
            if(expected?.Absent==true){
                if(oldExists)throw new InvalidDataException("Unexpected backup for absent original");
                if(liveExists){
                    if(replacements==null||discardedExists)throw new InvalidDataException("Ambiguous replacement for absent original");
                    RequireFingerprint(p.Live,p.Name,replacements);
                }
                continue;
            }
            var source=oldExists?old:p.Live;
            CheckTree(source);
            if(strictUpgrade||replacements==null||p.Name=="service"&&!incompleteService)verify(source,p.Name,previous);
            RequireFingerprint(source,p.Name,originals);
            if(replacements!=null&&oldExists&&liveExists){
                if(discardedExists)throw new InvalidDataException("Ambiguous replacement");
                RequireFingerprint(p.Live,p.Name,replacements);
            }
        }
    }
    // Move verified replacements aside rather than recursively deleting them. A crash
    // between directory moves is recoverable; unexpected bytes are left untouched.
    static void RestoreComponents((string Name,string Live)[] parts,string backup,string previous,Action<string,string,string> verify,ComponentFingerprint[]? originals=null,ComponentFingerprint[]? replacements=null,bool incompleteService=false,bool strictUpgrade=false){
        CheckRecovery(parts,backup,previous,verify,originals,replacements,incompleteService,strictUpgrade);
        foreach(var p in parts){
            var old=Path.Combine(backup,p.Name);
            var discarded=Path.Combine(backup,"replacement-"+p.Name);
            bool absent=originals?.Single(x=>x.Name==p.Name).Absent==true;
            if(!absent&&!Directory.Exists(old))continue;
            if(!PathAbsent(p.Live)){
                if(replacements!=null){
                    RequireFingerprint(p.Live,p.Name,replacements);
                    Directory.Move(p.Live,discarded);
                }else DeleteTree(p.Live);
            }
            if(!absent)Directory.Move(old,p.Live);
        }
        foreach(var p in parts){
            if(strictUpgrade||replacements==null||p.Name=="service"&&!incompleteService)verify(p.Live,p.Name,previous);
            RequireFingerprint(p.Live,p.Name,originals);
        }
    }
    static void ValidateTransaction(Transaction t){
        if(t.AppliedWrites&&(t.Originals==null||t.Replacements==null))throw new InvalidDataException("Applied transaction lacks signed replacement evidence");
        if(t.AttemptId!=null&&!Guid.TryParseExact(t.AttemptId,"N",out _))throw new InvalidDataException("Invalid recovery attempt identifier");
        if(!Package.ValidVersion(t.Version)||!Package.ValidVersion(t.Previous)||(t.RepairId==null?Version.Parse(t.Version)<=Version.Parse(t.Previous):!Guid.TryParseExact(t.RepairId,"N",out _)||t.Version!=t.Previous||t.Originals==null))throw new IOException("Invalid recovery transaction");
        if(t.Originals!=null&&(t.Originals.Length!=Parts.Length||t.Originals.Any(x=>x==null||
            !Parts.Any(p=>p.Name==x.Name)||x.Files is <0 or >30000||x.Bytes<0||x.Bytes>Package.MaxExpanded||
            (x.Absent||x.Files==0)&&(t.RepairId==null||t.Replacements==null||x.Name=="service"&&t.OriginalServiceRunning==null||x.Bytes!=0)||
            x.Absent&&(x.Files!=0||x.Sha256!=new string('0',64))||
            x.Sha256 is not {Length:64}||!x.Sha256.All(Uri.IsHexDigit))||
            t.Originals.Select(x=>x.Name).Distinct(StringComparer.Ordinal).Count()!=Parts.Length))
            throw new InvalidDataException("Invalid original component fingerprints");
        if(t.OriginalServiceRunning!=null&&(t.RepairId==null||t.Replacements==null))throw new InvalidDataException("Invalid service recovery state");
        if(t.Replacements!=null&&(t.Originals==null||t.Replacements.Length!=Parts.Length||t.Replacements.Any(x=>x==null||x.Absent||
            !Parts.Any(p=>p.Name==x.Name)||x.Files is <1 or >30000||x.Bytes<0||x.Bytes>Package.MaxExpanded||
            x.Sha256 is not {Length:64}||!x.Sha256.All(Uri.IsHexDigit))||
            t.Replacements.Select(x=>x.Name).Distinct(StringComparer.Ordinal).Count()!=Parts.Length))
            throw new InvalidDataException("Invalid replacement fingerprints");
    }
    static void VerifyRestored(Transaction t){
        ValidateTransaction(t);if(Package.ReadText(Current,256).Trim()!=t.Previous)throw new IOException("Restored version marker mismatch");
        foreach(var p in Parts){CheckTree(p.Live);if(t.RepairId==null||t.Replacements==null||p.Name=="service"&&t.OriginalServiceRunning==null)Package.RequireComponent(p.Live,p.Name,t.Previous);RequireFingerprint(p.Live,p.Name,t.Originals);}
    }
    // A repair can install a previously missing component without creating a backup.
    // Its replacement still needs to be moved aside on rollback.
    static bool NeedsRestoreMoves((string Name,string Live)[] parts,string backup,Transaction t)=>
        parts.Any(p=>!PathAbsent(Path.Combine(backup,p.Name))||
            t.Originals?.Single(x=>x.Name==p.Name).Absent==true&&!PathAbsent(p.Live));

    static async Task RestoreLocal(Transaction t){
        ValidateTransaction(t);if(Busy())throw new IOException("Recovery requires idle PC");
        using var gate=Lock(Path.Combine(Root,StationFiles.OperationLock));
        if(t.RepairId!=null)RequireRepairSessionClear();
        CheckRecovery(Parts,Backup,t.Previous,Package.RequireComponent,t.Originals,t.Replacements,t.OriginalServiceRunning!=null,t.RepairId==null);
        if(t.OriginalServiceRunning!=null){
            var running=RepairServiceRunning();
            // The server may reject applying before any file or service changes.
            // Avoid unnecessary service stop/restart if originals are unchanged.
            if(running==t.OriginalServiceRunning&&!NeedsRestoreMoves(Parts,Backup,t)&&Parts.All(p=>PathAbsent(Path.Combine(Backup,"replacement-"+p.Name)))){
                VerifyRestored(t);Save(Tx,t with{Restored=true});return;
            }
        }
        if(t.RepairId!=null)RequireRepairSessionClear();
        Service(false);
        if(NeedsRestoreMoves(Parts,Backup,t))await WaitForStationFiles();
        if(t.RepairId!=null)RequireRepairSessionClear();
        RestoreComponents(Parts,Backup,t.Previous,Package.RequireComponent,t.Originals,t.Replacements,t.OriginalServiceRunning!=null,t.RepairId==null);
        if(Directory.Exists(Agent))AgentAcl();Atomic(Current,t.Previous);File.Delete(Path.Combine(Root,StationFiles.ServiceHealth));
        // Commit the local restore before waiting for remote confirmation. A later run
        // must not stop or swap the already restored service merely because the server is offline.
        VerifyRestored(t);Save(Tx,t with{Restored=true});
    }
    static bool VerifiedRollback(Transaction t,bool healthConfirmed)=>healthConfirmed&&t.AppliedWrites&&t.RepairId==null&&
        t.OriginalServiceRunning!=false&&Guid.TryParseExact(t.AttemptId,"N",out var attempt)&&attempt!=Guid.Empty&&
        ReleaseVersion.UpdateCompatible(t.Previous)&&ReleaseVersion.UpdateCompatible(t.Version)&&Version.Parse(t.Previous)<Version.Parse(t.Version);
    static async Task ConfirmRollback(Transaction t,string detail){
        ValidateTransaction(t);
        if(!t.Restored)await RestoreLocal(t);
        else VerifyRestored(t);
        // The restored journal can survive a disconnected server; require a new
        // heartbeat on this attempt without restarting an already running service.
        if(t.OriginalServiceRunning==false){
            if(RepairServiceRunning())throw new IOException("Original stopped service state not confirmed");
            Save(Result,new Report(t.Version,"rolled-back","Original bytes restored; service remains stopped; health not confirmed",t.RepairId,t.AttemptId));File.Delete(Tx);return;
        }
        var boundary=DateTimeOffset.UtcNow;
        Service(true);
        if(!await Health(t.Previous,boundary))throw new IOException("Previous binaries restored; waiting for server heartbeat, recovery journal retained");
        var verified=VerifiedRollback(t,healthConfirmed:true);
        Save(Result,new Report(t.Version,"rolled-back",t.RepairId==null?detail:"Original bytes restored; integrity not confirmed",t.RepairId,t.AttemptId,verified?"verified":null,verified));File.Delete(Tx);
    }
}
