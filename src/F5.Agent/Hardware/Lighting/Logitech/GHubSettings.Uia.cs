using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace F5.AgentInternal;

internal static partial class GHubSettings
{
    static readonly string[] Settings=["Настройки приложения","Настройки G HUB","App settings","Application settings","G HUB settings"];
    static readonly string[] Gear=["Настройки","Settings"];
    static readonly string[] General=["Общие","General"];
    static readonly string[] GeneralTitles=["Общие настройки","General settings"];
    static readonly string[] HomeLabels=["Устройства","Профили","Devices","Profiles"];
    static readonly string[] Lighting=["Управление игровой подсветкой","Разрешить играм и приложениям управлять подсветкой",
        "Управление игровой подсветкой Разрешить играм и приложениям управлять подсветкой",
        "Game lighting control","Allow games & applications to control illumination","Allow games and applications to control illumination"];
    static readonly string[] Profile=["Постоянный профиль","Persistent profile"];
    static readonly string[] Yes=["Да","Yes"];
    static readonly string[] None=["Нет","Отсутствует","None"];

    static bool Named(string? label,string[] labels){
        var name=BannerText(label);
        return name.Length>0&&labels.Any(value=>Same(name,value));
    }
    static ConditionBase Labels(ConditionFactory cf,string[] labels)=>
        labels.Select(name=>(ConditionBase)cf.ByName(name,PropertyConditionFlags.IgnoreCase)).Aggregate((a,b)=>a.Or(b));
    // Some Chromium descendants omit IsOffscreen. An unknown element must never
    // become an action target, and an unknown dialog must still block automation.
    static bool? Offscreen(AutomationElement e)=>e.Properties.IsOffscreen.TryGetValue(out var off)?off:null;
    // The Chromium top-level provider can omit IsOffscreen even when its
    // controls support it. Only a verified native main window can substitute
    // for missing root visibility. Descendant actions always require UIA.
    static bool RootVisible(bool? offscreen,bool verifiedVisible)=>offscreen!=true&&verifiedVisible;
    internal static bool SettingsRoot(AutomationElement root,int pid){
        var hwnd=root.Properties.NativeWindowHandle.ValueOrDefault;
        return root.Properties.ProcessId.ValueOrDefault==pid&&root.Properties.IsEnabled.ValueOrDefault&&
            RootVisible(Offscreen(root),hwnd!=IntPtr.Zero&&IsWindowVisible(hwnd)&&MainWindow(hwnd,pid))&&
            Title(root.Properties.Name.ValueOrDefault)&&!UpdateDialog(root)&&Automation.FreeWindowPolicy.SafeRoot(root,pid);
    }
    static bool Available(AutomationElement e,int pid)=>e.Properties.ProcessId.ValueOrDefault==pid&&
        e.Properties.IsEnabled.ValueOrDefault&&Offscreen(e)==false&&!e.Properties.IsPassword.ValueOrDefault;
    static bool Labelled(AutomationElement e,int pid,string[] labels)
    {
        if(!Available(e,pid))return false;
        // A labelled drop-down may use its current selection for Name. Never export its value.
        if(OptionLabel(e.Properties.Name.ValueOrDefault,labels))return true;
        var text=e.Properties.LabeledBy.ValueOrDefault;
        return text!=null&&text.Properties.ProcessId.ValueOrDefault==pid&&text.ControlType==ControlType.Text&&OptionLabel(text.Name,labels);
    }
    // G HUB may expose the option title and description as a single multiline name.
    static bool OptionLabel(string? text,string[] labels)=>Named(BannerText(text).TrimEnd('.'),labels);

