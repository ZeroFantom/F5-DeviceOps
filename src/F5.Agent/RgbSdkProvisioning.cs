using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Reflection.PortableExecutable;

namespace F5.AgentInternal;

/// <summary>Downloads only pinned vendor SDK bytes when an authorized RGB operation needs them. Never runs a vendor installer or extracts arbitrary files.</summary>
internal static class RgbSdkProvisioning {
    sealed record Package(string Name,string Url,string Entry,string ArchiveHash,string DllHash,string Host);
    static readonly Package[] Packages=[
        new("LogitechLedEnginesWrapper.dll","https://www.logitechg.com/sdk/LED_SDK_9.00.zip","LED/Lib/LogitechLedEnginesWrapper/x64/LogitechLedEnginesWrapper.dll","72bff162eea84915699d4e902153b60bd85755c68f8a2a845c6ae6e81c98204d","46a0773e5ae6ef5b24557f3051e18a62527c7b2c133360dfb21522cbfe9cbdd1","logitechg.com"),
        new("MysticLight_SDK_x64.dll","https://download.msi.com/uti_exe/Mystic_light_SDK.zip","Mystic_light_SDK_1.0.0.08/MysticLight_SDK_x64.dll","799f06c8cbaba8854d6b30883c3e15c2d992c0a86130427fdc7df5f5f2dc7307","ad1bd5a464c120f086839631cf9cb7a56e8e7373209158e66c628a89be06d166","msi.com")
    ];
    static readonly SemaphoreSlim Gate=new(1,1);
    static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=TimeSpan.FromSeconds(45)};
    static string Root=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps","sdk-cache");
    static bool OrdinaryUser(){if(!OperatingSystem.IsWindows())return false;using var identity=WindowsIdentity.GetCurrent();return !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);}
    static Package Spec(string name)=>Packages.Single(p=>p.Name==name);
    static bool Match(Stream stream,string hash)=>Convert.ToHexString(SHA256.HashData(stream)).Equals(hash,StringComparison.OrdinalIgnoreCase);
    static bool SafeUri(Uri uri,string host)=>uri.Scheme=="https"&&uri.IsDefaultPort&&uri.UserInfo.Length==0&&(uri.IdnHost==host||uri.IdnHost.EndsWith("."+host,StringComparison.OrdinalIgnoreCase));
    static string PathFor(Package p)=>Path.Combine(Root,p.DllHash,p.Name);
    static void CheckPath(string path){
        for(string? current=path;!string.IsNullOrEmpty(current);current=Path.GetDirectoryName(current)){
            if((File.Exists(current)||Directory.Exists(current))&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)throw new IOException("Ссылка в пути SDK не разрешена.");
        }
    }
    static FileStream OpenVerified(Package p){
        var path=PathFor(p);CheckPath(path);
        var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try{if(stream.Length>64*1024*1024||!Match(stream,p.DllHash))throw new IOException("Контрольная сумма SDK не совпала.");return stream;}catch{stream.Dispose();throw;}
    }
    internal static bool Available(string name){
        if(!OrdinaryUser())return false;
        try{using var f=OpenVerified(Spec(name));return true;}catch{return false;}
    }
    internal static IntPtr Load(string name){
        if(!OrdinaryUser())throw new IOException("Кэш SDK доступен только обычному пользовательскому Agent.");
        var p=Spec(name);using var locked=OpenVerified(p);
        // Keep the verified file open without write/delete sharing while the loader maps it.
        // Do not search the user-writable SDK directory for dependencies.
        return NativeLibrary.Load(PathFor(p),typeof(RgbSdkProvisioning).Assembly,DllImportSearchPath.System32);
    }
    internal static async Task Ensure(string name,Func<bool>? permitted){
        if(Lighting.Installed(name)||Available(name))return;
        if(!OrdinaryUser())throw new IOException("Для повышенного сеанса импортируйте SDK через Setup.");
        var p=Spec(name);await Gate.WaitAsync();
        try{
            if(Lighting.Installed(name)||Available(name))return;
            void Check(){if(permitted?.Invoke()==false)throw new OperationCanceledException("Разрешение SDK отозвано.");}
            Check();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));var ct=timeout.Token;
            var uri=new Uri(p.Url);byte[]? archive=null;
            for(int hop=0;hop<4;hop++){
                Check();if(!SafeUri(uri,p.Host))throw new IOException("SDK: недопустимый адрес производителя.");
                using var response=await Http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,ct);
                if((int)response.StatusCode is >=300 and <400){uri=new Uri(uri,response.Headers.Location??throw new IOException("SDK: редирект без адреса."));continue;}
                response.EnsureSuccessStatusCode();const int limit=16*1024*1024;
                if(response.Content.Headers.ContentLength>limit)throw new IOException("SDK: архив слишком большой.");
                using var src=await response.Content.ReadAsStreamAsync(ct);using var data=new MemoryStream();var buffer=new byte[65536];
                while(true){Check();var n=await src.ReadAsync(buffer,ct);if(n==0)break;if(data.Length+n>limit)throw new IOException("SDK: архив слишком большой.");data.Write(buffer,0,n);}
                archive=data.ToArray();break;
            }
            if(archive==null)throw new IOException("SDK: слишком много перенаправлений.");
            using var bytes=new MemoryStream(archive);if(!Match(bytes,p.ArchiveHash))throw new IOException("SDK производителя обновился или архив повреждён. Нужна проверка новой версии, автоматическая загрузка остановлена.");
            bytes.Position=0;using var zip=new ZipArchive(bytes,ZipArchiveMode.Read);
            var entry=zip.Entries.SingleOrDefault(e=>e.FullName==p.Entry)??throw new IOException("SDK: ожидаемая DLL отсутствует.");
            if(entry.Length is <512 or >64*1024*1024)throw new IOException("SDK: недопустимый размер DLL.");
            using var extracted=new MemoryStream();using(var src=entry.Open())await src.CopyToAsync(extracted,ct);
            extracted.Position=0;if(!Match(extracted,p.DllHash))throw new IOException("SDK: неверный SHA-256 DLL.");
            extracted.Position=0;using(var pe=new PEReader(extracted,PEStreamOptions.LeaveOpen)){
                if(pe.PEHeaders.CoffHeader.Machine!=Machine.Amd64||(pe.PEHeaders.CoffHeader.Characteristics&Characteristics.Dll)==0)throw new IOException("SDK: требуется x64 DLL.");
            }
            Check();var path=PathFor(p);CheckPath(path);Directory.CreateDirectory(Path.GetDirectoryName(path)!);CheckPath(path);
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{extracted.Position=0;using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){await extracted.CopyToAsync(file,ct);file.Flush(true);}Check();File.Move(temp,path,true);using var verified=OpenVerified(p);}
            finally{if(File.Exists(temp))File.Delete(temp);}
        }finally{Gate.Release();}
    }
    internal static void SelfTest(){
        if(!SafeUri(new Uri(Packages[0].Url),"logitechg.com")||SafeUri(new Uri("https://logitechg.com.example.org/a"),"logitechg.com")||SafeUri(new Uri("http://logitechg.com/a"),"logitechg.com"))throw new Exception("SDK source allowlist");
        foreach(var p in Packages)if(p.ArchiveHash.Length!=64||p.DllHash.Length!=64||!p.ArchiveHash.All(Uri.IsHexDigit)||!p.DllHash.All(Uri.IsHexDigit))throw new Exception("SDK digest");
    }
}
