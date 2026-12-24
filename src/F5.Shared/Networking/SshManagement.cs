using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
namespace F5.Shared;
/// <summary>Параметры администрирования станции с открытым ключом подключения.</summary>
public record SshProfile(string AdminUser,string PublicKey,bool AllowPreviewMsi=false,bool UseGitHubPackage=true);
/// <summary>Локальный адрес и профиль обслуживания, назначенные станции.</summary>
public record ManagementAddress(string? Address,SshProfile? Ssh=null);
// A single response to the station's own fresh health report. No executable,
// paths, passwords, user names or keys can be supplied by this command.
/// <summary>Задание обслуживания, связанное с наблюдением подготовки конкретной станции.</summary>
public sealed record SshMaintenanceOrder(string StationId,DateTimeOffset ObservedAt,string Action) {
    /// <summary>Сверяет отчёт с идентификатором станции и временем исходного наблюдения.</summary>
    public bool Matches(StationPreparationReport r,DateTimeOffset now)=>
        StationId==r.StationId&&ObservedAt==r.At&&now>=r.At&&now-r.At<=TimeSpan.FromMinutes(2)&&
        (Action=="provision"&&r.SshService=="not-detected"||Action=="resume"&&r.SshService=="stopped");
}
/// <summary>Проверяет параметры SSH и получает от сервера адрес управления станцией.</summary>
public static class SshManagement {
    /// <summary>Проверяет принадлежность адреса поддерживаемым частным IPv4-диапазонам.</summary>
    public static bool PrivateIp(string? s){if(s==null||!IPAddress.TryParse(s,out var ip)||ip.AddressFamily!=AddressFamily.InterNetwork||ip.ToString()!=s)return false;var b=ip.GetAddressBytes();return b[0]==10||b[0]==172&&b[1]>=16&&b[1]<=31||b[0]==192&&b[1]==168;}
    /// <summary>Определяет доступность адреса в непосредственно подключённой локальной сети.</summary>
    public static bool OnLink(string s){
        if(!PrivateIp(s))return false;
        var target=IPAddress.Parse(s);var b=target.GetAddressBytes();
        return NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up&&n.NetworkInterfaceType!=NetworkInterfaceType.Loopback).SelectMany(n=>n.GetIPProperties().UnicastAddresses).Any(u=>u.Address.AddressFamily==AddressFamily.InterNetwork&&u.IPv4Mask!=null&&!u.Address.Equals(target)&&u.Address.GetAddressBytes().Zip(u.IPv4Mask.GetAddressBytes(),(v,m)=>(v,m)).Select((x,i)=>(x.v&x.m)==(b[i]&x.m)).All(x=>x));
    }
    /// <summary>Проверяет имя администратора и формат предоставленного открытого ключа.</summary>
    public static SshProfile Validate(SshProfile p){
        if(p.AdminUser==null||!Regex.IsMatch(p.AdminUser,@"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,19}\z")||p.PublicKey is not {Length:>0 and <=1024}||p.PublicKey.Any(char.IsControl))throw new InvalidDataException("Invalid SSH administrator or public key");
        var parts=p.PublicKey.Split(' ',StringSplitOptions.RemoveEmptyEntries);if(parts.Length<2||parts[0]!="ssh-ed25519")throw new InvalidDataException("Use an Ed25519 public key");
        var b=Convert.FromBase64String(parts[1]);if(b.Length!=51||BinaryPrimitives.ReadUInt32BigEndian(b)!=11||Encoding.ASCII.GetString(b,4,11)!="ssh-ed25519"||BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(15))!=32)throw new InvalidDataException("Invalid SSH key");
        return p with{AdminUser=p.AdminUser.ToLowerInvariant(),PublicKey="ssh-ed25519 "+Convert.ToBase64String(b)};
    }
    /// <summary>Запрашивает у сервера только адрес управления зарегистрированной станции.</summary>
    public static async Task<string?> Discover(Uri server,string id,string token,CancellationToken ct,string? tlsPin=null)=>
        (await ResolveManagement(server,id,token,ct,tlsPin,false))?.Address;
    /// <summary>Получает и проверяет ответ с адресом управления и назначенными параметрами SSH.</summary>
    public static async Task<ManagementAddress?> ResolveManagement(Uri server,string id,string token,CancellationToken ct,string? tlsPin,bool repair){
        if(server.Scheme!="https"||server.IsLoopback||!Guid.TryParseExact(id,"N",out _)||token is not {Length:64}||!token.All(Uri.IsHexDigit))return null;
        var candidates=(await Dns.GetHostAddressesAsync(server.DnsSafeHost,ct)).Where(a=>OnLink(a.ToString())).Distinct().Take(8).ToArray();
        foreach(var ip in candidates){
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var handler=new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false,ConnectCallback=async(ctx,cancel)=>{
                var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);try{await socket.ConnectAsync(ip,ctx.DnsEndPoint.Port,cancel);return new NetworkStream(socket,true);}catch{socket.Dispose();throw;}
            }};
            if(tlsPin!=null)handler.SslOptions.RemoteCertificateValidationCallback=(_,cert,_,errors)=>{if(cert==null)return false;using var copy=new System.Security.Cryptography.X509Certificates.X509Certificate2(cert);return LocalTls.VerifyForOrigin(copy,errors,tlsPin,server);};
            using var http=new HttpClient(handler);
            try{
                using var req=new HttpRequestMessage(HttpMethod.Get,new Uri(server,$"/api/v1/service/{id}/management-address"+(repair?"?sshRepair=true":"")));req.Headers.Authorization=new("Bearer",token);
                using var response=await http.SendAsync(req,timeout.Token);if(!response.IsSuccessStatusCode)continue;
                var result=await response.Content.ReadFromJsonAsync<ManagementAddress>(cancellationToken:timeout.Token);
                if(result?.Address==ip.ToString())return result;
            }catch(Exception) when(!ct.IsCancellationRequested){}
        }
        return null;
    }
    /// <summary>Проверяет разбор допустимых и отклонение некорректных параметров SSH.</summary>
    public static void SelfTest(){
        var b=new byte[51];BinaryPrimitives.WriteUInt32BigEndian(b,11);Encoding.ASCII.GetBytes("ssh-ed25519").CopyTo(b,4);BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(15),32);RandomNumberGenerator.Fill(b.AsSpan(19));
        var key="ssh-ed25519 "+Convert.ToBase64String(b);var p=new SshProfile("Admin",key+" comment");
        if(Validate(p).PublicKey!=key||Validate(p).AdminUser!="admin"||!PrivateIp("192.168.1.5")||PrivateIp("8.8.8.8")||PrivateIp("127.0.0.1"))throw new Exception("SSH validation failed");
        foreach(var bad in new[]{p with{AdminUser="*"},p with{PublicKey="command=bad "+key},p with{PublicKey=key+"\n"+key},p with{PublicKey="ssh-ed25519 AAAA"}}){bool rejected=false;try{Validate(bad);}catch{rejected=true;}if(!rejected)throw new Exception("Invalid SSH profile accepted");}
        Console.WriteLine("PASS: SSH profile and local management address validation");
    }
}
