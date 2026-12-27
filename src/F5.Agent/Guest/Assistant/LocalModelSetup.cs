using System.IO.Compression;
using System.Security.Cryptography;

namespace F5.AgentInternal;

// LM Studio's headless Windows package. Pin the version, size and digest rather
// than executing an installer script fetched at runtime. Per-user, no PATH edit.
internal static class LocalModelSetup {
    const string Package="https://llmster.lmstudio.ai/download/0.1.6-1-win32-x64.full.zip";
    const long Length=1228939502;
    const string Digest="55ce913d0449f3edf71ba0e712b7de3a7617cafe0e520fa4a76fadd3fc83d987695528dd7b22a010331a0cbd6746d691e8e47bbc42e4a2f8c9b66d8fc3d96d71";
    static readonly HttpClient Download=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(45)};

    internal static string? Cli(){
        if(!OperatingSystem.IsWindows())return null;
        return Find(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    }
    static string? Find(string home,string local){
        if(!Path.IsPathFullyQualified(home)||!Path.IsPathFullyQualified(local))return null;
        string? configured=null;
        try{
            var pointer=new FileInfo(Path.Combine(home,".lmstudio-home-pointer"));
            if(pointer.Exists&&pointer.Length is >0 and <2048&&!pointer.Attributes.HasFlag(FileAttributes.ReparsePoint)){
                var value=File.ReadAllText(pointer.FullName).Trim();
                if(Path.IsPathFullyQualified(value)&&!value.StartsWith(@"\\",StringComparison.Ordinal)){
                    var path=Path.GetFullPath(value);
                    if(path.StartsWith(Path.TrimEndingDirectorySeparator(home)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))configured=path;
                }
            }
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){}
        foreach(var root in new[]{configured,Path.Combine(home,".lmstudio"),Path.Combine(local,"lm-studio"),Path.Combine(home,".cache","lm-studio")}){
            if(root==null)continue;
            var exe=Path.Combine(root,"bin","lms.exe");
            if(File.Exists(exe))return exe;
        }
        return null;
    }
    static async Task Verify(Stream file,long length,string digest,CancellationToken ct){
        file.Position=0;
        if(file.Length!=length||!CryptographicOperations.FixedTimeEquals(await SHA512.HashDataAsync(file,ct),Convert.FromHexString(digest)))
            throw new InvalidDataException("Пакет LM Studio не прошёл проверку.");
        file.Position=0;
    }
    internal static async Task Install(Action<string> stage,Action<string,long?,long?> progress,Func<string,CancellationToken,Task> bootstrap,CancellationToken ct){
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitOperatingSystem||!GuestUiAutomation.GuestDesktop())
            throw new UnauthorizedAccessException("Нужен обычный профиль Windows.");
        var temp=Directory.CreateTempSubdirectory("F5-LM-");
        try{
            if(new DriveInfo(Path.GetPathRoot(temp.FullName)!).AvailableFreeSpace<9L*1024*1024*1024)
                throw new InsufficientMemoryException("Для установки LM Studio освободите 9 ГиБ.");
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(25));
            var token=timeout.Token;
            stage("installing");progress("runtime-download",0,Length);
            using var response=await Download.GetAsync(Package,HttpCompletionOption.ResponseHeadersRead,token);
            response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentLength is long n&&n!=Length)throw new InvalidDataException();
            var folder=Path.Combine(temp.FullName,"package");
            await using(var file=new FileStream(Path.Combine(temp.FullName,"lm.zip"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,131072,true)){
                await using var input=await response.Content.ReadAsStreamAsync(token);
                var buffer=new byte[131072];int read;
                while((read=await input.ReadAsync(buffer,token))!=0){
                    if(file.Position+read>Length)throw new InvalidDataException();
                    await file.WriteAsync(buffer.AsMemory(0,read),token);
                    progress("runtime-download",file.Position,Length);
                }
                progress("verifying",null,null);
                await Verify(file,Length,Digest,token);
                // Only unpack the authenticated stream. Keep the UI thread and heartbeats live.
                progress("extracting",null,null);
                await Task.Run(()=>ZipFile.ExtractToDirectory(file,folder),token);
            }
            token.ThrowIfCancellationRequested();
            if(!GuestUiAutomation.GuestDesktop())throw new UnauthorizedAccessException();
            if(Cli()==null){
                stage("starting");progress("bootstrap",null,null);
                await bootstrap(Path.Combine(folder,"llmster.exe"),token);
            }
            if(Cli()==null)throw new IOException("LM Studio не создала lms.exe.");
        }finally{
            try{await Task.Run(()=>temp.Delete(true));}catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
    }
    internal static async Task SelfTest(){
        using var sample=new MemoryStream([1,2,3]);
        var digest=Convert.ToHexString(SHA512.HashData(sample.ToArray()));
        await Verify(sample,3,digest,default);
        sample.WriteByte(9);
        try{await Verify(sample,3,digest,default);throw new Exception("Corrupt LM package accepted");}catch(InvalidDataException){}
        var temp=Directory.CreateTempSubdirectory("f5-lms-test-");
        try{
            var home=temp.FullName;var cli=Path.Combine(home,"models","bin","lms.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(cli)!);File.WriteAllBytes(cli,[]);
            File.WriteAllText(Path.Combine(home,".lmstudio-home-pointer"),Path.Combine(home,"models"));
            if(Find(home,home)!=cli)throw new Exception("LM Studio home pointer");
            File.WriteAllText(Path.Combine(home,".lmstudio-home-pointer"),Path.GetTempPath());
            if(Find(home,home)!=null)throw new Exception("External LM Studio pointer");
            Console.WriteLine("PASS: LM Studio user discovery and verified headless package gate");
        }finally{temp.Delete(true);}
    }
}
