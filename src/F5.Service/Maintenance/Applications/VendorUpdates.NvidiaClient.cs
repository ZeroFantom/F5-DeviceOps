using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
using System.Diagnostics;
using System.Security.Cryptography;

static partial class VendorUpdates {
    sealed record NvidiaClient(Version Version,string Digest);
    static string NvidiaClientPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "NVIDIA Corporation","NVIDIA App","CEF","NVIDIA App.exe");

    static bool UseNvidiaClient(Job job,Driver driver)=>job is
        {Kind:CommandId.UpdateNvidiaDriver,Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,ConfirmNvidiaBundle:true}&&
        driver.Current!=null&&driver.Current<driver.Latest;

    // Probe only. A missing, stale or unverifiable client may use the existing package workflow.
    static async Task<NvidiaClient?> FindNvidiaClient(Func<Version?> read,
        Func<bool,CancellationToken,Task<VendorReleases.Release>> lookup,
        Func<Version,CancellationToken,Task<string>> digest,Action<string> progress,CancellationToken cancel){
        cancel.ThrowIfCancellationRequested();
        try{
            if(read() is not {} version)return null;
            progress($"NVIDIA App {version} · сверяем версию с каталогом производителя.");
            var published=await lookup(false,cancel);
            cancel.ThrowIfCancellationRequested();
            if(version<published.Version){
                progress($"NVIDIA App {version} · в каталоге {published.Version}. Используем пакет Game Ready.");
                return null;
            }
            return new(version,await digest(version,cancel));
        }catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or
            System.Security.SecurityException or CryptographicException or HttpRequestException or System.ComponentModel.Win32Exception or
            InvalidOperationException or OperationCanceledException or TimeoutException or FormatException){
            cancel.ThrowIfCancellationRequested();
            progress("Не удалось подтвердить актуальность или подпись NVIDIA App. Используем пакет Game Ready.");
            return null;
        }
    }

    static async Task<string> NvidiaClientDigest(Version expected,CancellationToken cancel){
        var path=NvidiaClientPath;
        LauncherWorkflow.RequireOrdinaryFile(path);
        // Hold the same file against replacement while reading the version, signer and hash.
        // The interactive Worker verifies the signed executable again against this digest.
        await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length is <=0 or >1024L*1024*1024||ParseAppVersion(FileVersionInfo.GetVersionInfo(path).ProductVersion)!=expected)
            throw new InvalidDataException("Нельзя подтвердить версию NVIDIA App.");
        var system=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0");
        var start=new ProcessStartInfo(Path.Combine(system,"powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory
        };
        const string verify="""
            $ErrorActionPreference='Stop'
            $s=Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $env:F5_NV_CLIENT
            if($s.Status -ne 'Valid' -or !$s.SignerCertificate){exit 1}
            $name=$s.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName,$false)
            if($name -cne 'NVIDIA Corporation'){exit 2}
            exit 0
            """;
        foreach(var arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command",verify})start.ArgumentList.Add(arg);
        start.Environment["F5_NV_CLIENT"]=path;
        start.Environment["PSModulePath"]=Path.Combine(system,"Modules");
        cancel.ThrowIfCancellationRequested();
        using var check=Process.Start(start)??throw new IOException("Недоступна проверка подписи NVIDIA App.");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try{await check.WaitForExitAsync(limit.Token);}
        catch(OperationCanceledException){if(!check.HasExited)check.Kill();cancel.ThrowIfCancellationRequested();throw new TimeoutException();}
        if(check.ExitCode!=0)throw new InvalidDataException("Не подтверждена подпись NVIDIA App.");
        return Convert.ToHexString(await SHA256.HashDataAsync(stream,cancel));
    }

    static async Task<string> NativeNvidia(Job job,Driver driver,NvidiaClient client,Action<string> progress,
        Func<Task<string>> refresh,CancellationToken cancel){
        progress($"Обновление Game Ready до {Display(driver.Latest)} через NVIDIA App {client.Version}.");
        using var worker=await WorkerLaunch.Prepare(job,progress,cancel);
        // The catalogue lookup and Worker activation can overlap a Windows Update.
        var selected=AfterDownload(driver,await Detect());
        if(selected==null)return "Драйвер уже обновлён перед запуском NVIDIA App. "+ObserveNvidiaApp(InstalledNvidiaApp).Detail;
        cancel.ThrowIfCancellationRequested();
        await ClientProcesses.PrepareNvidia(job,progress,cancel);
        return await RunNvidiaClient(selected,client.Version,
            ()=>InteractiveInstall.Run(job.Kind,job.Id,client.Digest,progress,cancel:cancel,
                confirmNvidiaBundle:job.ConfirmNvidiaBundle,nvidiaTarget:Display(selected.Latest)),
            Detect,InstalledNvidiaApp,progress,refresh,TimeSpan.FromSeconds(3),cancel);
    }

    // Once the UI request is made, even a missing claim is not evidence that nothing ran.
    // Always report the two observed versions. Never switch to a second installer.
    static async Task<string> RunNvidiaClient(Driver driver,Version appBefore,Func<Task<string>> dispatch,
        Func<Task<Gpu>> detect,Func<Version?> read,Action<string> progress,Func<Task<string>> refresh,
        TimeSpan retry,CancellationToken cancel){
        try{
            var detail=await dispatch();
            progress("NVIDIA App · сверяем драйвер в Windows и версию приложения.");
            var binding=await VerifyDriver(driver,detect,retry);
            var app=ObserveNvidiaApp(read);
            if(!(app.Version>=appBefore))throw new IOException($"Не подтверждена NVIDIA App {appBefore} или новее.");
            return $"{binding} {app.Detail} Обновление через NVIDIA App. {detail}";
        }catch(OperationCanceledException e) when(cancel.IsCancellationRequested&&e.CancellationToken==cancel){throw;}
        catch(Exception e) when(e is not OutOfMemoryException){
            var observed=await DriverAfterInterruption(driver,detect,retry)+" "+ObserveNvidiaApp(read).Detail;
            progress(observed+" Обновляем опись ПО.");
            try{await refresh();}catch(Exception error) when(error is not OutOfMemoryException){}
            throw new IOException($"{observed} Обновление через NVIDIA App не подтверждено. {e.Message} Повторная установка не запускалась.",e);
        }
    }

    static async Task NvidiaClientSelfTest(Driver update){
        var job=new Job(Guid.NewGuid().ToString("N"),CommandId.UpdateNvidiaDriver,DateTimeOffset.UtcNow,
            Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,ConfirmNvidiaBundle:true);
        if(!UseNvidiaClient(job,update)||UseNvidiaClient(job with{ConfirmNvidiaBundle=false},update)||
           UseNvidiaClient(job with{Origin="local-service"},update)||UseNvidiaClient(job with{Kind=CommandId.UpdateNvidiaCheck},update)||
           UseNvidiaClient(job,update with{Current=null})||UseNvidiaClient(job,update with{Current=update.Latest})||
           UseNvidiaClient(job,update with{Current=new Version(622,0)}))
            throw new Exception("Native Game Ready must only update an older installed driver");
        var published=new Version(11,0,9,603);
        var previous=new Version(11,0,9,585);
        var newer=new Version(11,0,9,610);
        var digest=new string('D',64);
        var lookups=0;var hashes=0;
        Task<NvidiaClient?> Probe(Version? current,bool offline=false,bool invalid=false,CancellationToken cancel=default)=>
            FindNvidiaClient(()=>current,(logi,_)=>{
                if(logi)throw new Exception("Wrong catalogue");
                lookups++;
                if(offline)throw new HttpRequestException();
                return Task.FromResult(new VendorReleases.Release(published,update.Url));
            },(version,_)=>{
                if(version!=current)throw new Exception("Wrong client version");
                hashes++;
                if(invalid)throw new InvalidDataException();
                return Task.FromResult(digest);
            },_=>{},cancel);
        if(await Probe(null)!=null||lookups!=0||await Probe(previous)!=null||await Probe(published,offline:true)!=null||
           hashes!=0||await Probe(newer,invalid:true)!=null||await Probe(published)!=new NvidiaClient(published,digest)||
           await Probe(newer)!=new NvidiaClient(newer,digest)||hashes!=3)
            throw new Exception("NVIDIA App catalogue or client verification");
        try{await Probe(published,cancel:new CancellationToken(true));throw new Exception("Cancelled NVIDIA App probe fell back");}
        catch(OperationCanceledException){}

        int calls=0,refreshes=0;
        var bound=new Gpu(update.Model,update.HardwareId,update.Latest);
        Task<string> Run(Gpu gpu,Version? app,bool failed=false)=>RunNvidiaClient(update,published,()=>{
            calls++;
            return failed?Task.FromException<string>(new IOException("UIA test failure")):Task.FromResult("done");
        },()=>Task.FromResult(gpu),()=>app,_=>{},()=>{refreshes++;return Task.FromResult("ok");},TimeSpan.Zero,default);
        var result=await Run(bound,newer);
        if(calls!=1||refreshes!=0||!result.Contains("621.47")||!result.Contains("11.0.9.610"))
            throw new Exception("Native NVIDIA completion did not verify both versions");
        async Task Reject(Gpu gpu,Version? app,string evidence,bool failed=false){
            var before=calls;var refreshed=refreshes;
            try{await Run(gpu,app,failed);}
            catch(IOException e) when(calls==before+1&&refreshes==refreshed+1&&e.Message.Contains(evidence)&&
                e.Message.Contains("NVIDIA App")&&(!failed||e.Message.Contains("UIA test failure"))){return;}
            throw new Exception("Native NVIDIA retried or lost failure evidence");
        }
        await Reject(bound,published,"621.47",true);
        await Reject(bound with{Current=update.Current},published,"621.40");
        await Reject(bound with{PNPDeviceID="different"},published,"не удалось подтвердить");
        await Reject(bound,null,"не обнаружен");
        await Reject(bound,previous,"11.0.9.585");
        Console.WriteLine("PASS: Native NVIDIA App scope, catalogue fallback, single dispatch and Windows verification");
    }
}
