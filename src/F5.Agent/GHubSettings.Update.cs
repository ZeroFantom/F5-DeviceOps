using F5.Shared;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Conditions;
using FlaUI.UIA3;

namespace F5.AgentInternal;

internal static partial class GHubSettings
{
    enum UpdateStep { Wait, Settings, Updates, Download, Install, Current, Ambiguous }
    static readonly string[] UpdatePages=["Обновления","Обновления G HUB","Обновления приложения","Обновления ПО",
        "Updates","Application updates","G HUB updates","Software updates"];
    static readonly string[] SoftwareLabels=["Текущая версия программного обеспечения","Текущая версия ПО","Версия G HUB",
        "Current software version","Current G HUB version","G HUB version"];
    static readonly string[] Downloads=["Загрузить обновление","Скачать обновление","Загрузить обновления","Download update","Download updates","Download the update"];
    static readonly string[] Installs=["Установить обновление","Установить обновления","Install update","Install updates","Install the update"];
    static readonly string[] UpToDate=["Установлена последняя версия G HUB","Вы используете последнюю версию G HUB",
        "G HUB is up to date","G HUB is up to date.","You have the latest version of G HUB"];

    static bool SoftwareVersion(string? label)
    {
        if(label is not {Length:>0 and <=96})return false;
        foreach(var prefix in SoftwareLabels){
            if(!label.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))continue;
            var suffix=label[prefix.Length..];
            if(suffix.Length==0)return true;
            if(!char.IsWhiteSpace(suffix[0])&&suffix[0]!=':')return false;
            var version=suffix.TrimStart(' ',':','\n','\r','\t');
            return version.Length==0||Version.TryParse(version,out _);
        }
        return false;
    }

    static UpdateStep UpdateControl(ControlType type,string? label,bool toggle)
    {
        if(type==ControlType.Text)return Named(label,UpToDate)?UpdateStep.Current:UpdateStep.Wait;
        if(toggle||type is not (ControlType.TabItem or ControlType.ListItem or ControlType.Button))return UpdateStep.Wait;
        if(Named(label,Settings)||Named(label,Gear))return UpdateStep.Settings;
        if(Named(label,UpdatePages))return UpdateStep.Updates;
        if(type==ControlType.Button&&Named(label,Downloads))return UpdateStep.Download;
        if(type==ControlType.Button&&Named(label,Installs))return UpdateStep.Install;
        return UpdateStep.Wait;
    }

    // One navigation attempt per page, then at most one download and one install.
    // A generic firmware/device button outside the application settings is not a target.
    static UpdateStep NextUpdate(UpdateStep[] matches,bool settings,bool updates,bool downloaded,bool appScope)
    {
        if(appScope){
            var actions=matches.Where(s=>s is UpdateStep.Download or UpdateStep.Install or UpdateStep.Current).ToArray();
            if(actions.Length>1)return UpdateStep.Ambiguous;
            if(actions.Length==1)return downloaded&&actions[0]!=UpdateStep.Install?UpdateStep.Wait:actions[0];
        }
        if(downloaded||updates||appScope)return UpdateStep.Wait;
        var next=settings?UpdateStep.Updates:UpdateStep.Settings;
        return matches.Count(step=>step==next) switch { 0=>UpdateStep.Wait,1=>next,_=>UpdateStep.Ambiguous };
    }

    // Do not change the lighting worker's stricter rule for minimized windows.
    static bool MinimizedMain(IntPtr hwnd)
    {
        if(!IsIconic(hwnd)||GetWindow(hwnd,4)!=IntPtr.Zero||!IsWindowEnabled(hwnd)||
           (GetWindowLongW(hwnd,-16)&0x40000)==0||(GetWindowLongW(hwnd,-20)&0x80)!=0)return false;
        var title=new StringBuilder(80);
        return GetWindowText(hwnd,title,title.Capacity)>0&&Title(title.ToString());
    }

    static (Process? Client,IntPtr Handle,bool Blocked) UpdateWindow(Dictionary<int,Process> clients)
    {
        Process? client=null;
        IntPtr handle=IntPtr.Zero;
        bool blocked=false;
        if(!EnumWindows((h,_)=>{
            if(GetWindowThreadProcessId(h,out var pid)!=0&&clients.TryGetValue((int)pid,out var p)){
                if(MainWindow(h,p.Id)||MinimizedMain(h)){
                    if(client!=null)blocked=true;
                    client=p;
                    handle=h;
                }else if(IsWindowVisible(h))blocked=true; // Including owned dialogs.
            }
            return true;
        },IntPtr.Zero))blocked=true;
        return (client,handle,blocked);
    }

    static bool UpdateDialog(AutomationElement e)=>e.Properties.IsDialog.ValueOrDefault||
        Same(e.Properties.AriaRole.ValueOrDefault,"dialog")||Same(e.Properties.AriaRole.ValueOrDefault,"alertdialog");

    static (UpdateStep Step,AutomationElement? Target) UpdateTarget(AutomationElement root,int pid,bool settings,bool updates,bool downloaded)
    {
        if(!Available(root,pid)||!Title(root.Name)||UpdateDialog(root)||!Automation.FreeWindowPolicy.SafeRoot(root,pid))
            return (UpdateStep.Ambiguous,null);

        ConditionBase VersionLabels(ConditionFactory cf)=>SoftwareLabels.Select(name=>(ConditionBase)
            cf.ByName(name,PropertyConditionFlags.IgnoreCase|PropertyConditionFlags.MatchSubstring)).Aggregate((a,b)=>a.Or(b));
        var controls=root.FindAllDescendants(cf=>cf.ByControlType(ControlType.Window).Or(cf.ByControlType(ControlType.Custom))
            .Or(cf.ByControlType(ControlType.Group)).Or(cf.ByControlType(ControlType.Pane))
            .Or(cf.ByControlType(ControlType.Button)).Or(cf.ByControlType(ControlType.TabItem))
            .Or(cf.ByControlType(ControlType.ListItem)).Or(cf.ByControlType(ControlType.CheckBox))
            .Or(cf.ByControlType(ControlType.RadioButton))
            .Or(cf.ByControlType(ControlType.Text).Or(cf.ByControlType(ControlType.Header))
                .And(Labels(cf,[..Settings,..GeneralTitles,..UpToDate]).Or(VersionLabels(cf)))));
        if(controls.Length>256)return (UpdateStep.Ambiguous,null);
        var matches=new List<(UpdateStep Step,AutomationElement Target)>();
        bool appScope=false; // Re-establish from the current view, never from a previous click.
        foreach(var e in controls){
            if(e.IsOffscreen)continue;
            var type=e.ControlType;
            if(type==ControlType.Window||UpdateDialog(e))return (UpdateStep.Ambiguous,null);
            if(type is ControlType.Group or ControlType.Pane or ControlType.Custom)continue;
            if(e.Properties.ProcessId.ValueOrDefault!=pid||e.Properties.IsPassword.ValueOrDefault)return (UpdateStep.Ambiguous,null);
            var name=e.Name;
            if(Automation.InstallerConsent.Required(name,Automation.UiaSupport.OptionalId(e)))return (UpdateStep.Ambiguous,null);
            if(type is ControlType.Text or ControlType.Header){
                appScope|=SoftwareVersion(name)||Named(name,UpToDate);
                settings|=Named(name,Settings)||Named(name,GeneralTitles);
            }
            if(!e.IsEnabled)continue;
            var step=UpdateControl(type,name,e.Patterns.Toggle.IsSupported);
            if(step==UpdateStep.Updates&&e.Patterns.SelectionItem.IsSupported&&e.Patterns.SelectionItem.Pattern.IsSelected.Value)
                appScope=true;
            if(step!=UpdateStep.Wait)matches.Add((step,e));
        }
        var next=NextUpdate(matches.Select(m=>m.Step).ToArray(),settings,updates,downloaded,appScope);
        return (next,matches.FirstOrDefault(m=>m.Step==next).Target);
    }

    static async Task<bool> VerifiedClient(FileStream file,string sha256,CancellationToken ct)
    {
        LauncherWorkflow.RequireOrdinaryFile(App);
        return file.Length is >0 and <=CentralAssets.MaxPackage&&
            Same(Convert.ToHexString(await SHA256.HashDataAsync(file,ct).ConfigureAwait(false)),sha256)&&
            await Signed(ct).ConfigureAwait(false);
    }

    // Invoked only by the isolated installer worker. Never start the G HUB client from
    // this elevated process. Hold a verified file through each action, not the download.
    internal static async Task<string> StartUpdateAsync(string sha256,CancellationToken ct,Action beforeStep)
    {
        if(!OperatingSystem.IsWindows())return "unsupported";
        if(!CentralAssets.HashValid(sha256))return "unverified";
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(75));
        var token=limit.Token;
        string? sent=null;
        string failure="unverified";
        try{
            if(token.IsCancellationRequested||!Automation.Program.DesktopReady()||GuestResources.GameRunning())return "blocked";
            using var self=Process.GetCurrentProcess();
            var processes=Process.GetProcessesByName("lghub");
            try{
                var clients=processes.Where(p=>!p.HasExited&&p.SessionId==self.SessionId).ToDictionary(p=>p.Id);
                if(clients.Count==0)return "not-running";
                if(clients.Values.Any(p=>!ProcessMatches(p,self.SessionId)))return "unverified";
                LauncherWorkflow.RequireOrdinaryFile(App);
                using var file=File.OpenRead(App);
                if(!await VerifiedClient(file,sha256,token).ConfigureAwait(false))return "unverified";

                var (app,hwnd,blocked)=UpdateWindow(clients);
                if(blocked)return "blocked";
                if(app==null)return "hidden";
                var pid=app.Id;
                bool SameClient()=>ProcessMatches(app,self.SessionId)&&UpdateWindow(clients)==(app,hwnd,false);
                bool Ready()=>!token.IsCancellationRequested&&Automation.Program.DesktopReady()&&SameClient();
                if(!Ready()||!Automation.FreeWindowPolicy.Allowed(app)||GuestResources.GameRunning())return "blocked";
                const int ShowNoActivate=4,MinimizeNoActivate=7,Hide=0;
                bool hidden=!IsWindowVisible(hwnd),minimized=IsIconic(hwnd);
                beforeStep();
                if((hidden||minimized)&&!ShowWindowAsync(hwnd,ShowNoActivate))return "hidden";
                try{
                    for(int i=0;i<20&&(!IsWindowVisible(hwnd)||IsIconic(hwnd));i++)
                        await Task.Delay(100,token).ConfigureAwait(false);
                    if(!IsWindowVisible(hwnd)||!MainWindow(hwnd,pid))return "hidden";
                    failure="unsupported";
                    using var automation=new UIA3Automation();
                    bool settings=false,updates=false;
                    var watch=Stopwatch.StartNew();
                    while(Ready()&&IsWindowVisible(hwnd)&&MainWindow(hwnd,pid)){
                        beforeStep();
                        var root=automation.FromHandle(hwnd);
                        var (step,target)=UpdateTarget(root,pid,settings,updates,sent!=null);
                        if(step==UpdateStep.Ambiguous)return sent??"blocked";
                        if(step==UpdateStep.Current)return "current";
                        if(step==UpdateStep.Wait){
                            if(sent==null&&watch.Elapsed>TimeSpan.FromSeconds(5))return "unsupported";
                            await Task.Delay(sent==null?250:800,token).ConfigureAwait(false);
                            continue;
                        }
                        if(target==null||GuestResources.GameRunning())return sent??"blocked";
                        // A downloaded update may already have replaced the client. Never retarget
                        // a restarted process, even if its window looks identical.
                        if(sent!=null)LauncherWorkflow.RequireOrdinaryFile(App);
                        using var installFile=sent!=null?File.OpenRead(App):null;
                        if(installFile!=null&&!await VerifiedClient(installFile,sha256,token).ConfigureAwait(false))return "download";
                        var fresh=UpdateTarget(automation.FromHandle(hwnd),pid,settings,updates,sent!=null);
                        if(fresh.Step!=step||fresh.Target==null||!Ready()||!IsWindowVisible(hwnd)||!MainWindow(hwnd,pid))
                            return sent??"blocked";
                        target=fresh.Target;
                        if(!Available(target,pid)||UpdateControl(target.ControlType,target.Name,target.Patterns.Toggle.IsSupported)!=step||
                           Automation.InstallerConsent.Required(target.Name,Automation.UiaSupport.OptionalId(target)))return sent??"blocked";
                        failure="uncertain";
                        if(target.ControlType==ControlType.Button&&target.Patterns.Invoke.IsSupported){
                            var invoke=target.Patterns.Invoke.Pattern;
                            token.ThrowIfCancellationRequested();beforeStep();
                            try{invoke.Invoke();}
                            catch when(step==UpdateStep.Download&&app.HasExited){sent="download";return sent;}
                        }else if((step is UpdateStep.Settings or UpdateStep.Updates)&&target.Patterns.SelectionItem.IsSupported){
                            var selection=target.Patterns.SelectionItem.Pattern;
                            token.ThrowIfCancellationRequested();beforeStep();
                            selection.Select();
                        }else return sent??"unsupported";
                        if(step==UpdateStep.Install){sent="install";return sent;}
                        if(step==UpdateStep.Download){
                            sent="download";
                            file.Dispose(); // Allow the vendor updater to replace lghub.exe immediately.
                        }
                        settings|=step==UpdateStep.Settings;
                        updates|=step==UpdateStep.Updates;
                        failure="unsupported";
                        watch.Restart();
                        await Task.Delay(400,token).ConfigureAwait(false);
                    }
                    return sent??"blocked";
                }finally{
                    // Avoid hiding a dialog or a window that the user has since activated.
                    if((hidden||minimized)&&SameClient()&&IsWindowVisible(hwnd)&&MainWindow(hwnd,pid)&&
                       GuestUiAutomation.ForegroundPid()!=pid)ShowWindowAsync(hwnd,hidden?Hide:MinimizeNoActivate);
                }
            }finally{foreach(var p in processes)p.Dispose();}
        }catch(Automation.InstallerCancellation.ReviewRequired){throw;}
        catch(OperationCanceledException){return sent??"blocked";}
        catch{return sent??failure;}
    }

    static void UpdateSelfTest()
    {
        static UpdateStep Button(string label)=>UpdateControl(ControlType.Button,label,false);
        if(Button("ЗАГРУЗИТЬ ОБНОВЛЕНИЕ")!=UpdateStep.Download||Button("Download update")!=UpdateStep.Download||
           Button("Установить обновление")!=UpdateStep.Install||Button("INSTALL UPDATE")!=UpdateStep.Install||
           Button("Настройки")!=UpdateStep.Settings||Button("G HUB Settings")!=UpdateStep.Settings||
           !Named("Общие настройки",GeneralTitles)||Named("Общие настройки устройства",GeneralTitles)||
           NextUpdate([UpdateStep.Settings,UpdateStep.Updates],Named("Общие настройки",GeneralTitles),false,false,false)!=UpdateStep.Updates||
           UpdateControl(ControlType.TabItem,"ОБНОВЛЕНИЯ",false)!=UpdateStep.Updates||
           UpdateControl(ControlType.Text,"G HUB is up to date",false)!=UpdateStep.Current||
           UpdateControl(ControlType.CheckBox,"Download update",false)!=UpdateStep.Wait||
           UpdateControl(ControlType.Button,"Download update",true)!=UpdateStep.Wait||
           UpdateControl(ControlType.ListItem,"Install update",false)!=UpdateStep.Wait||
           new[]{"Automatic updates","Загружать обновления автоматически","Install","Download firmware update",
               "Принять и установить обновление","Install update and restart"}.Any(s=>Button(s)!=UpdateStep.Wait)||
           !SoftwareVersion("ТЕКУЩАЯ ВЕРСИЯ ПРОГРАММНОГО ОБЕСПЕЧЕНИЯ")||!SoftwareVersion("Current software version: 2026.8.1032158")||
           SoftwareVersion("Current firmware version")||SoftwareVersion("Current software version for device")||
           NextUpdate([UpdateStep.Settings],false,false,false,false)!=UpdateStep.Settings||
           NextUpdate([UpdateStep.Updates],true,false,false,false)!=UpdateStep.Updates||
           NextUpdate([UpdateStep.Download],true,true,false,false)!=UpdateStep.Wait||
           NextUpdate([UpdateStep.Install],true,true,true,false)!=UpdateStep.Wait||
           NextUpdate([UpdateStep.Download],false,false,false,true)!=UpdateStep.Download||
           NextUpdate([UpdateStep.Download,UpdateStep.Download],true,true,false,true)!=UpdateStep.Ambiguous||
           NextUpdate([UpdateStep.Download,UpdateStep.Install],true,false,false,true)!=UpdateStep.Ambiguous||
           NextUpdate([UpdateStep.Download],true,true,true,true)!=UpdateStep.Wait||
           NextUpdate([UpdateStep.Current],true,true,true,true)!=UpdateStep.Wait||
           NextUpdate([UpdateStep.Install],true,true,true,true)!=UpdateStep.Install||
           !RecordingProtocol.AllowedApplication("lghub"))
            throw new InvalidOperationException("G HUB update selector boundaries");
        Console.WriteLine("PASS: localized G HUB update selectors and one-shot navigation");
    }
}
