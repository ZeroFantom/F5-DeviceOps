using F5.Shared;
using Microsoft.Extensions.Logging;

// Runs in the replacement service as well, so older Updaters need no new command.
// A health heartbeat can arrive before Updater commits or rolls back its changes.
internal static class StationProvisioning {
    internal static bool Ready(string root,Uri server,bool lab)=>
        server.Scheme==Uri.UriSchemeHttps&&!lab&&
        !File.Exists(Path.Combine(root,"updater","transaction.json"))&&
        !File.Exists(Path.Combine(root,"migration.json"))&&
        !File.Exists(Path.Combine(root,ManagedInstallChannel.PendingFile));

    // An on-demand fallback can arrive while the service is still preparing
    // the machine at logon. Only one installer transaction may own the staging tree.
    static readonly SemaphoreSlim installers=new(1,1);
    internal static async Task Lighting(Action<string> record,ILogger log,CancellationToken ct){
        await installers.WaitAsync(ct);
        try{await StartLighting(record,log,ct);}
        finally{installers.Release();}
    }

    internal static async Task<bool> PrepareFallback(Uri server,bool lab,Action<string> record,ILogger log,CancellationToken ct){
        await installers.WaitAsync(ct);
        try{
            if(!Ready(Operations.Root,server,lab))return false;
            if(!OpenRgbPackage.Available()||OpenRgbMachine.Status()!="ready"||!OpenRgbPackage.DriverActive())
                await OpenRgbPackage.Prepare(record,log,ct);
            ct.ThrowIfCancellationRequested();
            return Ready(Operations.Root,server,lab)&&OpenRgbPackage.Available();
        }finally{installers.Release();}
    }

    static async Task StartLighting(Action<string> record,ILogger log,CancellationToken ct){
        // Install prerequisites sequentially. Both installers may need Windows Installer.
        try{
            var result=await RgbSdkProvisioning.PrepareMachine(ct,
                installRuntime:()=>RgbRuntime.Install(ct,()=>record("rgb-sdk-reboot")));
            if(result.State!="completed"){
                log.LogWarning("RGB SDK: {Details}",result.Summary);
                record("rgb-sdk-failed");
            }
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){return;}
        catch(Exception e){
            log.LogWarning("RGB SDK: {Type}",e.GetType().Name);
            record("rgb-sdk-failed");
        }
        if(!ct.IsCancellationRequested)await OpenRgbPackage.Prepare(record,log,ct);
    }

    internal static void SelfTest(){
        var prepare=new LocalAgentRequest("","","RGB","prepare",null);
        if(!OpenRgbMachine.IsSwitch(prepare)||LocalTransport.Valid(prepare)||
           OpenRgbMachine.IsSwitch(prepare with{Body="file"})||OpenRgbMachine.IsSwitch(prepare with{GuestToken="guest"})||
           OpenRgbMachine.IsSwitch(prepare with{HubSupported=true})||OpenRgbMachine.IsSwitch(prepare with{Path="install"}))
            throw new InvalidOperationException("RGB preparation command scope");
        var root=Directory.CreateTempSubdirectory("f5-preparation-");
        try{
            Directory.CreateDirectory(Path.Combine(root.FullName,"updater"));
            var server=new Uri("https://localhost/");
            bool Enabled()=>Ready(root.FullName,server,false);
            if(!Enabled()||Ready(root.FullName,server,true)||Ready(root.FullName,new("http://localhost/"),false))
                throw new InvalidOperationException("Managed HTTPS provisioning");
            foreach(var name in new[]{"updater/transaction.json","migration.json",ManagedInstallChannel.PendingFile}){
                var path=Path.Combine(root.FullName,name);
                File.WriteAllText(path,"pending");
                if(Enabled())throw new InvalidOperationException("Installation before commit");
                File.Delete(path);
                if(!Enabled())throw new InvalidOperationException("Preparation missed after commit");
            }
            Console.WriteLine("PASS: provisioning waits for enrollment, migration and updater commit");
        }finally{root.Delete(true);}
    }
}
