using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using F5.Shared;

sealed partial class Updater {
    sealed record SelfRelease(string Version,int Protocol,bool Busy);
    sealed record SelfStage(int Schema,string Version,string Sha256,string UpdaterHash);
    static bool NewerSelfVersion(string? version,string current)=>version!=null&&ReleaseVersion.UpdateCompatible(version)&&
        ReleaseVersion.UpdateCompatible(current)&&Version.Parse(version).Major==1&&Version.Parse(version)>Version.Parse(current);
    // Verify and extract into protected staging, then arm a separate SYSTEM task.
    // The handoff rechecks the entire signed kit before any mutation.
    async Task StageSelfRelease(HttpClient http){
        if(File.Exists(Tx)||File.Exists(Path.Combine(Up,"self-repair.json"))||File.Exists(Path.Combine(Root,"migration.json")))return;
        using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(15));var ct=cts.Token;
        using var response=await http.GetAsync("../updater-release",ct);
        if(response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound)return;
        response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentLength>8192)throw new IOException("Updater target size");
        await using var targetStream=await response.Content.ReadAsStreamAsync(ct);
        using var targetBytes=new MemoryStream();var buf=new byte[4096];int read;
        while((read=await targetStream.ReadAsync(buf,ct))>0){if(targetBytes.Length+read>8192)throw new IOException("Updater target size");targetBytes.Write(buf,0,read);}
        var target=System.Text.Json.JsonSerializer.Deserialize<SelfRelease>(targetBytes.ToArray(),Package.Json);
        if(target==null||target.Protocol!=1||target.Busy||!NewerSelfVersion(target.Version,ReleaseVersion.Current))return;
        if(!UpdateSessionGuard.SelfUpdateAllowed()||AutomationBusy()||!(await ReleaseSafetyClient.Check(http,"updater",target.Version,null)).Allowed)return;
        var key=Package.ReadText(Path.Combine(Up,"release-public.xml"),16384);
        if(File.Exists(SelfLastResult)){
            var prior=Package.Read<HandoffResult>(SelfLastResult);
            if(prior.Schema!=1||!ReleaseVersion.UpdateCompatible(prior.Version)||prior.State is not ("completed" or "rolled-back"))throw new InvalidDataException("Invalid last handoff result");
            if(Version.Parse(target.Version)<=Version.Parse(prior.Version))return;
        }
        var root=Path.Combine(Up,"self-stage");CheckTree(root);
        var stage=Path.Combine(root,"pending");var receipt=Path.Combine(stage,"verified.json");
        if(File.Exists(receipt)){
            // Never replace a previously verified pending operation silently.
            var prior=Package.Read<SelfStage>(receipt);
            if(prior.Schema!=1||prior.Version!=target.Version||!NewerSelfVersion(prior.Version,ReleaseVersion.Current))throw new IOException("Staged updater requires review");
            ArmHandoff(prior,key);return;
        }
        if(Directory.Exists(stage))throw new IOException("Incomplete updater staging requires review");
        Directory.CreateDirectory(root);
        var work=Path.Combine(root,"download");DeleteTree(work);Directory.CreateDirectory(work);
        try{
            async Task Fetch(string name,long limit){
                if(!(await ReleaseSafetyClient.Check(http,"updater",target.Version,null,ct)).Allowed)throw new IOException("Persistence gate");
                using var r=await http.GetAsync("../updater-release/"+target.Version+"/"+name,HttpCompletionOption.ResponseHeadersRead,ct);
                r.EnsureSuccessStatusCode();if(r.Content.Headers.ContentLength>limit)throw new IOException("Updater download size");
                await using var src=await r.Content.ReadAsStreamAsync(ct);
                await using var dst=new FileStream(Path.Combine(work,name),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                var buffer=new byte[131072];long n=0;int count;
                while((count=await src.ReadAsync(buffer,ct))>0){n+=count;if(n>limit)throw new IOException("Updater download size");await dst.WriteAsync(buffer.AsMemory(0,count),ct);}
                if(n==0)throw new IOException("Empty updater file");dst.Flush(true);
            }
            await Fetch("transition.json",16384);await Fetch("transition.sig",1024);
            var m=UpdaterTransitionKit.VerifyManifest(File.ReadAllBytes(Path.Combine(work,"transition.json")),File.ReadAllBytes(Path.Combine(work,"transition.sig")),key,target.Version);
            await Fetch("transition.zip",m.Size);
            using(var zip=new FileStream(Path.Combine(work,"transition.zip"),FileMode.Open,FileAccess.Read,FileShare.Read))
                UpdaterTransitionKit.ExtractVerified(zip,m,Path.Combine(work,"kit"),ct);
            Save(Path.Combine(work,"verified.json"),new SelfStage(1,m.Version,m.Sha256,m.UpdaterHash));
            Directory.Move(work,stage);
            ComponentEventSpool.Add(Root,"updater","updater-self-package-staged");
            if((await ReleaseSafetyClient.Check(http,"updater",target.Version,null,ct)).Allowed)ArmHandoff(Package.Read<SelfStage>(receipt),key);
        }finally{DeleteTree(work);}
    }
    internal static void SelfVersionTest(){
        if(!TerminalValid(new(1,"1.1.4","completed"),"1.1.4")||!TerminalValid(new(1,"1.1.4","rolled-back"),"1.1.3")||
            TerminalValid(new(1,"1.1.4","completed"),"1.1.3")||TerminalValid(new(1,"1.1.4","rolled-back"),"1.1.4")||
            TerminalValid(new(1,"1.1.4","unconfirmed"),"1.1.3")||TerminalValid(new(2,"1.1.4","completed"),"1.1.4"))
            throw new InvalidOperationException("Self-update terminal result contract");
        if(!NewerSelfVersion("1.2.0","1.1.3")||!NewerSelfVersion("1.1.4","1.1.3")||
            NewerSelfVersion("1.1.3","1.1.3")||NewerSelfVersion("1.1.2","1.1.3")||
            NewerSelfVersion("2.0.0","1.1.3")||NewerSelfVersion("1.01.4","1.1.3")||
            NewerSelfVersion("1.1.4-beta","1.1.3"))throw new InvalidOperationException("Self-update version contract");
    }
}
