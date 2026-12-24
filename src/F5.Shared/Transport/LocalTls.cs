using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace F5.Shared;
/// <summary>Проверяет TLS-сертификат сервера с учётом отпечатка, полученного при регистрации станции.</summary>
public static class LocalTls {
    /// <summary>Проверяет формат необязательного отпечатка сертификата SHA-256.</summary>
    public static bool ValidPin(string? pin)=>pin==null||pin is {Length:64}&&pin.All(Uri.IsHexDigit);
    /// <summary>Возвращает отпечаток сертификата SHA-256 в шестнадцатеричной записи.</summary>
    public static string Pin(X509Certificate2 cert)=>cert.GetCertHashString(HashAlgorithmName.SHA256);
    /// <summary>Проверяет системное доверие либо совпадение заданного отпечатка, срока действия и имени узла.</summary>
    public static bool Verify(X509Certificate2? cert,SslPolicyErrors errors,string? pin){
        if(pin==null)return errors==SslPolicyErrors.None;
        if(!ValidPin(pin)||cert==null||(errors&~SslPolicyErrors.RemoteCertificateChainErrors)!=0)return false;
        var now=DateTime.UtcNow;
        if(now<cert.NotBefore.ToUniversalTime()||now>cert.NotAfter.ToUniversalTime())return false;
        return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(pin),cert.GetCertHash(HashAlgorithmName.SHA256));
    }
    /// <summary>Распознаёт профиль автоматически выпущенного сертификата F5 для локальной сети.</summary>
    public static bool IsAutomaticLanCertificate(X509Certificate2 cert){
        if(!cert.SubjectName.RawData.AsSpan().SequenceEqual(cert.IssuerName.RawData)||
            !System.Text.RegularExpressions.Regex.IsMatch(cert.Subject,@"\ACN=F5 DeviceOps [0-9A-F]{24}\z"))return false;
        var constraints=cert.Extensions.OfType<X509BasicConstraintsExtension>().ToArray();
        var usage=cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().ToArray();
        return constraints.Length==1&&!constraints[0].CertificateAuthority&&usage.Length==1&&
            usage[0].EnhancedKeyUsages.Cast<Oid>().Any(x=>x.Value=="1.3.6.1.5.5.7.3.1")&&
            cert.Extensions.Cast<X509Extension>().Any(x=>x.Oid?.Value=="2.5.29.17");
    }

    /// <summary>
    /// Разрешает смену частного IP после обновления DHCP, если сервер предъявил уже зарегистрированный LAN-сертификат F5.
    /// Исключение неприменимо к новому отпечатку, публичному адресу, DNS-имени, отсутствующему или просроченному сертификату.
    /// В остальных случаях совпадение имени узла обязательно.
    /// </summary>
    public static bool VerifyForOrigin(X509Certificate2? cert,SslPolicyErrors errors,string? pin,Uri origin){
        if(Verify(cert,errors,pin))return true;
        if(pin==null||cert==null||origin.Scheme!="https"||!SshManagement.PrivateIp(origin.Host)||
            (errors&SslPolicyErrors.RemoteCertificateNameMismatch)==0||
            (errors&~(SslPolicyErrors.RemoteCertificateNameMismatch|SslPolicyErrors.RemoteCertificateChainErrors))!=0||
            !IsAutomaticLanCertificate(cert))return false;
        // Exact SHA-256 certificate pin and lifetime checks still apply. TLS proves possession of its private key.
        return Verify(cert,errors&~SslPolicyErrors.RemoteCertificateNameMismatch,pin);
    }
    /// <summary>Настраивает HTTP-клиент без перенаправлений и связывает проверку отпечатка с исходным адресом сервера.</summary>
    public static HttpClientHandler Handler(Uri origin,string? pin){
        if(!ValidPin(pin)||pin!=null&&origin.Scheme!="https")throw new InvalidDataException("Invalid F5 TLS trust");
        var handler=new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=pin==null};
        if(pin!=null)handler.ServerCertificateCustomValidationCallback=(request,cert,_,errors)=>
            request.RequestUri is {} u&&u.GetLeftPart(UriPartial.Authority).Equals(origin.GetLeftPart(UriPartial.Authority),StringComparison.OrdinalIgnoreCase)&&VerifyForOrigin(cert,errors,pin,origin);
        return handler;
    }
    /// <summary>Проверяет правила доверия сертификатам на примерах совпадения и смены адреса сервера.</summary>
    public static void SelfTest(){
        using var a=RSA.Create(2048);using var b=RSA.Create(2048);
        using var ca=new CertificateRequest("CN=F5 test",a,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddDays(1));
        using var cb=new CertificateRequest("CN=F5 test",b,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddDays(1));
        using var expired=new CertificateRequest("CN=F5 expired",a,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2),DateTimeOffset.UtcNow.AddDays(-1));
        var pin=Pin(ca);
        if(Verify(expired,SslPolicyErrors.RemoteCertificateChainErrors,Pin(expired))||!Verify(ca,SslPolicyErrors.RemoteCertificateChainErrors,pin)||Verify(cb,SslPolicyErrors.RemoteCertificateChainErrors,pin)||Verify(ca,SslPolicyErrors.RemoteCertificateNameMismatch,pin)||Verify(ca,SslPolicyErrors.RemoteCertificateChainErrors,null)||Verify(null,SslPolicyErrors.RemoteCertificateNotAvailable,pin))
            throw new InvalidOperationException("F5 TLS pin contract failed");
        using var autoKey=RSA.Create(2048);
        var req=new CertificateRequest("CN=F5 DeviceOps 0123456789ABCDEF01234567",autoKey,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var san=new SubjectAlternativeNameBuilder();san.AddIpAddress(System.Net.IPAddress.Parse("192.168.10.11"));
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid("1.3.6.1.5.5.7.3.1")},false));
        using var automatic=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddDays(1));
        using var stale=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2),DateTimeOffset.UtcNow.AddDays(-1));
        var autoPin=Pin(automatic);
        var mismatch=SslPolicyErrors.RemoteCertificateNameMismatch|SslPolicyErrors.RemoteCertificateChainErrors;
        var changed=new Uri("https://192.168.10.25:5275/");
        if(!IsAutomaticLanCertificate(automatic)||!VerifyForOrigin(automatic,mismatch,autoPin,changed)||
            VerifyForOrigin(automatic,mismatch,null,changed)||VerifyForOrigin(automatic,mismatch,pin,changed)||
            VerifyForOrigin(ca,mismatch,pin,changed)||VerifyForOrigin(stale,mismatch,Pin(stale),changed)||
            VerifyForOrigin(automatic,mismatch,new string('X',64),changed)||
            VerifyForOrigin(automatic,mismatch|SslPolicyErrors.RemoteCertificateNotAvailable,autoPin,changed)||
            VerifyForOrigin(automatic,mismatch,autoPin,new Uri("https://8.8.8.8/"))||
            VerifyForOrigin(automatic,mismatch,autoPin,new Uri("https://f5.example/"))||
            VerifyForOrigin(automatic,mismatch,autoPin,new Uri("http://192.168.10.25/")))
            throw new InvalidOperationException("F5 private LAN certificate migration contract failed");
        Console.WriteLine("PASS: strict TLS, exact F5 LAN pin after private IP change, wrong certificate and expired certificate rejected");
    }
}
