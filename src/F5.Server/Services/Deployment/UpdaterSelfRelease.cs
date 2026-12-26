using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using F5.Shared;

sealed class UpdaterSelfRelease {
    readonly string root;
    readonly bool migration;
    readonly object verificationGate=new();
    (UpdaterTransitionKit.Manifest Manifest,DateTime Modified)? verified;
    internal UpdaterSelfRelease(string dataDir,bool migration=false){this.migration=migration;root=Path.Combine(dataDir,migration?"legacy-station-transitions":"updater-self-releases");}
    // This directory is distinct from SSH transition kits: publishing an SSH kit
    // must not implicitly enable self-update distribution.
    internal static long Limit(string? name)=>name switch{
        "transition.json"=>16384,"transition.sig"=>1024,"transition.zip"=>UpdaterTransitionKit.MaxArchive,_=>0
    };
    internal FileStream? Open(string version,string name){
        var limit=Limit(name);
        if(limit==0||version!=ReleaseVersion.Current||!ReleaseVersion.UpdateCompatible(version))return null;
        FileStream? stream=null;
        try{
            var path=Path.Combine(root,version,name);
            for(string? p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))
                if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)return null;
            stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(stream.Length<1||stream.Length>limit)return null;
            var result=stream;stream=null;return result;
        }catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}finally{stream?.Dispose();}
    }
    internal bool Ready(string version,string publicKey){
        try{
            using var manifest=Open(version,"transition.json");using var signature=Open(version,"transition.sig");using var archive=Open(version,"transition.zip");
            if(manifest==null||signature==null||archive==null)return false;
            byte[] Bytes(Stream s){using var copy=new MemoryStream();s.CopyTo(copy);return copy.ToArray();}
            var metadata=Bytes(manifest);var sig=Bytes(signature);
            var m=migration?UpdaterTransitionKit.VerifyMigrationManifest(metadata,sig,publicKey,version):UpdaterTransitionKit.VerifyManifest(metadata,sig,publicKey,version);
            if(archive.Length!=m.Size)return false;
            // Validate on cold start and after archive changes without rehashing a large
            // ZIP for every station poll. The receiver always rechecks every byte.
            lock(verificationGate){
                var stamp=File.GetLastWriteTimeUtc(archive.SafeFileHandle);
                if(verified!=(m,stamp)){
                    if(migration)UpdaterTransitionKit.VerifyMigrationArchive(archive,m);else UpdaterTransitionKit.VerifyArchive(archive,m);
                    verified=(m,stamp);
                }
            }
            return true;
        }catch(Exception e) when(e is IOException or InvalidDataException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException or ArgumentException){return false;}
    }
    // The Local signing key is used only for installer-managed payloads.
    // No HTTP parameter, uploaded file or externally configured SSH kit enters this path.
    internal void PublishInstalled(string kit,RSA signer,CancellationToken ct){
        var version=ReleaseVersion.Current;
        var publicKey=ReleaseTrust.PublicKey(signer.ToXmlString(false));
        var target=Path.Combine(root,version);
        if(Ready(version,publicKey))return;
        if(Directory.Exists(target))throw new InvalidDataException("Existing updater package requires review");
        void NoLinks(string path){
            for(string? p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))
                if(File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException("Linked updater package");
        }
        ct.ThrowIfCancellationRequested();
        NoLinks(kit);
        Directory.CreateDirectory(root);
        NoLinks(root);
        var stage=Directory.CreateDirectory(Path.Combine(root,".bundled-"+Guid.NewGuid().ToString("N"))).FullName;
        try{
            var file=Path.Combine(stage,"transition.zip");
            using(var zip=ZipFile.Open(file,ZipArchiveMode.Create)){
                long size=0;int count=0;
                foreach(var part in migration?new[]{"agent","service","updater"}:new[]{"agent","updater"}){
                    ct.ThrowIfCancellationRequested();
                    RemoteDeployment.AddTree(zip,Path.Combine(kit,part),part,ref size,ref count);
                }
            }
            using(var input=File.OpenRead(file)){
                var digest=Convert.ToHexString(SHA256.HashData(input));
                input.Position=0;
                using var tree=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using(var zip=new ZipArchive(input,ZipArchiveMode.Read,true)){
                    const string prefix="updater/";
                    foreach(var entry in zip.Entries.Where(e=>e.FullName.StartsWith(prefix,StringComparison.Ordinal))
                                .OrderBy(e=>e.FullName.Replace('/','\\'),StringComparer.Ordinal)){
                        ct.ThrowIfCancellationRequested();
                        tree.AppendData(Encoding.UTF8.GetBytes(entry.FullName[prefix.Length..]+"\0"));
                        using var data=entry.Open();
                        tree.AppendData(SHA256.HashData(data));
                    }
                }
                var manifest=JsonSerializer.SerializeToUtf8Bytes(new UpdaterTransitionKit.Manifest(1,migration?"f5-legacy-station-transition":"f5-updater-transition",
                    version,"win-x64",input.Length,digest,Convert.ToHexString(tree.GetHashAndReset())),JsonSerializerOptions.Web);
                var signature=signer.SignData(manifest,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                input.Position=0;
                if(migration)UpdaterTransitionKit.VerifyMigrationArchive(input,UpdaterTransitionKit.VerifyMigrationManifest(manifest,signature,publicKey,version),ct);
                else UpdaterTransitionKit.VerifyArchive(input,UpdaterTransitionKit.VerifyManifest(manifest,signature,publicKey,version),ct);
                File.WriteAllBytes(Path.Combine(stage,"transition.json"),manifest);
                File.WriteAllBytes(Path.Combine(stage,"transition.sig"),signature);
                SshUpdaterRelease.RecordInstallerOrigin(stage, version, manifest, signer);
            }
            ct.ThrowIfCancellationRequested();
            Directory.Move(stage,target);
        }finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}
    }
    internal static void SelfTest(){
        var dir=Directory.CreateTempSubdirectory("f5-rollout-").FullName;
        try{
            using var key=RSA.Create(3072);
            using var wrong=RSA.Create(3072);
            var publish=new UpdaterSelfRelease(dir);
            var kit=Directory.CreateDirectory(Path.Combine(dir,"deployment-kit")).FullName;
            foreach(var part in new[]{"agent","updater"}){
                var folder=Directory.CreateDirectory(Path.Combine(kit,part)).FullName;
                var name=part=="agent"?"F5.Agent":"F5.Updater";
                foreach(var file in new[]{name+".exe",name+".dll",name+".deps.json",name+".runtimeconfig.json","F5.Shared.dll","coreclr.dll","hostfxr.dll","hostpolicy.dll"})
                    File.WriteAllText(Path.Combine(folder,file),file);
            }
            var nested=Directory.CreateDirectory(Path.Combine(kit,"updater","sub")).FullName;
            File.WriteAllText(Path.Combine(nested,"extra.bin"),"extra");
            var version=ReleaseVersion.Current;
            var missing=Path.Combine(kit,"agent","hostpolicy.dll");
            File.Delete(missing);
            bool rejected=false;
            try{publish.PublishInstalled(kit,key,default);}catch(InvalidDataException){rejected=true;}
            if(!rejected||Directory.Exists(Path.Combine(publish.root,version)))throw new Exception("Incomplete kit published");
            File.WriteAllText(missing,"hostpolicy.dll");
            publish.PublishInstalled(kit,key,default);
            publish.PublishInstalled(kit,key,default);
            rejected=false;
            try{publish.PublishInstalled(kit,wrong,default);}catch(InvalidDataException){rejected=true;}
            if(!rejected||!publish.Ready(version,key.ToXmlString(false))||publish.Ready(version,wrong.ToXmlString(false)))
                throw new Exception("Automatic publisher replaced trust");
            // The same exact installer package can be deliberately delivered over SSH,
            // without treating externally published HTTPS kits as installer-origin.
            SshUpdaterRelease.SelfTest(dir, version, key, wrong.ToXmlString(false));
            var migration=new UpdaterSelfRelease(dir,migration:true);
            rejected=false;try{migration.PublishInstalled(kit,key,default);}catch(InvalidDataException){rejected=true;}catch(FileNotFoundException){rejected=true;}catch(DirectoryNotFoundException){rejected=true;}
            if(!rejected||Directory.Exists(Path.Combine(migration.root,version)))throw new Exception("Full migration missing Service accepted");
            var service=Directory.CreateDirectory(Path.Combine(kit,"service")).FullName;
            foreach(var file in new[]{"F5.Service.exe","F5.Service.dll","F5.Service.deps.json","F5.Service.runtimeconfig.json","F5.Shared.dll","coreclr.dll","hostfxr.dll","hostpolicy.dll"})
                File.WriteAllText(Path.Combine(service,file),file);
            migration.PublishInstalled(kit,key,default);
            using(var legacy=SshUpdaterRelease.OpenLegacy(dir,version,key.ToXmlString(false))){
                if(legacy==null||legacy.Manifest.Purpose!="f5-legacy-station-transition")throw new Exception("Full migration not published");
                UpdaterTransitionKit.VerifyMigrationArchive(legacy.Archive,legacy.Manifest);
            }
            if(!migration.Ready(version,key.ToXmlString(false))||migration.Ready(version,wrong.ToXmlString(false)))throw new Exception("Full migration signing key isolation");
            var archive=Path.Combine(publish.root,version,"transition.zip");
            using(var f=File.Open(archive,FileMode.Open,FileAccess.ReadWrite)){
                var original=f.ReadByte();f.Position=0;f.WriteByte((byte)(original^1));
            }
            if(new UpdaterSelfRelease(dir).Ready(version,key.ToXmlString(false)))throw new Exception("Corrupt archive accepted");
            using(var f=File.OpenWrite(archive))f.SetLength(1);
            if(publish.Ready(version,key.ToXmlString(false)))throw new Exception("Truncated archive accepted");
            Console.WriteLine("PASS: verified, atomic updater publication, incomplete kit and signing key isolation");
        }finally{Directory.Delete(dir,true);}
        if(Limit("../transition.zip")!=0||Limit("bundle.zip")!=0||Limit("transition.json")!=16384||Limit("transition.zip")!=UpdaterTransitionKit.MaxArchive)
            throw new InvalidOperationException("Self-release filename or size contract");
    }
}
