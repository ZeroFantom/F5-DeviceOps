using F5.Shared;
using Microsoft.Win32;
using System.Diagnostics;

// Repair the installed product using the publisher's complete installer.
// Never stop anti-cheat processes, replace drivers individually, or force a restart.
internal static class FaceitRepair {
    const string Url="https://anticheat-client.faceit-cdn.net/FACEITInstaller_64.exe";
    const string Installer="FACEITInstaller_64.exe";
    const int MaxBytes=256*1024*1024;
    static readonly string[] Components=["faceitclient.exe","faceitservice.exe","preloader.dll","runtime.dll"];
    static readonly string[] Flags=["/VERYSILENT","/SUPPRESSMSGBOXES","/NORESTART","/NOCLOSEAPPLICATIONS","/NORESTARTAPPLICATIONS","/RESTARTEXITCODE=3010"];
    static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false});
    static readonly SemaphoreSlim Operation=new(1,1);
    internal enum Activity { Idle, Client, Installer, Unknown }

    /// <summary>Установщик и его дочерний Inno Setup проверяются и после истечения срока ожидания.</summary>
    internal static Activity Inspect(){
        try{
            foreach(var name in new[]{"FACEITInstaller_64","FACEITInstaller_64.tmp","faceitupdate","cs2","csgo","faceitclient"}){
                var processes=Process.GetProcessesByName(name);
                foreach(var p in processes)p.Dispose();
                if(processes.Length!=0)return name is "cs2" or "csgo" or "faceitclient"?Activity.Client:Activity.Installer;
            }
            return Activity.Idle;
        }catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException){
            return Activity.Unknown;
        }
    }

    internal static string? Block(Activity status)=>status switch{
        Activity.Idle=>null,
        Activity.Installer=>"Установщик FACEIT ещё работает. Второй запуск заблокирован. Дождитесь выхода установщика.",
        Activity.Client=>"Закройте CS2 и FACEIT AC перед восстановлением.",
        _=>"Не удалось проверить процессы FACEIT. Повторный запуск заблокирован."
    };

    static string? Missing(string folder)=>Components.FirstOrDefault(name=>{
        var file=new FileInfo(Path.Combine(folder,name));
        return !file.Exists||file.Length==0||(file.Attributes&FileAttributes.ReparsePoint)!=0;
    });
    static bool Registered(string folder){
        using var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\FACEITService");
        var path=(key?.GetValue("ImagePath") as string)?.Trim();
        if(string.IsNullOrEmpty(path)||key!.GetValue("Start") is 4)return false;
        var expected=Path.Combine(folder,"faceitservice.exe");
        return new[]{expected,"\""+expected+"\""}.Any(p=>path.Equals(p,StringComparison.OrdinalIgnoreCase)||
            path.StartsWith(p+" ",StringComparison.OrdinalIgnoreCase));
    }
    static async Task Verify(string file,CancellationToken cancel){
        LauncherWorkflow.RequireOrdinaryFile(file);
        var version=FileVersionInfo.GetVersionInfo(file);
        if(version.ProductName?.Trim()!="FACEIT AC"||version.FileDescription?.Trim()!="FACEIT AC Setup")
            throw new InvalidDataException("Не подтверждён продукт FACEIT AC Setup. Установка отменена.");
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory
        };
        const string verify="""
            $ErrorActionPreference='Stop'
            $s=Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $env:F5_FACEIT_SETUP
            if ($s.Status -ne 'Valid' -or !$s.SignerCertificate) { exit 1 }
            $name=$s.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName,$false)
            if ($name -cne 'ESL FACEIT Group Ltd.') { exit 2 }
            exit 0
            """;
        foreach(var arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command",verify})start.ArgumentList.Add(arg);
        start.Environment["F5_FACEIT_SETUP"]=file;
        using var check=Process.Start(start)??throw new IOException("Недоступна проверка подписи FACEIT.");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try{await check.WaitForExitAsync(limit.Token);}
        catch(OperationCanceledException){if(!check.HasExited)check.Kill();cancel.ThrowIfCancellationRequested();throw new IOException("Истекло время проверки подписи FACEIT.");}
        if(check.ExitCode!=0)throw new IOException("Windows не подтвердила подпись ESL FACEIT Group Ltd. Установка отменена.");
    }
    static async Task Download(string file,CancellationToken cancel){
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(5));
        try{
            using var response=await Http.GetAsync(Url,HttpCompletionOption.ResponseHeadersRead,limit.Token);
            if(response.StatusCode!=System.Net.HttpStatusCode.OK||response.Content.Headers.ContentLength>MaxBytes)
                throw new IOException($"Пакет FACEIT недоступен или слишком велик. HTTP {(int)response.StatusCode}.");
            await using var source=await response.Content.ReadAsStreamAsync(limit.Token);
            await using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            var buffer=new byte[81920];
            int count;
            while((count=await source.ReadAsync(buffer,limit.Token))!=0){
                if(output.Length+count>MaxBytes)throw new IOException("Размер установщика FACEIT превысил 256 МиБ.");
                await output.WriteAsync(buffer.AsMemory(0,count),limit.Token);
            }
        }catch(OperationCanceledException){cancel.ThrowIfCancellationRequested();throw new IOException("Истекло время загрузки FACEIT.");}
    }
    internal static async Task<JobResult> Run(Job job,Action<string> progress,CancellationToken cancel){
        if(job.Origin!=F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin||job.Kind!=MaintenanceJobs.Faceit||job.Color!=null)return new("declined","Требуется подтверждение администратора.");
        if(!await Operation.WaitAsync(0,cancel))return new("declined","Восстановление FACEIT уже выполняется.");
        try{return await Repair(progress,cancel);}
        finally{Operation.Release();}
    }

    static async Task<JobResult> Repair(Action<string> progress,CancellationToken cancel){
        if(Block(Inspect()) is {} busy)return new("declined",busy);
        var root=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var folder=Path.Combine(root,"FACEIT AC");
        if(!Path.IsPathFullyQualified(root)||!Directory.Exists(folder)||File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
            return new("declined","Не найдена стандартная установка в Program Files\\FACEIT AC. Проверьте путь или установите FACEIT AC с сайта издателя.");
        var before=Missing(folder);
        progress((before==null?"Файлы на месте.":$"Отсутствует {before}.")+" Загрузка официального установщика FACEIT AC.");
        var temp=Directory.CreateDirectory(Path.Combine(root,"F5-Faceit-"+Guid.NewGuid().ToString("N")));
        var file=Path.Combine(temp.FullName,Installer);
        try{
            await Download(file,cancel);
            using var locked=File.OpenRead(file);
            progress("Проверка продукта и подписи FACEIT");
            await Verify(file,cancel);
            if(Block(Inspect()) is {} reason)return new("declined",reason);
            var start=new ProcessStartInfo(file){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=temp.FullName};
            foreach(var arg in Flags)start.ArgumentList.Add(arg);
            start.ArgumentList.Add("/DIR="+folder);
            progress("Восстановление FACEIT AC без автоматической перезагрузки");
            cancel.ThrowIfCancellationRequested();
            using var setup=Process.Start(start)??throw new IOException("Не удалось запустить FACEIT AC Setup.");
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(10));
            try{await setup.WaitForExitAsync(timeout.Token);}
            catch(OperationCanceledException) when(timeout.IsCancellationRequested){
                if(!setup.HasExited)return new("failed","За 10 минут установка не завершилась. "+Block(Activity.Installer));
            }
            if(Inspect() is Activity.Installer or Activity.Unknown)
                return new("failed","Основной установщик завершился. Остановка всех процессов установки не подтверждена. Проверьте состояние перед повтором.");
            if(setup.ExitCode==3010)return new("failed","Для завершения FACEIT AC Setup нужна ручная перезагрузка. После неё проверьте запуск.");
            if(setup.ExitCode!=0)return new("failed",$"FACEIT AC Setup завершился с кодом {setup.ExitCode}. Проверьте журнал установки на ПК.");
            if(Missing(folder) is {} missing)return new("failed",$"После установки отсутствует {missing}. Проверьте журнал защиты Windows.");
            if(!Registered(folder))return new("failed","Файлы на месте. Проверьте путь и тип запуска службы FACEITService.");
            return new("completed",(before==null?"":$"Восстановлен {before}. ")+"Установщик завершён, проверены четыре файла и регистрация FACEITService. Запуск игры не проверялся.");
        }finally{
            try{File.Delete(file);temp.Delete();}catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
    }
    internal static void SelfTest(){
        if(Block(Activity.Idle)!=null||Enum.GetValues<Activity>().Except([Activity.Idle]).Any(a=>string.IsNullOrEmpty(Block(a))))
            throw new InvalidOperationException("FACEIT installer retry guard");
        if(!Flags.Contains("/NORESTART")||!Flags.Contains("/NOCLOSEAPPLICATIONS")||
           !MaintenanceJobs.Privileged(MaintenanceJobs.Faceit)||!MaintenanceJobs.Valid(MaintenanceJobs.Faceit,null)||
           MaintenanceJobs.Valid(MaintenanceJobs.Faceit,"custom")||MaintenanceCommandCatalog.Find(MaintenanceJobs.Faceit)?.MaxTargets!=DeviceOpsDefaults.Server.MaxStationsPerBatch)
            throw new InvalidDataException("FACEIT repair contract");
    }
}
