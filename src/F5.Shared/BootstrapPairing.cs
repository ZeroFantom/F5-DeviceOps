using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace F5.Shared;
// A server-issued batch authorization is carried in the downloaded Updater bundle.
// It is not a user-entered pairing code and is never placed in a URL.
public record BootstrapBundle(string Server,string Ticket,DateTimeOffset ExpiresAt,string Version,string? TlsPin=null);
public record BootstrapAutoRequest(string Ticket,string Nonce,string Machine,string Version,string AgentUser,string? InstalledId=null,bool ResumeSetup=false);
public record BootstrapAutoGrant(string Server,string Machine,string Id,string ServiceToken,string AgentToken,string AgentUser,string? ReleasePublicKey,SshProfile? Ssh=null);
public record BootstrapHello(string Id,string Machine,string Version);
public record BootstrapGrant(string Server,string Machine,string Id,string ServiceToken,string AgentToken,string AgentUser,string ReleasePublicKey,SshProfile Ssh);
public record BootstrapEnvelope(string Nonce,string Ciphertext,string Tag);
public record BootstrapReply(string State,BootstrapEnvelope? Envelope=null);
public record BootstrapDefaults(string Club,string AgentUser,string? ReleasePublicKey,SshProfile Ssh);
public record BootstrapPending(string Id,string Machine,string Ip,string Version,DateTimeOffset ExpiresAt,string State);
public static class BootstrapPairing {
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    public const int Port=5276;
    public const string Query="F5-DEVICEOPS-DISCOVER-1";
    /// <summary>Запрос адреса сервера, независимый от готовности первичного развёртывания.</summary>
    public const string RecoveryQuery="F5-DEVICEOPS-RECOVER-DISCOVER-1";
    static readonly byte[] BootstrapQueryBytes=Encoding.ASCII.GetBytes(Query);
    static readonly byte[] RecoveryQueryBytes=Encoding.ASCII.GetBytes(RecoveryQuery);
    /// <summary>Проверяет только тип UDP-запроса; ответ не является авторизацией или подтверждением подлинности сервера.</summary>
    public static bool CanAdvertise(ReadOnlySpan<byte> packet,bool bootstrapReady)=>
        packet.SequenceEqual(RecoveryQueryBytes)||(bootstrapReady&&packet.SequenceEqual(BootstrapQueryBytes));
    public static bool CodeValid(string? s)=>s is {Length:32}&&s.All(Uri.IsHexDigit);
    public static bool IdValid(string? s)=>s is {Length:64}&&s.All(Uri.IsHexDigit);
    public static string NewCode()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    public static string Id(string code)=>Convert.ToHexString(SHA256.HashData(Convert.FromHexString(code)));
    static byte[] Key(string code)=>SHA256.HashData(Convert.FromHexString(code).Concat(Encoding.ASCII.GetBytes("F5-bootstrap-v1")).ToArray());
    public static bool StationName(string? name)=>name is {Length:>0 and <=15}&&
        System.Text.RegularExpressions.Regex.IsMatch(name,@"\A[\p{L}\p{Nd}_-]+\z");
    // Linux permits long and dotted hostnames. The local agent and the server
    // must independently derive the same station name for same-host validation.
    public static string LocalStationName=>OperatingSystem.IsLinux()?LinuxStationName(Environment.MachineName):Environment.MachineName;
    static string LinuxStationName(string host){
        if(StationName(host))return host;
        var prefix=new string(host.Where(char.IsAsciiLetterOrDigit).Take(8).ToArray());
        var tag=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(host)))[..6];
        return (prefix.Length>0?prefix:"Linux")+"-"+tag;
    }
    // A station may be installed on the actual server. SSH and UDP discovery remain peer-only.
    public static bool OwnLanAddress(IPAddress address)=>SshManagement.PrivateIp(address.ToString())&&
        NetworkInterface.GetAllNetworkInterfaces().Any(n=>n.OperationalStatus==OperationalStatus.Up&&
            n.NetworkInterfaceType!=NetworkInterfaceType.Loopback&&n.GetIPProperties().UnicastAddresses.Any(u=>u.Address.Equals(address)));
    public static bool ServerAddress(IPAddress address)=>OwnLanAddress(address)||SshManagement.OnLink(address.ToString());
    public static Uri? Origin(string? s){
        if(!Uri.TryCreate(s,UriKind.Absolute,out var u)||u.Scheme!="https"||u.IsLoopback||u.UserInfo.Length!=0||u.AbsolutePath!="/"||u.Query.Length!=0||u.Fragment.Length!=0||u.Host.Length>253)return null;
        return u;
    }
    public static BootstrapEnvelope Seal(string code,BootstrapGrant grant){
        var nonce=RandomNumberGenerator.GetBytes(12);var plain=JsonSerializer.SerializeToUtf8Bytes(grant,Json);var cipher=new byte[plain.Length];var tag=new byte[16];var key=Key(code);
        try{using var aes=new AesGcm(key,16);aes.Encrypt(nonce,plain,cipher,tag,Encoding.ASCII.GetBytes(Id(code)));return new(Convert.ToBase64String(nonce),Convert.ToBase64String(cipher),Convert.ToBase64String(tag));}
        finally{CryptographicOperations.ZeroMemory(key);CryptographicOperations.ZeroMemory(plain);}
    }
    public static BootstrapGrant Open(string code,BootstrapEnvelope envelope){
        if(!CodeValid(code)||envelope.Ciphertext is not {Length:>0 and <=24000})throw new InvalidDataException("Invalid pairing response");
        var nonce=Convert.FromBase64String(envelope.Nonce);var cipher=Convert.FromBase64String(envelope.Ciphertext);var tag=Convert.FromBase64String(envelope.Tag);var plain=new byte[cipher.Length];var key=Key(code);
        try{using var aes=new AesGcm(key,16);aes.Decrypt(nonce,cipher,tag,plain,Encoding.ASCII.GetBytes(Id(code)));return JsonSerializer.Deserialize<BootstrapGrant>(plain,Json)??throw new InvalidDataException("Missing grant");}
        finally{CryptographicOperations.ZeroMemory(key);CryptographicOperations.ZeroMemory(plain);}
    }
    public static void SelfTest(){
        if(LinuxStationName("PC-01")!="PC-01"||!StationName(LinuxStationName("station-01.lan.local"))||
            LinuxStationName("long-machine-name-one")==LinuxStationName("long-machine-name-two")||
            !StationName("ПК_4")||StationName("pc.local")||StationName("pc\\test")||StationName("1234567890123456")||
            ServerAddress(IPAddress.Loopback)||ServerAddress(IPAddress.Parse("8.8.8.8"))||ServerAddress(IPAddress.IPv6Loopback))
            throw new InvalidOperationException("Bootstrap station or server address validation failed");
        if(!CanAdvertise(Encoding.ASCII.GetBytes(RecoveryQuery),false)||
            CanAdvertise(Encoding.ASCII.GetBytes(Query),false)||
            !CanAdvertise(Encoding.ASCII.GetBytes(Query),true)||
            CanAdvertise(Encoding.ASCII.GetBytes(RecoveryQuery+"x"),true)||
            CanAdvertise(Array.Empty<byte>(),true))
            throw new InvalidOperationException("Recovery discovery contract failed");
        var code=NewCode();var g=new BootstrapGrant("https://f5.example:5275/","PC01","test","service","agent","gamer","release",new("admin","public"));
        var e=Seal(code,g);if(Open(code,e)!=g)throw new Exception("Pairing roundtrip failed");
        bool reject=false;try{Open(NewCode(),e);}catch(CryptographicException){reject=true;}if(!reject)throw new Exception("Wrong pairing secret accepted");
        reject=false;var bytes=Convert.FromBase64String(e.Ciphertext);bytes[0]^=1;try{Open(code,e with{Ciphertext=Convert.ToBase64String(bytes)});}catch(CryptographicException){reject=true;}if(!reject||Origin("http://f5.example/")!=null||Origin("https://user@f5.example/")!=null)throw new Exception("Pairing integrity test failed");
        Console.WriteLine("PASS: authenticated bootstrap grant and server origin policy");
    }
}
