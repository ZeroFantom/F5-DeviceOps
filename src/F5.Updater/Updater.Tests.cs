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
    internal static void RecoverySelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-updater-recovery-"+Guid.NewGuid().ToString("N"));
        const string previous="1.0.0",target="1.1.0";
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
            var tx=Path.Combine(root,"transaction.json");Save(tx,new Transaction(target,previous,true,originals));
            var persisted=Package.Read<Transaction>(tx);ValidateTransaction(persisted);
            if(!persisted.Restored||persisted.Originals==null||!persisted.Originals.SequenceEqual(originals))throw new Exception("Recovery phase or integrity metadata lost");
            Atomic(tx,JsonSerializer.Serialize(new{version=target,previous},Package.Json));if(Package.Read<Transaction>(tx).Restored)throw new Exception("Legacy transaction incorrectly restored");
            var marker=Path.Combine(root,"health.json");var now=DateTimeOffset.UtcNow;
            Save(marker,new{version=previous,utc=now});if(!HealthMarker(previous,now,marker)||HealthMarker(target,now,marker))throw new Exception("Health marker version");
            Save(marker,new{version=previous,utc=now.AddMinutes(2)});if(HealthMarker(previous,now,marker))throw new Exception("Future health marker accepted");
            Save(marker,new{version=previous});if(HealthMarker(previous,now,marker))throw new Exception("Incomplete health marker accepted");
            Console.WriteLine("PASS: interrupted component swaps, durable restore phase, legacy transaction, health marker and fail-closed backup preflight");
        }finally{DeleteTree(root);}
    }
}
