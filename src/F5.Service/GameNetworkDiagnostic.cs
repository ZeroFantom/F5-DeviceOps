using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Diagnostics;
using System.Security.Authentication;

internal static class GameNetworkDiagnostic {
    static readonly (string Game,string Host)[] Targets=[
        ("Roblox","status.roblox.com"),("PUBG","support.pubg.com"),("Fortnite","status.epicgames.com"),("Phasmophobia","www.kineticgames.co.uk"),("Warzone","support.activision.com")
    ];
    // Conservative public IPv4 only: never connect to private, loopback, link-local or reserved ranges.
    internal static bool Public(IPAddress address){
        if(address.AddressFamily!=AddressFamily.InterNetwork)return false;
        var b=address.GetAddressBytes();int a=b[0],s=b[1],t=b[2];
        return a>0&&a<224&&a!=10&&a!=127&&!(a==100&&s>=64&&s<=127)&&!(a==169&&s==254)&&!(a==172&&s>=16&&s<=31)&&!(a==192&&(s==168||s==0||s==88&&t==99))&&!(a==198&&(s==18||s==19||s==51&&t==100))&&!(a==203&&s==0&&t==113);
    }
    static async Task<string> Probe(string game,string host){
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));var ct=deadline.Token;var watch=Stopwatch.StartNew();
        var stage="DNS";bool tcp=false;
        try{
            var addresses=(await Dns.GetHostAddressesAsync(host,ct)).Where(Public).Distinct().Take(3).ToArray();
            if(addresses.Length==0)return game+" ("+host+"): DNS — нет допустимого публичного IPv4; TCP/TLS не проверены.";
            stage="TCP";
            foreach(var address in addresses){
                using var client=new TcpClient(AddressFamily.InterNetwork);
                try{using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(2));await client.ConnectAsync(address,443,timeout.Token);}
                catch(Exception e) when(e is SocketException or OperationCanceledException){if(ct.IsCancellationRequested)break;continue;}
                tcp=true;stage="TLS";
                using var tls=new SslStream(client.GetStream(),false);
                try{await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost=host},ct);return game+" ("+host+"): DNS/TCP/TLS OK ("+watch.ElapsedMilliseconds+" мс, весь тест).";}
                catch(Exception e) when(e is AuthenticationException or IOException or OperationCanceledException){if(ct.IsCancellationRequested)break;}
            }
            return game+" ("+host+"): DNS OK; "+(tcp?"TCP OK; TLS не подтверждён":"TCP 443 не подтверждён; TLS не проверен")+".";
        }catch(Exception e) when(e is SocketException or IOException or OperationCanceledException or AuthenticationException){return game+" ("+host+"): "+stage+" не подтверждён (ошибка или таймаут).";}
    }
    internal static async Task<string> Run(Action<string> progress){
        progress("DNS / TCP 443 / TLS: публичные сайты пяти игр");
        var results=await Task.WhenAll(Targets.Select(x=>Probe(x.Game,x.Host)));
        return string.Join("\n",results)+"\nЭто проверка сайтов из службы Windows, не игровых серверов, UDP, Photon, авторизации или состояния инцидентов. Настройки не изменялись.";
    }
    internal static void SelfTest(){
        if(Targets.Length!=5||Targets.Select(x=>x.Host).Distinct().Count()!=5||!Public(IPAddress.Parse("8.8.8.8"))||new[]{"127.0.0.1","10.0.0.1","172.16.0.1","192.168.1.1","169.254.1.1","100.64.0.1","198.18.0.1","192.0.2.1","203.0.113.1","224.0.0.1","::1","::ffff:127.0.0.1"}.Any(s=>Public(IPAddress.Parse(s))))throw new Exception("Game network target / address policy failed");
        Console.WriteLine("PASS: fixed game network targets and public address policy");
    }
}
