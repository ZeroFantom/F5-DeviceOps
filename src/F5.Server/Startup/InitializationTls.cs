using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using F5.Shared;

/// <summary>Проверяет действующий HTTPS listener, а не только файл сертификата.
/// Подключение только к адресу, выбранному самим сервером; браузер не задаёт цель или pin.</summary>
internal sealed class InitializationTls(IPAddress listenerAddress,Uri origin,X509Certificate2 certificate,bool automatic){
    readonly string fingerprint=LocalTls.Pin(certificate);
    internal string Origin=>origin.GetLeftPart(UriPartial.Authority);
    internal string Fingerprint=>fingerprint;
    static bool CertificateMatches(X509Certificate2? presented,SslPolicyErrors errors,string expected,Uri origin,bool automatic){
        if(presented==null||!LocalTls.ValidPin(expected))return false;
        if(!CryptographicOperations.FixedTimeEquals(presented.GetCertHash(HashAlgorithmName.SHA256),Convert.FromHexString(expected)))return false;
        var now=DateTime.UtcNow;
        if(presented.NotBefore.ToUniversalTime()>now||presented.NotAfter.ToUniversalTime()<=now)return false;
        // A managed HTTPS certificate must satisfy ordinary OS trust and hostname checks.
        // Automatic F5 LAN certificates are accepted only with the exact enrollment pin
        // and the existing narrow private-IP profile; no blanket certificate bypass.
        return automatic?LocalTls.IsAutomaticLanCertificate(presented)&&LocalTls.VerifyForOrigin(presented,errors,expected,origin):errors==SslPolicyErrors.None;
    }
    internal async Task<string?> Verify(CancellationToken ct){
        if(origin.Scheme!="https"||origin.Port is <1 or >65535||origin.UserInfo.Length!=0||origin.AbsolutePath!="/"||origin.Query.Length!=0||origin.Fragment.Length!=0||
           listenerAddress.Equals(IPAddress.Any)||listenerAddress.Equals(IPAddress.IPv6Any)||automatic&&(!SshManagement.PrivateIp(listenerAddress.ToString())||origin.Host!=listenerAddress.ToString()))return null;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromSeconds(8));
        try{
            using var tcp=new TcpClient(listenerAddress.AddressFamily);
            await tcp.ConnectAsync(listenerAddress,origin.Port,limit.Token);
            using var tls=new SslStream(tcp.GetStream(),false,(_,remote,_,errors)=>{
                if(remote is not X509Certificate2 presented)return false;
                return CertificateMatches(presented,errors,fingerprint,origin,automatic);
            });
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost=origin.IdnHost,EnabledSslProtocols=SslProtocols.None,CertificateRevocationCheckMode=automatic?X509RevocationMode.NoCheck:X509RevocationMode.Online},limit.Token);
            return tls.IsAuthenticated&&tls.IsEncrypted&&tls.IsSigned?fingerprint:null;
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception e) when(e is IOException or SocketException or AuthenticationException or OperationCanceledException or CryptographicException or ArgumentException or InvalidOperationException){return null;}
    }
    internal static async Task SelfTest(){
        using var key=RSA.Create(2048);using var other=RSA.Create(2048);
        var req=new CertificateRequest("CN=F5 DeviceOps 0123456789ABCDEF01234567",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var san=new SubjectAlternativeNameBuilder();san.AddIpAddress(IPAddress.Parse("192.168.10.11"));req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid("1.3.6.1.5.5.7.3.1")},false));
        using var cert=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddDays(1));
        using var expired=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2),DateTimeOffset.UtcNow.AddDays(-1));
        using var wrong=new CertificateRequest("CN=wrong",other,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddDays(1));
        var origin=new Uri("https://192.168.10.11:5275/");
        var pin=LocalTls.Pin(cert);var chain=SslPolicyErrors.RemoteCertificateChainErrors;
        if(!CertificateMatches(cert,chain,pin,origin,true)||CertificateMatches(cert,chain,pin,origin,false)||
           CertificateMatches(wrong,chain,pin,origin,true)||CertificateMatches(expired,chain,LocalTls.Pin(expired),origin,true)||
           CertificateMatches(null,SslPolicyErrors.RemoteCertificateNotAvailable,pin,origin,true))
            throw new Exception("Initialization TLS trust contract failed");
        // Exercise an actual TLS handshake: an untrusted managed listener must be rejected,
        // even when it presents the expected certificate and owns the corresponding key.
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try{
            var port=((IPEndPoint)listener.LocalEndpoint).Port;
            async Task Serve(){
                using var client=await listener.AcceptTcpClientAsync(timeout.Token);
                using var ssl=new SslStream(client.GetStream());
                try{await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{ServerCertificate=cert},timeout.Token);}
                catch(AuthenticationException){}catch(IOException){}
            }
            var serve=Serve();
            var probe=new InitializationTls(IPAddress.Loopback,new Uri("https://127.0.0.1:"+port+"/"),cert,false);
            var result=await probe.Verify(timeout.Token);await serve;
            if(result!=null)throw new Exception("Untrusted managed TLS listener accepted");
        }finally{listener.Stop();}
        Console.WriteLine("PASS: initialization TLS trust, exact certificate, lifetime and real handshake rejection");
    }
}
