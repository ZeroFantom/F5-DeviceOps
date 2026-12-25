using System.Diagnostics;
using F5.Shared;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using R=F5.Shared.LauncherWorkflow.Result;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    // All operations are inside the existing isolated installer worker and its external watchdog.
    // Unknown outcome leaves the claim intact. A detached vendor process is not presumed finished.
    static void CheckLauncherDesktop(){
        if(!DesktopReady())throw new InvalidOperationException("Рабочий стол Windows стал недоступен.");
    }
    static void VerifyLauncherFile(string path,string[] publishers,string? sha,Action pulse){
        LauncherWorkflow.RequireOrdinaryFile(path);
        var script="$ErrorActionPreference='Stop'; $p=$env:F5_CHECK_FILE; if($env:F5_CHECK_SHA -and (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash -cne $env:F5_CHECK_SHA){throw 'Hash mismatch'}; $s=Get-AuthenticodeSignature -LiteralPath $p; if($s.Status -ne 'Valid' -or -not $s.SignerCertificate){throw 'Invalid signature'}; $n=$s.SignerCertificate.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName,$false); if($n -notin ($env:F5_CHECK_NAMES -split ';')){throw 'Wrong signer'}";
        var si=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        foreach(var x in new[]{"-NoProfile","-NonInteractive","-Command",script})si.ArgumentList.Add(x);
        si.Environment["F5_CHECK_FILE"]=path;si.Environment["F5_CHECK_SHA"]=sha??"";si.Environment["F5_CHECK_NAMES"]=string.Join(';',publishers);
        si.Environment["PSModulePath"]=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","Modules");
        using var process=Process.Start(si)??throw new IOException("Signature verifier did not start");
        var deadline=DateTime.UtcNow.AddSeconds(60);
        while(!process.WaitForExit(500)){pulse();if(DateTime.UtcNow>=deadline){process.Kill();throw new TimeoutException("Signature verification timeout");}}
        if(process.ExitCode!=0)throw new InvalidDataException("Проверка подписи издателя или SHA-256 не пройдена.");
    }
    static bool LauncherStopped(LauncherWorkflow.Profile p){
        var names=p.Key switch {
            "steam"=>new[]{"steam","steamwebhelper","steamerrorreporter"},
            "epic"=>new[]{"EpicGamesLauncher","EpicWebHelper"},
            "riot"=>new[]{"RiotClientServices","RiotClientUx","RiotClientUxRender"},
            "battlenet"=>new[]{"Battle.net","Agent"},
            "ea-app"=>new[]{"EADesktop","EALauncher","EABackgroundService"},
            "ubisoft"=>new[]{"UbisoftConnect","upc","UplayWebCore"},
            "gog"=>new[]{"GalaxyClient","GalaxyClientService","GalaxyCommunication"},
            _=>new[]{Path.GetFileNameWithoutExtension(p.ClientPath)}
        };
        foreach(var name in names){var rows=Process.GetProcessesByName(name);try{if(rows.Length!=0)return false;}finally{foreach(var row in rows)row.Dispose();}}
        return true;
    }
    static string? FindWinget(){
        // Do not execute a PATH entry, alias, or a binary supplied by the request.
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps");
        try{
            var paths=Directory.EnumerateDirectories(root,"Microsoft.DesktopAppInstaller_*_8wekyb3d8bbwe").Take(65).ToArray();
            if(paths.Length>64)return null;
            return paths.Select(p=>(Path:Path.Combine(p,"winget.exe"),Version:Version.TryParse(Path.GetFileName(p).Split('_').ElementAtOrDefault(1),out var v)?v:null))
                .Where(x=>x.Version!=null&&File.Exists(x.Path)).OrderByDescending(x=>x.Version).Select(x=>x.Path).FirstOrDefault();
        }catch(UnauthorizedAccessException){return null;}catch(DirectoryNotFoundException){return null;}
    }
    static bool OfficialWingetSource(string exe,Action pulse){
        var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var arg in new[]{"source","list","--name","winget","--disable-interactivity"})info.ArgumentList.Add(arg);
        using var process=Process.Start(info)??throw new IOException("WinGet source check failed");
        var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
        var deadline=DateTime.UtcNow.AddSeconds(20);
        while(!process.WaitForExit(500)){pulse();if(DateTime.UtcNow>=deadline){process.Kill();return false;}}
        if(!Task.WaitAll([stdout,stderr],TimeSpan.FromSeconds(2)))return false;
        var output=stdout.Result;
        return process.ExitCode==0&&output.Length<=16384&&output.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Contains("https://cdn.winget.microsoft.com/cache",StringComparer.OrdinalIgnoreCase);
    }
    static int RunLauncherCommand(string exe,IEnumerable<string> args,Action pulse,TimeSpan limit,Action beforeStep){
        CheckLauncherDesktop();pulse();
        var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=Path.GetDirectoryName(exe)!};
        foreach(var arg in args)info.ArgumentList.Add(arg);
        beforeStep(); // Let an already dispatched vendor command report its actual result.
        using var root=Process.Start(info)??throw new IOException("Launcher operation not started");
        using var consoleLifetime=new CancellationTokenSource();
        var consoleWatch=ServiceConsoleGuard.Watch(root,consoleLifetime.Token);
        try{
        var tracked=new Dictionary<int,DateTime>{{root.Id,root.StartTime.ToUniversalTime()}};
        var deadline=DateTime.UtcNow+limit;DateTime? quiet=null;
        while(DateTime.UtcNow<deadline){
            pulse();CheckLauncherDesktop();
            if(ProcessTree.Update(tracked).Count==0){
                quiet??=DateTime.UtcNow;
                if(root.HasExited&&DateTime.UtcNow-quiet.Value>=TimeSpan.FromSeconds(15))return root.ExitCode;
            }else quiet=null;
            Thread.Sleep(500);
        }
        // Never start another installer after timeout; leave claim for operator review.
        throw new TimeoutException("Завершение процесса не подтверждено.");
        }finally{consoleLifetime.Cancel();consoleWatch.GetAwaiter().GetResult();}
    }
    static R ObserveVersion(LauncherWorkflow.Profile p,string before,bool reinstall=false){
        var after=LauncherWorkflow.VersionOf(p);
        if(string.IsNullOrEmpty(after)||!LauncherStopped(p))return R.Uncertain;
        if(LauncherWorkflow.Increased(p.Key,before,after))return LauncherWorkflow.ConfirmedIncrease(p,before,after)?R.Updated:R.Uncertain;
        if(after==before){
            if(reinstall)return p.TargetClientVersion==after?R.Reinstalled:R.Uncertain;
            return p.TargetClientVersion==after?R.Current:R.CleanNoChange;
        }
        return R.Uncertain;
    }
    static R TryLauncherUi(LauncherWorkflow.Profile p,string before,Action pulse,Action beforeStep){
        if(!p.AllowUi)return R.Unavailable;
        if(!LauncherStopped(p))return R.Uncertain;
        CheckLauncherDesktop();
        beforeStep();
        using var root=Process.Start(new ProcessStartInfo(p.ClientPath){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(p.ClientPath)!})??throw new IOException("Клиент не запущен.");
        var tracked=new Dictionary<int,DateTime>{{root.Id,root.StartTime.ToUniversalTime()}};
        using var automation=new UIA3Automation();
        bool invoked=false;var deadline=DateTime.UtcNow.AddSeconds(30);
        while(DateTime.UtcNow<deadline){
            pulse();CheckLauncherDesktop();
            var living=ProcessTree.Update(tracked);
            if(living.Count==0)break;
            beforeStep();
            var windows=automation.GetDesktop().FindAllChildren(cf=>cf.ByControlType(ControlType.Window))
                .Where(w=>living.Contains(w.Properties.ProcessId.ValueOrDefault)&&!w.IsOffscreen&&w.Name==p.WindowTitle).ToArray();
            if(windows.Length==1){
                var pid=windows[0].Properties.ProcessId.ValueOrDefault;
                var buttons=windows[0].FindAllDescendants(cf=>cf.ByControlType(ControlType.Button)).Where(b=>
                    b.Properties.ProcessId.ValueOrDefault==pid&&!b.IsOffscreen&&b.IsEnabled&&b.Name==p.UpdateButton&&
                    LauncherWorkflow.ClientButton(b.Name)&&b.Patterns.Invoke.IsSupported).ToArray();
                if(buttons.Length==1){
                    var button=buttons[0];var pattern=button.Patterns.Invoke.Pattern;
                    CheckLauncherDesktop();
                    if(!ProcessTree.Update(tracked).Contains(pid)||windows[0].Name!=p.WindowTitle||windows[0].IsOffscreen||
                        button.Name!=p.UpdateButton||button.IsOffscreen||!button.IsEnabled||button.Properties.ProcessId.ValueOrDefault!=pid)return R.Uncertain;
                    pulse();beforeStep();invoked=true;pattern.Invoke();break;
                }
            }
            Thread.Sleep(800);
        }
        if(!invoked){
            // Only close the process that this worker launched; do not terminate an updater or type credentials.
            if(!root.HasExited&&ProcessTree.Update(tracked).Contains(root.Id)){beforeStep();root.CloseMainWindow();}
        }
        var finish=DateTime.UtcNow.AddSeconds(invoked?180:30);DateTime? quiet=null;
        while(DateTime.UtcNow<finish){
            pulse();CheckLauncherDesktop();
            if(ProcessTree.Update(tracked).Count==0&&LauncherStopped(p)){
                quiet??=DateTime.UtcNow;
                if(DateTime.UtcNow-quiet.Value>=TimeSpan.FromSeconds(10)){
                    var outcome=ObserveVersion(p,before);
                    // An invoked action with unchanged version is not proof of failure; never repeat it.
                    return invoked&&outcome==R.CleanNoChange?R.Uncertain:outcome;
                }
            }else quiet=null;
            Thread.Sleep(500);
        }
        return R.Uncertain;
    }
    static bool RunLauncherClient(InstallerRequest request,Action<string> progress,Action pulse,Action beforeStep){
        var product=LauncherWorkflow.FromKind(request.Kind)??throw new InvalidDataException("Launcher kind");
        var (p,digest)=LauncherWorkflow.ReadProfile(Root,product.Key);
        if(digest!=request.ProfileSha256||!p.PackageSha256.Equals(request.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Профиль изменён.");
        CheckLauncherDesktop();
        if(!LauncherStopped(p))throw new InvalidOperationException("Лаунчер или его процессы ещё работают.");
        VerifyLauncherFile(p.ClientPath,product.Publishers,null,pulse);
        var before=LauncherWorkflow.VersionOf(p)??throw new InvalidDataException("Версия клиента не подтверждена.");
        if(request.Expires<DateTimeOffset.UtcNow||before!=request.BeforeVersion)throw new InvalidDataException("Версия клиента изменилась после допуска.");
        if(p.TargetClientVersion is {} target&&target!=before&&LauncherWorkflow.CompareVersions(p.Key,before,target) is not >0)
            throw new InvalidDataException("Целевая версия не подтверждена как более новая. Обслуживание отменено до запуска.");
        var result=LauncherWorkflow.Execute(
            ()=>{
                if(p.TargetClientVersion==before)return Task.FromResult(R.Current);
                if(!p.AllowCli)return Task.FromResult(R.Unavailable);
                var winget=FindWinget();if(winget==null)return Task.FromResult(R.Unavailable);
                VerifyLauncherFile(winget,["Microsoft Corporation"],null,pulse);
                if(!OfficialWingetSource(winget,pulse))return Task.FromResult(R.Unavailable);
                if(LauncherWorkflow.VersionOf(p)!=before||!LauncherStopped(p))return Task.FromResult(R.Uncertain);
                var exit=RunLauncherCommand(winget,["upgrade","--id",product.WingetId!,"--exact","--source","winget","--version",p.TargetVersion!,"--silent","--disable-interactivity"],pulse,TimeSpan.FromMinutes(10),beforeStep);
                var observed=ObserveVersion(p,before);
                if(exit==0)return Task.FromResult(observed==R.Updated||observed==R.Current?observed:R.Uncertain);
                // Only documented pre-install absence / not-applicable results may advance to UI.
                if(unchecked((uint)exit) is 0x8A150010 or 0x8A150014 or 0x8A150017 or 0x8A15002B or 0x8A15004F)
                    return Task.FromResult(observed==R.CleanNoChange?R.Unavailable:observed);
                return Task.FromResult(R.Uncertain);
            },
            _=>{
                if(LauncherWorkflow.VersionOf(p)!=before)return Task.FromResult(R.Uncertain);
                VerifyLauncherFile(p.ClientPath,product.Publishers,null,pulse);
                return Task.FromResult(TryLauncherUi(p,before,pulse,beforeStep));
            },
            ()=>{
                if(!p.AllowReinstall)return Task.FromResult(R.Unavailable);
                if(LauncherWorkflow.VersionOf(p)!=before||!LauncherStopped(p))return Task.FromResult(R.Uncertain);
                var file=LauncherWorkflow.ApprovedPackage(Root,p);
                VerifyLauncherFile(file,product.Publishers,p.PackageSha256.ToUpperInvariant(),pulse);
                bool ok;
                if(p.PackageType=="msi")ok=RunLauncherCommand(Path.Combine(Environment.SystemDirectory,"msiexec.exe"),["/i",file,"/qn","/norestart"],pulse,TimeSpan.FromMinutes(10),beforeStep)==0;
                else {
                    // Local scenario only; no remotely supplied UI selectors, no removal or credential input.
                    var scenario=LoadScenario(request.Kind,request.Sha256,request.Id,out var central);
                    if(scenario==null||central)return Task.FromResult(R.Unavailable);
                    ok=Replay(file,scenario,progress,pulse,beforeStep);
                }
                return Task.FromResult(ok?ObserveVersion(p,before,true):R.Uncertain);
            },text=>{beforeStep();progress(text);}).GetAwaiter().GetResult();
        var after=LauncherWorkflow.VersionOf(p);
        if(result is R.Updated or R.Current or R.Reinstalled)VerifyLauncherFile(p.ClientPath,product.Publishers,null,pulse);
        InstallerProtocol.Write(Path.Combine(Queue,request.Id+".launcher-result.json"),new LauncherWorkflow.ExecutionResult(result.ToString(),before,after));
        progress("Launcher Manager: "+result);
        return result!=R.Uncertain;
    }
}
