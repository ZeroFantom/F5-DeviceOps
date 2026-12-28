using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using F5.Shared;
using System.Diagnostics;
using System.Net;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    // Official, interactive, in-place client maintenance. The vendor owns replacement of
    // obsolete files and any authentication. Never execute registry uninstall strings.
    static string? InstallerUrl(string key)=>key switch{
        "steam"=>"https://cdn.fastly.steamstatic.com/client/installer/SteamSetup.exe",
        "epic"=>"https://launcher-public-service-prod06.ol.epicgames.com/launcher/api/installer/download/EpicGamesLauncherInstaller.msi",
        "battlenet"=>"https://downloader.battle.net/download/getInstaller?os=win&installer=Battle.net-Setup.exe",
        "ea-app"=>"https://origin-a.akamaihd.net/EA-Desktop-Client-Download/installer-releases/EAappInstaller.exe",
        "ubisoft"=>"https://static3.cdn.ubi.com/orbit/launcher_installer/UbisoftConnectInstaller.exe",
        "gog"=>"https://webinstallers.gog-statics.com/download/GOG_Galaxy_2.0.exe",
        _=>null
    };
    static bool Official(string key,Uri url)=>url.IsAbsoluteUri&&url.Scheme=="https"&&url.IsDefaultPort&&url.UserInfo.Length==0&&
        url.Fragment.Length==0&&InstallerUrl(key) is {} source&&
        (url.IdnHost==new Uri(source).IdnHost||key=="epic"&&url.IdnHost=="epicgames-download1.akamaized.net");
    static async Task FetchInstaller(string key,string file,Func<bool> guard,CancellationToken ct){
        const long max=512L*1024*1024;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(4));
        using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=TimeSpan.FromSeconds(45)};
        http.DefaultRequestHeaders.UserAgent.ParseAdd("F5-DeviceOps/"+ReleaseVersion.Current);
        var url=new Uri(InstallerUrl(key)!);
        for(int i=0;i<5;i++){
            if(!Official(key,url))throw new InvalidDataException("Переход за пределы сайта издателя.");
            if(!guard())throw new OperationCanceledException();
            using var response=await http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,limit.Token);
            if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308){
                url=new(url,response.Headers.Location??throw new InvalidDataException());continue;
            }
            if(response.StatusCode!=HttpStatusCode.OK)throw new HttpRequestException("Vendor download unavailable");
            var expected=response.Content.Headers.ContentLength;
            if(expected is <=0 or >max)throw new InvalidDataException("Размер пакета за пределами лимита.");
            await using var input=await response.Content.ReadAsStreamAsync(limit.Token);
            await using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            var bytes=new byte[128*1024];long total=0,last=0;
            while(true){
                var count=await input.ReadAsync(bytes,limit.Token);if(count==0)break;
                if((total+=count)>max)throw new InvalidDataException("Превышен размер пакета.");
                if(Environment.TickCount64-last>3000){
                    if(!guard())throw new OperationCanceledException();
                    last=Environment.TickCount64;
                }
                await output.WriteAsync(bytes.AsMemory(0,count),limit.Token);
            }
            if(total<65536||expected!=null&&expected!=total)throw new InvalidDataException("Загрузка неполна.");
            return;
        }
        throw new InvalidDataException("Не удалось получить установщик с сайта издателя.");
    }

    static void CheckApp(Func<bool> guard){if(!guard())throw new OperationCanceledException();}
    static string BrowseSite(string url,Func<bool> guard,string code){
        CheckApp(guard);
        if(!GuestUiAutomation.GuestDesktop())
            return DesktopShell.OpenAsDesktopUser(url,guard)?code:"shell-unavailable";
        using var browser=Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
        return code;
    }

    static string OpenClient(string path,string[] publishers,Func<bool> guard,Func<string>? starter=null){
        LauncherWorkflow.RequireOrdinaryFile(path);
        using var pin=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        VerifyLauncherFile(path,publishers,null,()=>CheckApp(guard));
        CheckApp(guard);
        if(starter!=null){
            var status=starter();
            if(status!="starter-ready")return status;
            CheckApp(guard);
            if(!GuestUiAutomation.GuestDesktop())return "starter-unconfirmed";
        }else if(!GuestUiAutomation.GuestDesktop())
            return DesktopShell.OpenAsDesktopUser(path,guard)?"opened":"shell-unavailable";
        using var process=Process.Start(new ProcessStartInfo(path){WorkingDirectory=Path.GetDirectoryName(path)!,UseShellExecute=false});
        return process!=null?"opened":"failed";
    }
    static (string? File,InstalledComponent State) Locate(string key){
        string? found=null;
        var state=LauncherInventory.Collect(resolved:(name,path)=>{if(name==key)found=path;}).Single(x=>x.Key==key);
        return (found,state);
    }
    // Open only. Never pass a redirected path to the shell or maintenance workflow.
    static string? ClientTarget(string parent,string? target,string file){
        if(string.IsNullOrWhiteSpace(target)||target.Contains('/')||target.StartsWith('\\')||
           target.Split('\\').Any(x=>x is "" or "." or "..")||
           (target.Contains(':')&&!Path.IsPathFullyQualified(target)))return null;
        var path=Path.Combine(parent,target,file);
        return LauncherLocation.ClientPath(path)&&Path.GetFullPath(path).Equals(path,StringComparison.OrdinalIgnoreCase)?path:null;
    }
    static string? OpenLocation(string key){
        var candidates=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Check(string directory,string file){
            try{
                var parent=Path.GetDirectoryName(directory);
                if(parent==null||!SoftwareInventory.LocalPath(parent,true))return;
                var folder=new DirectoryInfo(directory);
                var path=ClientTarget(parent,folder.LinkTarget??folder.Name,file);
                if(path!=null&&SoftwareInventory.LocalPath(path,false))candidates.Add(path);
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){}
        }
        if(key=="tlauncher"){
            var roaming=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if(Path.IsPathFullyQualified(roaming)&&roaming.Length>2&&LauncherLocation.Supported(roaming[..2].ToUpperInvariant()))
                Check(Path.Combine(roaming,".minecraft"),"TLauncher.exe");
        }
        if(key is "epic" or "ea-app"){
            foreach(var root in LauncherInventory.Roots){
                if(key=="epic")Check(Path.Combine(root,@"Epic Games\Launcher\Portal\Binaries\Win64"),"EpicGamesLauncher.exe");
                else Check(Path.Combine(root,@"Electronic Arts\EA Desktop\EA Desktop"),"EADesktop.exe");
            }
        }
        return candidates.Count==1?candidates.Single():null;
    }
    static bool Running(string file){
        var rows=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(file));
        try{return rows.Length>0;}finally{foreach(var p in rows)p.Dispose();}
    }

    /// <summary>Повторно использует клиент только при совпадении пути, сеанса, владельца и прав обычного Agent.</summary>
    static bool CurrentClient(string file){
        var clients=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(file));
        try{
            using var self=Process.GetCurrentProcess();
            foreach(var p in clients){
                if(p.SessionId!=self.SessionId||!FreeWindowPolicy.Allowed(p)||
                    !string.Equals(p.MainModule?.FileName,file,StringComparison.OrdinalIgnoreCase))continue;
                if(GuestAppPilot.SameUser(p)&&!p.HasExited)return true;
            }
            return false;
        }finally{foreach(var p in clients)p.Dispose();}
    }

    internal static async Task<string> RunDesktopApp(Job job,Func<bool> guard,Func<Task<bool>> waitForVendor,CancellationToken ct,Action<GameProgress>? gameProgress=null,
        GtaLaunchHooks? hooks=null){
        if(!DesktopApps.Allowed(job)||!guard()||!DesktopApps.OpenOnly(job.Kind)&&!GuestUiAutomation.GuestDesktop())return "declined";
        if(ManagedApplications.Open(job.Kind) is {} utility)
            return await ClientPreparation.Open(utility,guard,ct);
        if(DesktopApps.LocalGame(job.Kind))return await LocalGameLaunch.Open(job.Kind,guard,ct,gameProgress,hooks);
        if(job.Kind==DesktopApps.Youtube){
            var confirmed=false;
            if(GuestUiAutomation.GuestDesktop()){
                try{confirmed=GuestBrowserPilot.VerifyYouTube(guard);}catch{ /* The fixed URL can still open without WebDriver. */ }
            }
            return BrowseSite("https://www.youtube.com/",guard,confirmed?"youtube":"browser");
        }
        if(job.Kind==DesktopApps.Discord){
            if(DiscordInstallation.Find() is not {} discord)return BrowseSite("https://discord.com/download",guard,"manual");
            return OpenClient(discord,DiscordInstallation.Publishers,guard);
        }
        if(DesktopApps.Product(job.Kind) is not {} product)return "declined";
        var key=product.Key;
        if(job.Kind=="app-site-"+key)return BrowseSite(DesktopApps.Website(key),guard,"site");
        // The publisher's manual instructions do not require a discoverable installation.
        if(job.Kind=="app-refresh-tlauncher")return BrowseSite(DesktopApps.Website(key),guard,"manual");
        var (client,before)=Locate(key);
        if(job.Kind=="app-open-tlauncher")return OpenTLauncher(client,before.InstallDrive,product.Publishers,guard);
        if(client==null&&before.InstallDrive=="unknown"&&job.Kind=="app-open-"+key)
            client=OpenLocation(key);
        if(client==null)return "missing";
        if(!DesktopApps.Upgrade(job.Kind))return OpenClient(client,product.Publishers,guard);
        if(!LauncherLocation.Supported(before.InstallDrive))return "missing";
        bool Updated(){
            CheckApp(guard);
            var (path,after)=Locate(key);
            if(path==null||!path.Equals(client,StringComparison.OrdinalIgnoreCase)||!LauncherLocation.Candidate(after)||before.Version==null||
                !LauncherWorkflow.Increased(key,before.Version,after.Version!))return false;
            VerifyLauncherFile(path,product.Publishers,null,()=>CheckApp(guard));
            return true;
        }
        async Task<string> NativeOrSite(){
            if(key is "riot" or "steam"){
                // Native auto-updaters can use an already open client. A separate installer
                // still requires an exclusive, stopped installation below.
                if(Running(client)){
                    VerifyLauncherFile(client,product.Publishers,null,()=>CheckApp(guard));
                    if(!CurrentClient(client))return "busy";
                }else if(OpenClient(client,product.Publishers,guard)!="opened")return "failed";
                // Native launchers can finish without any user action. Do not rely
                // on a manual "check again" click to notice an installed update.
                for(int attempt=0;attempt<12;attempt++){
                    await Task.Delay(TimeSpan.FromSeconds(5),ct);
                    if(Updated())return "updated";
                }
            }else BrowseSite(DesktopApps.Website(key),guard,"manual");
            return await waitForVendor()&&Updated()?"updated":"manual";
        }
        if(InstallerUrl(key)==null||key=="steam"&&string.IsNullOrWhiteSpace(before.Version))return await NativeOrSite();
        if(!LauncherLocation.Candidate(before)||LauncherWorkflow.CompareVersions(key,before.Version!,before.Version!)!=0)
            return "version";
        if(Running(client))return "busy";
        VerifyLauncherFile(client,product.Publishers,null,()=>CheckApp(guard));
        var folder=Directory.CreateTempSubdirectory("F5-client-");
        var msi=key=="epic";
        var file=Path.Combine(folder.FullName,msi?"EpicInstaller.msi":key+"-setup.exe");
        var canRemove=true;
        try{
            // Retry transport failures only, before any installer has run.
            // A trust, redirect or size rejection must never trigger another source.
            try{
                using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
                budget.CancelAfter(TimeSpan.FromMinutes(4));
                try{await FetchInstaller(key,file,guard,budget.Token);}
                catch(HttpRequestException){
                    CheckApp(guard);
                    File.Delete(file);
                    await Task.Delay(TimeSpan.FromSeconds(2),budget.Token);
                    await FetchInstaller(key,file,guard,budget.Token);
                }
            }catch(HttpRequestException){return await NativeOrSite();}
            catch(OperationCanceledException) when(!ct.IsCancellationRequested&&guard()){return "download";}
            LauncherWorkflow.RequireOrdinaryFile(file);
            using(var pin=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
                VerifyLauncherFile(file,product.Publishers,null,()=>CheckApp(guard));
                if(Running(client))return "busy";
                var latest=Locate(key);
                if(!string.Equals(latest.File,client,StringComparison.OrdinalIgnoreCase)||latest.State.Version!=before.Version)return "unverified";
                VerifyLauncherFile(client,product.Publishers,null,()=>CheckApp(guard));
                if(Running(client))return "busy";
                CheckApp(guard);
                // No silent flags, forced removal, PATH resolution, automatic EULA acceptance or password handling.
                var info=new ProcessStartInfo(msi?Path.Combine(Environment.SystemDirectory,"msiexec.exe"):file){
                    UseShellExecute=true,WorkingDirectory=folder.FullName};
                if(msi){info.ArgumentList.Add("/i");info.ArgumentList.Add(file);}
                using var process=Process.Start(info);
                if(process==null)return "unverified";
                canRemove=false;
                try{await process.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromMinutes(5),ct);}
                catch(TimeoutException){return "unverified";}
                if(process.ExitCode!=0)return "unverified";
            }
            for(int i=0;i<12;i++){
                await Task.Delay(TimeSpan.FromSeconds(3),ct);CheckApp(guard);
                if(!Updated())continue;
                canRemove=true;
                return "updated";
            }
            if(await waitForVendor()&&Updated()){canRemove=true;return "updated";}
            return "unverified";
        }catch(System.ComponentModel.Win32Exception e) when(e.NativeErrorCode==1223){
            return "declined";
        }finally{
            // A detached updater may still need the package. Never recursively delete a vendor directory.
            if(canRemove)try{File.Delete(file);folder.Delete(false);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }

    internal static void AppSelfTest(){
        TLauncherSelfTest();
        LocalGameFiles.SelfTest();
        LocalGameLaunch.SelfTest();
        if(!WaitForAdminWorker(new WorkerStartupFailure(2))||!WaitForAdminWorker(new WorkerStartupFailure(21))||
           new[]{3,22,23,24}.Any(code=>WaitForAdminWorker(new WorkerStartupFailure(code)))||
           WaitForAdminWorker(new System.ComponentModel.Win32Exception(1223))||WaitForAdminWorker(new IOException()))
            throw new Exception("Worker startup must distinguish unavailable elevation from cancelled consent");
        if(OperatingSystem.IsWindows()){
            // Inspect the plan only. A self-test must not create a Worker or prompt for UAC.
            var image=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent",StationFiles.AgentExecutable);
            var request=Guid.NewGuid().ToString("N");
            var worker=HelperStartInfo(request,true,false,image);
            var localWorker=HelperStartInfo(request,false,false,image);
            if(!worker.UseShellExecute||worker.Verb!="runas"||worker.FileName!=image||
               worker.WorkingDirectory!=Path.GetDirectoryName(image)||!worker.ArgumentList.SequenceEqual(["--worker-job",request])||
               localWorker.UseShellExecute||!string.IsNullOrEmpty(localWorker.Verb))
                throw new Exception("Worker elevation must use the installed executable and the Windows runas verb");
            foreach(var invalid in new[]{(request,image+".other"),(request+" --tray",image)}){
                try{HelperStartInfo(invalid.Item1,true,false,invalid.Item2);}
                catch(InvalidOperationException){continue;}
                throw new Exception("Invalid worker activation accepted");
            }
            var waiting=LocalWindow.PublicAutomationProgress("FlaUI Worker запущен без прав администратора (код 21). private");
            var resumed=LocalWindow.PublicAutomationProgress("FlaUI Worker готов. private");
            if(!waiting.Contains("код 21")||!waiting.Contains("не началась")||waiting.Contains("private")||
               !resumed.Contains("готов")||resumed.Contains("код 21")||resumed.Contains("private"))
                throw new Exception("Locked Agent must report the worker elevation requirement without raw progress");
            const string parent=@"D:\Apps";
            if(ClientTarget(parent,@"1.2.3\EA Desktop","EADesktop.exe")!=@"D:\Apps\1.2.3\EA Desktop\EADesktop.exe"||
               ClientTarget(parent,@"D:\Launcher","EpicGamesLauncher.exe")!=@"D:\Launcher\EpicGamesLauncher.exe"||
               new[]{@"\\host\share",@"\\?\C:\Apps",@"..\other",@"C:relative",@"E:\Apps",@"C:\Ads:stream",@"/remote"}.Any(x=>ClientTarget(parent,x,"TLauncher.exe")!=null))
                throw new Exception("Launcher directory target validation");
        }
        foreach(var p in LauncherWorkflow.Products){
            if(!Uri.TryCreate(DesktopApps.Website(p.Key),UriKind.Absolute,out var page)||page.Scheme!="https")throw new Exception("Manufacturer site");
            if(InstallerUrl(p.Key) is {} source){
                if(!Official(p.Key,new(source))||Official(p.Key,new(source.Replace("https://","http://")))||
                   Official(p.Key,new("https://example.com/installer.exe"))||Official(p.Key,new(source.Replace("https://","https://user@"))))
                    throw new Exception("Vendor download trust");
            }
        }
        if(DesktopApps.Allowed(new(Guid.NewGuid().ToString("N"),DesktopApps.Youtube,DateTimeOffset.UtcNow,Origin:"telegram")))throw new Exception("App channel");
    }
}