    static bool ProfileButton(string? name,string? css)=>BannerText(name).StartsWith("menu selected ",StringComparison.OrdinalIgnoreCase)&&
        css?.Split(' ').Contains("settings-select")==true;
    static bool ProfileButton(AutomationElement e)=>e.ControlType==ControlType.Button&&e.Patterns.ExpandCollapse.IsSupported&&
        ProfileButton(e.Name,e.Properties.ClassName.ValueOrDefault);
    // Chromium exposes offscreen settings and can recreate the entire document
    // after a selection. Locate one control per fresh snapshot, never by position.
    static AutomationElement? Locate(AutomationElement[] page,int pid,bool profile)
    {
        bool Candidate(AutomationElement e){
            if(!e.Properties.IsEnabled.ValueOrDefault||e.Properties.IsPassword.ValueOrDefault)return false;
            if(e.ControlType==ControlType.ComboBox)return Labelled(e,pid,profile?Profile:Lighting);
            if(profile)return ProfileButton(e);
            return e.ControlType is ControlType.Button or ControlType.CheckBox&&e.Patterns.Toggle.IsSupported&&
                (OptionLabel(e.Properties.Name.ValueOrDefault,Lighting)||Labelled(e,pid,Lighting));
        }
        var matches=page.Where(Candidate).Take(2).ToArray();
        if(matches.Length!=1)return null;
        if(profile&&matches[0].ControlType==ControlType.Button&&
           page.Count(e=>e.ControlType==ControlType.Text&&Named(e.Properties.Name.ValueOrDefault,Profile))!=1)return null;
        return matches[0];
    }

    static AutomationElement[] SettingsPage(AutomationElement root,int pid,WhatsNew? notice=null){
        if(!SettingsRoot(root,pid))return [];
        var page=root.FindAllDescendants();
        if(page.Length>512||notice?.Handle(page)==true||
            page.Any(e=>Offscreen(e)!=true&&(e.Properties.ControlType.ValueOrDefault==ControlType.Window||UpdateDialog(e))))return [];
        return page.Where(e=>e.Properties.ProcessId.ValueOrDefault==pid&&!e.Properties.IsPassword.ValueOrDefault).ToArray();
    }

    // The global gear can also be present on the settings page. Prefer its
    // General tab, and accept a generic gear name only on the known navigation bar.
    static string[] SettingsTarget(string[] visible,bool opened){
        bool Has(string name)=>visible.Any(s=>Same(s,name));
        if(visible.Any(s=>Named(s,GeneralTitles)))return [];
        if(visible.Any(s=>Named(s,General))&&visible.Any(s=>Named(s,UpdatePages)))return General;
        if(opened)return [];
        bool home=Has("Устройства")&&Has("Профили")||Has("Devices")&&Has("Profiles");
        return home?[..Settings,..Gear]:Settings;
    }

    static bool SettingsIcon(ControlType type,string? name,string? id)=>
        type==ControlType.ListItem&&id=="settings"&&Named(name,GeneralTitles);
    static bool SettingsIcon(AutomationElement e)=>e.ControlType==ControlType.ListItem&&SettingsIcon(e.ControlType,e.Properties.Name.ValueOrDefault,e.Properties.AutomationId.ValueOrDefault);
    static bool NavigateSettings(AutomationElement[] page,int pid,bool opened,Action guard,out bool general){
        general=false;
        var visible=page.Where(e=>Offscreen(e)==false&&e.ControlType is ControlType.Text or ControlType.TabItem
            or ControlType.ListItem or ControlType.Button or ControlType.Header).ToArray();
        // The global settings icon and the General page heading share the same label.
        var content=visible.Where(e=>!SettingsIcon(e)).ToArray();
        var labels=SettingsTarget(content.Select(e=>e.Properties.Name.ValueOrDefault??"").ToArray(),opened);
        var targets=content.Where(e=>e.ControlType is ControlType.Button or ControlType.TabItem or ControlType.ListItem)
            .Where(e=>Named(e.Properties.Name.ValueOrDefault,labels)).ToArray();
        if(!opened&&labels.Length>0&&labels!=General){
            var gear=visible.Where(SettingsIcon).ToArray();
            if(gear.Length!=0)targets=gear;
        }
        if(targets.Length!=1)return false;
        var target=targets[0];
        general=Named(target.Name,General);
        guard();
        if(!Available(target,pid)||(!Named(target.Name,labels)&&!SettingsIcon(target))||target.Patterns.Toggle.IsSupported)return false;
        if(target.Patterns.SelectionItem.IsSupported){
            var selection=target.Patterns.SelectionItem.Pattern;
            if(selection.IsSelected.Value)return false;
            selection.Select();
        }else if((target.ControlType==ControlType.Button||target.ControlType==ControlType.ListItem)&&target.Patterns.Invoke.IsSupported)
            target.Patterns.Invoke.Pattern.Invoke();
        else return false;
        return true;
    }

