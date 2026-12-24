using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.ServiceProcess;
using F5.Shared;
using Microsoft.Extensions.Logging;

// OpenRGB runs only from the ordinary desktop. SYSTEM stages the portable
// distribution and installs the signed vendor driver, never the RGB server.
internal static class OpenRgbPackage {
    internal record Artifact(string Url,int Size,string Digest);
    internal static readonly Artifact Rgb=new(
        "https://codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.1/OpenRGB_1.1_Windows_64_8e16de2.zip",
        22019605,"63291726C6FC84EB479EF2EE752E97E1187F6CE9C49FD27EEE40DED588A8172A");
    internal static readonly Artifact Pawn=new(
        "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe",
        3410960,"1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032");
    static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){
        Timeout=TimeSpan.FromSeconds(90),MaxResponseContentBufferSize=Rgb.Size
    };
    static bool Valid(Artifact source,byte[] bytes)=>bytes.Length==source.Size&&Convert.ToHexString(SHA256.HashData(bytes))==source.Digest;
    static bool Allowed(Artifact source,Uri u)=>u.Scheme=="https"&&u.IsDefaultPort&&u.UserInfo.Length==0&&
        (source==Rgb?u.Host=="codeberg.org":u.Host is "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com");
    static async Task<byte[]> Download(Artifact source,CancellationToken ct){
        var uri=new Uri(source.Url);
        for(int hops=0;hops<4&&Allowed(source,uri);hops++){
            using var response=await Http.GetAsync(uri,ct);
            if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308&&response.Headers.Location is {} next){
                uri=new Uri(uri,next);continue;
            }
            response.EnsureSuccessStatusCode();
            var bytes=await response.Content.ReadAsByteArrayAsync(ct);
            if(!Valid(source,bytes))throw new InvalidDataException("Unexpected RGB package hash.");
            return bytes;
        }
        throw new IOException("Unexpected RGB package redirect.");
    }
    static void SafeDirectory(string path){
        if(!Path.IsPathFullyQualified(path)||!Directory.Exists(path)||File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Untrusted RGB destination.");
    }
    static string Relative(string name){
        const string prefix="OpenRGB Windows 64-bit/";
        if(!name.StartsWith(prefix,StringComparison.Ordinal)||name.Contains('\\')||name.Contains(':')||
           name[prefix.Length..].Split('/').Any(s=>s==".."||s=="."))throw new InvalidDataException("Invalid OpenRGB entry.");
        return name[prefix.Length..];
    }
    internal static void Extract(byte[] bytes,string dir){
        if(!Valid(Rgb,bytes))throw new InvalidDataException("Unexpected OpenRGB download.");
        using var zip=new ZipArchive(new MemoryStream(bytes));
        if(zip.Entries.Count>128||zip.Entries.Sum(e=>e.Length)>64*1024*1024)throw new InvalidDataException();
        foreach(var entry in zip.Entries){
            var name=Relative(entry.FullName);
            if(name.Length==0||name.EndsWith('/'))continue;
            var file=Path.GetFullPath(Path.Combine(dir,name));
            if(!file.StartsWith(dir+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            entry.ExtractToFile(file,false);
        }
        using var exe=File.OpenRead(Path.Combine(dir,"OpenRGB.exe"));
        if(Convert.ToHexString(SHA256.HashData(exe))!=OpenRgbMachine.ExeHash||
            !File.Exists(Path.Combine(dir,"PawnIOLib.dll"))||!File.Exists(Path.Combine(dir,"platforms","qwindows.dll")))
            throw new InvalidDataException("Incomplete OpenRGB package.");
    }
    internal static bool Available()=>OpenRgbMachine.Installed()&&
        File.Exists(Path.Combine(OpenRgbMachine.Folder,"platforms","qwindows.dll"))&&
        File.Exists(Path.Combine(OpenRgbMachine.Folder,"PawnIOLib.dll"));
    static async Task Stage(string temp,CancellationToken ct){
        if(Directory.Exists(OpenRgbMachine.Folder)){
            SafeDirectory(OpenRgbMachine.Folder);
            if(Available())return;
        }
        var dir=Directory.CreateDirectory(Path.Combine(temp,"pkg")).FullName;
        Extract(await Download(Rgb,ct),dir);
        ct.ThrowIfCancellationRequested();
        var old=Path.Combine(temp,"previous");
        if(Directory.Exists(OpenRgbMachine.Folder))Directory.Move(OpenRgbMachine.Folder,old);
        try{Directory.Move(dir,OpenRgbMachine.Folder);}
        catch{if(Directory.Exists(old))Directory.Move(old,OpenRgbMachine.Folder);throw;}
    }
    internal static bool DriverActive(){
        var devices=ServiceController.GetDevices();
        try{return devices.Any(d=>string.Equals(d.ServiceName,"PawnIO",StringComparison.OrdinalIgnoreCase)&&d.Status==ServiceControllerStatus.Running);}
        finally{foreach(var d in devices)d.Dispose();}
    }
    static async Task<string> Driver(string temp,CancellationToken ct){
        if(DriverActive())return "ready";
        var file=Path.Combine(temp,"PawnIO_setup.exe");
        var data=await Download(Pawn,ct);
        await File.WriteAllBytesAsync(file,data,ct);
        await using var held=File.OpenRead(file);
        if(held.Length!=Pawn.Size||Convert.ToHexString(await SHA256.HashDataAsync(held,ct))!=Pawn.Digest)throw new InvalidDataException();
        await RgbRuntime.VerifyPublisher(file,"namazso.eu",ct);
        ct.ThrowIfCancellationRequested();
        var info=new ProcessStartInfo(file){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=temp};
        info.ArgumentList.Add("-install");info.ArgumentList.Add("-silent");
        using var setup=Process.Start(info)??throw new IOException("PawnIO did not start.");
        // Once the vendor installer owns a driver transaction, do not kill it.
        await setup.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(3));
        if(setup.ExitCode==3010)return "reboot";
        if(setup.ExitCode is not (0 or 1638))throw new IOException($"PawnIO returned {setup.ExitCode}.");
        for(int i=0;i<10&&!DriverActive();i++)await Task.Delay(500,ct);
        return DriverActive()?"ready":"driver";
    }
    static void State(string state){
        var tmp=OpenRgbMachine.StatusFile+"."+Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp,state);File.Move(tmp,OpenRgbMachine.StatusFile,true);
    }
    internal static async Task Prepare(Action<string> record,ILogger log,CancellationToken ct){
        try{
            if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,17763)||!Environment.Is64BitOperatingSystem)return;
            SafeDirectory(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            Directory.CreateDirectory(OpenRgbMachine.Root);
            SafeDirectory(OpenRgbMachine.Root);
            for(int i=1;i<=3;i++){
                var temp=Path.Combine(OpenRgbMachine.Root,Guid.NewGuid().ToString("N"));
                try{
                    Directory.CreateDirectory(temp);SafeDirectory(temp);
                    await Stage(temp,ct);
                    var state=await Driver(temp,ct);
                    State(state);
                    if(state!="ready")record(state=="reboot"?"rgb-pawn-reboot":"rgb-package-failed");
                    return;
                }catch(OperationCanceledException) when(ct.IsCancellationRequested){return;}
                catch(Exception e){
                    log.LogWarning("OpenRGB / PawnIO attempt {Attempt}: {Type} ({Code})",i,e.GetType().Name,e.HResult);
                    if(i==3||e is System.TimeoutException or InvalidDataException){State(OpenRgbMachine.Installed()?"driver":"failed");record("rgb-package-failed");return;}
                }finally{try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
                await Task.Delay(TimeSpan.FromSeconds(i*30),ct);
            }
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch(Exception e){log.LogWarning("OpenRGB / PawnIO: {Type}",e.GetType().Name);record("rgb-package-failed");}
    }
    internal static void SelfTest(){
        if(!Allowed(Rgb,new(Rgb.Url))||!Allowed(Pawn,new(Pawn.Url))||Allowed(Pawn,new("https://github.com.test/file"))||
            Allowed(Rgb,new("http://codeberg.org/file"))||Valid(Pawn,new byte[Pawn.Size])||
            Relative("OpenRGB Windows 64-bit/platforms/qwindows.dll")!="platforms/qwindows.dll")throw new InvalidDataException();
        foreach(var s in new[]{"OpenRGB Windows 64-bit/../a","OpenRGB Windows 64-bit/C:/a","OpenRGB Windows 64-bit/a\\b","other/x"}){
            try{Relative(s);throw new Exception("Invalid archive path accepted");}catch(InvalidDataException){}
        }
        Console.WriteLine("PASS: OpenRGB and PawnIO artifact and extraction rules");
    }
}
