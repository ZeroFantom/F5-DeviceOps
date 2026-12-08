using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using F5.Shared;

internal static class FirstRun {
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static async Task<(Uri Origin,IPAddress Address)[]> Discover(CancellationToken ct){
        using var udp=new UdpClient(AddressFamily.InterNetwork){EnableBroadcast=true};
        var bytes=Encoding.ASCII.GetBytes(BootstrapPairing.Query);
        await udp.SendAsync(bytes,new IPEndPoint(IPAddress.Broadcast,BootstrapPairing.Port),ct);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(5));var results=new HashSet<(Uri,IPAddress)>();
        try{while(results.Count<8){
            var p=await udp.ReceiveAsync(timeout.Token);if(p.Buffer.Length>512||!SshManagement.OnLink(p.RemoteEndPoint.Address.ToString()))continue;
            var u=BootstrapPairing.Origin(Encoding.UTF8.GetString(p.Buffer));if(u==null)continue;
            var addresses=await Dns.GetHostAddressesAsync(u.DnsSafeHost,timeout.Token);if(addresses.Length>0&&addresses.All(a=>a.Equals(p.RemoteEndPoint.Address)))results.Add((u,p.RemoteEndPoint.Address));
        }}catch(OperationCanceledException) when(!ct.IsCancellationRequested){}
        return results.ToArray();
    }
    internal static async Task<int> Run(){
        var kit=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));var agent=Path.Combine(kit,"agent","F5.Agent.exe");
        if(!File.Exists(agent)||!File.Exists(Path.Combine(kit,"service","F5.Service.exe"))){Console.Error.WriteLine("Нужен полный доверенный установочный комплект F5.");return 2;}
        using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var code=BootstrapPairing.NewCode();var id=BootstrapPairing.Id(code);var hello=new BootstrapHello(id,Environment.MachineName,ReleaseVersion.Current);
        Console.WriteLine("F5: поиск локального сервера...");
        var servers=await Discover(ct.Token);if(servers.Length==0){Console.Error.WriteLine("Сервер не найден. Проверьте HTTPS, DNS и UDP 5276.");return 4;}
        Console.WriteLine("Имя ПК: "+hello.Machine);
        Console.WriteLine("Код подтверждения (введите в веб-панели F5): "+code);
        Console.WriteLine("Ожидание разрешения администратора...");
        BootstrapGrant? grant=null;
        while(!ct.IsCancellationRequested&&grant==null){
            foreach(var server in servers){
                var u=server.Origin;
                try{
                    using var handler=new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false,ConnectCallback=async(ctx,cancel)=>{var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);try{await socket.ConnectAsync(server.Address,ctx.DnsEndPoint.Port,cancel);return new NetworkStream(socket,true);}catch{socket.Dispose();throw;}}};
                    using var http=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(5)};
                    using var response=await http.PostAsJsonAsync(new Uri(u,"/api/bootstrap/hello"),hello,ct.Token);
                    if(!response.IsSuccessStatusCode)continue;var reply=await response.Content.ReadFromJsonAsync<BootstrapReply>(cancellationToken:ct.Token);
                    if(reply is {State:"approved",Envelope:not null}){
                        var candidate=BootstrapPairing.Open(code,reply.Envelope);
                        if(BootstrapPairing.Origin(candidate.Server)!=u||candidate.Machine!=hello.Machine||!Guid.TryParseExact(candidate.Id,"N",out _))continue;
                        _=SshManagement.Validate(candidate.Ssh);_=ReleaseTrust.PublicKey(candidate.ReleasePublicKey);grant=candidate;break;
                    }
                }catch(Exception) when(!ct.IsCancellationRequested){}
            }
            if(grant==null)await Task.Delay(3000,ct.Token);
        }
        if(grant==null)return 5;
        Console.WriteLine("Регистрация подтверждена. Установка компонентов...");
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-bootstrap-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try{
            var acl=new DirectorySecurity();acl.SetAccessRuleProtection(true,false);var admin=new SecurityIdentifier("S-1-5-32-544");acl.SetOwner(admin);
            foreach(var sid in new[]{"S-1-5-18","S-1-5-32-544"})acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            new DirectoryInfo(root).SetAccessControl(acl);
            var file=Path.Combine(root,"enrollment.json");
            File.WriteAllText(file,JsonSerializer.Serialize(new{schema=1,role="service",machine=grant.Machine,server=grant.Server,id=grant.Id,token=grant.ServiceToken,allowInsecureLab=false,agentUser=grant.AgentUser,agentToken=grant.AgentToken,releasePublicKey=grant.ReleasePublicKey,ssh=grant.Ssh},Json));
            var start=new ProcessStartInfo(agent){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(agent)!};start.ArgumentList.Add("--managed-install");start.ArgumentList.Add(file);
            using var p=Process.Start(start)??throw new IOException("Agent setup unavailable");await p.WaitForExitAsync();
            Console.WriteLine(p.ExitCode==0?"Установка подтверждена. Агент запустится при входе пользователя.":"Установка не подтверждена; проверьте состояние на сервере. Код "+p.ExitCode);
            return p.ExitCode;
        }finally{Directory.Delete(root,true);}
    }
}
