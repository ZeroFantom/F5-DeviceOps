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
    enum UpdateStep { Wait, Settings, Updates, Check, Download, Install, Current, Ambiguous }
    static readonly string[] UpdatePages=["Обновления","Обновления G HUB","Обновления приложения","Обновления ПО",
        "Updates","Application updates","G HUB updates","Software updates"];
    static readonly string[] SoftwareLabels=["Текущая версия программного обеспечения","Текущая версия ПО","Версия G HUB",
        "Current software version","Current G HUB version","G HUB version"];
    static readonly string[] Downloads=["Загрузить обновление","Скачать обновление","Загрузить обновления","Download update","Download updates","Download the update"];
    static readonly string[] Installs=["Установить обновление","Установить обновления","Install update","Install updates","Install the update"];
    static readonly string[] UpToDate=["Установлена последняя версия G HUB","Вы используете последнюю версию G HUB",
        "G HUB is up to date","G HUB is up to date.","You have the latest version of G HUB"];

    static readonly string[] DownloadOffers=["Последнее обновление доступно для загрузки!",
        "Latest update is available for download!","The latest update is available for download!"];
    static readonly string[] InstallOffers=["Доступна новая версия G HUB.","A new version of G HUB is available.",
        "New version of G HUB available."];
    static string BannerText(string? value)=>value is {Length:>0 and <=128}
        ?string.Join(" ",value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)):"";

    static UpdateStep BannerAction(string? name)=>BannerText(name).ToUpperInvariant() switch {
        "ЗАГРУЗИТЬ" or "DOWNLOAD"=>UpdateStep.Download,
        "УСТАНОВИТЬ СЕЙЧАС" or "INSTALL NOW"=>UpdateStep.Install,
        _=>UpdateStep.Wait
    };

    // Generic buttons are meaningful only in the same row as the offer and its defer option.
    static UpdateStep BannerStep(string offer,string later,string action,bool downloaded)
    {
        var step=BannerAction(action);
        if(step==UpdateStep.Download&&!downloaded&&Named(offer,DownloadOffers)&&Named(BannerText(later),["Позже","Later"]))return step;
        if(step==UpdateStep.Install&&Named(offer,InstallOffers)&&Named(BannerText(later),["Установить позже","Install later"]))return step;
        return UpdateStep.Wait;
    }

    static bool BannerRow(System.Drawing.Rectangle offer,System.Drawing.Rectangle later,System.Drawing.Rectangle action)=>
        offer.Width>0&&later.Width>0&&action.Width>0&&offer.Right<=later.Left&&later.Right<=action.Left&&
        Math.Max(offer.Top,Math.Max(later.Top,action.Top))<Math.Min(offer.Bottom,Math.Min(later.Bottom,action.Bottom));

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

    static bool CheckButton(string? label,string? id)=>id=="settings-updates-check"&&
        Named(label,["ПРОВЕРИТЬ, ЕСТЬ ЛИ ОБНОВЛЕНИЯ","Check for updates"]);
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

    // Restore only the main vendor window.
    static bool MinimizedMain(IntPtr hwnd)
    {
        if(!IsIconic(hwnd)||GetWindow(hwnd,4)!=IntPtr.Zero||!IsWindowEnabled(hwnd)||
           !ClientFrame(hwnd)||(GetWindowLongW(hwnd,-20)&0x80)!=0)return false;
        var title=new StringBuilder(80);
        return GetWindowText(hwnd,title,title.Capacity)>0&&Title(title.ToString());
    }

    static bool ObstructsClient(bool owned,bool enabled,bool tool,int width,int height)=>
        owned||!enabled||(!tool&&width>0&&height>0);

    static (Process? Client,IntPtr Handle,bool Blocked) UpdateWindow(Dictionary<int,Process> clients)
    {
        Process? client=null;
        IntPtr handle=IntPtr.Zero;
        bool blocked=false;int count=0,visible=0;
        if(!EnumWindows((h,_)=>{
            if(GetWindowThreadProcessId(h,out var pid)!=0&&clients.TryGetValue((int)pid,out var p)){
                if(MainWindow(h,p.Id)||MinimizedMain(h)){
                    count++;
                    if(IsWindowVisible(h))visible++;
                    else if(visible!=0)return true;
                    client=p;
                    handle=h;
                }else if(IsWindowVisible(h)){
                    // Ignore only empty infrastructure windows and unowned tool overlays.
                    // A second application window or an owned dialog still blocks input.
                    if(!GetClientRect(h,out var size)||ObstructsClient(GetWindow(h,4)!=IntPtr.Zero,
                       IsWindowEnabled(h),(GetWindowLongW(h,-20)&0x80)!=0,size.Right,size.Bottom))blocked=true;
                }
            }
            return true;
        },IntPtr.Zero))blocked=true;
        return (client,handle,blocked||visible>1||visible==0&&count>1);
    }

    static bool UpdateDialog(AutomationElement e)=>e.Properties.IsDialog.ValueOrDefault||
        Same(e.Properties.AriaRole.ValueOrDefault,"dialog")||Same(e.Properties.AriaRole.ValueOrDefault,"alertdialog");

    static (UpdateStep Step,AutomationElement? Target) UpdateTarget(AutomationElement root,int pid,bool settings,bool updates,bool downloaded,bool checkedOnce)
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
                .And(Labels(cf,[..Settings,..GeneralTitles,..UpToDate,..DownloadOffers,..InstallOffers]).Or(VersionLabels(cf)))));
        if(controls.Length>256)return (UpdateStep.Ambiguous,null);
        var matches=new List<(UpdateStep Step,AutomationElement Target)>();
        List<AutomationElement> offers=[],defer=[],buttons=[];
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
                if(Named(name,DownloadOffers)||Named(name,InstallOffers))offers.Add(e);
                appScope|=SoftwareVersion(name)||Named(name,UpToDate);
                settings|=Named(name,Settings)||Named(name,GeneralTitles);
            }
            if(!e.IsEnabled)continue;
            if(type==ControlType.Button&&!e.Patterns.Toggle.IsSupported){
                if(!checkedOnce&&!downloaded&&CheckButton(name,e.Properties.AutomationId.ValueOrDefault))matches.Add((UpdateStep.Check,e));
                if(BannerAction(name)!=UpdateStep.Wait)buttons.Add(e);
                if(Named(BannerText(name),["Позже","Later","Установить позже","Install later"]))defer.Add(e);
            }
            var step=SettingsIcon(e)&&!e.Patterns.Toggle.IsSupported?UpdateStep.Settings:UpdateControl(type,name,e.Patterns.Toggle.IsSupported);
            if(step==UpdateStep.Updates)settings=true;
            if(step==UpdateStep.Updates&&e.Patterns.SelectionItem.IsSupported&&e.Patterns.SelectionItem.Pattern.IsSelected.Value)
                appScope=true;
            if(step!=UpdateStep.Wait)matches.Add((step,e));
        }
        if(offers.Count>0){
            if(offers.Count!=1||defer.Count>1||buttons.Count>1||
                matches.Any(m=>m.Step is UpdateStep.Download or UpdateStep.Install or UpdateStep.Current))
                return (UpdateStep.Ambiguous,null);
            if(defer.Count!=1||buttons.Count!=1)return (UpdateStep.Wait,null);
            var (offer,later,button)=(offers[0],defer[0],buttons[0]);
            if(!BannerRow(offer.BoundingRectangle,later.BoundingRectangle,button.BoundingRectangle))
                return (UpdateStep.Ambiguous,null);
            var action=BannerStep(offer.Name,later.Name,button.Name,downloaded);
            return (action,action==UpdateStep.Wait?null:button);
        }
        var next=NextUpdate(matches.Select(m=>m.Step).ToArray(),settings,updates,downloaded,appScope);
        if(next==UpdateStep.Wait&&appScope&&matches.Count(m=>m.Step==UpdateStep.Check)==1)next=UpdateStep.Check;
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
    internal static async Task<string> StartUpdateAsync(string sha256,CancellationToken ct,Action beforeStep,Action<string> progress)
    {
        if(!OperatingSystem.IsWindows())return "unsupported";
        if(!CentralAssets.HashValid(sha256))return "unverified";
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(5));
        var token=limit.Token;
        string? sent=null;
        string failure="unverified";
        try{
            token.ThrowIfCancellationRequested();
            if(!Automation.Program.DesktopReady())return "locked";
            if(GuestResources.GameRunning())return "game";
            using var self=Process.GetCurrentProcess();
            // Allow time for the unelevated Agent to activate the client.
            for(int i=0;i<30&&!LightingSetup.Running("ghub");i++){
                if(!Automation.Program.DesktopReady())return "locked";
                if(GuestResources.GameRunning())return "game";
                await Task.Delay(500,token).ConfigureAwait(false);
            }
            var processes=Process.GetProcessesByName("lghub");
            try{
                var clients=processes.Where(p=>!p.HasExited&&p.SessionId==self.SessionId).ToDictionary(p=>p.Id);
                if(clients.Count==0)return "not-running";
                if(clients.Values.Any(p=>!ProcessMatches(p,self.SessionId)))return "unverified";
                LauncherWorkflow.RequireOrdinaryFile(App);
                using var file=File.OpenRead(App);
                if(!await VerifiedClient(file,sha256,token).ConfigureAwait(false))return "unverified";

                var (app,hwnd,blocked)=UpdateWindow(clients);
                for(int i=0;i<40&&(app==null||blocked);i++){
                    await Task.Delay(500,token).ConfigureAwait(false);
                    (app,hwnd,blocked)=UpdateWindow(clients);
                }
                if(blocked)return "windows";
                if(app==null)return "hidden";
                var pid=app.Id;
                bool SameClient()=>ProcessMatches(app,self.SessionId)&&UpdateWindow(clients)==(app,hwnd,false);
                bool Ready()=>!token.IsCancellationRequested&&Automation.Program.DesktopReady()&&SameClient();
                // This fixed update flow is bound to the exact Logitech client, signed and
                // digest-checked above. Free recordings still require a non-elevated target.
                if(!Ready())return Automation.Program.DesktopReady()?"changed":"locked";
                if(GuestResources.GameRunning())return "game";
                const int ShowNoActivate=4,MinimizeNoActivate=7,Hide=0;
                bool hidden=!IsWindowVisible(hwnd),minimized=IsIconic(hwnd);
                beforeStep();
                if((hidden||minimized)&&!ShowWindowAsync(hwnd,ShowNoActivate))return "hidden";
                try{
                    for(int i=0;i<20&&(!IsWindowVisible(hwnd)||IsIconic(hwnd));i++)
                        await Task.Delay(100,token).ConfigureAwait(false);
                    if(!IsWindowVisible(hwnd)||!MainWindow(hwnd,pid))return "hidden";
                    LightingSetup.Activate(hwnd,Ready);
                    failure="unsupported";
                    using var automation=new UIA3Automation();
                    bool settings=false,updates=false,checkedOnce=false;
                    var watch=Stopwatch.StartNew();
                    while(Ready()&&IsWindowVisible(hwnd)&&MainWindow(hwnd,pid)){
                        beforeStep();
                        var root=automation.FromHandle(hwnd);
                        var (step,target)=UpdateTarget(root,pid,settings,updates,sent!=null,checkedOnce);
                        if(step==UpdateStep.Ambiguous){
                            // Chromium briefly exposes both pages during navigation.
                            if(watch.Elapsed>=TimeSpan.FromSeconds(10))return sent??"ambiguous";
                            await Task.Delay(400,token).ConfigureAwait(false);
                            continue;
                        }
                        if(step==UpdateStep.Current)return "current";
                        if(step==UpdateStep.Wait||step==UpdateStep.Settings&&watch.Elapsed<TimeSpan.FromSeconds(4)){
                            if(sent==null&&watch.Elapsed>TimeSpan.FromSeconds(settings||updates?15:45))return "unsupported";
                            await Task.Delay(sent==null?250:800,token).ConfigureAwait(false);
                            continue;
                        }
                        if(target==null)return sent??"ambiguous";
                        if(GuestResources.GameRunning())return sent??"game";
                        // A downloaded update may already have replaced the client. Never retarget
                        // a restarted process, even if its window looks identical.
                        if(sent!=null)LauncherWorkflow.RequireOrdinaryFile(App);
                        using var installFile=sent!=null?File.OpenRead(App):null;
                        if(installFile!=null&&!await VerifiedClient(installFile,sha256,token).ConfigureAwait(false))return "download";
                        var fresh=UpdateTarget(automation.FromHandle(hwnd),pid,settings,updates,sent!=null,checkedOnce);
                        if(fresh.Step!=step||fresh.Target==null||!Ready()||!IsWindowVisible(hwnd)||!MainWindow(hwnd,pid))
                            return sent??(Automation.Program.DesktopReady()?"changed":"locked");
                        target=fresh.Target;
                        var type=target.ControlType;
                        var name=target.Name;
                        var toggle=target.Patterns.Toggle.IsSupported;
                        if(!Available(target,pid)||(UpdateControl(type,name,toggle)!=step&&
                           !(step==UpdateStep.Check&&type==ControlType.Button&&!toggle&&CheckButton(name,target.Properties.AutomationId.ValueOrDefault))&&
                           !(step==UpdateStep.Settings&&!toggle&&SettingsIcon(target))&&
                           (type!=ControlType.Button||toggle||BannerAction(name)!=step))||
                           Automation.InstallerConsent.Required(target.Name,Automation.UiaSupport.OptionalId(target)))return sent??"ambiguous";
                        failure="uncertain";
                        if((target.ControlType==ControlType.Button||target.ControlType==ControlType.ListItem&&step is UpdateStep.Settings or UpdateStep.Updates)&&target.Patterns.Invoke.IsSupported){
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
                        if(step==UpdateStep.Download)progress("G HUB · загрузка запрошена. Ждём кнопку установки.");
                        checkedOnce|=step==UpdateStep.Check;
                        settings|=step==UpdateStep.Settings;
                        updates|=step==UpdateStep.Updates;
                        failure="unsupported";
                        watch.Restart();
                        await Task.Delay(2000,token).ConfigureAwait(false);
                    }
                    return sent??(Automation.Program.DesktopReady()?"changed":"locked");
                }finally{
                    // Avoid hiding a dialog or a window that the user has since activated.
                    if((hidden||minimized)&&SameClient()&&IsWindowVisible(hwnd)&&MainWindow(hwnd,pid)&&
                       GuestUiAutomation.ForegroundPid()!=pid)ShowWindowAsync(hwnd,hidden?Hide:MinimizeNoActivate);
                }
            }finally{foreach(var p in processes)p.Dispose();}
        }catch(Automation.InstallerCancellation.ReviewRequired){throw;}
        catch(OperationCanceledException){return sent??"timeout";}
        catch{return sent??failure;}
    }

    static void UpdateSelfTest()
    {
        if(ObstructsClient(false,true,true,64,64)||ObstructsClient(false,true,false,0,0)||
           !ObstructsClient(true,true,true,20,20)||!ObstructsClient(false,true,false,600,400)||
           !ObstructsClient(false,false,false,0,0))throw new Exception("G HUB helper window classification");
        if(!CheckButton("ПРОВЕРИТЬ, ЕСТЬ ЛИ ОБНОВЛЕНИЯ","settings-updates-check")||CheckButton("Check for updates","device"))throw new InvalidOperationException();
        static UpdateStep Button(string label)=>UpdateControl(ControlType.Button,label,false);
        const string download="Последнее обновление доступно для загрузки!",install="Доступна новая версия G HUB.";
        if(BannerStep(download,"ПОЗЖЕ","ЗАГРУЗИТЬ",false)!=UpdateStep.Download||
           BannerStep(download,"ПОЗЖЕ","ЗАГРУЗИТЬ",true)!=UpdateStep.Wait||
           BannerStep(install,"УСТАНОВИТЬ ПОЗЖЕ","УСТАНОВИТЬ\r\nСЕЙЧАС",true)!=UpdateStep.Install||
           BannerStep(install,"Установить позже","Установить сейчас",false)!=UpdateStep.Install||
           BannerStep(install,"Установить позже","Установить позже",false)!=UpdateStep.Wait||
           BannerStep("Обновление прошивки","Позже","Загрузить",false)!=UpdateStep.Wait||
           BannerStep(download,"Позже","Установить сейчас",false)!=UpdateStep.Wait||
           !BannerRow(new(20,40,100,10),new(150,35,60,20),new(215,35,60,20))||
           BannerRow(new(20,40,100,10),new(150,35,60,20),new(215,90,60,20))||
           Button("Загрузить")!=UpdateStep.Wait||Button("Установить сейчас")!=UpdateStep.Wait||
           Button("ЗАГРУЗИТЬ ОБНОВЛЕНИЕ")!=UpdateStep.Download||Button("Download update")!=UpdateStep.Download||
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
