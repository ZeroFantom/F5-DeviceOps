using F5.Shared;
using System.Security.Cryptography;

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

    internal static async Task Download(string destination,Action<string> progress){
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var ct=timeout.Token;
        using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=Timeout.InfiniteTimeSpan};
        progress("Загрузка Cloudflare WARP "+Version);
        using var response=await http.GetAsync(Source,HttpCompletionOption.ResponseHeadersRead,ct);
        if(response.StatusCode!=System.Net.HttpStatusCode.OK||
           response.Content.Headers.ContentLength is long size&&size!=Package.Bytes)
            throw new IOException("Установщик Cloudflare недоступен или изменился. Проверьте пакет клуба.");
        await using var source=await response.Content.ReadAsStreamAsync(ct);
        await using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await Copy(source,output,Package,ct);
    }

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