    // Chromium can put the popup beside the settings button in the document.
    // Only accept a unique actionable None that appeared after opening this menu.
    static AutomationElement[] NoneOptions(AutomationElement root,int pid){
        var matches=new List<AutomationElement>();
        var walker=root.Automation.TreeWalkerFactory.GetRawViewWalker();
        foreach(var label in SettingsPage(root,pid).Where(e=>Offscreen(e)==false&&Named(e.Properties.Name.ValueOrDefault,None))){
            var node=label;
            for(int depth=0;depth<4&&node!=null&&Available(node,pid)&&Named(node.Name,None);depth++,node=walker.GetParent(node)){
                if(!node.Patterns.SelectionItem.IsSupported&&!node.Patterns.Invoke.IsSupported)continue;
                if(!matches.Any(item=>item.Equals(node)))matches.Add(node);
                break;
            }
        }
        return matches.ToArray();
    }
    static bool PersistentProfile(AutomationElement root,AutomationElement box,int pid,bool apply,Action guard){
        if(!ProfileButton(box))return Choice(box,pid,Profile,None,apply,guard);
        if(Named(box.Name,["menu selected Нет","menu selected None"]))return true;
        if(!apply)return false;
        var popup=box.Patterns.ExpandCollapse.Pattern;
        if(popup.ExpandCollapseState.Value!=ExpandCollapseState.Collapsed||NoneOptions(root,pid).Length!=0)return false;
        guard();
        bool selected=false;
        popup.Expand();
        try{
            Thread.Sleep(2000);
            for(int attempt=0;attempt<20;attempt++){
                guard();
                var options=NoneOptions(root,pid);
                if(options.Length==0){Thread.Sleep(500);continue;}
                if(options.Length!=1||popup.ExpandCollapseState.Value!=ExpandCollapseState.Expanded||
                    !ProfileButton(box)||!Automation.FreeWindowPolicy.SafeRoot(root,pid))return false;
                var option=options[0];
                guard();
                if(!Available(option,pid)||!Named(option.Name,None))return false;
                if(option.Patterns.SelectionItem.IsSupported)option.Patterns.SelectionItem.Pattern.Select();
                else option.Patterns.Invoke.Pattern.Invoke();
                selected=true;
                Thread.Sleep(2000);
                return true; // Caller re-reads the new settings button.
            }
            return false;
        }finally{
            if(!selected&&popup.ExpandCollapseState.Value==ExpandCollapseState.Expanded){guard();popup.Collapse();}
        }
    }

    static bool Choice(AutomationElement box,int pid,string[] labels,string[] target,bool apply,Action guard)
    {
        var expand=box.Patterns.ExpandCollapse.Pattern;
        if(expand.ExpandCollapseState.Value!=ExpandCollapseState.Collapsed)throw new Automation.UiaSupport.UnsupportedOperation();
        guard();
        if(!Labelled(box,pid,labels))throw new Automation.UiaSupport.UnsupportedOperation();
        expand.Expand();
        try{
            for(int i=0;i<6;i++){
                Thread.Sleep(350);
                var items=box.FindAllDescendants(cf=>cf.ByProcessId(pid).And(cf.ByControlType(ControlType.ListItem)).And(Labels(cf,target)));
                if(items.Length==0)continue;
                if(items.Length!=1||!Available(items[0],pid)||!Named(items[0].Name,target))break;
                if(!items[0].Patterns.SelectionItem.IsSupported)break;
                var selection=items[0].Patterns.SelectionItem.Pattern;
                if(selection.IsSelected.Value)return true;
                if(!apply)return false;
                guard();
                if(!Labelled(box,pid,labels)||!Available(items[0],pid)||!Named(items[0].Name,target))break;
                selection.Select();
                for(int wait=0;wait<6;wait++){
                    Thread.Sleep(350);
                    // Some providers destroy the option immediately after selection.
                    // A fresh control is always read again before reporting "applied".
                    if(expand.ExpandCollapseState.Value==ExpandCollapseState.Collapsed||selection.IsSelected.Value)return true;
                }
                return false;
            }
            throw new Automation.UiaSupport.UnsupportedOperation();
        }finally{
            if(expand.ExpandCollapseState.Value==ExpandCollapseState.Expanded){
                guard();
                if(Labelled(box,pid,labels))expand.Collapse();
            }
        }
    }

