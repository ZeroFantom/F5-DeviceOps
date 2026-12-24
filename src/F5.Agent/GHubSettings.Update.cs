using F5.Shared;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace F5.AgentInternal;

internal static partial class GHubSettings
{
    enum UpdateStep { Wait, Settings, Updates, Check, Checked, Download, Install, Current, Ambiguous }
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

    static bool FirmwareMarker(string value)=>value.Contains("firmware",StringComparison.OrdinalIgnoreCase)||
        value.Contains("прошив",StringComparison.OrdinalIgnoreCase)||value.Contains("микропрограмм",StringComparison.OrdinalIgnoreCase);

    // G HUB can present the same action on the software version page and in the
    // bottom bar. Use only the validated bar, as on the home screen.
    // Never use a second button as a fallback if Invoke fails.
    static UpdateStep BannerWithPage(string offer,string later,string action,bool downloaded,
        UpdateStep[] page,bool softwareVersion,bool firmware)
    {
        if(firmware)return UpdateStep.Ambiguous;
        if(page.Length>0){
            var raw=BannerStep(offer,later,action,false);
            if(!softwareVersion||raw==UpdateStep.Wait||page.Length!=1||page[0]!=raw)return UpdateStep.Ambiguous;
        }
        return BannerStep(offer,later,action,downloaded);
    }

    static bool AmbiguityExpired(ref TimeSpan? since,TimeSpan elapsed,UpdateStep step)
    {
        if(step!=UpdateStep.Ambiguous){since=null;return false;}
        since??=elapsed;
        return elapsed-since.Value>=TimeSpan.FromSeconds(10);
    }

