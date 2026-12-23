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

    internal static async Task Lighting(Action<string> record,ILogger log,CancellationToken ct){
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
