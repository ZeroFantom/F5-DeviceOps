using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

// A fixed installation workflow, not a remote shell API. Only a trusted local build
// can be delivered. Windows administration credentials are never stored by F5.
sealed record RemoteDeployRequest(string Hostname,string? Username,string? Password,bool Confirmed,string? AgentUser=null,string? UpdaterFingerprint=null,bool UseClubPolicy=false,string? UpdateStationId=null);
sealed record DirectRemoteDeployment(string Ip,string Club,string Channel,RemoteDeployRequest Request);
sealed class RemoteDeployment(string dataDir,LanDiscovery discovery,Store store,OperationTracker operations,EventStore events,BootstrapEnrollment bootstrap,SemaphoreSlim single,Database database,Releases releases,BundledStationRelease stationRelease) {
    static readonly string[] Parts=["agent","service","updater"];
    internal string? UpdatePilot {get;init;}
    // Standalone Server ships a passive client payload; the full kit uses sibling directories.
    internal static string Kit=>LinuxServerPackage.Kit??(Directory.Exists(Path.Combine(AppContext.BaseDirectory,"deployment-kit"))?Path.Combine(AppContext.BaseDirectory,"deployment-kit"):Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..")));
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static bool HostValid(string? host,string machine)=>host is {Length:>0 and <=253}&&Uri.CheckHostName(host)==UriHostNameType.Dns&&host.Split('.')[0].Equals(machine,StringComparison.OrdinalIgnoreCase)&&Regex.IsMatch(host,@"\A[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\z");
    internal static bool Ready()=>OperatingSystem.IsWindows()&&ClientKitReady();
    internal static bool ClientKitReady(){try{return (OperatingSystem.IsWindows()||LinuxServerPackage.Kit!=null)&&Parts.All(p=>File.Exists(Path.Combine(Kit,p,"F5."+char.ToUpperInvariant(p[0])+p[1..]+".exe"))&&AssemblyName.GetAssemblyName(Path.Combine(Kit,p,"F5.Shared.dll")).Version?.ToString(3)==ReleaseVersion.Current);}catch{return false;}}
    internal static string? TrustedKey(){
        var path=Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.ReleasePublicKeyFile);
        if(string.IsNullOrWhiteSpace(path))return null;
        if(!Path.IsPathFullyQualified(path)||!File.Exists(path)||new FileInfo(path).Length>4096)throw new InvalidDataException("Некорректный файл доверенного ключа выпуска на сервере.");
        for(string? p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Путь к ключу выпуска содержит ссылку.");
        return ReleaseTrust.PublicKey(File.ReadAllText(path));
    }
    internal static bool MatchesApprovedUpdaterKey(string? key,string? fingerprint)=>
        fingerprint==null||(key!=null&&ReleaseTrust.Fingerprint(key).Equals(fingerprint,StringComparison.OrdinalIgnoreCase));

    // Only the authenticated F5 Updater receives this release. A LAN name or label,
    // a listening management port or an existing folder cannot authorize enrollment.
    static bool MatchesStation(Store store,DeploymentApproval plan,string stationId){
        var all=store.Views();
        return all.FirstOrDefault(x=>x.Id==stationId) is {ServiceOnline:true} station&&
            station.Club==plan.Club&&store.UniqueStation(stationId,plan.Machine)&&
            (station.Snapshot==null||string.Equals(station.Snapshot.Machine,plan.Machine,StringComparison.OrdinalIgnoreCase))&&
            store.NetworkTraffic?.Target(stationId,all)==plan.Ip;
    }
    async Task CheckUpdate(DeploymentApproval plan,string stationId,string key,CancellationToken ct){
        bool Eligible()=>bootstrap.ReleaseDefaults() is {} policy&&policy.Club==plan.Club&&
            policy.ReleasePublicKey==key&&stationRelease.VerifiedKey==key&&store.RequireClub(plan.Club)==plan.Club&&
            MatchesStation(store,plan,stationId);
        if(!Eligible())throw new InvalidDataException("Проверьте подписанный выпуск, клуб, имя и свежий адрес службы F5.");
        if(plan.Channel=="SSH"){
            StationSshTrust.Candidate? Target(){
                var policy=bootstrap.RemoteDefaults();
                if(policy?.Club!=plan.Club)return null;
                using var c=database.Open();
                return StationSshTrust.MaintenanceTarget(c,null,stationId,policy.Ssh,DateTimeOffset.UtcNow);
            }
            if(Target() is not {} row||row.Id!=stationId||row.Ip!=plan.Ip||
               !string.Equals(row.Machine,plan.Machine,StringComparison.OrdinalIgnoreCase)||
               await SshDeployment.ProbeCandidate(dataDir,row,ct)!="verified"||Target() is not {} current||
               current.Id!=row.Id||current.Ip!=row.Ip||current.Machine!=row.Machine||current.HostPublicKey!=row.HostPublicKey||
               current.ServerPublicKey!=row.ServerPublicKey||current.AdminUser!=row.AdminUser)
                throw new InvalidDataException("Нет свежего подтверждения SSH для этой станции. Проверьте привязку в разделе «Подготовка ПК».");
        }
        ct.ThrowIfCancellationRequested();
        if(!Eligible())throw new InvalidDataException("Перед назначением изменились данные станции или ключ выпуска.");
    }
    static string QueueUpdate(Store store,Releases releases,string stationId){
        if(store.PcServiceOnline(stationId,ReleaseVersion.Current))return "На связи служба F5 версии "+ReleaseVersion.Current+".";
        if(!store.AutomaticUpdateCandidate(stationId))throw new InvalidDataException("Не подтверждена совместимая предыдущая версия Agent и Service.");
        releases.QueueAutomatic(stationId);
        var target=releases.Target(stationId);
        if(target?.Version!=ReleaseVersion.Current||target.RepairId!=null||target.State is not ("queued" or "waiting" or "downloading" or "applying"))
            throw new InvalidDataException("Проверьте текущее назначение в разделе обновлений. Автоматический повтор не выполнен.");
        return "Обновление F5 до "+ReleaseVersion.Current+" назначено. Статус установки смотрите в разделе обновлений.";
    }
    internal static void SelfTest(){
        using var a=RSA.Create(3072);using var b=RSA.Create(3072);
        var approved=a.ToXmlString(false);var policy=b.ToXmlString(false);
        var fingerprint=ReleaseTrust.Fingerprint(approved);
        if(!MatchesApprovedUpdaterKey(approved,fingerprint)||
            !MatchesApprovedUpdaterKey(approved,fingerprint.ToLowerInvariant())||
            MatchesApprovedUpdaterKey(policy,fingerprint)||
            MatchesApprovedUpdaterKey(null,fingerprint)||
            !MatchesApprovedUpdaterKey(policy,null)||
            !MatchesApprovedUpdaterKey(null,null))
            throw new InvalidOperationException("Remote deployment final updater key approval failed");
        Console.WriteLine("PASS: explicit updater fingerprint binds final deployment key; policy cannot silently replace it");
        var root=Path.Combine(Path.GetTempPath(),"f5-remote-update-"+Guid.NewGuid().ToString("N"));
        try{
            var db=new Database(root);
            var traffic=new NetworkTrafficStore(new ClubAnalytics(db));
            var store=new Store(db){NetworkTraffic=traffic};
            store.ConfigureClub("LAB");
            var registrations=store.CreateBatch([new("PC24","PC24","LAB"),new("PC25","PC25","LAB")]);
            var pc=registrations[0];var other=registrations[1];
            var now=DateTimeOffset.UtcNow;
            var plan=new DeploymentApproval(Guid.NewGuid().ToString("N"),"192.168.9.124","PC24","LAB","SSH",now,now.AddHours(1),"approved");
            store.Poll(pc.Id,null,true,new("1.1.17"));
            if(MatchesStation(store,plan,pc.Id))throw new Exception("Missing peer accepted");
            traffic.Append(pc.Id,IPAddress.Parse(plan.Ip),new([plan.Ip],1,2,[],"estimated"));
            if(!MatchesStation(store,plan,pc.Id)||MatchesStation(store,plan,other.Id)||
               MatchesStation(store,plan with{Ip="192.168.9.125"},pc.Id)||
               MatchesStation(store,plan with{Club="OTHER"},pc.Id)||MatchesStation(store,plan with{Machine="PC25"},pc.Id))
                throw new Exception("Incorrect station association");
            var path=Path.Combine(root,"releases",ReleaseVersion.Current);
            Directory.CreateDirectory(path);
            foreach(var name in new[]{"manifest.json","manifest.sig","bundle.zip"})File.WriteAllText(Path.Combine(path,name),"test");
            var releases=new Releases(root);
            QueueUpdate(store,releases,pc.Id);
            var first=releases.Target(pc.Id);
            QueueUpdate(store,releases,pc.Id);
            if(first?.State!="queued"||first.Version!=ReleaseVersion.Current||releases.Target(pc.Id)!=first||
               releases.Target(other.Id)!=null||!store.Auth(pc.Id,pc.ServiceToken,true)||!store.Auth(pc.Id,pc.Token))
                throw new Exception("Signed update must be idempotent and preserve enrollment");
            releases.Cancel(pc.Id);
            try{QueueUpdate(store,releases,pc.Id);throw new Exception("Cancelled rollout reported as queued");}
            catch(InvalidDataException){}
            store.Poll(pc.Id,null,true,new(ReleaseVersion.Current));
            QueueUpdate(store,releases,pc.Id);
            if(releases.Target(pc.Id)!=null)throw new Exception("Current version was requeued");
            traffic.Append(other.Id,IPAddress.Parse(plan.Ip),new([plan.Ip],1,2,[],"estimated"));
            if(MatchesStation(store,plan,pc.Id))throw new Exception("Ambiguous IP accepted");
            Console.WriteLine("PASS: registered F5 update matches one club, station, name and authenticated peer without token rotation");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    }
    object TransitionStatus(){
        var policy=bootstrap.RemoteDefaults();string? fingerprint=null;bool filesPresent=false;
        try{
            if(policy?.ReleasePublicKey is {} key)fingerprint=ReleaseTrust.Fingerprint(key);
            var dir=Path.Combine(dataDir,"updater-transitions",ReleaseVersion.Current);
            filesPresent=new[]{"transition.json","transition.sig","transition.zip"}.All(n=>File.Exists(Path.Combine(dir,n)));
        }catch{fingerprint=null;filesPresent=false;}
        return new{version=ReleaseVersion.Current,club=policy?.Club,releaseFingerprint=fingerprint,filesPresent,sshReady=SshDeployment.Ready()&&policy!=null};
    }
    object Status(){string? fingerprint=null;string? keyError=null;try{if(bootstrap.EffectiveReleaseKey() is {} key)fingerprint=ReleaseTrust.Fingerprint(key);}catch{keyError="Доверенный публичный ключ выпуска недействителен.";}return new{ready=Ready(),networkOrigin=bootstrap.NetworkOrigin,tlsPin=bootstrap.TlsPin,version=ReleaseVersion.Current,channel="WinRM HTTPS",sshReady=Ready()&&SshDeployment.Ready()&&bootstrap.RemoteDefaults()!=null,sshTrusted=SshDeployment.TrustedHosts(discovery.SshCandidates()).Where(ip=>!StationSshTrust.BlocksFreshInstall(database,ip,null)).ToArray(),updaterFingerprint=fingerprint,signedUpdateReady=fingerprint!=null&&stationRelease.VerifiedKey is {} verified&&MatchesApprovedUpdaterKey(verified,fingerprint)&&bootstrap.ReleaseDefaults()!=null,updaterKeyError=keyError,updaterTransition=TransitionStatus(),clubPolicy=bootstrap.RemoteDefaults() is {} d?new{d.Club,d.AgentUser,sshAdmin=d.Ssh.AdminUser}:null};}
    string Origin(HttpContext ctx){if(!AdminSessions.SameOrigin(ctx))throw new InvalidDataException("Недопустимый источник запроса.");if(bootstrap.NetworkOrigin is {} configured&&(ctx.Request.IsHttps||ctx.Connection.RemoteIpAddress is {} ip&&IPAddress.IsLoopback(ip)))return configured;var origin=$"https://{ctx.Request.Host}/";if(!ctx.Request.IsHttps||!Uri.TryCreate(origin,UriKind.Absolute,out var u)||u.IsLoopback||u.UserInfo.Length!=0||u.AbsolutePath!="/"||u.Query.Length!=0||u.Fragment.Length!=0)throw new InvalidDataException("Откройте веб-панель по доверенному сетевому HTTPS-адресу сервера.");return origin;}
    internal static void AddTree(ZipArchive z,string path,string prefix,ref long size,ref int count){if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Ссылка в комплекте");foreach(var f in Directory.EnumerateFiles(path)){if((File.GetAttributes(f)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Ссылка в комплекте");size+=new FileInfo(f).Length;if(size>1_073_741_824||++count>20000)throw new InvalidDataException("Комплект слишком большой");z.CreateEntryFromFile(f,prefix+"/"+Path.GetFileName(f),CompressionLevel.Fastest);}foreach(var d in Directory.EnumerateDirectories(path))AddTree(z,d,prefix+"/"+Path.GetFileName(d),ref size,ref count);}
    static string Package(string path){long bytes=0;int count=0;using(var z=ZipFile.Open(path,ZipArchiveMode.Create)){foreach(var part in Parts)AddTree(z,Path.Combine(Kit,part),part,ref bytes,ref count);}using var f=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(f));}
    public static void Map(RouteGroupBuilder admin,RemoteDeployment self){
        admin.MapGet("/deployment/remote",()=>Results.Ok(self.Status()));
        admin.MapPost("/deployment/remote/execute",(HttpContext ctx,DirectRemoteDeployment req)=>self.ExecuteDirect(ctx,req));
        admin.MapPost("/lan/approvals/{id}/execute",(HttpContext ctx,string id,RemoteDeployRequest req)=>self.Execute(ctx,id,req));
        admin.MapPost("/lan/approvals/{id}/reviewed",(string id)=>self.Acknowledge(id));
        admin.MapPost("/lan/approvals/{id}/agent-enrollment",(HttpContext ctx,string id)=>self.AgentEnrollment(ctx,id));
    }
    async Task<IResult> ExecuteDirect(HttpContext ctx,DirectRemoteDeployment req){
        try{_ = Origin(ctx);}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
        if(req?.Request is not {Confirmed:true} r||req.Channel is not ("SSH" or "WinRM HTTPS")||!SshManagement.PrivateIp(req.Ip))
            return Results.BadRequest(new{error="Выберите локальный ПК и канал установки."});
        if(!Ready())return Results.Conflict(new{error="Клиентский комплект отсутствует или не соответствует версии сервера."});
        var host=await discovery.RefreshHost(req.Ip,req.Channel,ctx.RequestAborted);
        if(host?.Hostname==null||!SshManagement.OnLink(req.Ip)||!host.Ports.Contains(req.Channel)||!string.Equals(host.Hostname,r.Hostname,StringComparison.OrdinalIgnoreCase))
            return Results.Conflict(new{error="Автоматическая проверка ПК не подтвердила имя или выбранный канал. Проверьте доступность компьютера."});
        var machine=host.Hostname.Split('.')[0];
        if(!HostValid(r.Hostname,machine))return Results.BadRequest(new{error="Некорректное имя Windows."});
        DeploymentApproval plan;
        try{plan=discovery.Approve(new(req.Ip,machine,store.RequireClub(req.Club),req.Channel));}
        catch(InvalidDataException e){return Results.Conflict(new{error=e.Message});}
        try{
            var result=await Execute(ctx,plan.Id,r);
            if(result is IStatusCodeHttpResult status&&status.StatusCode is >=400)discovery.Revoke(plan.Id);
            return result;
        }catch{discovery.Revoke(plan.Id);throw;}
    }
    IResult Acknowledge(string id)=>discovery.Acknowledge(id)?Results.NoContent():Results.Conflict();
    IResult AgentEnrollment(HttpContext ctx,string id){try{var a=discovery.Find(id);if(a is not {State:"completed" or "reviewed",AgentId:not null}||!store.PcServiceOnline(a.AgentId))return Results.Conflict(new{error="Сначала подтвердите связь службы на этом ПК."});var origin=Origin(ctx);var token=store.ReissueInitialAgentToken(a.AgentId);if(token==null)return Results.Conflict(new{error="Агент уже подключался; новый токен автоматически не выдаётся."});return Results.Ok(new{schema=1,role="agent",machine=a.Machine,server=origin,id=a.AgentId,token,allowInsecureLab=false,tlsPin=bootstrap.TlsPin});}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}}
    async Task<IResult> Execute(HttpContext ctx,string id,RemoteDeployRequest req){
        string origin;try{origin=Origin(ctx);}catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
        var proposed=discovery.Find(id);if(proposed==null)return Results.NotFound();
        if(req==null||!req.Confirmed||(req.AgentUser!=null&&!ManagedInstallChannel.LocalAccountName(req.AgentUser))||!HostValid(req.Hostname,proposed.Machine)||req.Username?.Length>256||req.Password?.Length>1024||string.IsNullOrEmpty(req.Username)!=string.IsNullOrEmpty(req.Password))return Results.BadRequest(new{error="Подтвердите установку, укажите проверенное DNS-имя ПК и, при необходимости, отдельные реквизиты Windows."});
        if(proposed.Channel is not ("WinRM HTTPS" or "SSH")||!SshManagement.OnLink(proposed.Ip)||await discovery.RefreshHost(proposed.Ip,proposed.Channel,ctx.RequestAborted) is not {} observed||!string.Equals(observed.Hostname,req.Hostname,StringComparison.OrdinalIgnoreCase))return Results.Conflict(new{error="Автоматическая проверка не подтвердила доступность ПК или имя для выбранного канала."});
        bool overSsh=proposed.Channel=="SSH";
        var update=req.UpdateStationId;
        if(update!=null&&!Releases.Allowed(UpdatePilot,update))return Results.Conflict(new{error="Включён пилот обновления одной станции."});
        if(update!=null&&(!Guid.TryParseExact(update,"N",out _)||req.UpdaterFingerprint==null||!req.UseClubPolicy||
            !string.IsNullOrEmpty(req.Username)||!string.IsNullOrEmpty(req.Password)||req.AgentUser!=null))
            return Results.BadRequest(new{error="Для подписанного обновления укажите станцию и отпечаток ключа без реквизитов Windows."});
        if(update==null&&overSsh&&StationSshTrust.BlocksFreshInstall(database,proposed.Ip,proposed.Machine))return Results.Conflict(new{error="Для этой станции уже сохранена SSH-привязка или конфликт. Первичная SSH-установка запрещена; используйте штатный Updater или восстановление доверия."});
        if(update==null&&overSsh&&(!req.UseClubPolicy||!string.IsNullOrEmpty(req.Username)||!string.IsNullOrEmpty(req.Password)||!SshDeployment.Trusted(proposed.Ip)))return Results.Conflict(new{error="Для SSH нужны общая политика клуба, локальный ключ администратора и подтверждённый Ed25519 ключ ПК в known_hosts. Пароли SSH не принимаются."});
        string? releaseKey=null;
        if(req.UpdaterFingerprint!=null){try{releaseKey=bootstrap.EffectiveReleaseKey();if(releaseKey==null||!ReleaseTrust.Fingerprint(releaseKey).Equals(req.UpdaterFingerprint,StringComparison.OrdinalIgnoreCase))return Results.Conflict(new{error="Доверенный ключ выпуска изменился или не настроен. Обновите страницу и сверьте отпечаток."});}catch{return Results.Conflict(new{error="Доверенный публичный ключ выпуска недействителен."});}}
        SshProfile? ssh=null;string? sshUser=null;if(req.UseClubPolicy){var policy=update!=null?bootstrap.ReleaseDefaults():bootstrap.RemoteDefaults();if(policy==null||!policy.Club.Equals(proposed.Club,StringComparison.OrdinalIgnoreCase))return Results.Conflict(new{error="Общие параметры другого клуба или не настроены."});req=req with{AgentUser=policy.AgentUser};releaseKey=policy.ReleasePublicKey;ssh=overSsh?null:policy.Ssh;sshUser=policy.Ssh.AdminUser;}
        // The final key (including a club-policy override) must match explicit administrator approval.
        if(!MatchesApprovedUpdaterKey(releaseKey,req.UpdaterFingerprint))
            return Results.Conflict(new{error="Ключ обновлений общей политики клуба не совпадает с подтверждённым отпечатком. Сверьте настройки перед развёртыванием."});
        if(string.IsNullOrWhiteSpace(req.AgentUser))return Results.BadRequest(new{error="Укажите существующего локального пользователя Agent или используйте политику клуба. Установка только службы больше не поддерживается этим способом."});
        if(!Ready())return Results.Conflict(new{error="Нужен Windows-сервер с доверенным комплектом текущей версии рядом с F5.Server."});
        if(!await single.WaitAsync(0))return Results.Conflict(new{error="Уже выполняется развёртывание другого ПК."});
        var claimed=false;string? stage=null;string? agentId=null;bool done=false;string detail="Не подтверждено";
        try{
            // No DNS aliases, multi-address names or fallback to an IP without TLS validation.
            if(!overSsh){
                var addresses=await Dns.GetHostAddressesAsync(req.Hostname).WaitAsync(TimeSpan.FromSeconds(5));
                var ipv4=addresses.Where(x=>x.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork).ToArray();
                if(ipv4.Length==0||ipv4.Any(x=>x.ToString()!=proposed.Ip))throw new InvalidDataException("WinRM: имя должно однозначно соответствовать IPv4 и сертификату ПК. Для SSH с доверенным host key DNS не нужен.");
            }
            if(update!=null)await CheckUpdate(proposed,update,releaseKey!,ctx.RequestAborted);
            else if(overSsh&&StationSshTrust.BlocksFreshInstall(database,proposed.Ip,proposed.Machine))throw new InvalidDataException("Состояние SSH-привязки изменилось; первичная установка запрещена.");
            var plan=discovery.Claim(id);claimed=true;
            if(!operations.Start(id,"remote-deployment"))throw new InvalidDataException("Не удалось создать журнал операции");
            if(update!=null){
                // No grant, no enrollment association and no installation bridge for registered stations.
                operations.Update(id,"Назначение подписанного выпуска F5",50);
                detail=QueueUpdate(store,releases,update);done=true;
                return Results.Ok(new{id,state="completed",detail,agentId=update});
            }
            operations.Update(id,"Проверка локального комплекта",5);
            stage=Path.Combine(dataDir,"deployment-stage",id);Directory.CreateDirectory(stage);var archive=Path.Combine(stage,"kit.zip");var sha=await Task.Run(()=>Package(archive));
            if(overSsh&&StationSshTrust.BlocksFreshInstall(database,plan.Ip,plan.Machine))throw new InvalidDataException("Обнаружена существующая SSH-привязка; регистрация отменена.");
            // A station may have a custom display name. Refuse a stale fresh-install
            // request if the authenticated service has appeared while staging.
            if(store.NetworkTraffic?.StationNames(store.LanStations()).ContainsKey(plan.Ip)==true)
                throw new InvalidDataException("Служба F5 уже на связи. Обновите список ПК и выберите «Обновить через F5».");
            operations.Update(id,"Регистрация индивидуальных токенов",15);
            var r=store.CreateBatch([new(plan.Machine,plan.Machine,plan.Club)])[0];agentId=r.Id;discovery.Associate(id,r.Id);
            var grant=new ManagedInstallGrant(plan.Machine,origin,r.Id,r.ServiceToken,req.AgentUser!,r.Token,releaseKey,bootstrap.TlsPin,ssh);
            using var frame=new MemoryStream();await ManagedInstallChannel.WriteAsync(frame,grant,CancellationToken.None);
            // Base64 is transport encoding inside the authenticated remoting channel, not encryption.
            var enrollment=Convert.ToBase64String(frame.GetBuffer(),0,checked((int)frame.Length));
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(frame.GetBuffer());
            var input=JsonSerializer.Serialize(new{hostname=req.Hostname,ip=plan.Ip,machine=plan.Machine,username=req.Username,password=req.Password,archive,sha,operation=id,enrollment},Json);
            operations.Update(id,overSsh?"Подключение SSH":"Подключение WinRM HTTPS",20);
            var exit=overSsh?await SshDeployment.Run(stage,archive,sha,id,plan.Ip,plan.Machine,sshUser!,enrollment,(message,percent)=>operations.Update(id,message,percent),()=>!StationSshTrust.BlocksFreshInstall(database,plan.Ip,plan.Machine)):await RunBridge(input,id);
            if(exit!=0)throw new InvalidDataException(InstallationStatus.Describe(exit));
            operations.Update(id,"Проверка heartbeat на сервере",90);
            for(int i=0;i<30;i++){if(store.PcServiceOnline(r.Id,ReleaseVersion.Current)){done=true;detail=req.AgentUser==null?"Служба в сети; подключите агент в пользовательском сеансе.":"Служба в сети; автозапуск агента подготовлен для указанного пользователя. Ожидается его вход и отдельный heartbeat.";if(releaseKey!=null)detail+=" Updater установлен с утверждённым ключом выпуска.";if(overSsh)detail+=" Существующий OpenSSH сохранён.";break;}await Task.Delay(2000);}
            if(!done)detail="Установщик завершился, но heartbeat не подтверждён; требуется ручная проверка.";
        }catch(InvalidDataException e){detail=e.Message;if(!claimed)return Results.Conflict(new{error=detail});}
        catch(Exception){detail="Развёртывание не подтверждено. Этап: "+(operations.Get(id)?.Stage??"Подготовка")+". Проверьте выбранный канал, журнал Windows и состояние ПК. Автоматический повтор запрещён.";if(!claimed)return Results.Conflict(new{error=detail});}
        finally{
            try{if(stage!=null&&Directory.Exists(stage))Directory.Delete(stage,true);}catch{try{events.Audit("remote-deployment "+id+": local staging cleanup failed");}catch{}}
            try{if(claimed){discovery.Finish(id,done?"completed":"review",detail);operations.End(id,done);}}finally{single.Release();}
        }
        return Results.Ok(new{id,state=done?"completed":"review",detail,agentId});
    }
    async Task<int> RunBridge(string input,string operation){
        var exe=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
        var p=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in new[]{"-NoLogo","-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(Bridge))})p.ArgumentList.Add(a);
        using var proc=Process.Start(p)??throw new IOException("WinRM bridge unavailable");using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(20));
        async Task Read(){while(await proc.StandardOutput.ReadLineAsync(timeout.Token) is {} line){switch(line.Trim()){case "F5:IDENTITY":operations.Update(operation,"Имя Windows и IP подтверждены",30);break;case "F5:COPY":operations.Update(operation,"Передача доверенного комплекта",45);break;case "F5:VERIFY":operations.Update(operation,"Проверка SHA-256 и распаковка",65);break;case "F5:INSTALL":operations.Update(operation,"Установка службы и клиентских файлов",75);break;case "F5:CLEANUP":operations.Update(operation,"Очистка временного каталога",85);break;}}}
        var output=Read();var errors=proc.StandardError.ReadToEndAsync(timeout.Token); // Never forward raw remoting output: it may contain sensitive details.
        try{await proc.StandardInput.WriteAsync(Convert.ToBase64String(Encoding.UTF8.GetBytes(input)).AsMemory(),timeout.Token);proc.StandardInput.Close();await proc.WaitForExitAsync(timeout.Token);await output;await errors;return proc.ExitCode;}catch{try{if(!proc.HasExited)proc.Kill(true);}catch{}throw;}
    }
    // All dynamic data is deserialized from stdin, never interpolated into script or command arguments.
    const string Bridge="""
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$s=$null; $stage=$null; $rc=1
try {
  $r=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String([Console]::In.ReadToEnd())) | ConvertFrom-Json
  $params=@{ComputerName=$r.hostname;Port=5986;UseSSL=$true;Authentication='Kerberos';SessionOption=(New-PSSessionOption -OpenTimeout 20000 -OperationTimeout 1800000 -MaximumRedirection 0)}
  if($r.username){$params.Authentication='Negotiate';$params.Credential=[pscredential]::new($r.username,(ConvertTo-SecureString $r.password -AsPlainText -Force))}
  $s=New-PSSession @params
  Invoke-Command -Session $s -ScriptBlock {
    param($machine,$ip)
    if($env:COMPUTERNAME -ine $machine){throw 'machine mismatch'}
    if((Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop).ProductType -ne 1){throw 'Windows workstation required'}
    if(-not (Get-NetIPAddress -AddressFamily IPv4 -ErrorAction Stop | Where-Object IPAddress -eq $ip)){throw 'address mismatch'}
    if(-not ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))){throw 'administrator required'}
    # Managed Setup checks registration, paths and service ownership. Old folders alone are inconclusive.
  } -ArgumentList $r.machine,$r.ip
  [Console]::WriteLine('F5:IDENTITY')
  $stage=Invoke-Command -Session $s -ScriptBlock {
    param($id)
    if($id -notmatch '^[a-f0-9]{32}$'){throw 'invalid operation'}
    $p=Join-Path $env:ProgramFiles ('F5-Deployment-'+$id)
    if(Test-Path -LiteralPath $p){throw 'existing stage'}
    New-Item -Path $p -ItemType Directory | Out-Null
    $acl=Get-Acl -LiteralPath $p
    $acl.SetAccessRuleProtection($true,$false)
    foreach($rule in @($acl.Access)){[void]$acl.RemoveAccessRuleSpecific($rule)}
    foreach($sid in @('S-1-5-18','S-1-5-32-544')){$rule=[Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),'FullControl','ContainerInherit,ObjectInherit','None','Allow');$acl.AddAccessRule($rule)}
    Set-Acl -LiteralPath $p -AclObject $acl
    $p
  } -ArgumentList $r.operation
  [Console]::WriteLine('F5:COPY')
  Copy-Item -LiteralPath $r.archive -Destination (Join-Path $stage 'kit.zip') -ToSession $s -ErrorAction Stop
  [Console]::WriteLine('F5:VERIFY')
  Invoke-Command -Session $s -ScriptBlock {
    param($stage,$sha)
    $zip=Join-Path $stage 'kit.zip'
    if((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ine $sha){throw 'hash mismatch'}
    Expand-Archive -LiteralPath $zip -DestinationPath (Join-Path $stage 'kit')
  } -ArgumentList $stage,$r.sha
  [Console]::WriteLine('F5:INSTALL')
  $rc=Invoke-Command -Session $s -ScriptBlock {
    param($stage,$encoded)
    $setup=Join-Path $stage 'kit\agent\F5.Agent.exe'
    $enrollment=[Convert]::FromBase64String($encoded)
    if($enrollment.Length -lt 5 -or $enrollment.Length -gt 8196){throw 'Invalid installation frame'}
    $start=[Diagnostics.ProcessStartInfo]::new()
    $start.FileName=$setup
    $start.WorkingDirectory=[IO.Path]::GetDirectoryName($setup)
    $start.Arguments='--managed-install-stdin'
    $start.UseShellExecute=$false
    $start.RedirectStandardInput=$true
    $p=[Diagnostics.Process]::Start($start)
    try{
      $p.StandardInput.BaseStream.Write($enrollment,0,$enrollment.Length)
      $p.StandardInput.BaseStream.Flush()
      $p.StandardInput.Close()
      $p.WaitForExit()
      $p.ExitCode
    }finally{[Array]::Clear($enrollment,0,$enrollment.Length);$p.Dispose()}
  } -ArgumentList $stage,$r.enrollment
} catch { $rc=1 } finally {
  if($s){
    if($stage){if($rc -eq 0){[Console]::WriteLine('F5:CLEANUP')};try{Invoke-Command -Session $s -ScriptBlock {param($p) Remove-Item -LiteralPath $p -Recurse -Force -ErrorAction Stop} -ArgumentList $stage}catch{$rc=1}}
    Remove-PSSession $s -ErrorAction SilentlyContinue
  }
}
exit ([int]$rc)
""";
}
