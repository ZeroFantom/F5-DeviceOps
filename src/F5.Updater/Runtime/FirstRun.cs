using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using static F5.Shared.InstallationLog;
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
        // The account that supplied UAC credentials may differ from the interactive user.
        using var launcher=Process.GetCurrentProcess();
        var session=launcher.SessionId>0?(uint)launcher.SessionId:WTSGetActiveConsoleSessionId();if(session==uint.MaxValue)return null;
        var user=SessionValue(session,5);var domain=SessionValue(session,7);
        if(!string.Equals(domain,Environment.MachineName,StringComparison.OrdinalIgnoreCase)||user==null||!ManagedInstallChannel.LocalAccountName(user))return null;
        try{
            var sid=(SecurityIdentifier)new NTAccount(domain!,user).Translate(typeof(SecurityIdentifier));
            if(sid.AccountDomainSid==null||sid.Value.EndsWith("-500",StringComparison.Ordinal))return null;
            return user;
        }catch{return null;}
    }
    static bool Secret(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    static HttpClient Client(Uri origin,IPAddress address,string? pin){
        // Keep both ends of a same-PC connection on the advertised LAN interface, including retries.
        var local=BootstrapPairing.OwnLanAddress(address);
        Write(local?"Подключение к F5 Server на этом ПК через его сетевой адрес":"Подключение к F5 Server по локальной сети");
        var handler=new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false,ConnectCallback=async(ctx,cancel)=>{
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            try{
                if(local)socket.Bind(new IPEndPoint(address,0));
                await socket.ConnectAsync(address,ctx.DnsEndPoint.Port,cancel);
                return new NetworkStream(socket,true);
            }catch{socket.Dispose();throw;}
        }};
        if(pin!=null)handler.SslOptions.RemoteCertificateValidationCallback=(_,cert,_,errors)=>{if(cert==null)return false;using var copy=new System.Security.Cryptography.X509Certificates.X509Certificate2(cert);return LocalTls.VerifyForOrigin(copy,errors,pin,origin);};
        // The F5 pin is scoped to this fixed local server; normal TLS applies otherwise.
        return new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
    }
    // Only display known diagnostics. Never copy a response header or body into a privileged dialog.
    static string Denied(HttpResponseMessage response){
        var reason=response.Headers.TryGetValues("X-F5-Bootstrap-Reason",out var values)?values.FirstOrDefault():null;
        return "HTTP 403. "+(reason switch{
            "network"=>"F5 Server отклонил сетевой адрес. Проверьте локальный IPv4 и интерфейс, на котором запущен сервер.",
            "host-name"=>"Локальное подключение пришло с другим именем ПК. Проверьте имя Windows и перезапустите F5 Server после переименования.",
            "invitation"=>"Сервер не распознал приглашение. Скачайте новый архив на этом сервере и распакуйте оба файла в пустую папку.",
            "address-changed"=>"С регистрации изменился IP станции. Повторите запуск с прежним сетевым адресом.",
            "download"=>"Разрешение на загрузку комплекта истекло или отозвано. Проверьте регистрацию в «Рабочих станциях».",
            _=>"Сервер не сообщил причину отказа. Проверьте версию F5 Server и скачайте действующий комплект на этом сервере."
        });
    }
    internal static void SelfTest(){
        using var denied=new HttpResponseMessage(HttpStatusCode.Forbidden);
        var reasons=new HashSet<string>{Denied(denied)};
        foreach(var code in new[]{"network","host-name","invitation","address-changed","download"}){
            denied.Headers.Add("X-F5-Bootstrap-Reason",code);
            if(!reasons.Add(Denied(denied)))throw new Exception("Missing HTTP 403 diagnostic");
            denied.Headers.Clear();
        }
        denied.Headers.Add("X-F5-Bootstrap-Reason","untrusted-header");
        if(Denied(denied).Contains("untrusted-header"))throw new Exception("Untrusted header in installation log");
        Console.WriteLine("PASS: fixed bootstrap denial messages and no raw response text");
    }
    static string ProtectedStage(){
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-bootstrap-"+Guid.NewGuid().ToString("N"));
        var acl=new DirectorySecurity();acl.SetAccessRuleProtection(true,false);var admin=new SecurityIdentifier("S-1-5-32-544");acl.SetOwner(admin);
        foreach(var sid in new[]{"S-1-5-18","S-1-5-32-544"})acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        FileSystemAclExtensions.Create(new DirectoryInfo(root),acl);return root;
    }
    sealed record Installed(string? Id,string? Token);
    static string? InstalledId(out bool resumeSetup){
        resumeSetup=false;
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Service");
        var path=Path.Combine(root,"settings.json");
        if(!File.Exists(path))return null;
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new InstallationFailure("Папка службы или настройки содержат ссылку. Проверьте прежнюю установку F5.");
        try{
            var installed=Package.Read<Installed>(path);
            if(!Guid.TryParseExact(installed.Id,"N",out _)||!Secret(installed.Token))return null;
            // Older Setup wrote the updater after provisioning the agent but before
            // clearing the first-install marker. Only the server can confirm enrollment.
            if(ManagedInstallChannel.Pending(root,installed.Id!)){
                var updater=Path.Combine(root,"updater");
                if(!File.Exists(Path.Combine(updater,"bin",StationFiles.UpdaterExecutable))||
                   !File.Exists(Path.Combine(updater,"release-public.xml"))||
                   !File.Exists(Path.Combine(updater,"version.txt")))return null;
                resumeSetup=true;
            }
            return installed.Id;
        }catch(Exception e) when(e is JsonException or InvalidDataException){return null;}
    }

    // Only the same computer, user, ticket and IP may resume a failed download.
    // The local random value never leaves the machine. Do not persist the ticket or grants.
    static string RequestNonce(string ticket,string user){
        var dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5 DeviceOps Bootstrap","Current");
        if(!Directory.Exists(dir))return Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        foreach(var part in new[]{Path.GetDirectoryName(dir)!,dir})
            if((File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)throw new InstallationFailure("Папка установки Bootstrap содержит ссылку.");
        var file=Path.Combine(dir,"retry.key");
        if(!File.Exists(file)){
            var acl=new FileSecurity();acl.SetAccessRuleProtection(true,false);
            foreach(var sid in new[]{"S-1-5-18","S-1-5-32-544"})acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),FileSystemRights.FullControl,AccessControlType.Allow));
            using var output=new FileInfo(file).Create(FileMode.CreateNew,FileSystemRights.Write,FileShare.None,4096,FileOptions.None,acl);
            output.Write(RandomNumberGenerator.GetBytes(32));
        }
        if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0||new FileInfo(file).Length!=32)
            throw new InstallationFailure("Не удалось проверить локальный ключ повтора установки.");
        var key=File.ReadAllBytes(file);
        try{return Convert.ToHexString(HMACSHA256.HashData(key,System.Text.Encoding.UTF8.GetBytes(ticket+"|"+Environment.MachineName+"|"+user)));}
        finally{CryptographicOperations.ZeroMemory(key);}
    }
    internal static async Task<int> Run(string? ticketFile=null){
        Write("Проверка комплекта клуба");
        var config=ticketFile??Path.Combine(AppContext.BaseDirectory,"F5-enrollment.json");
        if(!Path.IsPathFullyQualified(config)||!Path.GetFileName(config).Equals("F5-enrollment.json",StringComparison.OrdinalIgnoreCase)||!File.Exists(config))
            return Fail(2,"Распакуйте архив целиком. Рядом с EXE нужен файл F5-enrollment.json.");
        var bundle=Package.Read<BootstrapBundle>(config);var origin=BootstrapPairing.Origin(bundle.Server);
        if(origin==null||!Secret(bundle.Ticket)||!LocalTls.ValidPin(bundle.TlsPin)||bundle.Version!=ReleaseVersion.Current||bundle.ExpiresAt<=DateTimeOffset.UtcNow)
            return Fail(2,"Комплект недействителен или устарел. Проверьте часы ПК и скачайте новый архив в разделе «Развёртывание».");
        if(!BootstrapPairing.StationName(Environment.MachineName))return Fail(2,"Проверьте имя ПК. Требуется локальное имя Windows до 15 символов.");
        Write("Проверка сеанса Windows");
        var user=LocalUser();
        if(user==null)return Fail(3,"Не удалось определить локального пользователя. Запустите EXE из обычного сеанса Windows. Встроенный Администратор и доменные учётные записи не подходят.");
        var installed=InstalledId(out var resumeSetup);
        Write("Проверка адреса сервера");
        using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(20));
        var ips=(await Dns.GetHostAddressesAsync(origin.DnsSafeHost,ct.Token)).Where(a=>a.AddressFamily==AddressFamily.InterNetwork&&BootstrapPairing.ServerAddress(a)).Distinct().ToArray();
        if(ips.Length!=1)return Fail(4,"Нужен один частный IPv4 сервера в локальной сети. Проверьте сетевой адаптер и DNS.");
        using var http=Client(origin,ips[0],bundle.TlsPin);
        var request=new BootstrapAutoRequest(bundle.Ticket,RequestNonce(bundle.Ticket,user),Environment.MachineName,ReleaseVersion.Current,user,installed,resumeSetup);
        Write("Регистрация на F5 Server по HTTPS");
        BootstrapAutoGrant? grant=null;
        Console.WriteLine("F5: автоматическая регистрация "+request.Machine+"...");
        for(int i=0;i<5&&grant==null;i++){
            try{
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct.Token);timeout.CancelAfter(TimeSpan.FromSeconds(15));
                using var response=await http.PostAsJsonAsync(new Uri(origin,"/api/bootstrap/auto"),request,timeout.Token);
                if(response.StatusCode==HttpStatusCode.NoContent&&installed!=null){
                    Write("Регистрация подтверждена. Передача управления установщику.");
                    return 110; // The installer waits for this process to exit before replacing Updater.
                }
                if(response.StatusCode==HttpStatusCode.ServiceUnavailable){
                    if(i==4)return Fail(5,"HTTP 503. Сервер не подготовил ключ выпуска или OpenSSH. Проверьте «Развёртывание».");
                    await Task.Delay(TimeSpan.FromSeconds(10),ct.Token);continue;
                }
                if(response.StatusCode==HttpStatusCode.Forbidden)return Fail(5,Denied(response));
                if(response.StatusCode==HttpStatusCode.Conflict&&resumeSetup)
                    return Fail(5,"HTTP 409. Не подтверждена прежняя регистрация Agent. Проверьте имя ПК и связь Agent в панели. Для повтора незавершённой установки используйте исходный действующий комплект.");
                if(response.StatusCode==HttpStatusCode.Conflict)return Fail(5,"HTTP 409. Проверьте существующую регистрацию ПК, повтор имени или IP и совпадение пользователя с администратором SSH.");
                if(response.StatusCode==HttpStatusCode.BadRequest)return Fail(5,"HTTP 400. Проверьте версию сервера, имя ПК и локального пользователя.");
                response.EnsureSuccessStatusCode();
                grant=await response.Content.ReadFromJsonAsync<BootstrapAutoGrant>(cancellationToken:timeout.Token);
            }catch(HttpRequestException) when(i<4){}catch(OperationCanceledException) when(i<4&&!ct.IsCancellationRequested){}
            if(grant==null)await Task.Delay(1500,ct.Token);
        }
        if(grant==null||BootstrapPairing.Origin(grant.Server)!=origin||grant.Machine!=request.Machine||grant.AgentUser!=user||!Guid.TryParseExact(grant.Id,"N",out _)||!Secret(grant.ServiceToken)||!Secret(grant.AgentToken)||grant.AgentToken==grant.ServiceToken)
            return Fail(5,"Ответ регистрации не соответствует этому ПК, пользователю или серверу.");
        var releaseKey=grant.ReleasePublicKey==null?null:ReleaseTrust.PublicKey(grant.ReleasePublicKey);
        var ssh=grant.Ssh==null?null:SshManagement.Validate(grant.Ssh);
        if(ssh!=null&&string.Equals(ssh.AdminUser,user,StringComparison.OrdinalIgnoreCase)){return Fail(5,"Администратор SSH должен отличаться от пользователя агента.");}
        Console.WriteLine(ssh==null?"Регистрация и Agent/Service продолжатся без SSH. Для автоматической подготовки SSH задайте отдельные учётные записи в F5 → Развёртывание → Первое подключение → Политика SSH. Не перерегистрируйте уже подключённый ПК.":"Получен публичный ключ SSH клуба. Существующий OpenSSH не перезаписывается.");
        var root=ProtectedStage();
        try{
            var archive=Path.Combine(root,"kit.zip");var extracted=Path.Combine(root,"kit");bool downloaded=false;
            Write("Загрузка Agent, Service и Updater с сервера");
            for(int i=0;i<5&&!downloaded;i++){
                using var req=new HttpRequestMessage(HttpMethod.Get,new Uri(origin,"/api/bootstrap/kit/"+grant.Id));req.Headers.Authorization=new("Bearer",grant.ServiceToken);
                using var response=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct.Token);
                if(response.StatusCode==HttpStatusCode.Forbidden)return Fail(6,Denied(response));
                if(response.StatusCode==HttpStatusCode.TooManyRequests){await Task.Delay(2000,ct.Token);continue;}
                response.EnsureSuccessStatusCode();
                if(response.Content.Headers.ContentLength is not long length||length<=0||length>Package.MaxArchive||!response.Headers.TryGetValues("X-F5-SHA256",out var values)||!Secret(values.SingleOrDefault()))throw new InvalidDataException("Invalid package metadata");
                var expected=values.Single();
                using(var output=new FileStream(archive,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.Asynchronous)){
                    using var input=await response.Content.ReadAsStreamAsync(ct.Token);var buffer=new byte[65536];int n;long size=0;
                    while((n=await input.ReadAsync(buffer,ct.Token))>0){size+=n;if(size>length)throw new IOException("Package exceeds expected size");await output.WriteAsync(buffer.AsMemory(0,n),ct.Token);}
                    if(size!=length)throw new IOException("Incomplete client package");output.Position=0;
                    if(!Convert.ToHexString(await SHA256.HashDataAsync(output,ct.Token)).Equals(expected,StringComparison.OrdinalIgnoreCase))throw new InstallationFailure("Контрольная сумма загруженного комплекта не совпала. Повторите загрузку.");
                }
                downloaded=true;
            }
            if(!downloaded)return Fail(6,"Сервер занят подготовкой других комплектов. Повторите запуск из той же папки.");
            Write("Проверка архива и распаковка компонентов");
            Package.Extract(archive,extracted,ReleaseVersion.Current,true);
            var installGrant=new ManagedInstallGrant(grant.Machine,grant.Server,grant.Id,grant.ServiceToken,
                grant.AgentUser,grant.AgentToken,releaseKey,bundle.TlsPin,ssh);
            if(!ManagedInstallChannel.Valid(installGrant,Environment.MachineName))throw new InvalidDataException("Invalid installation grant");
            var agent=Path.Combine(extracted,"agent",StationFiles.AgentExecutable);
            var start=new ProcessStartInfo(agent){UseShellExecute=false,RedirectStandardInput=true,WorkingDirectory=Path.GetDirectoryName(agent)!};
            start.ArgumentList.Add("--managed-install-stdin");
            start.Environment[F5.Shared.DeviceOpsDefaults.Variables.BootstrapLog]="1";
            Write("Запуск установщика Agent и Service");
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
            if(p.ExitCode==0)Write("Служба подключена. Запуск Agent запрошен в сеансе пользователя.");
            else if(p.ExitCode!=1){
                if(p.ExitCode==InstallationStatus.SshSetup&&InstallationStatus.SshIssueText(preparation?.SshSetupIssue) is {} detail)Write(detail);
                Write($"Код {p.ExitCode}. "+InstallationStatus.Describe(p.ExitCode));
            }
            return p.ExitCode==110?1:p.ExitCode;
        }finally{try{Directory.Delete(root,true);}catch{}}
    }
}
