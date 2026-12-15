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
    internal static bool Ready(bool warp,bool allowDefaults){
        try{
            if(Installed(warp))return true;
            if(allowDefaults&&!File.Exists(Package(warp))&&!ExplicitLocalPolicy(warp))return true;
            _=Pin(warp);return true;
        }catch{return false;}
    }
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
    static void Bind(NetworkInstaller spec){
        var warp=spec.Product=="warp";
        using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        string actual;
        if(warp){
            LauncherWorkflow.RequireOrdinaryFile(WarpFallback.Exe);
            using var file=File.OpenRead(WarpFallback.Exe);
            actual=Convert.ToHexString(SHA256.HashData(file));
        }else{
            using var service=machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\zapret");
            var image=service?.GetValue("ImagePath",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if(string.IsNullOrWhiteSpace(image))throw new IOException("Служба Zapret отсутствует.");
            actual=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(image)));
        }
        if(!ApexNetworkPolicy.Matches(spec.RuntimeSha256,actual))throw new IOException("Установка отличается от эталона клуба.");
        using var profile=machine.CreateSubKey(Key);
        var field=warp?"WarpFallbackSha256":"ServiceImageSha256";
        if(profile.GetValue(field) is string previous&&!ApexNetworkPolicy.Matches(previous,actual))throw new IOException("Локальная политика отличается от эталона клуба.");
        if(!warp)profile.SetValue("Name",spec.Name);
        profile.SetValue(field,actual);
    }
    // True selects the existing isolated F5 media profile instead of a system service.
    static async Task<bool> Prepare(Job job,CentralClient central,bool warp,Action<string> progress){
        if(Installed(warp))return false;
        var name=warp?"WARP":"Zapret";
        progress(name+" · проверка пакета станции");
        var file=Package(warp);
        if(File.Exists(file)){
            await Install(file,Pin(warp),name,null,progress);
        }else{
            var folder=Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if(folder.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException("Недопустимый каталог профилей.");
            file=Path.Combine(folder.FullName,Guid.NewGuid().ToString("N")+".msi");
            try{
                progress(name+" · получение утверждённого установщика клуба");
                var spec=await central.NetworkPackage(job,warp?"warp":"zapret",file);
                if(spec==null){
                    if(ExplicitLocalPolicy(warp))throw new InvalidOperationException(name+" · проверьте установленный профиль станции.");
                    if(!warp)return true;
                    spec=CloudflareInstaller.Package;
                    // Never reinstall over a different existing client. Bind only an exact verified match.
                    if(Present(true))Bind(spec);
                    else await CloudflareInstaller.Download(file,progress);
                }
                if(File.Exists(file))await Install(file,spec.Sha256,name,spec,progress);
            }finally{File.Delete(file);}
        }
        if(!Installed(warp))throw new IOException(name+" · установка или профиль не подтверждены.");
        return false;
    }
    static async Task Install(string file,string expected,string name,NetworkInstaller? spec,Action<string> progress){
        LauncherWorkflow.RequireOrdinaryFile(file);
        await using var locked=File.OpenRead(file);
        if(locked.Length is <=0 or >CentralAssets.MaxPackage||!ApexNetworkPolicy.Matches(expected,Convert.ToHexString(await SHA256.HashDataAsync(locked))))
            throw new InvalidDataException(name+" · пакет не соответствует утверждённому SHA-256.");
        if(spec!=null){
            await VerifySigner(file,spec);
            if(Present(spec.Product=="warp")){Bind(spec);return;}
        }
        progress(name+" · установка");
        var si=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe")){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(file)!};
        foreach(var arg in new[]{"/i",file,"/qn","/norestart"})si.ArgumentList.Add(arg);
        using var p=Process.Start(si)??throw new IOException("Windows Installer недоступен.");
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(8));
        try{await p.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){throw new IOException("Установка ещё не подтверждена. Проверьте Windows Installer перед повтором.");}
        if(p.ExitCode==3010)throw new IOException(name+" · требуется плановая перезагрузка.");
        if(p.ExitCode!=0)throw new IOException(name+" · установка или профиль не подтверждены. Код MSI "+p.ExitCode);
        if(spec!=null)Bind(spec);
    }
    internal static Task<string> Run(Job job,CentralClient central,Action<string> progress){
        bool media=false;
        async Task Stage(bool warp,Action<string> log){
            var builtIn=await Prepare(job,central,warp,log);
            if(!warp)media=builtIn;
        }
        async Task<string> Start(bool restart){
            if(!media)return ApexNetwork.Run(restart,CancellationToken.None);
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(5));
            return await MediaNetwork.PrepareProfile(restart,progress,timeout.Token);
        }
        return Execute(job.Kind,progress,Stage,Start,()=>WarpFallback.ConnectPrepared(CancellationToken.None));
    }
    static async Task<string> Execute(string kind,Action<string> progress,Func<bool,Action<string>,Task> prepare,
        Func<bool,Task<string>> start,Func<Task<string>> connect){
        if(!MaintenanceJobs.NetworkFix(kind))throw new InvalidOperationException("Неизвестная сетевая операция.");
        await prepare(false,progress);
        progress("Проверка профиля Zapret");
        var status=await start(kind=="fix-apex-network-restart");
        if(kind!="fix-apex-warp")return status;
        await prepare(true,progress);
        progress("Проверка подключения WARP");
        return status+" "+await connect();
    }
    internal static async Task SelfTest(){
        await CloudflareInstaller.SelfTest();
        var calls=new List<string>();
        Task Stage(bool warp,Action<string> log){calls.Add(warp?"warp":"zapret");return Task.CompletedTask;}
        Task<string> Connect(){calls.Add("connect");return Task.FromResult("online");}
        Task<string> Start(bool restart){calls.Add(restart?"restart":"start");return Task.FromResult("ready");}
        await Execute("fix-apex-warp",_=>{},Stage,Start,Connect);
        if(!calls.SequenceEqual(["zapret","start","warp","connect"]))throw new Exception("WARP order");
        calls.Clear();
        await Execute("fix-apex-network-restart",_=>{},Stage,Start,Connect);
        if(!calls.SequenceEqual(["zapret","restart"]))throw new Exception("Profile restart");
        calls.Clear();
        try{await Execute("fix-apex-warp",_=>{},Stage,_=>throw new IOException(),Connect);throw new Exception("Missing prerequisite accepted");}
        catch(IOException){}
        if(!calls.SequenceEqual(["zapret"]))throw new Exception("WARP attempted after failure");
        Console.WriteLine("PASS: network preparation, start order and failure isolation");
    }
}
