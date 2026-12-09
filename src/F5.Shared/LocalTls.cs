using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace F5.Shared;
/// <summary>Trust only the server certificate supplied by the administrator's F5 enrollment.</summary>
public static class LocalTls {
    public static bool ValidPin(string? pin)=>pin==null||pin is {Length:64}&&pin.All(Uri.IsHexDigit);
    public static string Pin(X509Certificate2 cert)=>cert.GetCertHashString(HashAlgorithmName.SHA256);
    public static bool Verify(X509Certificate2? cert,SslPolicyErrors errors,string? pin){
        if(pin==null)return errors==SslPolicyErrors.None;
        if(!ValidPin(pin)||cert==null||(errors&~SslPolicyErrors.RemoteCertificateChainErrors)!=0)return false;
        var now=DateTime.UtcNow;
        if(now<cert.NotBefore.ToUniversalTime()||now>cert.NotAfter.ToUniversalTime())return false;
        return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(pin),cert.GetCertHash(HashAlgorithmName.SHA256));
    }
    public static HttpClientHandler Handler(Uri origin,string? pin){
        if(!ValidPin(pin)||pin!=null&&origin.Scheme!="https")throw new InvalidDataException("Invalid F5 TLS trust");
        var handler=new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=pin==null};
        if(pin!=null)handler.ServerCertificateCustomValidationCallback=(request,cert,_,errors)=>
            request.RequestUri is {} u&&u.GetLeftPart(UriPartial.Authority).Equals(origin.GetLeftPart(UriPartial.Authority),StringComparison.OrdinalIgnoreCase)&&Verify(cert,errors,pin);
        return handler;
    }
    public static void SelfTest(){
        using var a=RSA.Create(2048);using var b=RSA.Create(2048);
        using var ca=new CertificateRequest("CN=F5 test",a,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddDays(1));
        using var cb=new CertificateRequest("CN=F5 test",b,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddDays(1));
        using var expired=new CertificateRequest("CN=F5 expired",a,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2),DateTimeOffset.UtcNow.AddDays(-1));
        var pin=Pin(ca);
        if(Verify(expired,SslPolicyErrors.RemoteCertificateChainErrors,Pin(expired))||!Verify(ca,SslPolicyErrors.RemoteCertificateChainErrors,pin)||Verify(cb,SslPolicyErrors.RemoteCertificateChainErrors,pin)||Verify(ca,SslPolicyErrors.RemoteCertificateNameMismatch,pin)||Verify(ca,SslPolicyErrors.RemoteCertificateChainErrors,null)||Verify(null,SslPolicyErrors.RemoteCertificateNotAvailable,pin))
            throw new InvalidOperationException("F5 TLS pin contract failed");
        Console.WriteLine("PASS: F5 TLS pin, wrong certificate and wrong name rejected");
    }
}