    static bool SoftwareVersion(string? label)
    {
        label=BannerText(label);
        if(label.Length==0)return false;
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

    static string? CheckOutcome(UpdateStep step,bool settings,bool updates,bool checkedOnce,TimeSpan elapsed){
        if(checkedOnce){
            if(step==UpdateStep.Checked&&elapsed>=TimeSpan.FromSeconds(20))return "checked";
            return elapsed>=TimeSpan.FromSeconds(45)?"check-timeout":null;
        }
        if(elapsed<TimeSpan.FromSeconds(settings||updates?20:45))return null;
        return updates?"updates-page":settings?"updates-tab":"navigation";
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
        bool blocked=false;int visible=0;
        if(!EnumWindows((h,_)=>{
            if(GetWindowThreadProcessId(h,out var pid)!=0&&clients.TryGetValue((int)pid,out var p)){
                // A tray host can retain several empty, hidden Chromium frames.
                // Ask the signed client to open its UI instead of binding a stale HWND.
                if(!IsWindowVisible(h))return true;
                if(MainWindow(h,p.Id)||MinimizedMain(h)){
                    visible++;
                    client=p;
                    handle=h;
                }else{
                    // Ignore only empty infrastructure windows and unowned tool overlays.
                    // A second application window or an owned dialog still blocks input.
                    if(!GetClientRect(h,out var size)||ObstructsClient(GetWindow(h,4)!=IntPtr.Zero,
                       IsWindowEnabled(h),(GetWindowLongW(h,-20)&0x80)!=0,size.Right,size.Bottom))blocked=true;
                }
            }
            return true;
        },IntPtr.Zero))blocked=true;
        return (client,handle,blocked||visible>1);
    }

    static bool UpdateDialog(AutomationElement e)=>e.Properties.IsDialog.ValueOrDefault||
        Same(e.Properties.AriaRole.ValueOrDefault,"dialog")||Same(e.Properties.AriaRole.ValueOrDefault,"alertdialog");

    static (UpdateStep Step,AutomationElement? Target) UpdateTarget(AutomationElement root,int pid,bool settings,bool updates,bool downloaded,bool checkedOnce,WhatsNew? notice=null)
    {
        if(!SettingsRoot(root,pid))
            return (UpdateStep.Ambiguous,null);

        // Match normalized labels locally. Chromium does not consistently support
        // substring conditions, and can expose the version on a Group instead of Text.
        var controls=root.FindAllDescendants();
        if(controls.Length>512)return (UpdateStep.Ambiguous,null);
        if(notice?.Handle(controls)==true)return (UpdateStep.Wait,null);
        var matches=new List<(UpdateStep Step,AutomationElement Target)>();
        List<AutomationElement> offers=[],defer=[],buttons=[];
        bool appScope=false,softwareVersion=false,firmware=false; // Always re-establish from the current view.
        foreach(var e in controls){
            var offscreen=Offscreen(e);
            if(offscreen==true)continue;
            var type=e.Properties.ControlType.ValueOrDefault;
            if(type==ControlType.Window||UpdateDialog(e))return (UpdateStep.Ambiguous,null);
            if(type is not (ControlType.Group or ControlType.Button or ControlType.TabItem or ControlType.ListItem
                or ControlType.CheckBox or ControlType.RadioButton or ControlType.Text or ControlType.Header))continue;
            if(e.Properties.ProcessId.ValueOrDefault!=pid||e.Properties.IsPassword.ValueOrDefault)return (UpdateStep.Ambiguous,null);
            var name=e.Properties.Name.ValueOrDefault??"";
            var id=Automation.UiaSupport.OptionalId(e);
            if(Automation.InstallerConsent.Required(name,id))return (UpdateStep.Ambiguous,null);
            firmware|=FirmwareMarker(name)||FirmwareMarker(id);
            if(offscreen==null)continue;
            if(type==ControlType.Group){
                softwareVersion|=SoftwareVersion(name)||id=="settings-updates-app-version";
                continue;
            }
            if(type is ControlType.Text or ControlType.Header){
                if(Named(name,DownloadOffers)||Named(name,InstallOffers))offers.Add(e);
                softwareVersion|=SoftwareVersion(name);
                appScope|=Named(name,UpToDate);
                settings|=Named(name,Settings)||Named(name,GeneralTitles);
            }
            if(!e.Properties.IsEnabled.ValueOrDefault)continue;
            if(type==ControlType.Button&&!e.Patterns.Toggle.IsSupported){
                if(!downloaded&&CheckButton(name,e.Properties.AutomationId.ValueOrDefault))matches.Add((UpdateStep.Check,e));
                if(BannerAction(name)!=UpdateStep.Wait)buttons.Add(e);
                if(Named(BannerText(name),["Позже","Later","Установить позже","Install later"]))defer.Add(e);
            }
            var step=SettingsIcon(e)&&!e.Patterns.Toggle.IsSupported?UpdateStep.Settings:UpdateControl(type,name,e.Patterns.Toggle.IsSupported);
            if(step==UpdateStep.Updates)settings=true;
            if(step==UpdateStep.Updates&&e.Patterns.SelectionItem.IsSupported&&e.Patterns.SelectionItem.Pattern.IsSelected.Value)
                appScope=true;
            if(step!=UpdateStep.Wait)matches.Add((step,e));
        }
        appScope|=softwareVersion;
        var page=matches.Where(m=>m.Step is UpdateStep.Download or UpdateStep.Install or UpdateStep.Current)
            .Select(m=>m.Step).ToArray();
        if(offers.Count>0){
            if(offers.Count!=1||defer.Count>1||buttons.Count>1)return (UpdateStep.Ambiguous,null);
            if(defer.Count!=1||buttons.Count!=1)return (page.Length==0?UpdateStep.Wait:UpdateStep.Ambiguous,null);
            var (offer,later,button)=(offers[0],defer[0],buttons[0]);
            if(!BannerRow(offer.BoundingRectangle,later.BoundingRectangle,button.BoundingRectangle))
                return (UpdateStep.Ambiguous,null);
            var action=BannerWithPage(offer.Name,later.Name,button.Name,downloaded,page,softwareVersion,firmware);
            return (action,action is UpdateStep.Install or UpdateStep.Download?button:null);
        }
        if(page.Length>0&&(firmware||buttons.Count>0))return (UpdateStep.Ambiguous,null);
        var next=NextUpdate(matches.Select(m=>m.Step).ToArray(),settings,updates,downloaded,appScope);
        if(next==UpdateStep.Wait&&appScope&&matches.Count(m=>m.Step==UpdateStep.Check)==1&&buttons.Count==0)
            next=checkedOnce?UpdateStep.Checked:UpdateStep.Check;
        return (next,matches.FirstOrDefault(m=>m.Step==next).Target);
    }

    static async Task<bool> VerifiedClient(FileStream file,string sha256,CancellationToken ct,bool unsplit)
    {
        LauncherWorkflow.RequireOrdinaryFile(App);
        return file.Length is >0 and <=CentralAssets.MaxPackage&&
            Same(Convert.ToHexString(await SHA256.HashDataAsync(file,ct).ConfigureAwait(false)),sha256)&&
            // Do not spawn a PowerShell verifier with an unsplit administrator token.
            (unsplit?GuestAppPilot.Signed(App,"ghub"):await Signed(ct).ConfigureAwait(false));
    }

    [DllImport("kernel32.dll")]
    static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int id);
    [DllImport("advapi32.dll")]
    static extern bool OpenProcessToken(SafeProcessHandle process,uint access,out SafeAccessTokenHandle token);

