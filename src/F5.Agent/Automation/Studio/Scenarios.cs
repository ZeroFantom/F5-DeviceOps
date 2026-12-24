using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using Avalonia.Controls;
using System.Diagnostics;
using System.Security.Cryptography;
using F5.Shared;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    static string ScenarioDir => Path.Combine(Root,"scenarios");
    static string ScenarioPath(string kind,string sha) => Path.Combine(ScenarioDir,kind+"-"+sha.ToUpperInvariant()+".json");
    static bool ValidKind(string kind) => CentralAssets.KindValid(kind);
    static bool SafeText(string? s,int max,bool empty=false) => s!=null && s.Length<=max && (empty||!string.IsNullOrWhiteSpace(s)) && !s.Any(char.IsControl);
    static bool Forbidden(string s) => new[]{"restart","reboot","перезагруз","uninstall","удалить","remove","clean install","чистая установка","reset","сброс"}.Any(x=>s.Contains(x,StringComparison.OrdinalIgnoreCase));
    static void ValidateScenario(RecordedScenario s)=>CentralAssets.ValidateScenario(s);
    static RecordedScenario? LoadScenario(string kind,string sha,string jobId,out bool fromCentral){
        fromCentral=false;var path=ScenarioPath(kind,sha);
        if(!File.Exists(path)){
            if(!File.Exists(Path.Combine(Root,"allow-central-scenarios")))return null;
            path=Path.Combine(Root,"packages",jobId,"central-scenario.json");if(!File.Exists(path))return null;fromCentral=true;
        }
        if(new FileInfo(path).Length>65536)throw new InvalidDataException("Scenario too large");
        var s=InstallerProtocol.Read<RecordedScenario>(path);ValidateScenario(s);
        if(s.Kind!=kind||!s.Sha256.Equals(sha,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Scenario package mismatch");return s;
    }
    static RecordedScenario ReadExternal(string path){if(new FileInfo(path).Length>65536)throw new InvalidDataException("Scenario too large");var s=InstallerProtocol.Read<RecordedScenario>(path);ValidateScenario(s);return s;}
    static int ScenarioSelfTest(){
        LocalAdmin.SelfTest();
        InstallerConsent.SelfTest();
        NvidiaExtraction.SelfTest();
        foreach(var kind in new[]{CommandId.UpdateGhub,CommandId.UpdateNvidiaApp,CommandId.UpdateNvidiaDriver}){
            var steps=Steps(kind);
            if(!MaintenanceJobs.NeedsAutomation(kind)||steps.Length<2||steps.Any(step=>step.Names.Length==0||step.Names.Any(name=>InstallerConsent.Required(name,null))||
                step.Titles.Any(title=>!AllowedTitle(kind,title))||step.Requires!=null&&!steps.TakeWhile(x=>x!=step).Any(x=>x.Id==step.Requires)))
                throw new InvalidOperationException("Vendor installer step mismatch");
        }
        if(MaintenanceJobs.NeedsAutomation(CommandId.UpdateNvidiaCheck))throw new InvalidOperationException("Driver scan must remain read-only");
        var valid=new RecordedScenario(1,CommandId.UpdateGhub,new string('A',64),[new("G HUB Installer","Install","install")]);
        ValidateScenario(valid);
        void Reject(RecordedScenario s){try{ValidateScenario(s);}catch(InvalidDataException){return;}throw new Exception("Invalid scenario accepted");}
        Reject(valid with {Schema=2});Reject(valid with {Kind="cmd"});Reject(valid with {Sha256="bad"});Reject(valid with {Steps=[]});
        Reject(valid with {Steps=[new("Other window","Install","")]});Reject(valid with {Steps=[new("G HUB Installer","Restart now","")]});
        Reject(valid with {Steps=[new("G HUB Installer","Install","a\nb")]});
        ValidateScenario(new(1,CommandId.UpdateSteam,new string('B',64),[new("Steam Setup","Next","")]));
        Reject(new(1,CommandId.UpdateSteam,new string('B',64),[new("Other window","Next","")]));
        if(!CentralAssets.AllowedUrl(CommandId.UpdateSteam,new Uri("https://cdn.fastly.steamstatic.com/client/installer/SteamSetup.exe"))||CentralAssets.AllowedUrl(CommandId.UpdateSteam,new Uri("https://example.com/SteamSetup.exe")))throw new Exception("Steam package URL validation failed");
        Console.WriteLine("PASS: scenario schema, allowlisted vendor/window, SHA-256, button restrictions");return 0;
    }
    static List<(RecordedStep Selector,AutomationElement Button)> Buttons(UIA3Automation automation,HashSet<int> living,string kind){
        var result=new List<(RecordedStep,AutomationElement)>();
        foreach(var w in InstallerWindows(automation,living,kind)){
            foreach(var b in w.FindAllDescendants(cf=>cf.ByControlType(ControlType.Button))){
                if(!living.Contains(b.Properties.ProcessId.ValueOrDefault)||!b.IsEnabled||b.IsOffscreen||!b.Patterns.Invoke.IsSupported)continue;
                var selector=new RecordedStep(w.Name,b.Name??"",UiaSupport.OptionalId(b));if(!SafeText(selector.Name,160)||!SafeText(selector.AutomationId,256,true)||Forbidden(selector.Name)||Forbidden(selector.AutomationId)||InstallerConsent.Required(selector.Name,selector.AutomationId))continue;
                result.Add((selector,b));
            }
        }return result;
    }
    static (RecordedStep Selector,AutomationElement Button)[] Match(List<(RecordedStep Selector,AutomationElement Button)> candidates,RecordedStep x)=>candidates.Where(b=>b.Selector.Window.Equals(x.Window,StringComparison.OrdinalIgnoreCase)&&b.Selector.Name.Equals(x.Name,StringComparison.OrdinalIgnoreCase)&&(x.AutomationId.Length==0||b.Selector.AutomationId==x.AutomationId)).ToArray();
    static async Task<RecordedScenario?> Record(Avalonia.Controls.Window owner,string kind,string source,Func<bool> available){
        if(!available()||!DesktopReady()||Directory.EnumerateFiles(Queue,"*.request.json").Any()||Directory.EnumerateFiles(Queue,"*.claimed.json").Any()||File.Exists(Path.Combine(Queue,"studio.claim")))throw new InvalidOperationException("Finish existing maintenance and resolve claims first.");
        if(!Path.GetExtension(source).Equals(".exe",StringComparison.OrdinalIgnoreCase)||new FileInfo(source).Length is <=0 or >2147483648L)throw new InvalidDataException("Invalid installer file");
        var id=Guid.NewGuid().ToString("N");var dir=Path.Combine(Root,"packages",id);var file=Path.Combine(dir,"installer.exe");
        // A package can be large. Keep Agent heartbeats and the cancel control responsive.
        var sha=await Task.Run(()=>{
            Directory.CreateDirectory(dir);File.Copy(source,file);
            using var input=File.OpenRead(file);
            var digest=Convert.ToHexString(SHA256.HashData(input));
            Verify(file,new InstallerRequest(id,kind,digest,DateTimeOffset.UtcNow.AddMinutes(2)));
            return digest;
        });
        if(!available()||!await Ui.Confirm(owner,"Запустить подписанный установщик на свободном административном ПК? Установка будет реальной.")){Directory.Delete(dir,true);return null;}
        var claim=Path.Combine(Queue,"studio.claim");var studioClaim=new StudioClaim(id,kind,sha);
        using(var gate=new FileStream(Path.Combine(Root,StationFiles.OperationLock),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
            if(!available()||!DesktopReady()||Directory.EnumerateFiles(Queue,"*.request.json").Any()||Directory.EnumerateFiles(Queue,"*.claimed.json").Any()||File.Exists(claim))throw new InvalidOperationException("Есть активная операция. Повторите позже.");
            ClaimStudio(claim,studioClaim);
        }
        ComponentEventSpool.Add(Root,"worker","studio-started");
        using var root=Process.Start(new ProcessStartInfo(file){UseShellExecute=false,WorkingDirectory=dir})??throw new IOException("Installer failed to launch");
        var tracked=new Dictionary<int,DateTime>{{root.Id,root.StartTime.ToUniversalTime()}};var steps=new List<RecordedStep>();var until=DateTime.UtcNow.AddMinutes(35);var lastAlive=DateTime.UtcNow;
        while(DateTime.UtcNow<until){
            if(!available()||!DesktopReady())throw new InvalidOperationException("Desktop locked. Manual review required.");var living=ProcessTree.Update(tracked);if(living.Count>0)lastAlive=DateTime.UtcNow;
            if(living.Count==0&&DateTime.UtcNow-lastAlive>TimeSpan.FromSeconds(20)){
                if(!root.HasExited||root.ExitCode is not (0 or 3010)||steps.Count==0)throw new InvalidOperationException("Installer completion not confirmed; review manually.");
                File.Delete(claim);ComponentEventSpool.Add(Root,"worker","studio-completed");return new(1,kind,sha,steps.ToArray());
            }
            var scanned=await StudioExchange(StudioCall("scan",studioClaim,tracked),StudioCallBudget);
            if(scanned.Outcome!="scanned")throw new IOException("Studio: исследование не подтверждено");
            var candidates=scanned.Candidates;
            var n=await ChooseButton(owner,candidates,steps.Count,()=>{
                if(!available()||!DesktopReady()||DateTime.UtcNow>=until)return -1;
                living=ProcessTree.Update(tracked);if(living.Count>0)lastAlive=DateTime.UtcNow;
                return living.Count==0&&DateTime.UtcNow-lastAlive>TimeSpan.FromSeconds(20)?0:1;
            });
            if(n<0){ComponentEventSpool.Add(Root,"worker","worker-review");throw new InvalidOperationException("Запись прервана. Проверьте установщик вручную.");}
            if(n==0||n>candidates.Length)continue;
            if(steps.Count>=40)throw new InvalidOperationException("Step limit reached");var x=candidates[n-1];
            if(!available()||!DesktopReady()||DateTime.UtcNow>=until)throw new InvalidOperationException("Desktop locked or deadline expired");
            var invoked=await StudioExchange(StudioCall("invoke",studioClaim,tracked,x),StudioCallBudget);
            if(!available())throw new InvalidOperationException("Запись прервана. Проверьте установщик вручную.");
            if(invoked.Outcome=="missing"){await Ui.Notice(owner,"Кнопка больше не доступна однозначно. Обновите список.");continue;}
            if(invoked.Outcome!="invoked")throw new IOException("Studio: действие не подтверждено");
            steps.Add(x);ComponentEventSpool.Add(Root,"worker","worker-step-"+steps.Count);await Task.Delay(750);
        }throw new TimeoutException("Recording timed out; review manually.");
    }
    static bool Replay(string file,RecordedScenario scenario,Action<string> progress,Action pulse,Action beforeStep){
        pulse();
        using var automation=new UIA3Automation();
        _=automation.GetDesktop();
        if(!DesktopReady())throw new InvalidOperationException("Сеанс Windows заблокирован.");
        beforeStep();
        using var root=Process.Start(new ProcessStartInfo(file){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(file)!})??throw new IOException("Installer failed to launch");
        var tracked=new Dictionary<int,DateTime>{{root.Id,root.StartTime.ToUniversalTime()}};var until=DateTime.UtcNow.AddMinutes(35);var lastAlive=DateTime.UtcNow;var lastStep=DateTime.UtcNow;int i=0;
        bool manual=false;
        var steps=scenario.Steps.Where(s=>!InstallerConsent.Required(s.Name,s.AutomationId)).ToArray();
        while(DateTime.UtcNow<until){pulse();if(!DesktopReady())throw new InvalidOperationException("Desktop locked");var living=ProcessTree.Update(tracked);if(living.Count>0)lastAlive=DateTime.UtcNow;
            if(living.Count==0&&DateTime.UtcNow-lastAlive>TimeSpan.FromSeconds(20))return steps.Length>0&&i==steps.Length&&root.HasExited&&(root.ExitCode is 0 or 3010);
            if(i<steps.Length&&living.Count>0)beforeStep();
            if(ManualDecision(InstallerWindows(automation,living,scenario.Kind),living)){
                if(!manual)progress(ConsentMessage);
                manual=true;
                Thread.Sleep(900);
                continue;
            }
            if(manual){manual=false;lastStep=DateTime.UtcNow;progress("FlaUI: проверка следующего шага");}
            if(i<steps.Length){
                if(DateTime.UtcNow-lastStep>TimeSpan.FromMinutes(8))throw new TimeoutException("Recorded step did not appear: "+(i+1));
                var match=Match(Buttons(automation,living,scenario.Kind),steps[i]);
                if(match.Length==1&&DesktopReady()){
                    var button=match[0].Button;
                    var pattern=button.Patterns.Invoke.Pattern;
                    if(!DesktopReady()||!ProcessTree.Update(tracked).Contains(button.Properties.ProcessId.ValueOrDefault)||
                        !button.IsEnabled||button.IsOffscreen||!string.Equals(button.Name,steps[i].Name,StringComparison.OrdinalIgnoreCase)||
                        InstallerConsent.Required(button.Name,UiaSupport.OptionalId(button)))
                        throw new InvalidOperationException("Installer control changed");
                    pulse();beforeStep();pattern.Invoke();i++;lastStep=DateTime.UtcNow;progress($"FlaUI: шаг {i}/{steps.Length}");Thread.Sleep(2000);
                }
            }
            Thread.Sleep(500);
        }return false;
    }
}
