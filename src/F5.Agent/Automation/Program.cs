using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using CommandId = F5.Shared.DeviceOpsDefaults.Commands;

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using F5.Shared;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    static bool IsActionProgress(string text){
        if(text is "FlaUI: Драйвер и NVIDIA App" or "FlaUI: Экспресс" or "FlaUI: Прокрутка условий до конца"
            or "FlaUI: Условия комплекта подтверждены в панели" or NvidiaAppWorker.Scrolled or NvidiaAppWorker.Accepted)return true;
        if(text.StartsWith("FlaUI: шаг ",StringComparison.Ordinal)||text is "FlaUI: Распаковка" or "FlaUI: Только графический драйвер" or "FlaUI: Перезагрузить позже"
           or "FlaUI: Снять создание ярлыка NVIDIA App" or "FlaUI: Снять запуск NVIDIA App")return true;
        return new[]{CommandId.UpdateNvidiaApp,CommandId.UpdateNvidiaDriver,CommandId.UpdateGhub}.SelectMany(Steps)
            .Any(s=>text=="FlaUI: "+s.Id||text=="MSAA: "+s.Id);
    }
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Service");
    static string Queue=>Path.Combine(Root,"automation");
    static ProcessStartInfo HelperStartInfo(string id,bool elevate,bool recording,string? caller){
        var exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent",StationFiles.AgentExecutable);
        if(!Guid.TryParseExact(id,"N",out _)||!string.Equals(caller,exe,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Для автоматизации нужен установленный Agent.");
        var start=new ProcessStartInfo(exe){UseShellExecute=elevate,WorkingDirectory=Path.GetDirectoryName(exe)!};
        if(elevate)start.Verb="runas";
        start.ArgumentList.Add(recording?"--record-window":"--worker-job");
        start.ArgumentList.Add(id);
        return start;
    }
    internal static Process StartHelper(string id,bool elevate,bool recording)=>
        Process.Start(HelperStartInfo(id,elevate,recording,Environment.ProcessPath))??throw new IOException("Windows не запустила FlaUI.");
    internal sealed class WorkerStartupFailure(int code):IOException(code switch{
        2=>"FlaUI не подтвердил условия запуска. Проверьте версию агента.",
        21=>"Windows запустила Worker без прав администратора. На свободном ПК выберите «Запустить FlaUI Worker» в Setup Center от имени администратора.",
        22=>"Worker запущен вне интерактивного сеанса Windows.",
        23=>"Worker не получил доступ к активному рабочему столу. Проверьте локальный сеанс и блокировку экрана.",
        24=>"Worker запущен вне папки установленного F5 Agent.",
        3=>"FlaUI не получил задание или не смог занять рабочий стол. Проверьте доступность рабочего стола, другие задания и незавершённые установки.",
        _=>"FlaUI завершился до подтверждения запуска."
    }){
        internal int ExitCode=>code;
    }
    // A child can start with the wrong token even after ShellExecute succeeds.
    // Keep the existing service deadline for a separately started admin Worker.
    // Older workers used 2 for several startup checks. Keep the grace period
    // for compatibility, but only 21 confirms a missing administrator token.
    // A cancelled UAC prompt or a busy Worker must still fail immediately.
    internal static bool WaitForAdminWorker(Exception error)=>error is WorkerStartupFailure {ExitCode:2 or 21};
    internal static void Launch(string id,bool elevate){
        using var child=StartHelper(id,elevate,false);
        // ShellExecute can succeed even when the child immediately rejects the desktop or lock.
        // The local helper has its own short deadline, so only observe the remote startup path.
        if(elevate){
            try{
                if(child.WaitForExit(8_000)&&child.ExitCode!=0)
                    throw new WorkerStartupFailure(child.ExitCode);
            }catch(System.ComponentModel.Win32Exception e) when(e.NativeErrorCode==5){
                // An elevated process may not grant query access. The service still checks ready.json.
            }
        }
    }
    static WorkerDemand? ReadDemand(string id){
        try{
            var demand=InstallerProtocol.Read<WorkerDemand>(Path.Combine(Queue,id+".demand.json"));
            return demand.Matches(id,DateTimeOffset.UtcNow)?demand:null;
        }catch(Exception e) when(e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException){return null;}
    }
    internal static bool CanEmbed(){
        using var identity=WindowsIdentity.GetCurrent();
        using var self=Process.GetCurrentProcess();
        var exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent",StationFiles.AgentExecutable);
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)&&self.SessionId>0&&
               string.Equals(Environment.ProcessPath,exe,StringComparison.OrdinalIgnoreCase)&&DesktopReady();
    }
    static FileStream OpenWorkerLease(){
        Directory.CreateDirectory(Queue);
        var lease=new FileStream(Path.Combine(Queue,"worker.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        try{
            File.Delete(Path.Combine(Queue,"ghub-client-ready.json"));File.Delete(Path.Combine(Queue,"ready.json"));File.Delete(Path.Combine(Queue,"launcher-workflow-ready.json"));
            if(File.Exists(Path.Combine(Queue,"studio.claim")))throw new InvalidOperationException("Есть незавершённая запись. Требуется ручная проверка.");
            return lease;
        }catch{lease.Dispose();throw;}
    }
    [STAThread] internal static int RunMode(string[] args){
        if(args.Length==1&&args[0]=="--self-test")return ScenarioSelfTest();
        using var identity=WindowsIdentity.GetCurrent();
        bool automatic=args is ["--worker-job",_];
        int Error(string message,int code){if(!automatic)EntryPoint.RunWindow(()=>Ui.ErrorWindow(message));return code;}
        if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))return Error("Worker запущен без прав администратора.",automatic?21:2);
        using var current=Process.GetCurrentProcess();
        if(current.SessionId==0)return Error("Нужен интерактивный сеанс Windows.",automatic?22:2);
        if(!DesktopReady())return Error("Нужен разблокированный локальный рабочий стол.",automatic?23:2);
        if(!Path.GetFullPath(AppContext.BaseDirectory).StartsWith(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return Error("Запускайте автоматизацию только из установленного F5 Agent.",automatic?24:2);
        Directory.CreateDirectory(Queue);
        WorkerDemand? demand=null;
        if(args is ["--worker-job",var id]&&Guid.TryParseExact(id,"N",out _)){
            // Local dispatch can reach the desktop before the service receives the job.
            // Vendor metadata can take up to 45 seconds before Service publishes its demand.
            var deadline=Environment.TickCount64+120_000;
            do{
                if(!DesktopReady())return 3;
                demand=ReadDemand(id);
                if(demand!=null)break;
                Thread.Sleep(400);
            }while(Environment.TickCount64<deadline);
            if(demand==null)return 3;
        }
        FileStream singleton;
        try{singleton=OpenWorkerLease();}
        catch(InvalidOperationException e){return Error(e.Message,3);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return Error("Автоматизация или редактор уже работает либо недоступен.",3);}
        using var lifetime=singleton;
        // The isolated, elevated one-job worker has no separate UI. The service
        // forwards its progress and cancellation state to the installed Agent.
        if(demand!=null){
            try{return WorkerLoop(()=>false,_=>{},demand);}
            catch(Exception e) when(e is not OutOfMemoryException){ComponentEventSpool.Add(Root,"worker","worker-review");return 3;}
        }
        if(args.Length==1&&args[0]=="--studio")return EntryPoint.RunWindow(()=>new StudioWindow());
        if(args is ["--record-window",var session]&&Guid.TryParseExact(session,"N",out _))
            return EntryPoint.RunWindow(()=>new RecordingWindow(session));
        if(args.Length!=0)return 2;
        WorkerWindow? window=null;EntryPoint.RunWindow(()=>window=new WorkerWindow());return window?.Result??1;
    }

    static int WorkerLoop(Func<bool> stop,Action<string> display,WorkerDemand? demand){
        var nvidiaReady=Path.Combine(Queue,"nv-client-ready.json");
        var ghubReady=Path.Combine(Queue,"ghub-client-ready.json");
        var ready=Path.Combine(Queue,"ready.json");var launcherReady=Path.Combine(Queue,"launcher-workflow-ready.json");
        ComponentEventSpool.Add(Root,"worker","worker-started");
        var providerError=Path.Combine(Queue,"provider-error.json");
        bool providerReady=false;
        try{while(!stop()){
            if(demand!=null&&ReadDemand(demand.Id)!=demand)return 0;
            if(!DesktopReady()){providerReady=false;File.Delete(ready);File.Delete(launcherReady);File.Delete(ghubReady);display("Рабочий стол недоступен. Ожидание.");Thread.Sleep(1000);continue;}
            if(Directory.EnumerateFiles(Queue,"*.claimed.json").Any()){display("Незавершённая установка. Требуется ручная проверка.");ComponentEventSpool.Add(Root,"worker","worker-review");return 3;}
            if(!providerReady){
                display("Проверка FlaUI и доступа к UI Automation…");
                try{
                    CheckUiaProvider().GetAwaiter().GetResult();
                    File.Delete(providerError);
                    providerReady=true;
                }catch(Exception e) when(e is not OutOfMemoryException){
                    display("FlaUI не смог открыть UI Automation. Установщик не запущен. Проверьте установку Agent и локальный сеанс Windows.");
                    InstallerProtocol.Write(providerError,DateTimeOffset.UtcNow);
                    ComponentEventSpool.Add(Root,"worker","worker-review");
                    return 3;
                }
                // The user may have locked the session or stopped the Worker while the child was starting.
                continue;
            }
            var stamp=DateTimeOffset.UtcNow;
            InstallerProtocol.Write(nvidiaReady,stamp);InstallerProtocol.Write(ghubReady,stamp);InstallerProtocol.Write(launcherReady,stamp);InstallerProtocol.Write(ready,stamp);display("Готов к заданиям сервера");
            foreach(var request in Directory.EnumerateFiles(Queue,"*.request.json")){
                if(stop())break;
                var id=Path.GetFileName(request).Split('.')[0];if(!Guid.TryParseExact(id,"N",out _))continue;
                if(demand!=null&&(id!=demand.Id||ReadDemand(id)!=demand))continue;
                var claim=Path.Combine(Queue,id+".claimed.json");try{File.Move(request,claim);}catch(IOException){continue;}
                File.Delete(ready);File.Delete(launcherReady);File.Delete(ghubReady);File.Delete(nvidiaReady);var status=Path.Combine(Queue,id+".progress.json");
                void Progress(string s){display(s);InstallerProtocol.Write(status,s);}
                ComponentEventSpool.Add(Root,"worker","worker-job-started",id);
                InstallerReply result;bool release=false;
                try{var r=InstallerProtocol.Read<InstallerRequest>(claim);if(!InstallerProtocol.Valid(r)||r.Id!=id||demand!=null&&demand.Kind!=r.Kind||!DesktopReady()||r.Expires<DateTimeOffset.UtcNow||r.Expires>DateTimeOffset.UtcNow.AddMinutes(3))throw new InvalidDataException("Invalid or expired request");
                    if(InstallerCancellation.Requested(Queue,r)){
                        // Only the owner of the atomic claim, before launching any child.
                        if(File.Exists(Path.Combine(Queue,id+".execution.json")))throw new InstallerCancellation.ReviewRequired();
                        result=new(false,InstallerCancellation.BeforeStart);release=true;
                    }else{
                        Progress("FlaUI: запуск изолированного исполнителя и проверка пакета");
                        int stepNo=0;bool usedMsaa=false;
                        void StepProgress(string message){Progress(message);if(message.StartsWith("MSAA: ",StringComparison.Ordinal))usedMsaa=true;if(IsActionProgress(message)&&++stepNo<=40)ComponentEventSpool.Add(Root,"worker","worker-step-"+stepNo,id);}
                        string? nativeCode=null;
                        string? clientResult=null;
                        var outcome=IsolatedInstall(id,StepProgress,InstallerProtocol.GHubClient(r)?code=>nativeCode=code:null,
                            r.ConfirmNvidiaBundle?code=>clientResult=code:null);
                        release=outcome||clientResult==GameReadyClient.NoChange;
                        result=clientResult switch{
                            GameReadyClient.Verified=>new(true,"NVIDIA App · установленный Game Ready подтверждён в разделе «Драйверы»."),
                            GameReadyClient.NoChange=>new(false,"NVIDIA App · обновление не началось. Проверьте окно «Драйверы» и версию клиента."),
                            GameReadyClient.Unverified when outcome=>new(true,"Раздел «Драйверы» в NVIDIA App не подтверждён. Версии проверены отдельно в Windows."),
                            GameReadyClient.Unverified=>new(false,"Новая версия в разделе «Драйверы» не подтверждена. Проверьте установку перед повтором."),
                            _=>nativeCode!=null?new(true,nativeCode):new(outcome,(usedMsaa?"MSAA: ":"FlaUI: ")+(outcome?"окна установщика закрылись, служба проверяет версию.":"не подтверждено завершение. Требуется ручная проверка."))
                        };
                    }
                }catch(InstallerCancellation.ReviewRequired e){result=new(false,e.Message);}
                catch(UiaSupport.UnsupportedOperation e){result=new(false,e.Message);}
                catch(InstallerWorkerFailure e){result=new(false,e.Message);}
                catch(Exception e){result=new(false,"FlaUI: требуется ручная проверка ("+e.GetType().Name+").");}
                InstallerProtocol.Write(Path.Combine(Queue,id+".reply.json"),result);
                if(result.Detail!=InstallerCancellation.BeforeStart)ComponentEventSpool.Add(Root,"worker",release?"worker-job-completed":"worker-review",id);
                // On an uncertain failure leave the claim: prevent overlapping installers.
                if(release)File.Delete(claim);else {display(result.Detail);return 3;}
                if(demand!=null)return 0;
                break;
            }
            Thread.Sleep(1000);
        }return 0;}finally{File.Delete(ready);File.Delete(launcherReady);File.Delete(ghubReady);File.Delete(nvidiaReady);ComponentEventSpool.Add(Root,"worker","worker-stopped");}
    }
    internal static bool DesktopReady(){using var self=Process.GetCurrentProcess();if((uint)self.SessionId!=WTSGetActiveConsoleSessionId())return false;var desktop=OpenInputDesktop(0,false,1);if(desktop==IntPtr.Zero)return false;try{var b=new byte[256];return GetUserObjectInformation(desktop,2,b,b.Length,out _)&&System.Text.Encoding.Unicode.GetString(b).TrimEnd('\0').Equals("Default",StringComparison.OrdinalIgnoreCase);}finally{CloseDesktop(desktop);}}
    [DllImport("kernel32.dll")]static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("user32.dll")]static extern IntPtr OpenInputDesktop(uint flags,bool inherit,uint access);
    [DllImport("user32.dll")]static extern bool CloseDesktop(IntPtr h);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool GetUserObjectInformation(IntPtr h,int index,byte[] buffer,int length,out int needed);
    static void Verify(string file,InstallerRequest r){
        if(LauncherWorkflow.FromKind(r.Kind) is {} launcher){VerifyLauncherFile(file,launcher.Publishers,r.Sha256,()=>{});return;}
        LauncherWorkflow.RequireOrdinaryFile(file);
        var script="$ErrorActionPreference='Stop'; $p=$env:F5_PACKAGE; if((Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash -cne $env:F5_SHA){throw 'Hash mismatch'}; $s=Get-AuthenticodeSignature -LiteralPath $p; if($s.Status -ne 'Valid' -or -not $s.SignerCertificate){throw 'Invalid signature'}; $n=$s.SignerCertificate.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName,$false); if($env:F5_VENDOR -eq 'logitech'){if($n -notin @('Logitech Inc','Logitech Inc.','Logitech, Inc.','Logitech Europe S.A.')){throw 'Wrong signer'}}elseif($env:F5_VENDOR -eq 'valve'){if($n -notin @('Valve Corp.','Valve Corp','Valve Corporation')){throw 'Wrong signer'}}elseif($n -ne 'NVIDIA Corporation'){throw 'Wrong signer'}";
        var si=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){UseShellExecute=false,CreateNoWindow=true};foreach(var a in new[]{"-NoProfile","-NonInteractive","-Command",script})si.ArgumentList.Add(a);si.Environment["F5_PACKAGE"]=file;si.Environment["F5_SHA"]=r.Sha256.ToUpperInvariant();si.Environment["F5_VENDOR"]=r.Kind==CommandId.UpdateGhub?"logitech":r.Kind==CommandId.UpdateSteam?"valve":"nvidia";
        si.Environment["PSModulePath"]=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","Modules");
        using var p=Process.Start(si)??throw new IOException("Signature verifier failed");if(!p.WaitForExit(60000)){p.Kill();throw new TimeoutException("Signature verification timeout");}if(p.ExitCode!=0)throw new InvalidDataException("Signature or SHA-256 check failed");
    }
    // Filter in UIA before reading window properties. An unrelated provider cannot supply an installer selector.
    static AutomationElement[] InstallerWindows(UIA3Automation automation,HashSet<int> living,string kind,bool builtIn=false){
        if(living.Count==0)return [];
        var desktop=automation.GetDesktop();
        return living.Chunk(32).SelectMany(ids=>desktop.FindAllChildren(cf=>
            cf.ByControlType(ControlType.Window).And(ids.Select(pid=>(FlaUI.Core.Conditions.ConditionBase)cf.ByProcessId(pid))
                .Aggregate((left,right)=>left.Or(right)))))
            .Where(w=>living.Contains(w.Properties.ProcessId.ValueOrDefault)&&w.Properties.Name.TryGetValue(out var name)&&
                (AllowedTitle(kind,name)||builtIn&&NvidiaExtraction.PackageTitle(kind,name))).ToArray();
    }
    static bool ManualDecision(AutomationElement[] windows,HashSet<int> living){
        foreach(var window in windows){
            var controls=window.FindAllDescendants(cf=>cf.ByControlType(ControlType.Button)
                .Or(cf.ByControlType(ControlType.CheckBox)).Or(cf.ByControlType(ControlType.RadioButton)));
            if(controls.Any(e=>living.Contains(e.Properties.ProcessId.ValueOrDefault)&&
                InstallerConsent.Required(e.Properties.Name.ValueOrDefault,UiaSupport.OptionalId(e))&&
                (!e.Properties.IsOffscreen.TryGetValue(out var offscreen)||!offscreen)))return true;
        }
        return false;
    }
    const string ConsentMessage="FlaUI: ожидание решения по лицензии. Ознакомьтесь с условиями в окне установщика на ПК.";
    static bool RunInstaller(string file,string kind,Action<string> progress,Action pulse,Action beforeStep,string digest,bool bundle,bool appTerms){
        pulse();
        using var automation=new UIA3Automation();
        _=automation.GetDesktop();
        if(!DesktopReady())throw new InvalidOperationException("Сеанс Windows заблокирован.");
        beforeStep();
        bool prepared=NvidiaAppPayload.Prepared(kind,digest,file);
        bool alreadyInstalled=prepared&&NvidiaAppPayload.MatchesClient();
        using var root=Process.Start(new ProcessStartInfo(file){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(file)!})??throw new IOException("Installer failed to launch");
        var startedUtc=root.StartTime.ToUniversalTime();
        var tracked=new Dictionary<int,DateTime>{{root.Id,startedUtc}};
        NvidiaAppWorker? app=kind==CommandId.UpdateNvidiaApp?new(prepared&&appTerms?file:null):null;
        GHubInstaller? ghub=kind==CommandId.UpdateGhub?new():null;
        var driverSession=new GameReadyWizard.Session();
        var verifiedSetup=new Dictionary<int,DateTime>();
        bool VerifiedSetup(int pid){
            if(!tracked.TryGetValue(pid,out var start))return false;
            if(verifiedSetup.TryGetValue(pid,out var known)&&known==start)return true;
            using var process=Process.GetProcessById(pid);
            var path=process.MainModule?.FileName;
            if(process.StartTime.ToUniversalTime()!=start||!NativeAppPath(path,Path.GetPathRoot(Environment.SystemDirectory)!))return false;
            VerifyLauncherFile(path!,["NVIDIA Corporation"],null,pulse);
            if(process.HasExited||!ProcessTree.Update(tracked).Contains(pid))return false;
            verifiedSetup[pid]=start;
            return true;
        }
        void VerifiedDriver(int pid){
            if(!tracked.TryGetValue(pid,out var started))throw new InvalidDataException();
            if(pid==root.Id||verifiedSetup.TryGetValue(pid,out var checkedAt)&&started==checkedAt)return;
            using var process=Process.GetProcessById(pid);
            var path=process.MainModule?.FileName;
            if(process.StartTime.ToUniversalTime()!=started||path==null||
               !Path.GetFileName(path).Equals("setup.exe",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
            VerifyLauncherFile(path,["NVIDIA Corporation"],null,pulse);
            if(process.HasExited||!ProcessTree.Update(tracked).Contains(pid))throw new InvalidDataException();
            verifiedSetup[pid]=started;
        }
        bool manual=false;string? extractionHint=null,driverStatus=null;var done=new HashSet<string>();var until=DateTime.UtcNow.AddMinutes(35);var lastAlive=DateTime.UtcNow;var lastReport=DateTime.MinValue;
        while(DateTime.UtcNow<until){
            pulse();
            if(!DesktopReady())throw new InvalidOperationException("Рабочий стол заблокирован во время установки; автоматизация остановлена");
            var living=ProcessTree.Update(tracked);if(living.Count>0)lastAlive=DateTime.UtcNow;
            if(living.Count==0&&DateTime.UtcNow-lastAlive>TimeSpan.FromSeconds(20)){
                if(!root.HasExited)return false;
                if(ghub?.Detected==true)return ghub.CanVerify(root.ExitCode);
                if(app!=null){
                    if(app.PackageFailure is {} failure)throw new NvidiaAppWorker.Review(failure);
                    if(root.ExitCode==3010)throw new NvidiaAppWorker.Review(NvidiaAppWorker.RebootCode);
                    if(root.ExitCode!=0)return false;
                    if(NvidiaAppWorker.Completed(done))return true;
                    if(!prepared||!NvidiaAppPayload.VerifiedChange(alreadyInstalled,pulse))return false;
                    progress("NVIDIA App · мастер завершился без итогового окна. Файл 11.0.9.603 и подпись проверены, сверяем версию в Windows.");
                    return true;
                }
                return (root.ExitCode is 0 or 3010)&&(kind==CommandId.UpdateNvidiaDriver?GameReadyWizard.Completed(done):done.Contains("Обновление"));
            }
            if(living.Count>0)beforeStep();
            if(ghub?.TryObserve(automation,living,tracked,progress,pulse)==true){
                Thread.Sleep(600);
                continue;
            }
            if(app!=null){
                var count=done.Count;
                app.Tick(automation,living,tracked,root.Id,VerifiedSetup,done,progress,()=>{pulse();beforeStep();});
                if(done.Count!=count)Thread.Sleep(2000);
                else if(DateTime.UtcNow-startedUtc<TimeSpan.FromSeconds(30)){
                    for(int sample=0;sample<8;sample++){Thread.Sleep(100);ProcessTree.Update(tracked);}
                }else Thread.Sleep(800);
                continue;
            }
            if(kind==CommandId.UpdateNvidiaDriver)GameReadyWizard.CheckPackage(automation,living);
            if(kind==CommandId.UpdateNvidiaDriver&&!done.Contains("Распаковка")&&!done.Contains("Далее")){
                var result=NvidiaExtraction.ConfirmNative(automation,living,tracked,root.Id,file,startedUtc,
                    ()=>{pulse();beforeStep();},out var hint);
                if(result==NvidiaExtraction.Result.Invoked){
                    done.Add("Распаковка");progress("FlaUI: Распаковка");Thread.Sleep(2000);continue;
                }
                if(result!=NvidiaExtraction.Result.Absent){
                    if(result==NvidiaExtraction.Result.Consent)hint=ConsentMessage;
                    if(extractionHint!=hint||DateTime.UtcNow-lastReport>TimeSpan.FromSeconds(15)){
                        progress(hint);lastReport=DateTime.UtcNow;extractionHint=hint;
                    }
                    Thread.Sleep(900);continue;
                }
            }
            var windows=InstallerWindows(automation,living,kind,builtIn:true);
            if(kind==CommandId.UpdateNvidiaDriver&&windows is [var driverWindow]&&
                NvidiaDriver.Contains(driverWindow.Properties.Name.ValueOrDefault,StringComparer.OrdinalIgnoreCase)&&
                !driverWindow.FindAllDescendants(cf=>cf.ByControlType(ControlType.Button)).Any(b=>
                    b.Properties.IsOffscreen.TryGetValue(out var off)&&!off&&b.Properties.Name.ValueOrDefault?.Trim() is "OK" or "ОК")){
                var count=done.Count;
                var status=GameReadyWizard.Advance(automation,driverWindow,tracked,done,driverSession,()=>{pulse();beforeStep();},VerifiedDriver,digest,bundle);
                if(driverStatus!=status){progress(status);driverStatus=status;}
                Thread.Sleep(done.Count!=count?1700:750);
                continue;
            }
            if(ManualDecision(windows,living)){
                if(!manual)progress(ConsentMessage);
                manual=true;
                Thread.Sleep(900);
                continue;
            }
            if(manual){manual=false;lastReport=DateTime.MinValue;}
            if(kind==CommandId.UpdateNvidiaDriver&&!done.Contains("Распаковка")&&!done.Contains("Далее")){
                // A plain “OK” is not an installer step. It is allowed only on the recognized path prompt.
                var extraction=NvidiaExtraction.Confirm(automation,windows,living,tracked,startedUtc,()=>{pulse();beforeStep();});
                if(extraction==NvidiaExtraction.Result.Invoked){
                    done.Add("Распаковка");progress("FlaUI: Распаковка");Thread.Sleep(2000);continue;
                }
                if(extraction!=NvidiaExtraction.Result.Absent){
                    var hint=extraction==NvidiaExtraction.Result.Consent?ConsentMessage:
                        "FlaUI: ожидание проверки окна распаковки NVIDIA на ПК. Не удалось подтвердить диалог или безопасный путь.";
                    if(extractionHint!=hint||DateTime.UtcNow-lastReport>TimeSpan.FromSeconds(15)){
                        progress(hint);lastReport=DateTime.UtcNow;extractionHint=hint;
                    }
                    Thread.Sleep(900);continue;
                }
                extractionHint=null;
            }
            if(kind==CommandId.UpdateNvidiaDriver){
                if(DateTime.UtcNow-lastReport>TimeSpan.FromSeconds(15)){
                    progress("Game Ready · проверка окна распаковки и состава установщика");
                    lastReport=DateTime.UtcNow;
                }
                for(int i=0;i<6;i++){Thread.Sleep(125);ProcessTree.Update(tracked);}
                continue;
            }
            if(DateTime.UtcNow-lastReport>TimeSpan.FromSeconds(15)){
                progress(InstallerProgress(living.Count,windows.Length,done));lastReport=DateTime.UtcNow;
                // Log only controls inside known installer windows, never text inputs or the desktop.
                // Button discovery stays local; structured step events are sent by the service.
            }
            foreach(var step in Steps(kind)){
                if(done.Contains(step.Id)||step.Requires!=null&&!done.Contains(step.Requires))continue;
                var buttons=windows.Where(w=>step.Titles.Contains(w.Name,StringComparer.OrdinalIgnoreCase))
                    .SelectMany(w=>w.FindAllDescendants(cf=>cf.ByControlType(ControlType.Button))
                        .Where(b=>b.Properties.ProcessId.ValueOrDefault==w.Properties.ProcessId.ValueOrDefault))
                    .Where(b=>living.Contains(b.Properties.ProcessId.ValueOrDefault)&&b.Properties.IsEnabled.ValueOrDefault&&
                        b.Properties.IsOffscreen.TryGetValue(out var off)&&!off&&
                        step.Names.Contains(b.Properties.Name.ValueOrDefault?.Trim(),StringComparer.OrdinalIgnoreCase)).ToArray();
                if(buttons.Length!=1)continue;
                if(!DesktopReady())continue;
                if(!buttons[0].Patterns.Invoke.IsSupported)throw new UiaSupport.UnsupportedOperation(); // never click by global coordinates
                var pattern=buttons[0].Patterns.Invoke.Pattern;
                if(!DesktopReady()||!ProcessTree.Update(tracked).Contains(buttons[0].Properties.ProcessId.ValueOrDefault))throw new InvalidOperationException("Installer control changed");
                var button=buttons[0];
                if(!button.Properties.IsEnabled.ValueOrDefault||!button.Properties.IsOffscreen.TryGetValue(out var offscreen)||offscreen||
                    InstallerConsent.Required(button.Name,UiaSupport.OptionalId(button))||ManualDecision(windows,living)||
                    !step.Names.Contains(button.Name.Trim(),StringComparer.OrdinalIgnoreCase))continue;
                pulse();beforeStep();pattern.Invoke();done.Add(step.Id);progress("FlaUI: "+step.Id);Thread.Sleep(2000);break;
            }
            Thread.Sleep(800);
        }
        if(app?.AwaitingDecision==true)throw new NvidiaAppWorker.Review(NvidiaAppWorker.DecisionCode);
        if(app?.PackageFailure is {} packageError)throw new NvidiaAppWorker.Review(packageError);
        return false;
    }
    record Step(string Id,string[] Titles,string[] Names,string? Requires=null);
    static readonly string[] NvidiaDriver=["NVIDIA Installer","Программа установки NVIDIA"];
    static readonly string[] NvidiaApp=["NVIDIA App","NVIDIA app Installer","NVIDIA Installer","Программа установки NVIDIA"];
    static bool NativeAppTitle(string kind,string title)=>kind==CommandId.UpdateNvidiaApp&&title=="NVIDIA";
    static bool NativeAppPath(string? path,string root)=>string.Equals(path,Path.Combine(root,"NVIDIA","NVAPP2","setup.exe"),StringComparison.OrdinalIgnoreCase);
    static string InstallerProgress(int living,int windows,HashSet<string> done){
        if(living==0)return "FlaUI · проверка завершения процессов установщика";
        if(windows==0)return "FlaUI · процесс запущен, ожидаем подтверждённое окно установщика";
        return done.Count==0?"FlaUI · окно найдено, ожидаем доступное действие":"FlaUI · выполнено: "+string.Join(", ",done);
    }
    static readonly string[] GHub=["Logitech G HUB","Logitech G HUB Installer","G HUB","G HUB Installer"];
    static bool AllowedTitle(string kind,string title)=>CentralAssets.AllowedTitle(kind,title);
    static Step[] Steps(string kind)=>kind switch{
        CommandId.UpdateNvidiaDriver=>[new("Далее",NvidiaDriver,["ДАЛЕЕ","NEXT"]),new("Закрыть",NvidiaDriver,["ЗАКРЫТЬ","CLOSE"],"Далее")],
        CommandId.UpdateNvidiaApp=>[new("Обновить версию",NvidiaApp,["UPGRADE","ОБНОВИТЬ ВЕРСИЮ"]),
            new("Установка",NvidiaApp,["INSTALL","УСТАНОВИТЬ"]),new("Готово",NvidiaApp,["DONE","ГОТОВО","CLOSE","ЗАКРЫТЬ"],"Установка")],
        _=>[new("Обновление",GHub,["UPDATE","ОБНОВИТЬ","INSTALL","УСТАНОВИТЬ"]),new("Готово",GHub,["DONE","ГОТОВО","CLOSE","ЗАКРЫТЬ"],"Обновление")]
    };
}
