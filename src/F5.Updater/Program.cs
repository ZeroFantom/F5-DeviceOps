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

internal static class Program {
    static async Task<int> Main(string[] args) {
        if(args.SequenceEqual(new[]{"--self-test"})) { Package.SelfTest(); Updater.RecoverySelfTest(); ReleaseTrust.SelfTest(); BootstrapPairing.SelfTest(); Console.WriteLine("Updater self-test OK"); return 0; }
        if(args.Length!=0)return 2;
        using var id=WindowsIdentity.GetCurrent();
        if(!new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator))return 3;
        try { if(!Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Service")))return await FirstRun.Run(); await new Updater().Run(); return 0; }
        catch(Exception e) { ComponentEventSpool.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Service"),"updater","updater-failed");Console.Error.WriteLine("Updater failed: "+e.GetType().Name+". Check update state and rollback before retrying."); return 1; }
    }
}
record Config(string Server,string Id,string Token,bool AllowInsecureLab);
record Target(string Version,string State,bool Busy);
record Manifest(int Schema,string Version,string Architecture,long Size,string Sha256,string[] Components);
record ComponentFingerprint(string Name,int Files,long Bytes,string Sha256);
record Transaction(string Version,string Previous,bool Restored=false,ComponentFingerprint[]? Originals=null);
record Report(string Version,string State,string Detail);
static class Package {
    internal static readonly string[] Parts=["agent","service"];
    internal static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    internal const long MaxArchive=1073741824, MaxExpanded=3221225472;
    internal static bool ValidVersion(string? value)=>ReleaseVersion.UpdateCompatible(value);
    internal static T Read<T>(string p)=>JsonSerializer.Deserialize<T>(File.ReadAllText(p),Json)??throw new InvalidDataException("Invalid JSON");
    internal static Manifest Verify(byte[] manifest,byte[] sig,string publicKey,string version){
        using var rsa=RSA.Create();rsa.FromXmlString(publicKey);
        if(rsa.KeySize<3072||!rsa.VerifyData(manifest,sig,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))throw new InvalidDataException("Release signature invalid");
        var m=JsonSerializer.Deserialize<Manifest>(manifest,Json)??throw new InvalidDataException("Missing manifest");
        if(m.Schema!=1||m.Version!=version||!ValidVersion(version)||m.Architecture!="win-x64"||m.Size<=0||m.Size>MaxArchive||m.Sha256 is not {Length:64}||!m.Sha256.All(Uri.IsHexDigit)||m.Components==null||!m.Components.SequenceEqual(Parts))throw new InvalidDataException("Invalid signed manifest");return m;
    }
    internal static string EntryPath(string root,string name){
        var n=name.Replace('\\','/');var s=n.TrimEnd('/').Split('/');
        if(n.StartsWith('/')||s.Length<2||!Parts.Contains(s[0],StringComparer.Ordinal)||s.Any(x=>x.Length==0||x is "." or ".."||x.EndsWith('.')||x.EndsWith(' ')||x.Any(c=>c<32||":*?\"<>|".Contains(c))||Regex.IsMatch(x.Split('.')[0],@"\A(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])\z",RegexOptions.IgnoreCase)))throw new InvalidDataException("Invalid ZIP entry");
        var path=Path.GetFullPath(Path.Combine(root,Path.Combine(s)));if(!path.StartsWith(Path.GetFullPath(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("ZIP traversal");return path;
    }
    internal static void Extract(string archive,string root,string version){
        Directory.CreateDirectory(root);using var z=ZipFile.OpenRead(archive);long total=0;var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(z.Entries.Count>30000)throw new InvalidDataException("Too many ZIP entries");
        foreach(var e in z.Entries){var path=EntryPath(root,e.FullName);if(!seen.Add(path)||((e.ExternalAttributes>>16)&0xF000)==0xA000||((e.ExternalAttributes&0x400)!=0))throw new InvalidDataException("Duplicate or linked ZIP entry");checked{total+=e.Length;}if(total>MaxExpanded)throw new InvalidDataException("Expanded archive exceeds limit");if(e.FullName.EndsWith('/')||e.FullName.EndsWith('\\')){Directory.CreateDirectory(path);continue;}Directory.CreateDirectory(Path.GetDirectoryName(path)!);e.ExtractToFile(path,false);}
        foreach(var part in Parts)RequireComponent(Path.Combine(root,part),part,version);
    }
    internal static void RequireComponent(string path,string part,string version){
        if(!Parts.Contains(part,StringComparer.Ordinal)||!Directory.Exists(path))throw new IOException("Missing component directory: "+part);
        var name=part=="agent"?"F5.Agent":"F5.Service";
        foreach(var file in new[]{name+".exe",name+".dll",name+".deps.json",name+".runtimeconfig.json","F5.Shared.dll","coreclr.dll","hostfxr.dll","hostpolicy.dll"})
            if(!File.Exists(Path.Combine(path,file)))throw new IOException("Incomplete component: "+part+"/"+file);
        foreach(var assembly in new[]{name,"F5.Shared"}){
            var metadata=System.Reflection.AssemblyName.GetAssemblyName(Path.Combine(path,assembly+".dll"));
            if(metadata.Name!=assembly||metadata.Version?.ToString(3)!=version)throw new InvalidDataException("Component version mismatch: "+part+"/"+assembly);
        }
    }
    internal static void SelfTest(){var root=Path.Combine(Path.GetTempPath(),"F5-updater-test");_ = EntryPath(root,"agent/F5.Agent.exe");foreach(var bad in new[]{"agent/../bad.exe","/agent/a","service/a:stream","agent/CON.exe","agent/a. ","agent//a","updater/x"}){try{EntryPath(root,bad);throw new Exception("Accepted unsafe path: "+bad);}catch(InvalidDataException){}}using var rsa=RSA.Create(3072);if(!ValidVersion("1.1.0")||!ReleaseVersion.ServiceCompatible("1.1.0")||!MaintenanceJobs.SupportsFullscreen("1.1.0")||!MaintenanceJobs.SupportsSoftwareRefresh("1.1.0")||!MaintenanceJobs.SupportsRestart("1.1.0")||!MaintenanceJobs.SupportsSteamUpdate("1.1.0")||!LauncherReview.Supports("1.1.0")||!DeviceTests.Supports("1.1.0")||!ValidVersion("1.0.0")||!ValidVersion("0.9.9")||!ReleaseVersion.ServiceCompatible("1.0.0")||!MaintenanceJobs.SupportsFullscreen("1.0.0")||!MaintenanceJobs.SupportsSoftwareRefresh("1.0.0")||!MaintenanceJobs.SupportsRestart("1.0.0")||!MaintenanceJobs.SupportsSteamUpdate("1.0.0")||!LauncherReview.Supports("1.0.0")||!DeviceTests.Supports("1.0.0"))throw new Exception("Stable protocol compatibility");foreach(var badVersion in new[]{"0.9.4","0.9.05","1.0.1","1.1.1","1.2.0","2.0.0","1.0.0.0","1.0.0-beta","01.0.0"})if(ValidVersion(badVersion))throw new Exception("Unexpected release version: "+badVersion);var stable=JsonSerializer.SerializeToUtf8Bytes(new Manifest(1,"1.0.0","win-x64",1,new string('A',64),Parts),Json);var stableSig=rsa.SignData(stable,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);Verify(stable,stableSig,rsa.ToXmlString(false),"1.0.0");var next=JsonSerializer.SerializeToUtf8Bytes(new Manifest(1,"1.1.0","win-x64",1,new string('A',64),Parts),Json);Verify(next,rsa.SignData(next,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1),rsa.ToXmlString(false),"1.1.0");try{Verify(stable,stableSig,rsa.ToXmlString(false),"0.9.9");throw new Exception("Manifest version substitution accepted");}catch(InvalidDataException){}var data=JsonSerializer.SerializeToUtf8Bytes(new Manifest(1,"0.9.5","win-x64",1,new string('A',64),Parts),Json);var sig=rsa.SignData(data,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);Verify(data,sig,rsa.ToXmlString(false),"0.9.5");sig[0]^=1;try{Verify(data,sig,rsa.ToXmlString(false),"0.9.5");throw new Exception("Accepted invalid signature");}catch(InvalidDataException){}}
}
sealed class Updater {
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Service");
    static readonly string Agent=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent");
    static readonly string Up=Path.Combine(Root,"updater"), Stage=Path.Combine(Up,"stage"), Backup=Path.Combine(Up,"backup"), Tx=Path.Combine(Up,"transaction.json"), Current=Path.Combine(Up,"version.txt"), Result=Path.Combine(Up,"result.json");
    static readonly (string Name,string Live)[] Parts=[("service",Path.Combine(Root,"bin")),("agent",Agent)];
    static void CheckTree(string path){if(!Directory.Exists(path))return;if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Reparse point: "+Path.GetFileName(path));foreach(var f in Directory.EnumerateFiles(path))if((File.GetAttributes(f)&FileAttributes.ReparsePoint)!=0)throw new IOException("Reparse file");foreach(var d in Directory.EnumerateDirectories(path))CheckTree(d);}
    static void DeleteTree(string path){if(Directory.Exists(path)){CheckTree(path);Directory.Delete(path,true);}}
    static void Atomic(string path,string content){var temp=path+".tmp";using(var f=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None)){var b=System.Text.Encoding.UTF8.GetBytes(content);f.Write(b);f.Flush(true);}File.Move(temp,path,true);}
    static void Save<T>(string path,T value)=>Atomic(path,JsonSerializer.Serialize(value,Package.Json));
    static FileStream Lock(string path)=>new(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    static bool Running(string name){var processes=Process.GetProcessesByName(name);try{return processes.Length>0;}finally{foreach(var p in processes)p.Dispose();}}
    static bool AutomationBusy()=>Running("F5.Automation")||Directory.Exists(Path.Combine(Root,"automation"))&&Directory.EnumerateFiles(Path.Combine(Root,"automation")).Any(f=>f.EndsWith(".request.json")||f.EndsWith(".claimed.json")||Path.GetFileName(f)=="studio.claim");
    static bool Busy()=>Running("F5.Agent")||AutomationBusy();
    static string PausePath=>Path.Combine(Agent,UpdatePause.FileName);
    static dynamic? AgentTask(){try{var cls=Type.GetTypeFromProgID("Schedule.Service");if(cls==null)return null;dynamic svc=Activator.CreateInstance(cls)!;svc.Connect();dynamic task=svc.GetFolder("\\").GetTask("F5DeviceOpsAgent");dynamic def=task.Definition;if((int)def.Actions.Count!=1||(int)def.Principal.LogonType!=3||(int)def.Principal.RunLevel!=0)return null;dynamic action=def.Actions.Item(1);return ((string)action.Path).Equals(Path.Combine(Agent,"F5.Agent.exe"),StringComparison.OrdinalIgnoreCase)&&(string)action.Arguments=="--tray --managed"?task:null;}catch{return null;}}
    static void ResumeAgent(){if(File.Exists(PausePath))File.Delete(PausePath);if(!File.Exists(Tx)&&!Busy()){try{dynamic? task=AgentTask();if(task!=null)task.Run(null);}catch(Exception e){ComponentEventSpool.Add(Root,"updater","updater-agent-resume-failed");Console.Error.WriteLine("Agent resume not confirmed: "+e.GetType().Name);}}}
    static async Task<bool> PauseAgent(){if(!Busy())return true;if(AutomationBusy()||AgentTask()==null)return false;
        var marker=new UpdatePause(Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow.AddMinutes(2));Atomic(PausePath,JsonSerializer.Serialize(marker));
        for(int i=0;i<30;i++){await Task.Delay(2000);if(!Busy())return true;if(AutomationBusy())return false;}
        return false;
    }
    static void Service(bool start){
        using var sc=new ServiceController("F5DeviceOpsService");sc.Refresh();var desired=start?ServiceControllerStatus.Running:ServiceControllerStatus.Stopped;
        if(sc.Status==desired)return;
        if(start){
            if(sc.Status==ServiceControllerStatus.StartPending){sc.WaitForStatus(desired,TimeSpan.FromSeconds(30));return;}
            if(sc.Status!=ServiceControllerStatus.Stopped)sc.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(30));
            sc.Start();
        }else{
            if(sc.Status==ServiceControllerStatus.StartPending)sc.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(30));
            sc.Refresh();if(sc.Status==ServiceControllerStatus.Stopped)return;if(sc.Status!=ServiceControllerStatus.StopPending)sc.Stop();
        }
        sc.WaitForStatus(desired,TimeSpan.FromSeconds(30));
    }
    static void AgentAcl(){var acl=new DirectorySecurity();acl.SetAccessRuleProtection(true,false);foreach(var (sid,rights) in new[]{("S-1-5-18",FileSystemRights.FullControl),("S-1-5-32-544",FileSystemRights.FullControl),("S-1-5-32-545",FileSystemRights.ReadAndExecute)})acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),rights,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));new DirectoryInfo(Agent).SetAccessControl(acl);}
    static bool HealthMarker(string version,DateTimeOffset now,string path){
        try{using var doc=JsonDocument.Parse(File.ReadAllText(path));var h=doc.RootElement;return h.GetProperty("version").GetString()==version&&h.GetProperty("utc").GetDateTimeOffset() is var utc&&utc<=now.AddSeconds(5)&&utc>=now.AddSeconds(-45);}
        catch(Exception e) when(e is IOException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or UnauthorizedAccessException){return false;}
    }
    static async Task<bool> Health(string version){for(int i=0;i<30;i++){await Task.Delay(2000);using var sc=new ServiceController("F5DeviceOpsService");try{if(sc.Status==ServiceControllerStatus.Running&&HealthMarker(version,DateTimeOffset.UtcNow,Path.Combine(Root,"service-health.json")))return true;}catch(InvalidOperationException){}}return false;}
    /// <summary>Отпечаток имён, размеров и SHA-256 всех файлов исходного компонента.</summary>
    static ComponentFingerprint Fingerprint(string path,string name){
        if(!Directory.Exists(path))throw new IOException("Missing original component");
        CheckTree(path);
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var files=Directory.EnumerateFiles(path,"*",SearchOption.AllDirectories)
            .Select(f=>(File:f,Relative:Path.GetRelativePath(path,f).Replace('\\','/')))
            .OrderBy(f=>f.Relative,StringComparer.Ordinal).Take(30001).ToArray();
        if(files.Length is <1 or >30000)throw new IOException("Invalid original file count");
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
    static void RequireFingerprint(string path,string name,ComponentFingerprint[]? originals){
        // Legacy transactions did not contain fingerprints; retain their original validation path.
        if(originals==null)return;
        var expected=originals.Single(x=>x.Name==name);
        if(Fingerprint(path,name)!=expected)throw new InvalidDataException("Original component integrity mismatch: "+name);
    }
    static void CheckRecovery((string Name,string Live)[] parts,string backup,string previous,Action<string,string,string> verify,ComponentFingerprint[]? originals=null){
        // Validate ALL original components before removing any live directory.
        foreach(var p in parts){
            var old=Path.Combine(backup,p.Name);var source=Directory.Exists(old)?old:p.Live;
            CheckTree(source);verify(source,p.Name,previous);RequireFingerprint(source,p.Name,originals);
        }
    }
    static void RestoreComponents((string Name,string Live)[] parts,string backup,string previous,Action<string,string,string> verify,ComponentFingerprint[]? originals=null){
        CheckRecovery(parts,backup,previous,verify,originals);
        foreach(var p in parts){
            var old=Path.Combine(backup,p.Name);
            if(!Directory.Exists(old))continue;
            // Keep the original in backup until replacement deletion succeeds. A crash
            // before Directory.Move leaves a recoverable original; a crash afterward
            // is recognized by the validated previous version in the live directory.
            DeleteTree(p.Live);Directory.Move(old,p.Live);
        }
        foreach(var p in parts){verify(p.Live,p.Name,previous);RequireFingerprint(p.Live,p.Name,originals);}
    }
    static void ValidateTransaction(Transaction t){
        if(!Package.ValidVersion(t.Version)||!Package.ValidVersion(t.Previous)||Version.Parse(t.Version)<=Version.Parse(t.Previous))throw new IOException("Invalid recovery transaction");
        if(t.Originals!=null&&(t.Originals.Length!=Parts.Length||t.Originals.Any(x=>x==null||
            !Parts.Any(p=>p.Name==x.Name)||x.Files is <1 or >30000||x.Bytes<0||x.Bytes>Package.MaxExpanded||
            x.Sha256 is not {Length:64}||!x.Sha256.All(Uri.IsHexDigit))||
            t.Originals.Select(x=>x.Name).Distinct(StringComparer.Ordinal).Count()!=Parts.Length))
            throw new InvalidDataException("Invalid original component fingerprints");
    }
    static void VerifyRestored(Transaction t){
        ValidateTransaction(t);if(File.ReadAllText(Current).Trim()!=t.Previous)throw new IOException("Restored version marker mismatch");
        foreach(var p in Parts){CheckTree(p.Live);Package.RequireComponent(p.Live,p.Name,t.Previous);RequireFingerprint(p.Live,p.Name,t.Originals);}
    }
    static void RestoreLocal(Transaction t){
        ValidateTransaction(t);if(Busy())throw new IOException("Recovery requires idle PC");
        using var gate=Lock(Path.Combine(Root,"operation.lock"));
        CheckRecovery(Parts,Backup,t.Previous,Package.RequireComponent,t.Originals);
        Service(false);RestoreComponents(Parts,Backup,t.Previous,Package.RequireComponent,t.Originals);
        AgentAcl();Atomic(Current,t.Previous);File.Delete(Path.Combine(Root,"service-health.json"));
        // Commit the local restore before waiting for remote confirmation. A later run
        // must not stop or swap the already restored service merely because the server is offline.
        VerifyRestored(t);Save(Tx,t with{Restored=true});
    }
    static async Task ConfirmRollback(Transaction t,string detail){
        ValidateTransaction(t);
        if(!t.Restored)RestoreLocal(t);
        else VerifyRestored(t);
        Service(true);
        if(!await Health(t.Previous))throw new IOException("Previous binaries restored; waiting for server heartbeat, recovery journal retained");
        Save(Result,new Report(t.Version,"rolled-back",detail));File.Delete(Tx);
    }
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
    internal async Task Run(){CheckTree(Root);CheckTree(Agent);using var run=Lock(Path.Combine(Up,"run.lock"));
        if(File.Exists(Path.Combine(Root,"migration.json"))||File.Exists(Path.Combine(Up,"self-repair.json")))return;
        // Recovery is local and must not depend on network availability.
        if(File.Exists(Tx)){var t=Package.Read<Transaction>(Tx);ValidateTransaction(t);if(!t.Restored&&!await PauseAgent()){ResumeAgent();return;}try{await ConfirmRollback(t,"Recovered previous binaries");}finally{ResumeAgent();}}
        else if(File.Exists(PausePath))ResumeAgent();
        var cfg=Package.Read<Config>(Path.Combine(Root,"settings.json"));if(!Uri.TryCreate(cfg.Server,UriKind.Absolute,out var uri)||uri.Scheme is not ("https" or "http")||(uri.Scheme!="https"&&!(uri.IsLoopback&&cfg.AllowInsecureLab))||uri.AbsolutePath!="/"||uri.UserInfo.Length!=0||uri.Query.Length!=0||uri.Fragment.Length!=0||!Guid.TryParseExact(cfg.Id,"N",out _)||cfg.Token is not {Length:64}||!cfg.Token.All(Uri.IsHexDigit))throw new InvalidDataException("Invalid service settings");
        using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){BaseAddress=new Uri(uri.GetLeftPart(UriPartial.Authority)+"/api/v1/service/"+cfg.Id+"/release/"),Timeout=TimeSpan.FromMinutes(15)};http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",cfg.Token);
        async Task<bool> Fetch(string path,string file,long limit){using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(15));using var r=await http.GetAsync(path,HttpCompletionOption.ResponseHeadersRead,cts.Token);if(r.StatusCode==HttpStatusCode.NoContent)return false;r.EnsureSuccessStatusCode();if(r.Content.Headers.ContentLength>limit)throw new IOException("Download exceeds limit");await using var src=await r.Content.ReadAsStreamAsync(cts.Token);await using var dst=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);var buf=new byte[131072];long n=0;int count;while((count=await src.ReadAsync(buf,cts.Token))>0){n+=count;if(n>limit)throw new IOException("Download exceeds limit");await dst.WriteAsync(buf.AsMemory(0,count),cts.Token);}return true;}
        async Task Send(Report r,bool terminal=false){ComponentEventSpool.Add(Root,"updater","updater-"+r.State);using var response=await http.PostAsJsonAsync("report",r,Package.Json);if(terminal&&response.StatusCode==HttpStatusCode.Conflict)return;response.EnsureSuccessStatusCode();}
        async Task Flush(){if(!File.Exists(Result))return;await Send(Package.Read<Report>(Result),true);File.Delete(Result);}
        await Flush();DeleteTree(Stage);Directory.CreateDirectory(Stage);var targetPath=Path.Combine(Stage,"target.json");if(!await Fetch("../release",targetPath,8192))return;var target=Package.Read<Target>(targetPath);var v=target.Version;if(!Package.ValidVersion(v))throw new InvalidDataException("Invalid target version");var previous=File.ReadAllText(Current).Trim();if(!Package.ValidVersion(previous))throw new InvalidDataException("Invalid installed version");
        async Task Finish(string state,string detail){Save(Result,new Report(v,state,detail.Length>1000?detail[..1000]:detail));await Flush();}
        if(Version.Parse(v)<Version.Parse(previous)){await Finish("failed","Downgrades are not accepted");return;}if(v==previous){await Finish("completed","Already installed");return;}if(target.State=="applying")throw new IOException("Interrupted rollout requires review");
        if(target.Busy||AutomationBusy()||(Busy()&&AgentTask()==null)){await Send(new(v,"waiting","Wait for a free PC and a managed Agent"));return;}
        FileStream? gate=null;bool committed=false,pauseRequested=false;try{
            await Send(new(v,"downloading","Downloading signed release"));var mp=Path.Combine(Stage,"manifest.json");var sp=Path.Combine(Stage,"manifest.sig");var zip=Path.Combine(Stage,"bundle.zip");if(!await Fetch(v+"/manifest.json",mp,16384)||!await Fetch(v+"/manifest.sig",sp,1024))throw new IOException("Missing manifest");var m=Package.Verify(File.ReadAllBytes(mp),File.ReadAllBytes(sp),File.ReadAllText(Path.Combine(Up,"release-public.xml")),v);
            if(!await Fetch(v+"/bundle.zip",zip,m.Size)||new FileInfo(zip).Length!=m.Size)throw new IOException("Size mismatch");using(var f=File.OpenRead(zip))if(!Convert.ToHexString(SHA256.HashData(f)).Equals(m.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Hash mismatch");var files=Path.Combine(Stage,"files");Package.Extract(zip,files,v);
            pauseRequested=Busy();if(!await PauseAgent()){await Send(new(v,"waiting","Agent is active, a game or local maintenance is running"));return;}
            try{gate=Lock(Path.Combine(Root,"operation.lock"));}catch(IOException){await Send(new(v,"waiting","Service busy"));return;}if(Busy()){await Send(new(v,"waiting","Interactive components active"));return;}
            foreach(var p in Parts)Package.RequireComponent(p.Live,p.Name,previous);
            var originals=Parts.Select(p=>Fingerprint(p.Live,p.Name)).ToArray();
            DeleteTree(Backup);Directory.CreateDirectory(Backup);Save(Tx,new Transaction(v,previous,Originals:originals));await Send(new(v,"applying","Replacing binaries"));Service(false);
            CheckRecovery(Parts,Backup,previous,Package.RequireComponent,originals);
            foreach(var p in Parts){Directory.Move(p.Live,Path.Combine(Backup,p.Name));Directory.Move(Path.Combine(files,p.Name),p.Live);}AgentAcl();File.Delete(Path.Combine(Root,"service-health.json"));gate.Dispose();gate=null;Service(true);if(!await Health(v))throw new IOException("New heartbeat not confirmed");Atomic(Current,v);Save(Result,new Report(v,"completed","Service heartbeat confirmed"));File.Delete(Tx);committed=true;await Flush();DeleteTree(Stage);
        }catch(Exception e){gate?.Dispose();gate=null;if(committed||File.Exists(Result)&&!File.Exists(Tx))throw;if(File.Exists(Tx)){var t=Package.Read<Transaction>(Tx);await ConfirmRollback(t,"Previous binaries restored: "+e.GetType().Name);await Flush();}else await Finish("failed",e.GetType().Name+": update not applied");throw;}finally{gate?.Dispose();if(pauseRequested||File.Exists(PausePath))ResumeAgent();}
    }
}
