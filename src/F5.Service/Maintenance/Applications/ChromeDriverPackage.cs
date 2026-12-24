using F5.Shared;
using Microsoft.Extensions.Logging;

// The service only stages verified bytes. Browser and driver run as the desktop user.
internal static class ChromeDriverPackage {
    static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){
        Timeout=TimeSpan.FromSeconds(60),MaxResponseContentBufferSize=20*1024*1024
    };
    static void CheckDirectory(string path){
        if(!Path.IsPathFullyQualified(path)||!Directory.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("Unexpected browser directory");
    }
    internal static async Task Prepare(Action<string> record,ILogger log,CancellationToken ct){
        try{
            if(BrowserAutomation.Current is not {} package)return;
            var root=BrowserAutomation.Root;
            CheckDirectory(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            CheckDirectory(Directory.CreateDirectory(Path.GetDirectoryName(root)!).FullName);
            CheckDirectory(Directory.CreateDirectory(root).FullName);
            var exists=Directory.Exists(package.Folder);
            if(exists){
                CheckDirectory(package.Folder);
                if(package.Installed())return;
            }
            var binary=package.Read(await Http.GetByteArrayAsync(package.Url,ct));
            var temp=Path.Combine(root,"stage-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try{
                var file=Path.Combine(temp,"chromedriver.exe");
                await File.WriteAllBytesAsync(file,binary,ct);
                if(BrowserAutomation.Current!=package)return;
                // Do not touch the manually installed driver or a different running version.
                if(exists){
                    CheckDirectory(package.Folder);
                    File.Move(file,Path.Combine(package.Folder,"chromedriver.exe"),true);
                }else Directory.Move(temp,package.Folder);
                if(!package.Installed())throw new InvalidDataException("ChromeDriver verification failed");
                record("chrome-driver-ready");
            }finally{if(Directory.Exists(temp))Directory.Delete(temp,true);}
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch(Exception e){
            log.LogWarning("ChromeDriver verification or installation: {Type}",e.GetType().Name);
            record("chrome-driver-failed");
        }
    }
}
