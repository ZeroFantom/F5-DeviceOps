using F5.Shared;
using Microsoft.AspNetCore.DataProtection;
using System.Net;
using System.Security.Cryptography;

internal static partial class LinuxServer {
    internal static async Task SelfTest(){
        using var package=LinuxServerPackage.Load()??throw new InvalidOperationException("Run the published Linux server");
        var old=Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.DataDir);
        var test=Directory.CreateTempSubdirectory("f5-linux-server-");
        try{
            var data=test.FullName;
            Environment.SetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.DataDir,data);
            using var first=PrepareHttps(data,IPAddress.Parse("192.168.10.11")).Certificate;
            using var second=PrepareHttps(data,IPAddress.Parse("192.168.10.12")).Certificate;
            if(!first.HasPrivateKey||LocalTls.Pin(first)!=LocalTls.Pin(second))throw new Exception("Linux server TLS changed");
            ServiceProvider Provider(){
                var services=new ServiceCollection();
                ConfigureKeys(services,data);
                return services.BuildServiceProvider();
            }
            byte[] encrypted;
            var plain=RandomNumberGenerator.GetBytes(32);
            using(var provider=Provider())
                encrypted=provider.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Protect(plain);
            using(var provider=Provider()){
                var result=provider.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Unprotect(encrypted);
                if(!result.SequenceEqual(plain))throw new Exception("Linux storage key reload failed");
            }
            if(await DeploymentTrust.Prepare(true,default) is not IStatusCodeHttpResult {StatusCode:200}||
               await SshDeployment.VerifyInitializationIdentity(default) is not {Length:64})
                throw new Exception("Linux SSH identity failed");
            if(!OperatingSystem.IsLinux())throw new PlatformNotSupportedException();
            var unsafePath=EnsurePrivate(Path.Combine(data,"unsafe-test"));
            File.SetUnixFileMode(unsafePath,PrivateDir|UnixFileMode.GroupRead);
            try{EnsurePrivate(unsafePath);throw new Exception("Linux server accepted a shared data directory");}
            catch(UnauthorizedAccessException){}
            var link=Path.Combine(data,"linked-test");
            Directory.CreateSymbolicLink(link,Identity(data));
            try{EnsurePrivate(link);throw new Exception("Linux server accepted linked storage");}
            catch(IOException){}
            Directory.Delete(link);
            Console.WriteLine("PASS: Linux Server private storage, persistent HTTPS, data protection and Ed25519 keys");
            var releases=new Releases(data);
            using var bundle=new BundledStationRelease(data,releases,()=>null);
            bundle.PrepareLinux(null,default);
            using var reloaded=SigningKey(data,false);
            var version=ReleaseVersion.Current;
            if(bundle.LocalKey==null||reloaded==null||ReleaseTrust.PublicKey(reloaded.ToXmlString(false))!=bundle.LocalKey||
               releases.ReadExecutableReference(version,bundle.LocalKey)==null||
               !new UpdaterSelfRelease(data).Ready(version,bundle.LocalKey)||
               !RemoteDeployment.ClientKitReady()||RemoteDeployment.Ready())
                throw new Exception("Linux Windows payload validation failed");
            Console.WriteLine("PASS: Linux Server React entry, embedded Windows kit and signed releases");
            await BootstrapLocalTest.Run();
        }finally{
            Environment.SetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.DataDir,old);
            test.Delete(true);
        }
    }
}
