using F5.Shared;
using Microsoft.AspNetCore.DataProtection;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

// The private identity follows a Linux server installation, never an extracted
// executable's temporary directory. No machine-wide certificate store is used.
internal static partial class LinuxServer {
    internal const string IdentityName=".linux-identity";
    const UnixFileMode PrivateFile=UnixFileMode.UserRead|UnixFileMode.UserWrite;
    const UnixFileMode PrivateDir=PrivateFile|UnixFileMode.UserExecute;

    internal static string EnsurePrivate(string directory){
        if(!OperatingSystem.IsLinux())throw new PlatformNotSupportedException();
        directory=Path.GetFullPath(directory);
        for(string? p=directory;p!=null;p=Path.GetDirectoryName(p))
            if(Directory.Exists(p)&&File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Ссылка в пути каталога F5.");
        Directory.CreateDirectory(directory,PrivateDir);
        if(File.GetUnixFileMode(directory)!=PrivateDir)
            throw new UnauthorizedAccessException("Каталог F5 должен иметь права 0700.");
        return directory;
    }
    internal static string Identity(string data)=>EnsurePrivate(Path.Combine(EnsurePrivate(data),IdentityName));
    internal static void VerifyPrivateFile(string path){
        if(!OperatingSystem.IsLinux())throw new PlatformNotSupportedException();
        if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)||File.GetUnixFileMode(path)!=PrivateFile)
            throw new UnauthorizedAccessException("Для файла ключа F5 нужны права 0600.");
    }

    static byte[] Secret(string path,Func<byte[]> generate){
        if(!OperatingSystem.IsLinux())throw new PlatformNotSupportedException();
        if(!File.Exists(path)){
            var fresh=generate();
            var stage=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                using(var output=new FileStream(stage,new FileStreamOptions{
                    Mode=FileMode.CreateNew,Access=FileAccess.Write,Share=FileShare.None,UnixCreateMode=PrivateFile})){
                    output.Write(fresh);output.Flush(true);
                }
                File.Move(stage,path);
            }finally{CryptographicOperations.ZeroMemory(fresh);File.Delete(stage);}
        }
        VerifyPrivateFile(path);
        if(new FileInfo(path).Length is <1 or >32768)throw new InvalidDataException("Invalid F5 identity file");
        return File.ReadAllBytes(path);
    }

    internal static RSA? SigningKey(string data,bool allowCreate){
        var path=Path.Combine(Identity(data),"release.pk8");
        if(!allowCreate&&!File.Exists(path))return null;
        var bytes=Secret(path,()=>{using var key=RSA.Create(3072);return key.ExportPkcs8PrivateKey();});
        var rsa=RSA.Create();
        try{
            rsa.ImportPkcs8PrivateKey(bytes,out int count);
            if(count!=bytes.Length||rsa.KeySize!=3072)throw new InvalidDataException("Invalid F5 release identity");
            return rsa;
        }catch{rsa.Dispose();throw;}
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }

    static X509Certificate2 Certificate(string path,Func<X509Certificate2> generate){
        var pfx=Secret(path,()=>{using var cert=generate();return cert.Export(X509ContentType.Pkcs12);});
        try{return X509CertificateLoader.LoadPkcs12(pfx,null,X509KeyStorageFlags.EphemeralKeySet);}
        finally{CryptographicOperations.ZeroMemory(pfx);}
    }

    internal static AutomaticLocalHttps PrepareHttps(string data,IPAddress ip){
        var cert=Certificate(Path.Combine(Identity(data),"lan.pfx"),
            ()=>AutomaticLocalHttps.Generate(ip,AutomaticLocalHttps.Scope(data)));
        if(!cert.HasPrivateKey||!LocalTls.IsAutomaticLanCertificate(cert)||
           cert.NotBefore.ToUniversalTime()>DateTime.UtcNow||cert.NotAfter.ToUniversalTime()<=DateTime.UtcNow){
            cert.Dispose();throw new InvalidDataException("Недействительный LAN-сертификат F5.");
        }
        return new(ip,cert);
    }

    internal static void ConfigureKeys(IServiceCollection services,string data){
        var identity=Identity(data);
        var cert=Certificate(Path.Combine(identity,"data.pfx"),()=>{
            using var rsa=RSA.Create(3072);
            var request=new CertificateRequest("CN=F5 DeviceOps Local Storage",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment,true));
            return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddYears(20));
        });
        services.AddDataProtection().SetApplicationName("F5.DeviceOps.ClubStorage")
            .PersistKeysToFileSystem(new DirectoryInfo(EnsurePrivate(Path.Combine(data,"storage-keys"))))
            .ProtectKeysWithCertificate(cert).UnprotectKeysWithAnyCertificate(cert);
    }
}