    static bool ClientIdentity(string? caller,string? owner,bool ordinary,int session,int expected)=>
        !string.IsNullOrEmpty(caller)&&caller==owner&&ordinary&&session>0&&session==expected;
    static bool OrdinaryClient(Process client,int session){
        try{
            if(!ProcessMatches(client,session))return false;
            // On an unsplit desktop Windows can report TokenElevation even for
            // StandardAgent's SAFER NormalUser token. Only the same filtered
            // client can match it. Never reinterpret access or inspection errors.
            if(!Automation.FreeWindowPolicy.Allowed(client,out var elevated))
                return elevated&&GuestUiAutomation.GuestDesktop()&&UnsplitConsole.Matches(client);
            using var handle=OpenProcess(0x1000,false,client.Id); // PROCESS_QUERY_LIMITED_INFORMATION
            if(handle.IsInvalid||!OpenProcessToken(handle,8,out var token))return false; // TOKEN_QUERY
            using(token){
                using var self=WindowsIdentity.GetCurrent();
                using var owner=new WindowsIdentity(token.DangerousGetHandle());
                return ClientIdentity(self.User?.Value,owner.User?.Value,GuestUiAutomation.GuestDesktop(),client.SessionId,session)
                    &&!client.HasExited;
            }
        }catch(Exception e) when(e is not OutOfMemoryException){return false;}
    }
    static bool OrdinarySession(int session){
        var clients=Process.GetProcessesByName("lghub");
        try{return clients.All(p=>p.HasExited||p.SessionId!=session||OrdinaryClient(p,session));}
        catch(Exception e) when(e is not OutOfMemoryException){return false;}
        finally{foreach(var client in clients)client.Dispose();}
    }

    internal static bool UpdateDesktop()=>GuestUiAutomation.GuestDesktop()||UnsplitConsole.Agent();