    static bool Enabled(AutomationElement control,int pid,bool apply,Action guard)
    {
        if(control.ControlType==ControlType.ComboBox)return Choice(control,pid,Lighting,Yes,apply,guard);
        var toggle=control.Patterns.Toggle.Pattern;
        var state=toggle.ToggleState.Value;
        if(state==ToggleState.On)return true;
        if(state!=ToggleState.Off)throw new Automation.UiaSupport.UnsupportedOperation();
        if(!apply)return false;
        guard();
        if(!Labelled(control,pid,Lighting)||toggle.ToggleState.Value!=ToggleState.Off)throw new Automation.UiaSupport.UnsupportedOperation();
        toggle.Toggle();
        Thread.Sleep(2000);
        return true; // Read back on the refreshed document, never on a detached button.
    }

    // Always invoked inside the isolated lighting worker. At most one mutation per option.
    internal static string Configure(int pid,long started,IntPtr hwnd,Func<bool> allowed,CancellationToken ct)
    {
        bool changed=false;
        string stage="navigation";
        try{
            using var self=Process.GetCurrentProcess();
            using var app=Process.GetProcessById(pid);
            void Guard(){
                ct.ThrowIfCancellationRequested();
                if(!allowed()||!LightingSetup.Interactive()||!ProcessMatches(app,self.SessionId)||app.StartTime.ToUniversalTime().Ticks!=started||
                    !MainWindow(hwnd,pid)||!IsWindowVisible(hwnd))throw new OperationCanceledException();
            }
            Guard();
            if(!GuestAppPilot.Trusted(app,"ghub",false)&&!UnsplitConsole.Matches(app))return "hub-session";
            using var automation=new UIA3Automation();
            var notice=new WhatsNew(automation,pid,hwnd,()=>{
                Guard();
                if(LocateWindow(self.SessionId)!=new VendorWindow(pid,hwnd))throw new WhatsNew.Blocked();
            });
            var total=Stopwatch.StartNew();
            stage="wdl-uncertain";
            void DeviceGuard(){
                Guard();
                if(LocateWindow(self.SessionId)!=new VendorWindow(pid,hwnd))throw new OperationCanceledException();
            }
            if(!DynamicLighting.Prepare(()=>SettingsPage(automation.FromHandle(hwnd),pid,notice),
                pid,hwnd,DeviceGuard,ct,out changed))return stage;
            stage="navigation";
            int moves=0;
            (AutomationElement Root,AutomationElement Control)? Find(bool profile,bool navigate=false){
                var wait=Stopwatch.StartNew();
                bool scrolled=false;
                while(total.Elapsed<TimeSpan.FromSeconds(55)&&wait.Elapsed<TimeSpan.FromSeconds(navigate&&moves==0?30:10)){
                    Guard();
                    var root=automation.FromHandle(hwnd);
                    var page=SettingsPage(root,pid,navigate?notice:null);
                    if(navigate&&page.Any(e=>e.ControlType is ControlType.Button or ControlType.CheckBox&&
                        Offscreen(e)==false&&e.Properties.IsEnabled.TryGetValue(out var enabled)&&!enabled&&
                        OptionLabel(e.Properties.Name.ValueOrDefault,Lighting))){
                        stage="lighting-disabled";
                        return null;
                    }
                    var control=Locate(page,pid,profile);
                    if(control!=null){
                        if(Available(control,pid))return (root,control);
                        if(!scrolled&&control.Patterns.ScrollItem.IsSupported){
                            Guard();
                            scrolled=true;
                            control.Patterns.ScrollItem.Pattern.ScrollIntoView();
                            Thread.Sleep(500);
                            continue;
                        }
                    }
                    if(navigate&&moves<2&&control==null&&NavigateSettings(page,pid,moves>0,Guard,out bool general)){
                        moves=general?2:moves+1;
                        wait.Restart();
                        Thread.Sleep(2000);
                    }else Thread.Sleep(400);
                }
                return null;
            }
            var light=Find(false,true);
            if(light==null)return stage=="lighting-disabled"?stage:moves==0?"navigation":"lighting-missing";
            stage="lighting-missing";
            bool enabled=Enabled(light.Value.Control,pid,false,Guard);
            stage="profile-missing";
            var profile=Find(true);
            if(profile==null)return stage;
            bool none=PersistentProfile(profile.Value.Root,profile.Value.Control,pid,false,Guard);
            Guard();
            if(enabled&&none)return changed?"applied":"ready";
            if(!enabled){
                stage="lighting-uncertain";
                light=Find(false);
                if(light==null)return "lighting-missing";
                changed=true;
                if(!Enabled(light.Value.Control,pid,true,Guard))return stage;
                light=Find(false);
                if(light==null||!Enabled(light.Value.Control,pid,false,Guard))return stage;
            }
            if(!none){
                stage="profile-uncertain";
                profile=Find(true);
                if(profile==null)return "profile-missing";
                changed=true;
                if(!PersistentProfile(profile.Value.Root,profile.Value.Control,pid,true,Guard))return stage;
            }
            stage="profile-uncertain";
            profile=Find(true);
            if(profile==null||!PersistentProfile(profile.Value.Root,profile.Value.Control,pid,false,Guard))return stage;
            stage="lighting-uncertain";
            light=Find(false);
            if(light==null||!Enabled(light.Value.Control,pid,false,Guard))return stage;
            Guard();
            return "applied";
        }
        catch(WhatsNew.Blocked e){return e.Code;}
        catch(OperationCanceledException){return changed?stage:"blocked";}
        catch(Exception e) when(Automation.UiaSupport.Unsupported(e)){return changed?stage:"unsupported";}
        catch{return stage;}
    }

