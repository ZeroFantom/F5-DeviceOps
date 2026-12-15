using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using F5.Shared;

sealed class CentralClient(Uri server,string id,string token,string? tlsPin=null) : IDisposable {
    readonly HttpClient http=new(LocalTls.Handler(server,tlsPin)){Timeout=Timeout.InfiniteTimeSpan};
    HttpRequestMessage Request(HttpMethod method,string path){var r=new HttpRequestMessage(method,$"{server.GetLeftPart(UriPartial.Authority)}/api/v1/service/{id}/{path}");r.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);return r;}
    internal bool CanFetchNetwork=>server.Scheme==Uri.UriSchemeHttps;
    internal Task<NetworkInstaller?> NetworkPackage(Job job,string product,string destination,CancellationToken cancel)=>
        JobCancellation.Download<NetworkInstaller?>(TimeSpan.FromMinutes(6),cancel,async ct=>{
        if(!CanFetchNetwork||!NetworkInstaller.InScope(job.Kind,product)||!Guid.TryParseExact(job.Id,"N",out _))
            throw new InvalidOperationException("Для получения сетевых пакетов нужен HTTPS и активное сетевое задание.");
        var route=$"jobs/{job.Id}/network/{product}/";
        using var meta=Request(HttpMethod.Get,route+"manifest");
        meta.Headers.Add("X-F5-Network-Defaults","1");
        using var info=await http.SendAsync(meta,HttpCompletionOption.ResponseHeadersRead,ct);
        if(info.StatusCode==HttpStatusCode.NoContent)return null;
        if(!info.IsSuccessStatusCode||info.Content.Headers.ContentLength>4096)throw new IOException("На сервере нет утверждённого пакета "+product);
        await info.Content.LoadIntoBufferAsync(4096,ct);
        var spec=await info.Content.ReadFromJsonAsync<NetworkInstaller>(cancellationToken:ct);
        if(spec?.Valid(product)!=true)throw new InvalidDataException("Проверьте манифест пакета "+product);
        using var request=Request(HttpMethod.Get,route+spec.Sha256);
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentLength!=spec.Bytes)throw new IOException("Размер MSI не подтверждён.");
        await using var source=await response.Content.ReadAsStreamAsync(ct);
        await using var file=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        var buffer=new byte[128*1024];long count=0;int n;
        while((n=await source.ReadAsync(buffer,ct))>0){
            count+=n;if(count>spec.Bytes)throw new IOException("Превышен размер пакета.");
            await file.WriteAsync(buffer.AsMemory(0,n),ct);
        }
        if(count!=spec.Bytes)throw new IOException("Неполная загрузка MSI.");
        return spec;
    });
    public Task<string> Download(string kind,string jobId,Uri? url,string file,Action<string> progress,PackageRequest? pinned=null,CancellationToken cancel=default)=>
        JobCancellation.Download(TimeSpan.FromMinutes(60),cancel,async ct=>{
        if(pinned==null?!CentralAssets.AllowedUrl(kind,url):url!=null||!pinned.IsLauncherPackage(kind))throw new InvalidDataException("Недопустимый URL пакета производителя");
        using var request=Request(HttpMethod.Post,$"jobs/{jobId}/package");request.Content=JsonContent.Create(pinned??new PackageRequest(url!.AbsoluteUri));
        progress("Ожидание центрального кеша (сервер может загружать пакет производителя)");
        using var r=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);r.EnsureSuccessStatusCode();
        if(!r.Headers.TryGetValues("X-F5-SHA256",out var values)||!CentralAssets.HashValid(values.SingleOrDefault()))throw new InvalidDataException("Сервер не предоставил SHA-256");var expected=values.Single();
        var hit=r.Headers.TryGetValues("X-F5-Cache",out var cache)&&cache.SingleOrDefault()=="HIT";long? size=r.Content.Headers.ContentLength;if(size is <=0 or >CentralAssets.MaxPackage)throw new IOException("Недопустимый размер пакета");
        if(pinned!=null&&!expected.Equals(pinned.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("SHA-256 не соответствует профилю");
        await using var src=await r.Content.ReadAsStreamAsync(ct);
        return await StorePackage(src,file,size,pinned,expected,hit,progress,ct);
    });

    static async Task<string> StorePackage(Stream src,string file,long? size,PackageRequest? pinned,string expected,
        bool hit,Action<string> progress,CancellationToken ct){
        var part=file+"."+Guid.NewGuid().ToString("N")+".part";
        try{
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long count=0,next=0;var buffer=new byte[128*1024];int n;
            await using(var dst=new FileStream(part,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                while((n=await src.ReadAsync(buffer,ct))>0){
                    count+=n;
                    if(count>CentralAssets.MaxPackage)throw new IOException("Пакет слишком большой");
                    hash.AppendData(buffer,0,n);
                    await dst.WriteAsync(buffer.AsMemory(0,n),ct);
                    if(count>=next){
                        progress($"{(hit?"Кеш HIT":"Кеш MISS")} · {count/1048576} МБ"+(size is >0?$" / {size.Value/1048576} МБ ({count*100/size.Value}%)":""));
                        next=count+4*1048576;
                    }
                }
                await dst.FlushAsync(ct);
            }
            var actual=Convert.ToHexString(hash.GetHashAndReset());
            if(count==0||pinned!=null&&count!=pinned.Size||size.HasValue&&count!=size.Value||!actual.Equals(expected,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Размер или SHA-256 центрального пакета не совпадает");
            ct.ThrowIfCancellationRequested();
            File.Move(part,file);
            return actual;
        }finally{if(File.Exists(part))File.Delete(part);}
    }

    internal static async Task DownloadSelfTest(string dir){
        var path=Path.Combine(dir,"installer.exe");
        var data=new byte[182000];
        var digest=Convert.ToHexString(SHA256.HashData(data));
        using var input=new MemoryStream(data);
        using var cancel=new CancellationTokenSource();
        try{
            await StorePackage(input,path,data.Length,null,digest,false,_=>cancel.Cancel(),cancel.Token);
            throw new Exception("Cancelled download published");
        }catch(OperationCanceledException e) when(e.CancellationToken==cancel.Token){}
        if(File.Exists(path)||Directory.EnumerateFiles(dir,"*.part").Any())throw new Exception("Cancelled package leaked");
        input.Position=0;
        if(await StorePackage(input,path,data.Length,null,digest,false,_=>{},CancellationToken.None)!=digest||new FileInfo(path).Length!=data.Length)
            throw new Exception("Unexpected package after cancellation");
        File.Delete(path);
    }

    public Task FetchScenario(string kind,string jobId,string sha,string dir,Action<string> progress,CancellationToken cancel=default)=>
        JobCancellation.Download(TimeSpan.FromSeconds(30),cancel,async ct=>{
        // Explicit local administrator opt-in; centrally published actions run with elevated UI privileges.
        if(!File.Exists(Path.Combine(Operations.Root,"allow-central-scenarios")))return false;
        if(File.Exists(Path.Combine(Operations.Root,"scenarios",kind+"-"+sha.ToUpperInvariant()+".json")))return false;
        using var request=Request(HttpMethod.Get,$"jobs/{jobId}/scenario/{sha}");using var r=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        if(r.StatusCode==HttpStatusCode.NotFound){progress("Для этого SHA-256 центральный сценарий не опубликован");return false;}r.EnsureSuccessStatusCode();
        await using var src=await r.Content.ReadAsStreamAsync(ct);using var mem=new MemoryStream();var b=new byte[8192];int n;while((n=await src.ReadAsync(b,ct))>0){if(mem.Length+n>65536)throw new InvalidDataException("Scenario too large");mem.Write(b,0,n);}
        var scenario=System.Text.Json.JsonSerializer.Deserialize<RecordedScenario>(mem.ToArray(),new System.Text.Json.JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new InvalidDataException("Invalid scenario");
        CentralAssets.ValidateScenario(scenario);if(scenario.Kind!=kind||!scenario.Sha256.Equals(sha,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Scenario package mismatch");
        InstallerProtocol.Write(Path.Combine(dir,"central-scenario.json"),scenario);progress("Получен утверждённый центральный сценарий SHA-256");
        return true;
    });
    public void Dispose()=>http.Dispose();
}
