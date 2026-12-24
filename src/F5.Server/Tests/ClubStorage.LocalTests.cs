using F5.Shared;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

sealed partial class ClubStorage {
    internal static async Task LocalStorageSelfTest(){
        var root=Directory.CreateTempSubdirectory("f5-club-").FullName;
        const string club="Local Lab";
        var protection=new EphemeralDataProtectionProvider();
        try{
            var storage=new ClubStorage(root,protection);
            var revision=await storage.VerifyForInitialization(club,default);
            var cfg=storage.Read(club);
            var prefix="F5-DeviceOps/clubs/"+Slug(club);
            var exports=Resolve(cfg,prefix+"/exports");
            if(!LocalRevision(revision)||!cfg.Local||storage.NasRevision(club)!=null||
                storage.Revision("local lab")!=revision||storage.Revision("Elsewhere")==revision||
                storage.UseModelCache(club)||storage.List(null).Length!=0||storage.List(club).Length!=1||
                Directory.EnumerateFileSystemEntries(exports).Any()||Directory.Exists(storage.Dir))
                throw new Exception("Local storage default, cache or probe cleanup");
            await storage.Mkdir(club,new("","test"),default);
            var bytes=Encoding.UTF8.GetBytes("local file");
            var ctx=new DefaultHttpContext();
            ctx.Request.Body=new MemoryStream(bytes);ctx.Request.ContentLength=bytes.Length;
            await storage.Upload(club,"test","a.txt",ctx.Request,default,(_,_)=>{});
            storage=new ClubStorage(root,protection);
            var file=(await storage.Browse(club,"test",default)).Entries.Single();
            if(file.Name!="a.txt"||file.Bytes!=bytes.Length||(await storage.Preview(club,"test/a.txt",default)).Content!="local file"||
               (await storage.Browse("Elsewhere","",default)).Entries.Any(x=>x.Name=="test"))
                throw new Exception("Local storage restart or club isolation");
            ctx.Response.Body=new MemoryStream();
            await storage.Download(club,"test/a.txt",ctx,(_,_)=>{});
            if(!((MemoryStream)ctx.Response.Body).ToArray().SequenceEqual(bytes))throw new Exception("Download corrupted");
            await storage.Modify(club,new("test/a.txt","delete",null,file.Modified,false,true),default,(_,_)=>{});
            var entry=(await storage.Trash(club,default)).Entries.Single();
            await storage.ChangeTrash(club,new(entry.Id,"restore",true),default);
            if((await storage.Preview(club,"test/a.txt",default)).Content!="local file")throw new Exception("Lost restored file");
            try{await storage.Browse(club,"../..",default);throw new Exception("Traversal allowed");}catch(InvalidDataException){}
            if(!OperatingSystem.IsWindows()){
                var link=Path.Combine(cfg.Root,"link");
                Directory.CreateSymbolicLink(link,root);
                try{await storage.Browse(club,"link",default);throw new Exception("Link followed");}catch(InvalidDataException){}
                Directory.Delete(link);
            }
            var hash=Convert.ToHexString(SHA256.HashData(bytes));
            File.WriteAllBytes(Path.Combine(storage.PackageFolder(cfg),hash+".exe"),bytes);
            var assets=new AssetStore(root){Nas=storage};
            var package=await assets.LauncherPackage(club,"update-launcher-steam",new PackageRequest("",hash,bytes.Length),default);
            await using(var stream=package.Stream)if(stream.Length!=bytes.Length)throw new Exception("Local launcher package unavailable");
            var backup=await storage.GameBackup(club,"phasmophobia","123",true,default);
            if(!Directory.Exists(Resolve(cfg,backup.RelativePath)))throw new Exception("Missing game backup directory");

            var hold=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var active=storage.With(club,_=>hold.Task,default);
            try{await storage.Forget(club,default);throw new Exception("Storage switched during a transfer");}
            catch(InvalidDataException){}
            finally{hold.SetResult(true);await active;}
            Directory.CreateDirectory(storage.Dir);
            var config=storage.ConfigPath(club);
            File.WriteAllText(config,"{}");
            try{await storage.Browse(club,"",default);throw new Exception("Corrupt SMB profile fell back to disk");}
            catch(Exception e) when(e is InvalidDataException or JsonException){}
            var nas=new Saved(club,@"\\server\share","test","secret",DateTimeOffset.UtcNow);
            File.WriteAllText(config,JsonSerializer.Serialize(nas));
            if(storage.Read(club).Local||storage.NasRevision(club)==null||JsonSerializer.Serialize(storage.List(club)).Contains("secret"))
                throw new Exception("NAS profile selection or credential leak");
            Directory.Delete(exports);File.WriteAllText(exports,"blocked");
            try{await storage.Forget(club,default);throw new Exception("Invalid destination accepted");}catch(InvalidDataException){}
            if(storage.Read(club).Local)throw new Exception("NAS forgotten before local probe");
            File.Delete(exports);
            await storage.Forget(club,default);
            if(!storage.Read(club).Local||File.Exists(config)||storage.Revision(club)!=revision||
                (await storage.Preview(club,"test/a.txt",default)).Content!="local file")
                throw new Exception("Failed to restore local files after switching back");
            Console.WriteLine("PASS: optional NAS, local club files, isolation, cache, trash, launcher package and safe switching");
        }finally{Directory.Delete(root,true);}
    }
}