    internal static void SelfTest()
    {
        UpdateSelfTest();
        WhatsNew.SelfTest();
        DynamicLighting.SelfTest();
        if(!RootVisible(null,true)||!RootVisible(false,true)||RootVisible(true,true)||
           RootVisible(null,false)||RootVisible(false,false)||RootVisible(true,false))
            throw new InvalidOperationException("G HUB native root visibility");
        if(!OptionLabel(" Управление\u00a0игровой  подсветкой. ",Lighting)||
           !ProfileButton("menu selected По умолчанию","dls-select dls-select--filled settings-select")||
           ProfileButton("Список языков","dls-select settings-select")||
           !OptionLabel("Управление игровой подсветкой.",Lighting)||!ProfileButton("menu selected Нет","dls-select settings-select")||
           ProfileButton("menu selected Нет","ProfilesSelect")||!Title("Logitech\u00a0G\u00a0HUB")||!SettingsIcon(ControlType.ListItem,"Общие настройки","settings")||
           SettingsIcon(ControlType.Text,"Общие настройки","settings")||SettingsIcon(ControlType.ListItem,"Общие настройки","home")||
           !Title("Logitech G HUB")||Title("Logitech G HUB Installer")||Title("G HUB Settings - Web")||
           !Named("УПРАВЛЕНИЕ ИГРОВОЙ ПОДСВЕТКОЙ",Lighting)||!Named("Allow games & applications to control illumination",Lighting)||
           !OptionLabel("Управление игровой подсветкой\r\nРазрешить играм и приложениям управлять подсветкой",Lighting)||
           Named("Автоматически отключать подсветку",Lighting)||Named("Системные уведомления",Lighting)||
           !Named("Настройки",SettingsTarget(["Устройства","Игры","Сообщество","Профили"],false))||
           Named("Настройки",SettingsTarget(["Устройства"],false))||SettingsTarget(["Устройства","Профили"],true).Length!=0||
           !Named("Общие",SettingsTarget(["Общие","Обновления","Настройки"],false))||
           SettingsTarget(["Настройки","Общие","Обновления","Общие настройки"],false).Length!=0||
           !Named("Нет",None)||Named("Рабочий стол: По умолчанию",Profile)||
           !Named("Постоянный профиль",Profile)||!Named("PERSISTENT PROFILE",Profile)||Named("Активный профиль",Profile)||
           !Named("ДА",Yes)||Named("Нет",Yes)||!Named("None",None)||Named("Имя · None",None)||Named("Settings",Settings)||
           Report("wdl-uncertain").Ok||Report("wdl-uncertain").Code!="wdl-uncertain"||
           Report("lighting-disabled").Ok||Report("lighting-disabled").Code!="lighting-disabled"||
           Report("custom").Ok||Report("custom").Message.Contains("custom")||!Report("ready").Ok||!Report("applied").Ok)
            throw new InvalidOperationException("G HUB selector boundaries");
        Console.WriteLine("PASS: fixed Logitech G HUB options, window and result allowlist");
    }
}
