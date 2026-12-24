using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

namespace F5.Network;

// Pinned official release; preparation only. Never executes archive content,
// modifies live service configuration or replaces an existing staged directory.
internal static class ZapretPackageStage {
    internal const string Version="2.0.0";
    internal const long ArchiveBytes=1795254;
    internal const string ArchiveSha="D684DD566FF286A4C4FC5615E06455058859F01E98142E2853468A9509AC3D70";
    static readonly Uri Source=new("https://github.com/Flowseal/zapret-discord-youtube/releases/download/2.0.0/zapret-discord-youtube-2.0.0.zip");
    static bool AllowedUri(Uri u)=>u.IsAbsoluteUri&&u.Scheme=="https"&&u.IsDefaultPort&&u.UserInfo.Length==0&&u.Host is "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com";
    static void CheckAncestors(string path){
        for(string? p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("Каталог подготовки содержит точку перенаправления.");
    }
    static void Verify(string path,long size,string sha){
        using var f=File.OpenRead(path);
        if(f.Length!=size||!Convert.ToHexString(SHA256.HashData(f)).Equals(sha,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Размер или SHA-256 пакета Zapret не совпадает.");
    }
    static async Task Download(string file,CancellationToken ct){
        using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(60)};
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));var token=timeout.Token;
        var uri=Source;
        for(var redirects=0;redirects<5;redirects++){
            if(!AllowedUri(uri))throw new InvalidDataException("Недопустимый адрес загрузки пакета.");
            using var response=await client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,token);
            if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308){
                var next=response.Headers.Location??throw new InvalidDataException("Пустое перенаправление.");
                uri=new Uri(uri,next);continue;
            }
            response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentLength is long length&&length!=ArchiveBytes)throw new InvalidDataException("Недопустимый размер загрузки.");
            await using var input=await response.Content.ReadAsStreamAsync(token);
            await using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            var buffer=new byte[65536];long total=0;int n;
            while((n=await input.ReadAsync(buffer.AsMemory(),token))>0){
                total+=n;if(total>ArchiveBytes)throw new InvalidDataException("Превышен размер пакета.");
                await output.WriteAsync(buffer.AsMemory(0,n),token);
            }
            if(total!=ArchiveBytes)throw new InvalidDataException("Неполная загрузка пакета.");
            await output.FlushAsync(token);return;
        }
        throw new IOException("Слишком много перенаправлений.");
    }
    static bool Reserved(string s){
        var stem=s.Split('.')[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"||stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&stem[3] is >= '1' and <= '9';
    }
    static void Extract(string archive,string destination){
        using var zip=ZipFile.OpenRead(archive);
        if(zip.Entries.Count is <1 or >2000)throw new InvalidDataException("Недопустимое количество элементов ZIP.");
        var root=Path.GetFullPath(destination)+Path.DirectorySeparatorChar;
        long total=0;
        foreach(var entry in zip.Entries){
            var name=entry.FullName.Replace('\\','/');
            bool directory=name.EndsWith('/');
            var parts=name.TrimEnd('/').Split('/');
            if(parts.Any(p=>p.Length==0||p is "." or ".."||p.EndsWith('.')||p.EndsWith(' ')||p.IndexOfAny(Path.GetInvalidFileNameChars())>=0||p.Contains(':')||Reserved(p)))throw new InvalidDataException("Недопустимый путь ZIP.");
            var target=Path.GetFullPath(Path.Combine(destination,Path.Combine(parts)));
            if(!target.StartsWith(root,StringComparison.OrdinalIgnoreCase)||((entry.ExternalAttributes>>16)&0xf000)==0xa000||(entry.ExternalAttributes&0x400)!=0)throw new InvalidDataException("Недопустимая ссылка или путь ZIP.");
            total=checked(total+entry.Length);
            if(total>64*1024*1024||entry.Length>32*1024*1024)throw new InvalidDataException("Превышен размер распаковки.");
            if(directory){Directory.CreateDirectory(target);continue;}
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var from=entry.Open();using var to=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            var buffer=new byte[65536];long written=0;int n;
            while((n=from.Read(buffer,0,buffer.Length))>0){written+=n;if(written>entry.Length)throw new InvalidDataException("Некорректный размер элемента ZIP.");to.Write(buffer,0,n);}
            if(written!=entry.Length)throw new InvalidDataException("Неполный элемент ZIP.");
        }
    }
    // Each run gets a clean expansion from the verified ZIP. An edited staging folder
    // must never become executable input to the service.
    internal static async Task<string> MediaPackage(string root,Action<string> progress,CancellationToken ct){
        CheckAncestors(Operations.Root);
        Directory.CreateDirectory(root);
        CheckAncestors(root);
        var staged=Path.Combine(Operations.Root,"network-staging",Version+"-"+ArchiveSha[..12],"zapret.zip");
        var archive=Path.Combine(root,"zapret.zip");
        if(File.Exists(staged)){
            CheckAncestors(staged);Verify(staged,ArchiveBytes,ArchiveSha);
            File.Copy(staged,archive,true);
        }else if(!File.Exists(archive)){
            var temp=Path.Combine(root,Guid.NewGuid().ToString("N")+".download");
            try{
                progress("Загрузка Zapret "+Version+" из релиза Flowseal");
                await Download(temp,ct);Verify(temp,ArchiveBytes,ArchiveSha);
                File.Move(temp,archive);
            }finally{File.Delete(temp);}
        }
        CheckAncestors(archive);
        Verify(archive,ArchiveBytes,ArchiveSha);
        var fresh=Path.Combine(root,"session-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fresh);
        try{
            Extract(archive,fresh);
            var expected=Path.Combine(fresh,"zapret-discord-youtube-"+Version);
            if(!File.Exists(Path.Combine(expected,"bin","winws2.exe")))throw new InvalidDataException("Состав архива Zapret изменился.");
            return expected;
        }catch{Directory.Delete(fresh,true);throw;}
    }
    internal static async Task<string> Run(Action<string> progress,CancellationToken ct){
        var parent=Path.Combine(Operations.Root,"network-staging");
        CheckAncestors(Operations.Root);Directory.CreateDirectory(parent);CheckAncestors(parent);
        var final=Path.Combine(parent,Version+"-"+ArchiveSha[..12]);
        if(Directory.Exists(final)||File.Exists(final))throw new IOException("Пакет уже подготовлен. Не перезаписываем каталог; технику необходимо проверить его или удалить вручную.");
        var temp=Path.Combine(parent,"incoming-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try{
            var archive=Path.Combine(temp,"zapret.zip");var extracted=Path.Combine(temp,"package");Directory.CreateDirectory(extracted);
            progress("Загрузка закреплённого релиза Zapret "+Version);
            try{await Download(archive,ct);}
            catch(OperationCanceledException) when(ct.IsCancellationRequested){throw new OperationCanceledException(ct);}
            progress("Проверка SHA-256 и безопасная распаковка");
            Verify(archive,ArchiveBytes,ArchiveSha);Extract(archive,extracted);
            var managers=Directory.GetFiles(extracted,"service.bat",SearchOption.AllDirectories);
            if(managers.Length!=1||!File.Exists(Path.Combine(Path.GetDirectoryName(managers[0])!,"bin","winws2.exe")))throw new InvalidDataException("Структура официального пакета не подтверждена.");
            ct.ThrowIfCancellationRequested();
            Directory.Move(temp,final);
            return "Zapret "+Version+" подготовлен; SHA-256 подтверждён. Каталог: "+final+". Ничего не установлено и не запущено. Требуется проверка стратегии на свободном ПК.";
        }finally{if(Directory.Exists(temp))Directory.Delete(temp,true);}
    }
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-zapret-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var zip=Path.Combine(root,"fixture.zip");
            using(var z=ZipFile.Open(zip,ZipArchiveMode.Create)){using var w=new StreamWriter(z.CreateEntry("bin/test.txt").Open());w.Write("fixture");}
            var digest=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip)));Verify(zip,new FileInfo(zip).Length,digest);
            bool rejected=false;try{Verify(zip,new FileInfo(zip).Length,new string('0',64));}catch(InvalidDataException){rejected=true;}if(!rejected)throw new Exception("Hash mismatch accepted");
            var good=Path.Combine(root,"good");Directory.CreateDirectory(good);Extract(zip,good);if(File.ReadAllText(Path.Combine(good,"bin","test.txt"))!="fixture")throw new Exception("ZIP content mismatch");
            var bad=Path.Combine(root,"bad.zip");using(var z=ZipFile.Open(bad,ZipArchiveMode.Create)){using var w=new StreamWriter(z.CreateEntry("../escaped.txt").Open());w.Write("fixture");}
            rejected=false;try{Extract(bad,good);}catch(InvalidDataException){rejected=true;}if(!rejected||File.Exists(Path.Combine(root,"escaped.txt")))throw new Exception("ZIP traversal accepted");
            if(AllowedUri(new Uri("http://github.com/"))||AllowedUri(new Uri("https://evil.example/"))||!AllowedUri(Source))throw new Exception("Download host validation failed");
            Console.WriteLine("PASS: pinned package hash, bounded ZIP path validation and download host policy");
        }finally{Directory.Delete(root,true);}
    }
}
