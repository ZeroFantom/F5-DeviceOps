using F5.Shared;
using System.IO.Compression;
using System.Security.Cryptography;

namespace F5.AgentInternal;

// Version-pinned optional native mod. No remote URL, archive entry path, installer,
// driver, scheduled task or firewall rule can be supplied by a station job.
internal static partial class ViceLinkPackage {
    const string Url="https://git.gtahub.st/NextMP/ViceLink/releases/download/v0.25.1/ViceLink-v0.25.1-UPDATE.zip";
    // Destination seen on the publisher's 302 for this exact release. No wildcard CDN or user input.
    const string Mirror="https://lucia.st/git/NextMP/ViceLink/v0.25.1/16707/ViceLink-v0.25.1-UPDATE.zip";
    const string Package="DD33E91100FCCC0F39A3B6E277419014C119D1120873A3587F348F71995A5CAB";
    internal const string Server="3AA2B49A597B28F9A3F35A9D6C20B38678B523C2ADD0A6B706C3CB46CE0CA47A";
    static readonly (string Entry,string Target,int Size,string Hash)[] Parts=[
        ("mods/ViceLink.dll","mods/ViceLink.dll",17025024,"AC722A996341FD598068C2322BA2D82216CCFBF98A7A76DB2E0BD2DD3E3FB268"),
        ("mods/ViceLink/rvas.json","mods/ViceLink/rvas.json",46190,"6AEED4AF0C9126F12DD0A8572249D5F256A22FBF26F5C148727D047EE16B814B"),
        ("server/vicelink-server.exe","vicelink-server.exe",9464832,Server)
    ];
    internal static string Root(LocalGameFiles.Installation app)=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps",ViceLinkEdition.Russian?"ViceLink-0.25.1-F5-ru":"ViceLink-0.25.1");
    internal static string Mods(LocalGameFiles.Installation app)=>Path.Combine(Root(app),"mods");
    static string Target(string root,string relative)=>Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar));

    internal static void Verify(string root){
        if(!LocalGameCache.LocalDirectory(root))throw new InvalidDataException();
        foreach(var part in Parts){
            var file=Target(root,part.Target);
            LauncherWorkflow.RequireOrdinaryFile(file);
            using var input=File.OpenRead(file);
            var expected=Expected(part.Entry,part.Size,part.Hash);
            if(input.Length!=expected.Size||!LocalGameCache.SingleLink(input.SafeFileHandle)||
                Convert.ToHexString(SHA256.HashData(input))!=expected.Digest)throw new InvalidDataException();
        }
        foreach(var dir in new[]{root,Path.Combine(root,"mods"),Path.Combine(root,"mods","ViceLink")}){
            if(Directory.EnumerateFiles(dir).Any(file=>Path.GetExtension(file).ToLowerInvariant() is ".dll" or ".exe" or ".asi"&&
                !Parts.Any(p=>Target(root,p.Target).Equals(file,StringComparison.OrdinalIgnoreCase))))throw new InvalidDataException();
        }
    }

    internal static void Extract(byte[] bytes,string stage){
        if(Convert.ToHexString(SHA256.HashData(bytes))!=Package)throw new InvalidDataException();
        using var zip=new ZipArchive(new MemoryStream(bytes,false),ZipArchiveMode.Read);
        foreach(var part in Parts){
            if(zip.GetEntry(part.Entry) is not {} item||item.Length!=part.Size)throw new InvalidDataException();
            var file=Target(stage,part.Target);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var original=item.Open();
            if(Convert.ToHexString(SHA256.HashData(original))!=part.Hash)throw new InvalidDataException();
            using var source=ViceLinkEdition.Russian&&part.Entry=="mods/ViceLink.dll"?OpenClient():item.Open();
            using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            source.CopyTo(output);
            output.Flush(true);
        }
    }

    /// <summary>Принимает прямой ответ или единственный переход к закреплённому архиву этой версии.</summary>
    static async Task<byte[]> Fetch(HttpClient client,CancellationToken cancel){
        using var first=await client.GetAsync(Url,cancel);
        if(first.StatusCode==System.Net.HttpStatusCode.OK)return await first.Content.ReadAsByteArrayAsync(cancel);
        if(first.StatusCode!=System.Net.HttpStatusCode.Found||
           !string.Equals(first.Headers.Location?.OriginalString,Mirror,StringComparison.Ordinal)){
            first.EnsureSuccessStatusCode();
            throw new InvalidDataException("Сервер Vice Link не вернул полный архив.");
        }
        using var last=await client.GetAsync(Mirror,cancel);
        last.EnsureSuccessStatusCode();
        if(last.StatusCode!=System.Net.HttpStatusCode.OK)throw new InvalidDataException("Архив Vice Link получен не полностью.");
        return await last.Content.ReadAsByteArrayAsync(cancel);
    }

    /// <summary>Повторяет только временные ошибки сети. Перед распаковкой проверяется SHA-256 архива.</summary>
    static async Task<byte[]> Download(HttpClient client,CancellationToken cancel){
        for(int attempt=0;;attempt++){
            try{return await Fetch(client,cancel);}
            catch(HttpRequestException e) when(attempt==0&&(e.StatusCode==null||(int)e.StatusCode>=500)){}
            catch(TaskCanceledException) when(attempt==0&&!cancel.IsCancellationRequested){}
            await Task.Delay(750,cancel);
        }
    }

    internal static async Task Ensure(LocalGameFiles.Installation app,Func<bool> allowed,CancellationToken cancel){
        var root=Root(app);
        bool repair=false;
        if(LocalGameCache.LocalDirectory(root)){
            try{Verify(root);return;}
            catch(Exception e) when(e is IOException or InvalidDataException){repair=true;}
        }
        if(repair||!Directory.Exists(root)){
            using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){
                Timeout=TimeSpan.FromSeconds(90),MaxResponseContentBufferSize=14*1024*1024};
            client.DefaultRequestHeaders.UserAgent.ParseAdd("F5-DeviceOps/"+ReleaseVersion.Current);
            var bytes=await Download(client,cancel);
            if(!allowed())throw new OperationCanceledException();
            var stage=root+"-"+Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(stage);
            try{
                if(!LocalGameCache.LocalDirectory(stage))throw new InvalidDataException();
                Extract(bytes,stage);
                Verify(stage);
                if(!allowed())throw new OperationCanceledException();
                if(repair){
                    if(!LocalGameCache.LocalDirectory(root))throw new InvalidDataException("ViceLink cache path changed.");
                    var backup=root+"-invalid-"+Guid.NewGuid().ToString("N");
                    Directory.Move(root,backup);
                    try{Directory.Move(stage,root);}
                    catch{if(!Directory.Exists(root))Directory.Move(backup,root);throw;}
                }else Directory.Move(stage,root);
            }finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}
        }
        Verify(root);
    }
}
