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
    internal ServiceHeartbeat Capabilities(ServiceHeartbeat req){
        if(!req.ClubNetworkInstallers||!req.CombinedNetworkReady)return req;
        var zapret=req.ApexNetworkReady||Read("zapret")!=null;
        return req with{ApexNetworkReady=zapret,WarpFallbackReady=zapret&&(req.WarpFallbackReady||Read("warp")!=null)};
    }
    internal static void SelfTest(){
        var directory=Path.Combine(Path.GetTempPath(),"f5-installer-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try{
            var packages=new NetworkPackages(directory);
            var service=new ServiceHeartbeat(ClubNetworkInstallers:true,CombinedNetworkReady:true);
            foreach(var product in new[]{"warp","zapret"}){
                var file=packages.PathFor(product,".msi");
                File.WriteAllText(file,"fixture");
                var hash=new string('A',64);
                InstallerProtocol.Write(packages.PathFor(product,".json"),new NetworkInstaller(product,"Fixture",hash,hash,hash,7));
                if(packages.Read(product)==null||packages.Capabilities(service).WarpFallbackReady!=(product=="zapret"))
                    throw new Exception("Network installation order");
            }
            if(packages.Capabilities(service with{ClubNetworkInstallers=false}).ApexNetworkReady||
                NetworkInstaller.InScope("fix-apex-network","warp")||NetworkInstaller.InScope("inventory","zapret")||
                !NetworkInstaller.InScope("fix-apex-warp","warp")||!NetworkInstaller.InScope("fix-apex-warp","zapret")||
                packages.Read("../zapret")!=null)throw new Exception("Network installation scope");
            File.AppendAllText(packages.PathFor("zapret",".msi"),"changed");
            if(packages.Capabilities(service).WarpFallbackReady)throw new Exception("Wrong package size accepted");
            Console.WriteLine("PASS: club MSI manifest, size, capabilities and network task scope");
        }finally{Directory.Delete(directory,true);}
    }
    internal IResult Get(string product,string item){
        if(Read(product) is not {} spec)return Results.NotFound();
        if(item=="manifest")return Results.Ok(spec);
        if(item!=spec.Sha256)return Results.Conflict();
        try{return Results.File(File.OpenRead(PathFor(product,".msi")),"application/octet-stream");}
        catch(IOException){return Results.Conflict();}
    }
}