    // Only the fixed authenticated update offer uses desktop=true. A desktop with
    // unsplit tokens can target an existing verified window, never launch one.
    internal static async Task<string> StartUpdateAsync(string sha256,CancellationToken ct,Action beforeStep,Action<string> progress,bool desktop=false,Action<string>? phase=null)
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
            bool unsplit=desktop&&!GuestUiAutomation.GuestDesktop();
            if(desktop&&(unsplit?!UnsplitConsole.Agent():!OrdinarySession(self.SessionId)))return "hub-session";
            LauncherWorkflow.RequireOrdinaryFile(App);
            using var file=File.OpenRead(App);
            if(!await VerifiedClient(file,sha256,token,unsplit).ConfigureAwait(false))return "unverified";
            bool Allowed()=>!token.IsCancellationRequested&&LightingSetup.Interactive();
            bool Check(){beforeStep();return Allowed();}
            Task<bool> ActivateClient(){
                if(unsplit)return Task.FromResult(false);
                if(desktop){
                    if(!Check()||!GuestUiAutomation.GuestDesktop()||!OrdinarySession(self.SessionId))return Task.FromResult(false);
                    beforeStep();
                    using var child=Process.Start(new ProcessStartInfo(App){
                        UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(App)!
                    });
                    return Task.FromResult(child!=null);
                }
                progress("G HUB · запуск приложения через Проводник пользователя. Ожидаем главное окно.");
                return Task.FromResult(DesktopShell.OpenAsDesktopUser(App,Check));
            }
            // The desktop Agent gets first chance. If UAC interrupted it, request
            // the verified client via Explorer, never as the elevated installer.
            var window=await VendorWindow.Wait(()=>LocateWindow(self.SessionId),ActivateClient,Check,token,grace:desktop?0:20);
            if(window.Blocked)return "windows";
            if(!window.Ready)return "hidden";
            using var app=Process.GetProcessById(window.Pid);
            var hwnd=window.Handle;
            var pid=app.Id;
            bool ClientAllowed()=>!desktop||(unsplit?UnsplitConsole.Matches(app):OrdinaryClient(app,self.SessionId));
            if(!ClientAllowed())return "hub-session";
            bool SameClient()=>ProcessMatches(app,self.SessionId)&&ClientAllowed()&&LocateWindow(self.SessionId)==window;
            bool Ready()=>!token.IsCancellationRequested&&Automation.Program.DesktopReady()&&SameClient();
            // This fixed update flow is bound to the exact Logitech client, signed and
            // digest-checked above. Free recordings still require a non-elevated target.
            if(!Ready())return Automation.Program.DesktopReady()?"changed":"locked";
            if(GuestResources.GameRunning())return "game";
            const int Restore=9,MinimizeNoActivate=7,Hide=0;
            bool hidden=!IsWindowVisible(hwnd),minimized=IsIconic(hwnd);
            beforeStep();
            if(unsplit&&!Ready())return "changed";
            if((hidden||minimized)&&!ShowWindowAsync(hwnd,Restore))return "hidden";
            try{
                for(int i=0;i<20&&(!IsWindowVisible(hwnd)||IsIconic(hwnd));i++)
                    await Task.Delay(100,token).ConfigureAwait(false);
                if(!IsWindowVisible(hwnd)||!MainWindow(hwnd,pid))return "hidden";
                LightingSetup.Activate(hwnd,Ready);
                failure="navigation";
                using var automation=new UIA3Automation();
                var notice=new WhatsNew(automation,pid,hwnd,()=>{
                    beforeStep();
                    if(!Ready()||!IsWindowVisible(hwnd)||!MainWindow(hwnd,pid)||GuestResources.GameRunning())
                        throw new WhatsNew.Blocked();
                });
                bool settings=false,updates=false,checkedOnce=false;
                var watch=Stopwatch.StartNew();
                TimeSpan? ambiguousSince=null;
                (UpdateStep Step,AutomationElement? Target) ReadTarget(bool initial=false){
                    // Chromium can replace nodes between enumeration and reading the
                    // current labels. Retry reads only, never Invoke or Select.
                    try{return UpdateTarget(automation.FromHandle(hwnd),pid,settings,updates,sent!=null,checkedOnce,
                        initial&&sent==null&&!checkedOnce?notice:null);}
                    catch(FlaUI.Core.Exceptions.ElementNotAvailableException){return (UpdateStep.Ambiguous,null);}
                    catch(COMException e) when(e.HResult==unchecked((int)0x80040201)){return (UpdateStep.Ambiguous,null);}
                }
                while(Ready()&&IsWindowVisible(hwnd)&&MainWindow(hwnd,pid)){
                    beforeStep();
                    var (step,target)=ReadTarget(initial:true);
                    if(step==UpdateStep.Ambiguous){
                        // Start on the first ambiguous frame, not at the previous click.
                        if(AmbiguityExpired(ref ambiguousSince,watch.Elapsed,step))return sent??"ambiguous";
                        await Task.Delay(400,token).ConfigureAwait(false);
                        continue;
                    }
                    if(step==UpdateStep.Current)return "current";
                    if(step is UpdateStep.Wait or UpdateStep.Checked||step==UpdateStep.Settings&&watch.Elapsed<TimeSpan.FromSeconds(4)){
                        AmbiguityExpired(ref ambiguousSince,watch.Elapsed,step);
                        if(sent==null&&CheckOutcome(step,settings,updates,checkedOnce,watch.Elapsed) is {} outcome)return outcome;
                        await Task.Delay(sent==null?250:800,token).ConfigureAwait(false);
                        continue;
                    }
                    if(target==null)return sent??"ambiguous";
                    if(GuestResources.GameRunning())return sent??"game";
                    // A downloaded update may already have replaced the client. Never retarget
                    // a restarted process, even if its window looks identical.
                    if(sent!=null)LauncherWorkflow.RequireOrdinaryFile(App);
                    using var installFile=sent!=null?File.OpenRead(App):null;
                    if(installFile!=null&&!await VerifiedClient(installFile,sha256,token,unsplit).ConfigureAwait(false))return "download";
                    var fresh=ReadTarget();
                    if(fresh.Step==UpdateStep.Ambiguous){
                        if(AmbiguityExpired(ref ambiguousSince,watch.Elapsed,fresh.Step))return sent??"ambiguous";
                        await Task.Delay(400,token).ConfigureAwait(false);
                        continue;
                    }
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
                        if(desktop&&!Ready())return sent??"changed";
                        if(step==UpdateStep.Install)sent="uncertain";
                        try{invoke.Invoke();}
                        catch when(step==UpdateStep.Download&&app.HasExited){sent="download";return sent;}
                    }else if((step is UpdateStep.Settings or UpdateStep.Updates)&&target.Patterns.SelectionItem.IsSupported){
                        var selection=target.Patterns.SelectionItem.Pattern;
                        token.ThrowIfCancellationRequested();beforeStep();
                        if(desktop&&!Ready())return sent??"changed";
                        selection.Select();
                    }else return sent??"unsupported";
                    if(step==UpdateStep.Install){sent="install";return sent;}
                    if(step==UpdateStep.Download){
                        sent="download";
                        file.Dispose(); // Allow the vendor updater to replace lghub.exe immediately.
                    }
                    if(step==UpdateStep.Download){
                        progress("G HUB · загрузка запрошена. Ждём кнопку установки.");
                        phase?.Invoke(HubClientOffer.Downloading);
                    }
                    checkedOnce|=step==UpdateStep.Check;
                    settings|=step==UpdateStep.Settings;
                    updates|=step==UpdateStep.Updates;
                    failure=checkedOnce?"check-timeout":updates?"updates-page":settings?"updates-tab":"navigation";
                    if(step==UpdateStep.Check){
                        progress("G HUB · проверка запрошена. Ожидаем ответ приложения.");
                        phase?.Invoke(HubClientOffer.Checking);
                    }
                    ambiguousSince=null;
                    watch.Restart();
                    await Task.Delay(2000,token).ConfigureAwait(false);
                }
                return sent??(Automation.Program.DesktopReady()?"changed":"locked");
            }finally{
                // Avoid hiding a dialog or a window that the user has since activated.
                if((hidden||minimized)&&SameClient()&&IsWindowVisible(hwnd)&&MainWindow(hwnd,pid)&&
                   GuestUiAutomation.ForegroundPid()!=pid)ShowWindowAsync(hwnd,hidden?Hide:MinimizeNoActivate);
            }
        }catch(WhatsNew.Blocked notice){return notice.Code;}
        catch(Automation.InstallerCancellation.ReviewRequired){throw;}
        catch(OperationCanceledException){return sent??(!Automation.Program.DesktopReady()?"locked":GuestResources.GameRunning()?"game":"timeout");}
        catch{return sent??failure;}
    }

    static void UpdateSelfTest()
    {
        VendorWindow.SelfTest();
        UnsplitConsole.SelfTest();
        if(!ClientIdentity("user","user",true,1,1)||ClientIdentity("user","other",true,1,1)||
           ClientIdentity("user","user",false,1,1)||ClientIdentity(null,null,true,1,1)||
           ClientIdentity("user","user",true,0,0)||ClientIdentity("user","user",true,1,2))
            throw new InvalidOperationException("G HUB desktop owner or session scope");
        if(CheckOutcome(UpdateStep.Checked,true,true,true,TimeSpan.FromSeconds(8))!=null||
           CheckOutcome(UpdateStep.Checked,true,true,true,TimeSpan.FromSeconds(21))!="checked"||
           CheckOutcome(UpdateStep.Wait,true,true,true,TimeSpan.FromSeconds(46))!="check-timeout"||
           CheckOutcome(UpdateStep.Wait,true,true,false,TimeSpan.FromSeconds(25))!="updates-page"||
           !SoftwareVersion("Текущая версия программного обеспечения 2026.8.1050085")||
           !CheckButton("ПРОВЕРИТЬ, ЕСТЬ ЛИ\r\nОБНОВЛЕНИЯ","settings-updates-check"))
            throw new Exception("G HUB check confirmation boundaries");
        if(ObstructsClient(false,true,true,64,64)||ObstructsClient(false,true,false,0,0)||
           !ObstructsClient(true,true,true,20,20)||!ObstructsClient(false,true,false,600,400)||
           !ObstructsClient(false,false,false,0,0))throw new Exception("G HUB helper window classification");
        if(!CheckButton("ПРОВЕРИТЬ, ЕСТЬ ЛИ ОБНОВЛЕНИЯ","settings-updates-check")||CheckButton("Check for updates","device"))throw new InvalidOperationException();
        static UpdateStep Button(string label)=>UpdateControl(ControlType.Button,label,false);
        const string download="Последнее обновление доступно для загрузки!",install="Доступна новая версия G HUB.";
        static UpdateStep Bar(bool installing,bool downloaded,bool softwareVersion,params UpdateStep[] page)=>
            installing?BannerWithPage(install,"УСТАНОВИТЬ ПОЗЖЕ","УСТАНОВИТЬ СЕЙЧАС",downloaded,page,softwareVersion,false):
                BannerWithPage(download,"ПОЗЖЕ","ЗАГРУЗИТЬ",downloaded,page,softwareVersion,false);
        var downloadButton=Button("ЗАГРУЗИТЬ ОБНОВЛЕНИЕ");
        var installButton=Button("УСТАНОВИТЬ ОБНОВЛЕНИЕ");
        if(Bar(false,false,false)!=UpdateStep.Download||Bar(false,true,false)!=UpdateStep.Wait||
           Bar(true,true,false)!=UpdateStep.Install||Bar(true,false,false)!=UpdateStep.Install||
           Bar(false,false,true,downloadButton)!=UpdateStep.Download||Bar(false,true,true,downloadButton)!=UpdateStep.Wait||
           Bar(true,true,true,installButton)!=UpdateStep.Install||Bar(true,false,true,installButton)!=UpdateStep.Install||
           Bar(true,true,false,installButton)!=UpdateStep.Ambiguous||Bar(false,false,false,downloadButton)!=UpdateStep.Ambiguous||
           Bar(false,false,true,installButton)!=UpdateStep.Ambiguous||Bar(true,true,true,downloadButton)!=UpdateStep.Ambiguous||
           Bar(true,true,true,installButton,installButton)!=UpdateStep.Ambiguous||
           Bar(true,true,true,installButton,UpdateStep.Current)!=UpdateStep.Ambiguous||
           BannerWithPage(install,"ПОЗЖЕ","УСТАНОВИТЬ СЕЙЧАС",true,[installButton],true,false)!=UpdateStep.Ambiguous||
           BannerWithPage(install,"УСТАНОВИТЬ ПОЗЖЕ","УСТАНОВИТЬ СЕЙЧАС",true,[installButton],true,
               FirmwareMarker("Обновление прошивки"))!=UpdateStep.Ambiguous||!FirmwareMarker("device-firmware-install")||
           FirmwareMarker("Текущая версия программного обеспечения"))
            throw new InvalidOperationException("G HUB software page and home banner must select one consistent action");
        TimeSpan? since=null;
        bool Expired(double seconds,UpdateStep step)=>AmbiguityExpired(ref since,TimeSpan.FromSeconds(seconds),step);
        if(Expired(12,UpdateStep.Ambiguous)||Expired(12.4,UpdateStep.Install)||since!=null||
           Expired(25,UpdateStep.Ambiguous)||Expired(34,UpdateStep.Wait)||Expired(35,UpdateStep.Ambiguous)||
           Expired(44.9,UpdateStep.Ambiguous)||!Expired(45,UpdateStep.Ambiguous))
            throw new InvalidOperationException("G HUB ambiguity timeout must measure consecutive ambiguous frames");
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
