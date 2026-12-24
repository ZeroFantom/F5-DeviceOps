using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Runtime.Versioning;
using F5.Shared;

/// <summary>Private LAN listener with a per-profile certificate; never adds a system trust root.</summary>
internal sealed record AutomaticLocalHttps(IPAddress Address,X509Certificate2 Certificate){
    internal const int Port=F5.Shared.DeviceOpsDefaults.Server.Port;
    internal string Origin=>new UriBuilder("https",Address.ToString(),Port).Uri.GetLeftPart(UriPartial.Authority);
    internal string Pin=>LocalTls.Pin(Certificate);
    internal static IPAddress? SelectAddress(){
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n=>n.OperationalStatus==OperationalStatus.Up&&n.NetworkInterfaceType is (NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.Wireless80211))
            .Where(n=>!new[]{"vpn","fixnet","virtual","hyper-v","vethernet","wintun","tap-windows","wireguard","warp"}.Any(x=>(n.Name+" "+n.Description).Contains(x,StringComparison.OrdinalIgnoreCase)))
            .SelectMany(n=>{var p=n.GetIPProperties();return p.UnicastAddresses.Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork&&a.IPv4Mask!=null&&SshManagement.PrivateIp(a.Address.ToString())).Select(a=>new{a.Address,Gateway=p.GatewayAddresses.Any(g=>g.Address.AddressFamily==AddressFamily.InterNetwork&&SshManagement.PrivateIp(g.Address.ToString())),Wired=n.NetworkInterfaceType!=NetworkInterfaceType.Wireless80211,n.Id});})
            .OrderByDescending(a=>a.Gateway).ThenByDescending(a=>a.Wired).ThenBy(a=>a.Id,StringComparer.Ordinal).ThenBy(a=>a.Address.ToString(),StringComparer.Ordinal).Select(a=>a.Address).FirstOrDefault();
    }
    [SupportedOSPlatform("windows")]
    internal static AutomaticLocalHttps? Prepare(string dataDir){
        var ip=SelectAddress();if(ip==null)return null;
        var scope=Scope(dataDir);
        var label="F5 DeviceOps LAN "+scope;
        using var store=new X509Store(StoreName.My,StoreLocation.CurrentUser);store.Open(OpenFlags.ReadWrite);
        var now=DateTime.UtcNow;
        // Keep the most recent valid certificate for this profile instead of generating a new identity on every DHCP change.
        // Older versions required the current IP in SAN and thereby invalidated every installed station's exact pin.
        var cert=store.Certificates.Cast<X509Certificate2>().Where(c=>c.FriendlyName==label&&c.HasPrivateKey&&
            c.NotBefore.ToUniversalTime()<=now&&c.NotAfter.ToUniversalTime()>now&&LocalTls.IsAutomaticLanCertificate(c))
            .OrderByDescending(c=>c.NotAfter).ThenBy(c=>c.Thumbprint,StringComparer.Ordinal).FirstOrDefault();
        if(cert!=null)return new(ip,cert);
        using var generated=Generate(ip,scope);
        var password=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));var pfx=generated.Export(X509ContentType.Pkcs12,password);
        try{
            cert=X509CertificateLoader.LoadPkcs12(pfx,password,X509KeyStorageFlags.UserKeySet|X509KeyStorageFlags.PersistKeySet);
            cert.FriendlyName=label;store.Add(cert);return new(ip,cert);
        }finally{CryptographicOperations.ZeroMemory(pfx);}
    }
    internal static string Scope(string dataDir)=>Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(dataDir).ToUpperInvariant())))[..24];
    internal static X509Certificate2 Generate(IPAddress ip,string scope){
        using var rsa=RSA.Create(3072);
        var req=new CertificateRequest("CN=F5 DeviceOps "+scope,rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var san=new SubjectAlternativeNameBuilder();san.AddIpAddress(ip);req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment,true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid("1.3.6.1.5.5.7.3.1")},false));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddYears(10));
    }
}
