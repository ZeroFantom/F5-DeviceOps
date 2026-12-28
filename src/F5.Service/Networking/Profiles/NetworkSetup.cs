using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
using Microsoft.Win32;
using System.Diagnostics;
using System.Security.Cryptography;

namespace F5.Network;

// A local approval takes precedence over a signed package from the enrolled HTTPS server.
internal static class NetworkSetup {
    const string Key=@"SOFTWARE\F5\DeviceOps\NetworkProfiles\Apex";
    static string Package(bool warp)=>Path.Combine(Operations.Root,"network-profiles",warp?"warp.msi":"zapret.msi");
    static bool Installed(bool warp)=>warp?WarpFallback.Ready():ApexNetwork.Ready();
    static string Pin(bool warp){
        using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var profile=machine.OpenSubKey(Key);
        var pin=profile?.GetValue(warp?"WarpMsiSha256":"ZapretMsiSha256") as string;
        var target=profile?.GetValue(warp?"WarpFallbackSha256":"ServiceImageSha256") as string;
        using var service=machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\zapret");
        if(warp?File.Exists(WarpFallback.Exe):service!=null)throw new InvalidOperationException("Существующая установка не утверждена. Проверьте конфигурацию станции.");
        if(!CentralAssets.HashValid(pin)||!CentralAssets.HashValid(target)||!warp&&string.IsNullOrWhiteSpace(profile?.GetValue("Name") as string))
            throw new InvalidOperationException("На станции нет утверждённого профиля установки.");
        LauncherWorkflow.RequireOrdinaryFile(Package(warp));
        return pin!;
    }
    static bool ExplicitLocalPolicy(bool warp){
        using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var profile=machine.OpenSubKey(Key);
        return profile?.GetValue(warp?"WarpMsiSha256":"ZapretMsiSha256")!=null||
               profile?.GetValue(warp?"WarpFallbackSha256":"ServiceImageSha256")!=null;
    }
    internal static bool LocalWarpPolicy=>ExplicitLocalPolicy(true)||File.Exists(Package(true));
    internal record Readiness(bool CanPrepare,string Evidence);
    static string RuntimeDigest(bool warp){
        if(warp){
            LauncherWorkflow.RequireOrdinaryFile(WarpFallback.Exe);
            using var file=File.OpenRead(WarpFallback.Exe);
            if(file.Length is <=0 or >CentralAssets.MaxPackage)throw new IOException("Недопустимый размер файла WARP.");
            return Convert.ToHexString(SHA256.HashData(file));
        }
        using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var service=machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\zapret");
        var image=service?.GetValue("ImagePath",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        if(string.IsNullOrWhiteSpace(image))throw new IOException("Служба Zapret отсутствует.");
        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(image)));
    }
    sealed record PreviewCache(long Size,DateTime Modified,bool Defaults,long Until,Readiness Result);
    static volatile PreviewCache? lastWarp;
    // A check can wait for Windows certificate validation. It never blocks heartbeats.
    // Preview results may gate a button, but never authorize the actual command.
    internal static async Task<Readiness> Preview(bool warp,bool allowDefaults,CancellationToken cancel){
        try{
            if(Installed(warp))return new(true,"local");
            if(File.Exists(Package(warp))||ExplicitLocalPolicy(warp)){
                _=Pin(warp);
                return new(true,"local");
            }
            if(!Present(warp))return new(allowDefaults,"absent");
            if(!warp)return new(allowDefaults,RuntimeDigest(false));
            var info=new FileInfo(WarpFallback.Exe);
            if(info.Length is <=0 or >CentralAssets.MaxPackage)return new(false,"blocked");
            if(lastWarp is {} previous&&previous.Size==info.Length&&previous.Modified==info.LastWriteTimeUtc&&
               previous.Defaults==allowDefaults&&previous.Until>Environment.TickCount64)return previous.Result;
            var digest=RuntimeDigest(true);
            var supported=allowDefaults&&(ApexNetworkPolicy.Matches(CloudflareInstaller.Package.RuntimeSha256,digest)||
                await CloudflareInstaller.IsCompatibleCli(digest,cancel));
            var result=new Readiness(supported,digest);
            lastWarp=new(info.Length,info.LastWriteTimeUtc,allowDefaults,Environment.TickCount64+(supported?600000:120000),result);
            return result;
        }catch(OperationCanceledException)when(cancel.IsCancellationRequested){throw;}
        catch{return new(false,"blocked");}
    }
    internal static async Task<(Readiness Zapret,Readiness Warp)> Preview(bool defaults,CancellationToken cancel)=>
        (await Preview(false,defaults,cancel),await Preview(true,defaults,cancel));

    static async Task VerifySigner(string file,NetworkInstaller spec){
        var si=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){UseShellExecute=false,CreateNoWindow=true};
        const string verify="""
            $ErrorActionPreference='Stop'
            $s=Get-AuthenticodeSignature -LiteralPath $env:F5_MSI
            if($s.Status -ne 'Valid' -or -not $s.SignerCertificate){exit 1}
            $h=[Security.Cryptography.SHA256]::Create()
            if([BitConverter]::ToString($h.ComputeHash($s.SignerCertificate.RawData)).Replace('-','') -ine $env:F5_SIGNER){exit 2}
            $n=$s.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName,$false)
            if($env:F5_PRODUCT -eq 'warp' -and $n -notin @('Cloudflare, Inc.','Cloudflare Inc.','Cloudflare, Inc')){exit 3}
            """;
        foreach(var arg in new[]{"-NoProfile","-NonInteractive","-Command",verify})si.ArgumentList.Add(arg);
        si.Environment["F5_MSI"]=file;si.Environment["F5_SIGNER"]=spec.Signer;si.Environment["F5_PRODUCT"]=spec.Product;
        using var verifier=Process.Start(si)??throw new IOException("Проверка подписи MSI недоступна.");
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(1));
        try{await verifier.WaitForExitAsync(timeout.Token);}catch(OperationCanceledException){verifier.Kill();throw new IOException("Тайм-аут проверки подписи.");}
        if(verifier.ExitCode!=0)throw new InvalidDataException("Недействительная подпись MSI или издатель отличается от утверждённого.");
    }
    static bool Present(bool warp){
        if(warp)return File.Exists(WarpFallback.Exe);
        using var service=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\zapret");
        return service!=null;
    }
    internal static bool HasZapretService=>Present(false);
    static void Bind(NetworkInstaller spec){
        var warp=spec.Product=="warp";
        using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        var actual=RuntimeDigest(warp);
        if(!ApexNetworkPolicy.Matches(spec.RuntimeSha256,actual))throw new IOException(warp?
            "WARP · установленная версия warp-cli.exe отличается от пакета клуба. Проверьте версию и утверждение клиента.":
            "Zapret · путь или параметры службы отличаются от утверждённого профиля клуба.");
        using var profile=machine.CreateSubKey(Key);
        var field=warp?"WarpFallbackSha256":"ServiceImageSha256";
        if(profile.GetValue(field) is string previous&&!ApexNetworkPolicy.Matches(previous,actual))throw new IOException((warp?"WARP":"Zapret")+" · локальное утверждение отличается от пакета клуба.");
        if(!warp)profile.SetValue("Name",spec.Name);
        profile.SetValue(field,actual);
    }
    readonly record struct Preparation(bool Media=false,string? VerifiedCli=null);
    static async Task<Preparation> Prepare(Job job,CentralClient central,bool warp,Action<string> progress,Func<bool> zapretAllowed,CancellationToken cancel){
        cancel.ThrowIfCancellationRequested();
        ApexNetwork.RequireRegion(zapretAllowed);
        if(Installed(warp))return default;
        var name=warp?"WARP":"Zapret";
        progress(name+" · проверка пакета станции");
        var file=Package(warp);
        if(File.Exists(file)){
            await Install(file,Pin(warp),name,null,progress,zapretAllowed,cancel);
        }else{
            var folder=Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if(folder.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException("Недопустимый каталог профилей.");
            file=Path.Combine(folder.FullName,Guid.NewGuid().ToString("N")+".msi");
            try{
                progress(name+" · получение утверждённого установщика клуба");
                var spec=await central.NetworkPackage(job,warp?"warp":"zapret",file,cancel);
                if(spec==null){
                    if(ExplicitLocalPolicy(warp))throw new InvalidOperationException(name+" · проверьте установленный профиль станции.");
                    if(!warp)return new(Media:true);
                    spec=CloudflareInstaller.Package;
                    if(Present(true)){
                        // Only the explicit "no club manifest" response permits the vendor fallback.
                        // A different signed build is scoped to this job and never pinned for guests.
                        var digest=RuntimeDigest(true);
                        if(ApexNetworkPolicy.Matches(spec.RuntimeSha256,digest))Bind(spec);
                        else{
                            progress("Проверка установленного Cloudflare WARP");
                            if(!await CloudflareInstaller.IsCompatibleCli(digest,CancellationToken.None))
                                throw new IOException("WARP · версия или подпись установленного клиента не подтверждена. Проверьте пакет Cloudflare.");
                            return new(VerifiedCli:digest);
                        }
                    }else await CloudflareInstaller.Download(file,progress,cancel);
                }
                if(File.Exists(file))await Install(file,spec.Sha256,name,spec,progress,zapretAllowed,cancel);
            }finally{File.Delete(file);}
        }
        if(!Installed(warp))throw new IOException(name+" · установка или профиль не подтверждены.");
        return default;
    }
    static async Task Install(string file,string expected,string name,NetworkInstaller? spec,Action<string> progress,Func<bool> zapretAllowed,CancellationToken cancel){
        cancel.ThrowIfCancellationRequested();
        LauncherWorkflow.RequireOrdinaryFile(file);
        await using var locked=File.OpenRead(file);
        if(locked.Length is <=0 or >CentralAssets.MaxPackage||!ApexNetworkPolicy.Matches(expected,Convert.ToHexString(await SHA256.HashDataAsync(locked,cancel))))
            throw new InvalidDataException(name+" · пакет не соответствует утверждённому SHA-256.");
        if(spec!=null){
            await VerifySigner(file,spec);
            if(Present(spec.Product=="warp")){Bind(spec);return;}
        }
        progress(name+" · установка");
        var si=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe")){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(file)!};
        foreach(var arg in new[]{"/i",file,"/qn","/norestart"})si.ArgumentList.Add(arg);
        cancel.ThrowIfCancellationRequested();
        ApexNetwork.RequireRegion(zapretAllowed);
        using var p=Process.Start(si)??throw new IOException("Windows Installer недоступен.");
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(8));
        try{await p.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){throw new IOException("Установка ещё не подтверждена. Проверьте Windows Installer перед повтором.");}
        if(p.ExitCode==3010)throw new IOException(name+" · требуется плановая перезагрузка.");
        if(p.ExitCode!=0)throw new IOException(name+" · установка или профиль не подтверждены. Код MSI "+p.ExitCode);
        if(spec!=null)Bind(spec);
    }
    // A read-only probe never grants permission to connect using an unapproved client.
    internal static async Task<bool> ObserveWarp(CancellationToken ct){
        if(!File.Exists(WarpFallback.Exe))return false;
        LauncherWorkflow.RequireOrdinaryFile(WarpFallback.Exe);
        using var locked=File.OpenRead(WarpFallback.Exe);
        if(locked.Length is <=0 or >CentralAssets.MaxPackage)return false;
        string? digest=null;
        if(!WarpFallback.Ready()){
            if(LocalWarpPolicy)return false;
            digest=Convert.ToHexString(await SHA256.HashDataAsync(locked,ct));
            if(!await CloudflareInstaller.IsCompatibleCli(digest,ct))return false;
        }
        return await WarpFallback.ObserveTunnel(digest,ct);
    }
    // No installation, repair, local BAT, service restart or fallback CLI approval for a guest.
    static async Task<string> Guest(Job job,Action<string> progress,Func<bool> allowed,CancellationToken cancel,AltPlan plan){
        if(!GuestConnection.Valid(job))throw new InvalidOperationException("Недопустимая цель подключения.");
        ApexNetwork.RequireRegion(allowed);
        cancel.ThrowIfCancellationRequested();
        bool warp=job.Actor is "warp" or "zapret-warp";
        bool globalUdp=job.Actor=="zapret-warp";
        var common=job.Actor=="zapret"?MediaNetwork.AllowedTargets(WebsitePolicyAgent.AllowsMedia):null;
        if(warp&&!WarpFallback.Ready())throw new InvalidOperationException("Сначала администратор должен подготовить WARP.");
        var kind=(job.Actor=="youtube"||warp&&!WebsitePolicyAgent.AllowsMedia(DesktopApps.Discord))?DesktopApps.Youtube:DesktopApps.Discord;
        if(common==null&&!WebsitePolicyAgent.AllowsMedia(kind))throw new InvalidOperationException("Сайт ограничен правилами клуба.");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(4));
        string result;
        if(ApexNetwork.Ready()){
            if(common!=null){
                using var service=new System.ServiceProcess.ServiceController("zapret");
                MediaNetwork.BeforeApprovedStart(service.Status==System.ServiceProcess.ServiceControllerStatus.Running);
                _=ApexNetwork.Run(false,cancel,allowed);
                result=await MediaNetwork.VerifyApproved(common,limit.Token,allowed);
                service.Refresh();
                if(!ApexNetwork.Ready()||service.Status!=System.ServiceProcess.ServiceControllerStatus.Running)throw new InvalidOperationException("Работа Zapret не подтверждена.");
            }else{
                result=ApexNetwork.Run(false,cancel,allowed);
                if(!warp&&!await MediaNetwork.Reachable(kind,limit.Token))throw new InvalidOperationException("Доступность сервиса не подтверждена.");
            }
        }else{
            if(Present(false)||ExplicitLocalPolicy(false)||File.Exists(Package(false)))
                throw new InvalidOperationException("Сначала администратор должен проверить профиль Zapret.");
            result=common!=null?await MediaNetwork.PrepareProfile(false,progress,limit.Token,allowed,cancel,plan,common):
                await MediaNetwork.Prepare(kind,progress,allowed,limit.Token,allowed,cancel,plan);
        }
        if(!warp)return result;
        ApexNetwork.RequireRegion(allowed);
        var profile=MediaNetwork.ActiveName;
        var connected=await WarpFallback.ConnectPrepared(limit.Token,globalUdp:globalUdp,beforeMutation:()=>ApexNetwork.RequireRegion(allowed));
        plan.Connected(profile);
        return result+" "+connected;
    }
    internal static Task<string> Run(Job job,CentralClient central,Action<string> progress,Func<bool> zapretAllowed,CancellationToken cancel,AltPlan plan){
        if(GuestConnection.IsGuest(job.Origin))return Guest(job,progress,zapretAllowed,cancel,plan);
        var common=MaintenanceJobs.ZapretNetworkFix(job.Kind)?MediaNetwork.AllowedTargets(WebsitePolicyAgent.AllowsMedia):null;
        bool media=false;string? verifiedCli=null;
        async Task Stage(bool warp,Action<string> log){
            var prepared=await Prepare(job,central,warp,log,zapretAllowed,cancel);
            if(warp)verifiedCli=prepared.VerifiedCli;else media=prepared.Media;
        }
        async Task<string> Start(bool restart){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(5));
            if(media)return await MediaNetwork.PrepareProfile(restart,progress,timeout.Token,zapretAllowed,cancel,plan,common);
            if(common==null)return ApexNetwork.Run(restart,cancel,zapretAllowed);
            MediaNetwork.CheckPolicy(common,true);
            using var service=new System.ServiceProcess.ServiceController("zapret");
            MediaNetwork.BeforeApprovedStart(service.Status==System.ServiceProcess.ServiceControllerStatus.Running);
            _=ApexNetwork.Run(restart,cancel,zapretAllowed);
            progress("Служба Zapret запущена. Проверяем разрешённые ресурсы.");
            var report=await MediaNetwork.VerifyApproved(common,timeout.Token,zapretAllowed);
            service.Refresh();
            if(!ApexNetwork.Ready()||service.Status!=System.ServiceProcess.ServiceControllerStatus.Running)
                throw new InvalidOperationException("После проверки ресурсов работа утверждённой службы Zapret не подтверждена.");
            return report;
        }
        async Task<string> Connect(){
            cancel.ThrowIfCancellationRequested();
            var profile=media?MediaNetwork.ActiveName:null;
            var result=await ConnectApproved();
            plan.Connected(profile);
            return result;
        }
        async Task<string> ConnectApproved(){
            if(verifiedCli==null)return await WarpFallback.ConnectPrepared(CancellationToken.None,globalUdp:true);
            // Hold the exact verified file against writes/replacement for the entire CLI exchange.
            LauncherWorkflow.RequireOrdinaryFile(WarpFallback.Exe);
            using var locked=File.OpenRead(WarpFallback.Exe);
            if(ExplicitLocalPolicy(true)||File.Exists(Package(true))||
               !ApexNetworkPolicy.Matches(verifiedCli,Convert.ToHexString(SHA256.HashData(locked))))
                throw new IOException("WARP · клиент или локальная политика изменились во время проверки.");
            return await WarpFallback.ConnectPrepared(CancellationToken.None,verifiedCli,globalUdp:true);
        }
        return Execute(job.Kind,progress,Stage,Start,Connect);
    }
    static async Task<string> Execute(string kind,Action<string> progress,Func<bool,Action<string>,Task> prepare,
        Func<bool,Task<string>> start,Func<Task<string>> connect){
        if(!MaintenanceJobs.NetworkFix(kind))throw new InvalidOperationException("Неизвестная сетевая операция.");
        await prepare(false,progress);
        progress("Проверка профиля Zapret");
        var status=await start(kind==CommandId.FixApexNetworkRestart);
        if(kind!=CommandId.FixApexWarp)return status;
        await prepare(true,progress);
        progress("Проверка подключения WARP");
        try{return status+" "+await connect();}
        catch(WarpFallback.DiagnosticFailure error){
            // The first stage already completed. Preserve its result while
            // leaving the overall operation failed and the CLI output private.
            throw new InvalidOperationException(status+" "+error.Message,error);
        }
    }
    internal static async Task SelfTest(){
        await CloudflareInstaller.SelfTest();
        await NetworkStop.SelfTest();
        WarpFallback.DiagnosticSelfTest();
        await WarpFallback.ConnectionSelfTest();
        Operations.NetworkPermissionSelfTest();
        var calls=new List<string>();
        Task Stage(bool warp,Action<string> log){calls.Add(warp?"warp":"zapret");return Task.CompletedTask;}
        Task<string> Connect(){calls.Add("connect");return Task.FromResult("online");}
        Task<string> Start(bool restart){calls.Add(restart?"restart":"start");return Task.FromResult("ready");}
        await Execute(CommandId.FixApexWarp,_=>{},Stage,Start,Connect);
        if(!calls.SequenceEqual(["zapret","start","warp","connect"]))throw new Exception("WARP order");
        calls.Clear();
        try{
            await Execute(CommandId.FixApexWarp,_=>{},Stage,Start,()=>throw new WarpFallback.DiagnosticFailure("WARP · Mode"));
            throw new Exception("Unverified WARP accepted");
        }catch(InvalidOperationException e) when(e.Message=="ready WARP · Mode"){}
        if(!calls.SequenceEqual(["zapret","start","warp"]))throw new Exception("WARP diagnostic retry");
        calls.Clear();
        await Execute(CommandId.FixApexNetworkRestart,_=>{},Stage,Start,Connect);
        if(!calls.SequenceEqual(["zapret","restart"]))throw new Exception("Profile restart");
        calls.Clear();
        try{await Execute(CommandId.FixApexWarp,_=>{},Stage,_=>throw new IOException(),Connect);throw new Exception("Missing prerequisite accepted");}
        catch(IOException){}
        if(!calls.SequenceEqual(["zapret"]))throw new Exception("WARP attempted after failure");
        Console.WriteLine("PASS: network preparation, start order and failure isolation");
    }
}
