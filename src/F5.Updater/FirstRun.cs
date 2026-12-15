using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

internal static class FirstRun {
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    [DllImport("kernel32.dll")]static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("wtsapi32.dll",CharSet=CharSet.Unicode)]static extern bool WTSQuerySessionInformationW(IntPtr server,uint session,int info,out IntPtr value,out uint bytes);
    [DllImport("wtsapi32.dll")]static extern void WTSFreeMemory(IntPtr value);
    static string? SessionValue(uint session,int info){
        if(!WTSQuerySessionInformationW(IntPtr.Zero,session,info,out var p,out var size))return null;
        try{return size>2&&size<=1024?Marshal.PtrToStringUni(p):null;}finally{WTSFreeMemory(p);}
    }
    static string? LocalUser(){
        var session=WTSGetActiveConsoleSessionId();if(session==uint.MaxValue)return null;
        var user=SessionValue(session,5);var domain=SessionValue(session,7);
        if(!string.Equals(domain,Environment.MachineName,StringComparison.OrdinalIgnoreCase)||user==null||!Regex.IsMatch(user,@"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,19}\z"))return null;
        try{
            var sid=(SecurityIdentifier)new NTAccount(domain!,user).Translate(typeof(SecurityIdentifier));
            if(sid.AccountDomainSid==null||sid.Value.EndsWith("-500",StringComparison.Ordinal))return null;
            return user;
        }catch{return null;}
    }
    static bool Secret(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    static HttpClient Client(Uri origin,IPAddress address,string? pin){
        var handler=new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false,ConnectCallback=async(ctx,cancel)=>{
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            try{await socket.ConnectAsync(address,ctx.DnsEndPoint.Port,cancel);return new NetworkStream(socket,true);}catch{socket.Dispose();throw;}
        }};
        if(pin!=null)handler.SslOptions.RemoteCertificateValidationCallback=(_,cert,_,errors)=>{if(cert==null)return false;using var copy=new System.Security.Cryptography.X509Certificates.X509Certificate2(cert);return LocalTls.VerifyForOrigin(copy,errors,pin,origin);};
        // The F5 pin is scoped to this fixed local server; normal TLS applies otherwise.
        return new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
    }
    static string ProtectedStage(){
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-bootstrap-"+Guid.NewGuid().ToString("N"));
        var acl=new DirectorySecurity();acl.SetAccessRuleProtection(true,false);var admin=new SecurityIdentifier("S-1-5-32-544");acl.SetOwner(admin);
        foreach(var sid in new[]{"S-1-5-18","S-1-5-32-544"})acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        FileSystemAclExtensions.Create(new DirectoryInfo(root),acl);return root;
    }
    internal static async Task<int> Run(string? ticketFile=null){
        var config=ticketFile??Path.Combine(AppContext.BaseDirectory,"F5-enrollment.json");
        if(!Path.IsPathFullyQualified(config)||!Path.GetFileName(config).Equals("F5-enrollment.json",StringComparison.OrdinalIgnoreCase))return 2;
        if(!File.Exists(config)){
            Console.Error.WriteLine("Скачайте комплект Updater своего клуба из веб-панели F5 → Развёртывание → Первое подключение. Код вводить не нужно.");return 2;
        }
        var bundle=Package.Read<BootstrapBundle>(config);var origin=BootstrapPairing.Origin(bundle.Server);
        if(origin==null||!Secret(bundle.Ticket)||!LocalTls.ValidPin(bundle.TlsPin)||bundle.Version!=ReleaseVersion.Current||bundle.ExpiresAt<=DateTimeOffset.UtcNow){Console.Error.WriteLine("Комплект устарел. Скачайте актуальный Updater клуба.");return 2;}
        var user=LocalUser();if(user==null){Console.Error.WriteLine("Войдите на игровом ПК в обычную локальную учётную запись Windows, затем запустите Updater от администратора.");return 3;}
        if(Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent"))){Console.Error.WriteLine("Агент уже установлен. Существующее подключение сохраняется.");return 3;}
        using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(20));
        var ips=(await Dns.GetHostAddressesAsync(origin.DnsSafeHost,ct.Token)).Where(a=>a.AddressFamily==AddressFamily.InterNetwork&&SshManagement.OnLink(a.ToString())).Distinct().ToArray();
        if(ips.Length!=1){Console.Error.WriteLine("Локальный адрес сервера не определён однозначно. Проверьте сеть и DNS.");return 4;}
        using var http=Client(origin,ips[0],bundle.TlsPin);
        // Retry the same request, never create a second station or replace an existing token.
        var request=new BootstrapAutoRequest(bundle.Ticket,Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),Environment.MachineName,ReleaseVersion.Current,user);
        BootstrapAutoGrant? grant=null;
        Console.WriteLine("F5: автоматическая регистрация "+request.Machine+"...");
        for(int i=0;i<5&&grant==null;i++){
            try{
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct.Token);timeout.CancelAfter(TimeSpan.FromSeconds(15));
                using var response=await http.PostAsJsonAsync(new Uri(origin,"/api/bootstrap/auto"),request,timeout.Token);
                if(response.StatusCode==HttpStatusCode.ServiceUnavailable){
                    Console.Error.WriteLine("Сервер готовит ключи. Проверьте OpenSSH Client, ключ выпуска и политику SSH в разделе «Развёртывание». Ожидание готовности…");
                    if(i<4)await Task.Delay(TimeSpan.FromSeconds(10),ct.Token);
                    continue;
                }
                if(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Conflict or HttpStatusCode.BadRequest){Console.Error.WriteLine("Регистрация отклонена: "+(int)response.StatusCode+". Проверьте срок комплекта и отсутствие дублирующей станции.");return 5;}
                if(response.IsSuccessStatusCode)grant=await response.Content.ReadFromJsonAsync<BootstrapAutoGrant>(cancellationToken:timeout.Token);
            }catch(HttpRequestException){}catch(OperationCanceledException) when(!ct.IsCancellationRequested){}
            if(grant==null)await Task.Delay(1500,ct.Token);
        }
        if(grant==null||BootstrapPairing.Origin(grant.Server)!=origin||grant.Machine!=request.Machine||grant.AgentUser!=user||!Guid.TryParseExact(grant.Id,"N",out _)||!Secret(grant.ServiceToken)||!Secret(grant.AgentToken)||grant.AgentToken==grant.ServiceToken)return 5;
        var releaseKey=grant.ReleasePublicKey==null?null:ReleaseTrust.PublicKey(grant.ReleasePublicKey);
        var ssh=grant.Ssh==null?null:SshManagement.Validate(grant.Ssh);
        if(ssh!=null&&string.Equals(ssh.AdminUser,user,StringComparison.OrdinalIgnoreCase)){Console.Error.WriteLine("Администратор SSH должен отличаться от пользователя агента.");return 5;}
        Console.WriteLine(ssh==null?"Регистрация и Agent/Service продолжатся без SSH. Для автоматической подготовки SSH задайте отдельные учётные записи в F5 → Развёртывание → Первое подключение → Политика SSH. Не перерегистрируйте уже подключённый ПК.":"Получен публичный ключ SSH клуба. Существующий OpenSSH не перезаписывается.");
        var root=ProtectedStage();
        try{
            var archive=Path.Combine(root,"kit.zip");var extracted=Path.Combine(root,"kit");bool downloaded=false;
            Console.WriteLine("Загрузка агента, службы и Updater с локального сервера...");
            for(int i=0;i<5&&!downloaded;i++){
                using var req=new HttpRequestMessage(HttpMethod.Get,new Uri(origin,"/api/bootstrap/kit/"+grant.Id));req.Headers.Authorization=new("Bearer",grant.ServiceToken);
                using var response=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct.Token);
                if(response.StatusCode==HttpStatusCode.TooManyRequests){await Task.Delay(2000,ct.Token);continue;}
                response.EnsureSuccessStatusCode();
                if(response.Content.Headers.ContentLength is not long length||length<=0||length>Package.MaxArchive||!response.Headers.TryGetValues("X-F5-SHA256",out var values)||!Secret(values.SingleOrDefault()))throw new InvalidDataException("Invalid package metadata");
                var expected=values.Single();
                using(var output=new FileStream(archive,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.Asynchronous)){
                    using var input=await response.Content.ReadAsStreamAsync(ct.Token);var buffer=new byte[65536];int n;long size=0;
                    while((n=await input.ReadAsync(buffer,ct.Token))>0){size+=n;if(size>length)throw new IOException("Package exceeds expected size");await output.WriteAsync(buffer.AsMemory(0,n),ct.Token);}
                    if(size!=length)throw new IOException("Incomplete client package");output.Position=0;
                    if(!Convert.ToHexString(await SHA256.HashDataAsync(output,ct.Token)).Equals(expected,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Client package digest mismatch");
                }
                downloaded=true;
            }
            if(!downloaded)return 6;
            Package.Extract(archive,extracted,ReleaseVersion.Current,true);
            var installGrant=new ManagedInstallGrant(grant.Machine,grant.Server,grant.Id,grant.ServiceToken,
                grant.AgentUser,grant.AgentToken,releaseKey,bundle.TlsPin,ssh);
            if(!ManagedInstallChannel.Valid(installGrant,Environment.MachineName))throw new InvalidDataException("Invalid installation grant");
            var agent=Path.Combine(extracted,"agent","F5.Agent.exe");
            var start=new ProcessStartInfo(agent){UseShellExecute=false,RedirectStandardInput=true,WorkingDirectory=Path.GetDirectoryName(agent)!};
            start.ArgumentList.Add("--managed-install-stdin");
            Console.WriteLine("Регистрация готова. Установка и запуск агента...");
            using var p=Process.Start(start)??throw new IOException("Agent setup unavailable");
            using(var sendTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(30))){
                try{await ManagedInstallChannel.WriteAsync(p.StandardInput.BaseStream,installGrant,sendTimeout.Token);}
                finally{p.StandardInput.Close();}
            }
            await p.WaitForExitAsync();
            Console.WriteLine(p.ExitCode==0?"Служба подключена; запуск агента запрошен в пользовательском сеансе.":InstallationStatus.Describe(p.ExitCode));
            var preparation=StationPreparation.Read(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Service"),grant.Id);
            if(StationPreparation.ManualGuidance(preparation) is {} guidance)Console.WriteLine("После установки: "+guidance);
            if(preparation?.WindowsWakeAction=="configured-pending")Console.WriteLine("Magic Packet настроен в драйвере без перезапуска адаптера. Проверьте применение в окно обслуживания.");
            else if(preparation?.WindowsWakeAction=="uncertain")Console.WriteLine("Результат настройки Magic Packet не подтверждён. Автоматический повтор не выполняется.");
            if(preparation?.SshPolicy=="failed"&&InstallationStatus.SshIssueText(preparation.SshSetupIssue) is {} issue&&issue!=InstallationStatus.Describe(p.ExitCode))
                Console.Error.WriteLine(issue);
            return p.ExitCode;
        }finally{try{Directory.Delete(root,true);}catch{}}
    }
}
