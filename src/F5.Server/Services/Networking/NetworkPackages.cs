using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;

// Only server operators with filesystem access can publish packages.
sealed class NetworkPackages(string directory){
    string PathFor(string product,string suffix)=>Path.Combine(directory,product+suffix);
    internal NetworkInstaller? Read(string product){
        if(product is not ("zapret" or "warp"))return null;
        try{
            var json=PathFor(product,".json");
            if(!File.Exists(json))return null;
            LauncherWorkflow.RequireOrdinaryFile(json);
            if(new FileInfo(json).Length>4096)return null;
            var spec=InstallerProtocol.Read<NetworkInstaller>(json);
            if(spec?.Valid(product)!=true)return null;
            var file=PathFor(product,".msi");
            LauncherWorkflow.RequireOrdinaryFile(file);
            return new FileInfo(file).Length==spec.Bytes?spec:null;
        }catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException){return null;}
    }
    (bool Ready,string? Issue) Resolve(string product,string? evidence,bool builtIn,bool canFetch){
        // A local approval (or a local conflict) takes precedence. An available
        // server MSI alone cannot repair a different existing install.
        if(evidence=="local")return (builtIn,builtIn?null:"local");
        if(evidence=="checking")return (false,"checking");
        if(evidence=="blocked")return (false,"local");
        if(evidence!="absent"&&!CentralAssets.HashValid(evidence))return (false,"unconfirmed");
        if(canFetch&&Read(product) is {} package){
            if(evidence=="absent"||ApexNetworkPolicy.Matches(package.RuntimeSha256,evidence!))return (true,null);
            return (false,"mismatch");
        }
        if(canFetch&&!Absent(product))return (false,"package");
        return builtIn?(true,null):(false,product=="warp"&&evidence!="absent"?"signature":"unconfirmed");
    }
    internal ServiceHeartbeat Capabilities(ServiceHeartbeat req){
        req=req with{NetworkIssues=null};
        if(!req.CombinedNetworkReady)return req;
        if(req.NetworkProbe is {} probe){
            var z=Resolve("zapret",probe.Zapret,req.ApexNetworkReady,req.ClubNetworkInstallers);
            var w=Resolve("warp",probe.Warp,req.WarpFallbackReady,req.ClubNetworkInstallers);
            return req with{NetworkProbe=null,ApexNetworkReady=z.Ready,WarpFallbackReady=z.Ready&&w.Ready,
                NetworkIssues=z.Issue==null&&w.Issue==null?null:new(z.Issue,w.Issue)};
        }
        if(!req.ClubNetworkInstallers)return req;
        var zapret=req.ApexNetworkReady||Read("zapret")!=null;
        return req with{ApexNetworkReady=zapret,WarpFallbackReady=zapret&&(req.WarpFallbackReady||Read("warp")!=null)};
    }
    internal static void SelfTest(){
        var directory=Path.Combine(Path.GetTempPath(),"f5-installer-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try{
            var packages=new NetworkPackages(directory);
            var service=new ServiceHeartbeat(ClubNetworkInstallers:true,CombinedNetworkReady:true);
            if(packages.Get("warp","manifest",true) is not Microsoft.AspNetCore.Http.HttpResults.NoContent||
               packages.Get("warp","manifest") is Microsoft.AspNetCore.Http.HttpResults.NoContent||
               packages.Get("../warp","manifest",true) is Microsoft.AspNetCore.Http.HttpResults.NoContent)
                throw new Exception("Built-in package opt-in");
            foreach(var product in new[]{"warp","zapret"}){
                var file=packages.PathFor(product,".msi");
                File.WriteAllText(file,"fixture");
                if(packages.Get(product,"manifest",true) is Microsoft.AspNetCore.Http.HttpResults.NoContent)
                    throw new Exception("Incomplete club package silently ignored");
                var hash=new string('A',64);
                InstallerProtocol.Write(packages.PathFor(product,".json"),new NetworkInstaller(product,"Fixture",hash,hash,hash,7));
                if(packages.Read(product)==null||packages.Capabilities(service).WarpFallbackReady!=(product=="zapret"))
                    throw new Exception("Network installation order");
            }
            if(packages.Capabilities(service with{ClubNetworkInstallers=false}).ApexNetworkReady||
                NetworkInstaller.InScope(CommandId.FixApexNetwork,"warp")||NetworkInstaller.InScope("inventory","zapret")||
                !NetworkInstaller.InScope(CommandId.FixApexWarp,"warp")||!NetworkInstaller.InScope(CommandId.FixApexWarp,"zapret")||
                packages.Read("../zapret")!=null)throw new Exception("Network installation scope");
            var same=new string('a',64);
            var different=new string('B',64);
            ServiceHeartbeat Check(string zapret,string warp)=>packages.Capabilities(service with{
                ApexNetworkReady=true,WarpFallbackReady=true,NetworkProbe=new(zapret,warp)});
            if(!Check(same,"absent").WarpFallbackReady||!Check("local",same).WarpFallbackReady||
               Check(same,different) is not {ApexNetworkReady:true,WarpFallbackReady:false,NetworkIssues.Warp:"mismatch",NetworkProbe:null}||
               Check(different,same) is not {ApexNetworkReady:false,WarpFallbackReady:false,NetworkIssues.Zapret:"mismatch"}||
               Check("blocked",same).ApexNetworkReady||Check(same,"checking").WarpFallbackReady||
               Check(same,"invalid").WarpFallbackReady)
                throw new Exception("Existing local and centrally pinned network profiles");
            File.AppendAllText(packages.PathFor("zapret",".msi"),"changed");
            if(Check("absent",same).NetworkIssues?.Zapret!="package")throw new Exception("Damaged network manifest");
            if(packages.Capabilities(service).WarpFallbackReady)throw new Exception("Wrong package size accepted");
            Console.WriteLine("PASS: club MSI manifest, size, capabilities and network task scope");
        }finally{Directory.Delete(directory,true);}
    }
    // Built-in packages are opt-in per request. Never treat a broken or partial club profile as absent.
    bool Absent(string product){
        if(product is not ("zapret" or "warp"))return false;
        try{
            foreach(var ext in new[]{".json",".msi"}){
                try{_ = File.GetAttributes(PathFor(product,ext));return false;}
                catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
            }
            return true;
        }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
    }
    internal IResult Get(string product,string item,bool defaults=false){
        if(defaults&&item=="manifest"&&Absent(product))return Results.NoContent();
        if(Read(product) is not {} spec)return Results.NotFound();
        if(item=="manifest")return Results.Ok(spec);
        if(item!=spec.Sha256)return Results.Conflict();
        try{return Results.File(File.OpenRead(PathFor(product,".msi")),"application/octet-stream");}
        catch(IOException){return Results.Conflict();}
    }
}
