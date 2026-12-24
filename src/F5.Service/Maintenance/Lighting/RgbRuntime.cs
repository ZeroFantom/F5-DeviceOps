using System.Diagnostics;
using System.Security.Cryptography;
using F5.Shared;

/// <summary>Optional prerequisite for Logitech LED 9.00. Shared by managed provisioning and the administrator SDK job.</summary>
internal static class RgbRuntime {
    // Official x64 target of https://aka.ms/highdpimfc2013x64enu. A replacement needs review.
    const string Url="https://download.visualstudio.microsoft.com/download/pr/10912041/cee5d6bca2ddbcd039da727bf4acb48a/vcredist_x64.exe";
    const string Sha256="a4bba7701e355ae29c403431f871a537897c363e215cafe706615e270984f17c";
    const int Size=7200744;
    static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){
        Timeout=TimeSpan.FromSeconds(60),MaxResponseContentBufferSize=Size
    };
    static bool Matches(Stream stream)=>stream.Length==Size&&Convert.ToHexString(SHA256.HashData(stream)).Equals(Sha256,StringComparison.OrdinalIgnoreCase);
    internal static async Task VerifyPublisher(string file,string publisher,CancellationToken cancel){
        if(publisher is not ("Microsoft Corporation" or "namazso.eu"))throw new InvalidOperationException();
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory
        };
        const string verify="""
            $ErrorActionPreference='Stop'
            $s=Get-AuthenticodeSignature -LiteralPath $env:F5_RUNTIME_FILE
            if($s.Status -ne 'Valid' -or -not $s.SignerCertificate){exit 1}
            $name=$s.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName,$false)
            if($name -cne $env:F5_RUNTIME_SIGNER){exit 2}
            exit 0
            """;
        foreach(var arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command",verify})info.ArgumentList.Add(arg);
        info.Environment["F5_RUNTIME_FILE"]=file;
        info.Environment["F5_RUNTIME_SIGNER"]=publisher;
        using var verifier=Process.Start(info)??throw new IOException("SDK: проверка подписи Microsoft недоступна.");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        try{await verifier.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){verifier.Kill();cancel.ThrowIfCancellationRequested();throw new IOException("SDK: истекло время проверки подписи Microsoft.");}
        if(verifier.ExitCode!=0)throw new IOException($"Windows не подтвердила подпись {publisher}. Установка отменена.");
    }
    static string Result(int code,bool ready){
        if(code==3010)return "Visual C++ запросил перезагрузку. Запланируйте её вручную и проверьте SDK.";
        if(code==1638&&ready)return "Уже установлен совместимый Visual C++ 2013 x64.";
        if(code!=0)throw new IOException($"SDK: ошибка установки Visual C++ 2013 x64 (код {code}).");
        if(!ready)throw new IOException("SDK: после установки Visual C++ в System32 нет MSVCR120.dll.");
        return "Visual C++ 2013 x64 установлен.";
    }
    static readonly SemaphoreSlim installation=new(1,1);
    internal static async Task<string> Install(CancellationToken cancel,Action? reboot=null){
        await installation.WaitAsync(cancel);
        try{
            if(!RgbSdkProvisioning.RuntimeMissing("ghub"))return "Visual C++ уже доступен.";
            return await RunInstaller(cancel,reboot);
        }finally{installation.Release();}
    }
    static async Task<string> RunInstaller(CancellationToken cancel,Action? reboot){
        // Never allow an argument, a file, or a URI supplied by a job.
        using var response=await Http.GetAsync(Url,cancel);
        if(response.StatusCode!=System.Net.HttpStatusCode.OK)throw new IOException($"SDK: загрузка Visual C++ с сайта Microsoft вернула HTTP {(int)response.StatusCode}.");
        var data=await response.Content.ReadAsByteArrayAsync(cancel);
        if(data.Length!=Size)throw new IOException("SDK: изменился размер дистрибутива Microsoft.");
        var parent=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if(!Path.IsPathFullyQualified(parent)||File.GetAttributes(parent).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("SDK: недоступен защищённый каталог Program Files.");
        var directory=Path.Combine(parent,"F5-Runtime-"+Guid.NewGuid().ToString("N"));
        var file=Path.Combine(directory,"vcredist_x64.exe");
        Directory.CreateDirectory(directory);
        try{
            using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))await output.WriteAsync(data,cancel);
            LauncherWorkflow.RequireOrdinaryFile(file);
            using var locked=File.OpenRead(file);
            if(!Matches(locked))throw new IOException("SDK: не совпал SHA-256 дистрибутива Microsoft. Установка отменена.");
            await VerifyPublisher(file,"Microsoft Corporation",cancel);
            if(!RgbSdkProvisioning.RuntimeMissing("ghub"))return "Visual C++ уже доступен.";
            var info=new ProcessStartInfo(file){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=directory};
            foreach(var arg in new[]{"/install","/quiet","/norestart"})info.ArgumentList.Add(arg);
            cancel.ThrowIfCancellationRequested();
            using var setup=Process.Start(info)??throw new IOException("SDK: Windows не запустила установку Visual C++.");
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(8));
            // Never terminate an in-progress system installer or initiate a restart.
            try{await setup.WaitForExitAsync(timeout.Token);}
            catch(OperationCanceledException){throw new IOException("SDK: установка Visual C++ не завершилась за 8 минут. Проверьте её перед повтором.");}
            if(setup.ExitCode==3010)reboot?.Invoke();
            return Result(setup.ExitCode,!RgbSdkProvisioning.RuntimeMissing("ghub"));
        }finally{
            try{File.Delete(file);Directory.Delete(directory);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
    }
    internal static void SelfTest(){
        using var bad=new MemoryStream(new byte[Size]);
        if(Matches(bad)||Convert.FromHexString(Sha256).Length!=32||!Result(3010,false).Contains("вручную")||
            !Result(0,true).Contains("установлен")||!Result(1638,true).Contains("совместимый"))
            throw new InvalidOperationException("VC++ verification");
        foreach(var code in new[]{0,1603,1638}){
            try{Result(code,false);throw new InvalidOperationException("Missing runtime accepted");}catch(IOException){}
        }
        Console.WriteLine("PASS: Logitech runtime digest and non-restarting installation outcomes");
    }
}
