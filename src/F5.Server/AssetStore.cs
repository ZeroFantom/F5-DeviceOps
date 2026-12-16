using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using F5.Shared;

sealed class AssetStore {
    readonly string packages,scenarios;
    long nasWrites,nasRestores,nasFailures;
    readonly HashSet<string> mirrored=new(StringComparer.OrdinalIgnoreCase);
    public ClubStorage? Nas {get;set;}
    public Action<string>? Audit {get;set;}
    void Log(string message){try{Audit?.Invoke(message);}catch{}}
    async Task Mirror(string club,string file,Meta m,CancellationToken ct){
        if(Nas==null||Nas.NasRevision(club) is not {} revision)return;
        var k=club+"\n"+revision+"\n"+m.Sha256;if(mirrored.Contains(k))return;
        try{await using var src=Open(file);if(await Nas.MirrorPackage(club,m.Sha256,m.Size,src,ct)){Interlocked.Increment(ref nasWrites);Log("NAS cache: published "+m.Sha256[..12]);}if(mirrored.Count>=2000)mirrored.Clear();mirrored.Add(k);}
        catch(Exception) when(!ct.IsCancellationRequested){Interlocked.Increment(ref nasFailures);Log("NAS cache: mirror unavailable; using local cache");}
    }
    async Task<bool> Restore(string club,string file,Meta m,CancellationToken ct){
        if(Nas==null||Nas.Revision(club)==null)return false;
        var tmp=file+".part";
        try{
            await using(var dst=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,true)){if(!await Nas.RestorePackage(club,m.Sha256,m.Size,dst,ct))return false;await dst.FlushAsync(ct);}
            await using(var src=Open(tmp)){if(src.Length!=m.Size||!Convert.ToHexString(await SHA256.HashDataAsync(src,ct)).Equals(m.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("NAS hash mismatch");}
            File.Move(tmp,file);Interlocked.Increment(ref nasRestores);Log("NAS cache: verified restore "+m.Sha256[..12]);return true;
        }catch(Exception) when(!ct.IsCancellationRequested){Interlocked.Increment(ref nasFailures);Log("NAS cache: restore rejected; using vendor");return false;}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    readonly SemaphoreSlim gate=new(1,1);
    readonly object scenarioGate=new();
    readonly HttpClient http=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=Timeout.InfiniteTimeSpan};
    static readonly TimeSpan Ttl=TimeSpan.FromHours(6);
    const long Quota=12L*1024*1024*1024;
    public AssetStore(string root){packages=Path.Combine(root,"package-cache");scenarios=Path.Combine(root,"central-scenarios");Directory.CreateDirectory(packages);Directory.CreateDirectory(scenarios);http.DefaultRequestHeaders.UserAgent.ParseAdd("F5DeviceOps/0.4.3");foreach(var p in Directory.EnumerateFiles(packages,"*.part"))File.Delete(p);}
    record Meta(string Sha256,long Size,DateTimeOffset Stored);
    public record Cached(FileStream Stream,string Sha256,bool Hit);
    static async Task<bool> Verified(string file,Meta m,CancellationToken ct){
        if(!File.Exists(file))return false;
        await using var stream=Open(file);
        return stream.Length==m.Size&&Convert.ToHexString(await SHA256.HashDataAsync(stream,ct)).Equals(m.Sha256,StringComparison.OrdinalIgnoreCase);
    }
    public async Task<Cached> LauncherPackage(string club,string kind,PackageRequest request,CancellationToken cancel){
        if(!request.IsLauncherPackage(kind))throw new InvalidDataException("Invalid package identity");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(10));
        var ct=limit.Token;
        var meta=new Meta(request.Sha256!.ToUpperInvariant(),request.Size!.Value,DateTimeOffset.UtcNow);
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(club+"\n"+kind+"\n"+meta.Sha256)));
        var file=Path.Combine(packages,key+".exe");
        await gate.WaitAsync(ct);
        try{
            if(!await Verified(file,meta,ct)){
                File.Delete(file);
                MakeRoom(meta.Size);
                if(!await Restore(club,file,meta,ct))throw new IOException("Approved launcher package unavailable");
                InstallerProtocol.Write(file+".json",meta);
            }
            return new(Open(file),meta.Sha256,true);
        }finally{gate.Release();}
    }
    public async Task<Cached> Get(string club,string kind,Uri uri,CancellationToken cancel){
        if(!CentralAssets.AllowedUrl(kind,uri))throw new InvalidDataException("Недопустимый URL установщика");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);limit.CancelAfter(TimeSpan.FromMinutes(45));var ct=limit.Token;
        await gate.WaitAsync(ct);
        try{
            var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(kind+"\n"+uri.AbsoluteUri)));var file=Path.Combine(packages,key+".exe");var side=file+".json";
            if(File.Exists(side)){
                Meta? m=null;try{m=InstallerProtocol.Read<Meta>(side);}catch{Log("Package cache: invalid local metadata");}
                if(m!=null&&CentralAssets.HashValid(m.Sha256)&&m.Size>0&&m.Size<=CentralAssets.MaxPackage&&DateTimeOffset.UtcNow-m.Stored<Ttl){
                    if(await Verified(file,m,ct)){await Mirror(club,file,m,ct);return new(Open(file),m.Sha256,true);}
                    if(File.Exists(file))File.Delete(file);
                    if(Nas?.NasRevision(club)!=null){MakeRoom(m.Size);if(await Restore(club,file,m,ct))return new(Open(file),m.Sha256,true);}
                }
            }
            // Expired entries and incomplete publications are never served.
            foreach(var p in Directory.EnumerateFiles(packages,"*.exe"))if(p==file||!File.Exists(p+".json")||DateTime.UtcNow-File.GetLastWriteTimeUtc(p)>=Ttl){File.Delete(p);File.Delete(p+".json");}
            foreach(var receipt in Directory.EnumerateFiles(packages,"*.exe.json"))if(!File.Exists(receipt[..^5])&&DateTime.UtcNow-File.GetLastWriteTimeUtc(receipt)>=Ttl)File.Delete(receipt);
            MakeRoom(CentralAssets.MaxPackage);
            var part=file+".part";
            try{
                using var response=await VendorGet(kind,uri,ct);var size=response.Content.Headers.ContentLength;
                if(size is <=0 or >CentralAssets.MaxPackage||response.Content.Headers.ContentType?.MediaType?.Contains("html",StringComparison.OrdinalIgnoreCase)==true)throw new InvalidDataException("Недопустимый ответ производителя");
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);long count=0;
                await using(var dst=new FileStream(part,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    await using var src=await response.Content.ReadAsStreamAsync(ct);var buffer=new byte[128*1024];int n;
                    while((n=await src.ReadAsync(buffer,ct))>0){count+=n;if(count>CentralAssets.MaxPackage)throw new IOException("Пакет слишком большой");hash.AppendData(buffer,0,n);await dst.WriteAsync(buffer.AsMemory(0,n),ct);}await dst.FlushAsync(ct);
                }
                if(count==0||size.HasValue&&count!=size.Value)throw new IOException("Неполная загрузка");var sha=Convert.ToHexString(hash.GetHashAndReset());
                File.Move(part,file);var meta=new Meta(sha,count,DateTimeOffset.UtcNow);InstallerProtocol.Write(side,meta);await Mirror(club,file,meta,ct);return new(Open(file),sha,false);
            }finally{if(File.Exists(part))File.Delete(part);}
        }finally{gate.Release();}
    }
    void MakeRoom(long required){
        var files=Directory.EnumerateFiles(packages,"*.exe").OrderBy(File.GetLastWriteTimeUtc).ToArray();var total=files.Sum(p=>new FileInfo(p).Length);
        foreach(var old in files){if(total<=Quota-required)break;var bytes=new FileInfo(old).Length;File.Delete(old);total-=bytes;Log("Package cache: local eviction; receipt retained");}
        if(total>Quota-required)throw new IOException("Кеш заполнен");
    }
    static FileStream Open(string path)=>new(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
    async Task<HttpResponseMessage> VendorGet(string kind,Uri uri,CancellationToken ct){
        for(int i=0;i<5;i++){
            if(!CentralAssets.AllowedUrl(kind,uri))throw new InvalidDataException("Redirect outside vendor package allowlist");
            var r=await http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,ct);
            if((int)r.StatusCode is >=300 and <400){var next=r.Headers.Location;r.Dispose();if(next==null)throw new IOException("Redirect without location");uri=new Uri(uri,next);continue;}
            if(!r.IsSuccessStatusCode){var code=r.StatusCode;r.Dispose();throw new IOException($"Производитель: HTTP {(int)code}");}return r;
        }throw new IOException("Too many redirects");
    }
    string ScenarioPath(string kind,string hash){if(!CentralAssets.KindValid(kind)||!CentralAssets.HashValid(hash))throw new InvalidDataException("Invalid scenario key");return Path.Combine(scenarios,kind+"-"+hash.ToUpperInvariant()+".json");}
    public RecordedScenario? Scenario(string kind,string hash){lock(scenarioGate){var p=ScenarioPath(kind,hash);if(!File.Exists(p))return null;var s=InstallerProtocol.Read<RecordedScenario>(p);CentralAssets.ValidateScenario(s);if(s.Kind!=kind||!s.Sha256.Equals(hash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Scenario key mismatch");return s;}}
    public RecordedScenario[] List(){lock(scenarioGate)return Directory.EnumerateFiles(scenarios,"*.json").Select(p=>{var s=InstallerProtocol.Read<RecordedScenario>(p);CentralAssets.ValidateScenario(s);return s;}).ToArray();}
    public void Publish(RecordedScenario s){CentralAssets.ValidateScenario(s);lock(scenarioGate){var p=ScenarioPath(s.Kind,s.Sha256);if(!File.Exists(p)&&Directory.EnumerateFiles(scenarios,"*.json").Count()>=500)throw new InvalidDataException("Scenario limit reached");InstallerProtocol.Write(p,s with {Sha256=s.Sha256.ToUpperInvariant()});}}
    public bool Delete(string kind,string hash){lock(scenarioGate){var p=ScenarioPath(kind,hash);if(!File.Exists(p))return false;File.Delete(p);return true;}}
    public object Stats(){var files=Directory.EnumerateFiles(packages,"*.exe").Select(p=>{try{return new FileInfo(p).Length;}catch(IOException){return 0L;}}).ToArray();return new {packages=files.Length,bytes=files.Sum(),quota=Quota,ttlHours=Ttl.TotalHours,scenarios=List().Length,nasWrites=Interlocked.Read(ref nasWrites),nasRestores=Interlocked.Read(ref nasRestores),nasFailures=Interlocked.Read(ref nasFailures)};}
}
