using F5.Shared;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace F5.Network;

// These three pins come from the same Cloudflare GA x64 MSI. No mutable "latest" URL,
// redirects, shell scripts, service tokens or command parameters from the requesting PC.
internal static class CloudflareInstaller {
    internal const string Version="2026.9.4083.0";
    static readonly Uri Source=new("https://downloads.cloudflareclient.com/v1/download/windows/version/"+Version);
    internal static readonly NetworkInstaller Package=new("warp","Cloudflare WARP "+Version,
        "886A97433AFFFE0233EA61CFF18D6893EBE1586DF5A67DB5D8075385DB1E2C5E",
        "47EDBB43CA1EE17C3F244B46B120D564547B886643078EE84813DB9C968FD973",
        "634B8DA74247F39BD98B94052CF398F1B6B14E330AEE26B02D0452C496FC1676",68591616);

    // Existing client only. The caller must enforce both local and club policy and
    // recheck the same digest before use. This probe grants no persistent approval.
    internal static async Task<bool> IsCompatibleCli(string digest,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(!OperatingSystem.IsWindows()||!CentralAssets.HashValid(digest))return false;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        try{
            var path=WarpFallback.Exe;
            LauncherWorkflow.RequireOrdinaryFile(path);
            await using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,
                FileOptions.Asynchronous|FileOptions.SequentialScan);
            if(file.Length is <=0 or >CentralAssets.MaxPackage)return false;
            var actual=Convert.ToHexString(await SHA256.HashDataAsync(file,limit.Token));
            if(!ApexNetworkPolicy.Matches(digest,actual))return false;
            if(!await VerifyCliSigner(path,limit.Token))return false;
            LauncherWorkflow.RequireOrdinaryFile(path);
            var info=FileVersionInfo.GetVersionInfo(path);
            limit.Token.ThrowIfCancellationRequested();
            return CliMetadata(info.ProductName,info.FileDescription,info.ProductVersion);
        }catch(Exception){
            ct.ThrowIfCancellationRequested();
            return false;
        }
    }

    // The pinned CLI has no OriginalFilename, and its FileVersion differs from ProductVersion.
    static bool CliMetadata(string? product,string? description,string? version)=>
        product=="warp-cli"&&description=="warp-cli"&&version is {Length:>=5 and <=23}&&
        version.All(c=>char.IsAsciiDigit(c)||c=='.')&&System.Version.TryParse(version,out var parsed)&&
        parsed.Major is >0 and <=65535&&parsed.Minor<=65535&&parsed.Build is >=0 and <=65535&&parsed.Revision<=65535;

    static bool CliSigner(string digest,string publisher,IEnumerable<string?> purposes)=>
        ApexNetworkPolicy.Matches(Package.Signer,digest)&&
        publisher is "Cloudflare, Inc." or "Cloudflare Inc." or "Cloudflare, Inc"&&
        purposes.Contains("1.3.6.1.5.5.7.3.3",StringComparer.Ordinal);

    static async Task<bool> VerifyCliSigner(string path,CancellationToken ct){
        // Ask Windows for the exact certificate whose signature it verified. Inspecting
        // arbitrary embedded certificates alone would not bind the signer to these bytes.
        const string verify="""
            $ErrorActionPreference='Stop'
            $s=Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $env:F5_WARP_CLI
            if($s.Status -ne 'Valid' -or -not $s.SignerCertificate){exit 1}
            $der=$s.SignerCertificate.RawData
            if($der.Length -gt 65536){exit 2}
            [Console]::Write([Convert]::ToBase64String($der))
            """;
        var system=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0");
        var si=new ProcessStartInfo(Path.Combine(system,"powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,WorkingDirectory=system
        };
        foreach(var arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command",verify})si.ArgumentList.Add(arg);
        si.Environment["PSModulePath"]=Path.Combine(system,"Modules");
        si.Environment["F5_WARP_CLI"]=path;
        ct.ThrowIfCancellationRequested();
        using var verifier=Process.Start(si);
        if(verifier==null)return false;
        try{
            var output=verifier.StandardOutput.ReadToEndAsync(ct);
            await verifier.WaitForExitAsync(ct);
            var encoded=await output;
            if(verifier.ExitCode!=0||encoded.Length is 0 or >87384)return false;
            using var cert=X509CertificateLoader.LoadCertificate(Convert.FromBase64String(encoded));
            var eku=cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().SingleOrDefault();
            return eku!=null&&CliSigner(cert.GetCertHashString(HashAlgorithmName.SHA256),
                cert.GetNameInfo(X509NameType.SimpleName,false),eku.EnhancedKeyUsages.Cast<Oid>().Select(oid=>oid.Value));
        }catch{
            try{if(!verifier.HasExited)verifier.Kill();}catch{}
            throw;
        }
    }

    internal static Task Download(string destination,Action<string> progress,CancellationToken cancel)=>
        JobCancellation.Download(TimeSpan.FromMinutes(6),cancel,async ct=>{
        using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=Timeout.InfiniteTimeSpan};
        progress("Загрузка Cloudflare WARP "+Version);
        using var response=await http.GetAsync(Source,HttpCompletionOption.ResponseHeadersRead,ct);
        if(response.StatusCode!=System.Net.HttpStatusCode.OK||
           response.Content.Headers.ContentLength is long size&&size!=Package.Bytes)
            throw new IOException("Установщик Cloudflare недоступен или изменился. Проверьте пакет клуба.");
        await using var source=await response.Content.ReadAsStreamAsync(ct);
        await using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await Copy(source,output,Package,ct);
        return true;
    });

    static async Task Copy(Stream source,Stream output,NetworkInstaller package,CancellationToken ct){
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[128*1024];long total=0;
        while(true){
            int n=await source.ReadAsync(buffer,ct);
            if(n==0)break;
            total+=n;
            if(total>package.Bytes)throw new InvalidDataException("Получен слишком большой установщик WARP.");
            hash.AppendData(buffer,0,n);
            await output.WriteAsync(buffer.AsMemory(0,n),ct);
        }
        if(total!=package.Bytes||!ApexNetworkPolicy.Matches(package.Sha256,Convert.ToHexString(hash.GetHashAndReset())))
            throw new InvalidDataException("Проверка SHA-256 установщика WARP не пройдена.");
    }

    internal static async Task SelfTest(){
        if(!Package.Valid("warp")||Source.Scheme!="https"||Source.Host!="downloads.cloudflareclient.com")
            throw new Exception("Invalid WARP source");
        const string cli="warp-cli",publisher="Cloudflare, Inc.",codeSigning="1.3.6.1.5.5.7.3.3";
        if(!CliMetadata(cli,cli,Version)||!CliMetadata(cli,cli,"2026.8.3200.0")||
           CliMetadata("warp-svc",cli,Version)||CliMetadata(cli,"warp-svc",Version)||
           new string?[]{null,"","0.0.0.0","2026.1","2026.1.9-beta","2026.1.9.0.1","2026.1.65536.0"}.Any(v=>CliMetadata(cli,cli,v))||
           !CliSigner(Package.Signer,publisher,[codeSigning])||CliSigner(Package.RuntimeSha256,publisher,[codeSigning])||
           CliSigner(Package.Signer,publisher,[])||CliSigner(Package.Signer,publisher,["1.3.6.1.5.5.7.3.1"])||
           CliSigner(Package.Signer,publisher+" Test",[codeSigning])||await IsCompatibleCli("invalid",CancellationToken.None))
            throw new Exception("WARP CLI identity checks");
        try{await IsCompatibleCli(Package.RuntimeSha256,new CancellationToken(true));throw new Exception("WARP probe ignored cancellation");}
        catch(OperationCanceledException){}
        Console.WriteLine("PASS: WARP CLI product, version, signer pin, publisher, code signing and cancellation");
        var fixture=Package with{Bytes=3,Sha256=Convert.ToHexString(SHA256.HashData("abc"u8))};
        foreach(string value in new[]{"ab","abcd","abd","abc"}){
            using var input=new MemoryStream(System.Text.Encoding.ASCII.GetBytes(value));
            try{
                await Copy(input,Stream.Null,fixture,CancellationToken.None);
                if(value!="abc")throw new Exception("Unexpected WARP content accepted");
            }catch(InvalidDataException)when(value!="abc"){}
        }
        Console.WriteLine("PASS: pinned Cloudflare package, size, truncation and digest");
    }
}
