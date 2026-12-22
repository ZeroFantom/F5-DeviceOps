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

    static bool Named(string? label,string[] labels)=>label is {Length:>0 and <=96}&&labels.Any(value=>Same(label.Trim(),value));
    static ConditionBase Labels(ConditionFactory cf,string[] labels)=>
        labels.Select(name=>(ConditionBase)cf.ByName(name,PropertyConditionFlags.IgnoreCase)).Aggregate((a,b)=>a.Or(b));
    static bool Available(AutomationElement e,int pid)=>e.Properties.ProcessId.ValueOrDefault==pid&&
        e.IsEnabled&&!e.IsOffscreen&&!e.Properties.IsPassword.ValueOrDefault;
    static bool Labelled(AutomationElement e,int pid,string[] labels)
    {
        if(!Available(e,pid))return false;
        // A labelled drop-down may use its current selection for Name. Never export its value.
        var text=e.Properties.LabeledBy.ValueOrDefault;
        if(text!=null)return text.Properties.ProcessId.ValueOrDefault==pid&&text.ControlType==ControlType.Text&&OptionLabel(text.Name,labels);
        return OptionLabel(e.Name,labels);
    }
    // G HUB may expose the option title and description as a single multiline name.
    static bool OptionLabel(string? text,string[] labels)=>text is {Length:>0 and <=96}&&Named(text.ReplaceLineEndings(" ").TrimEnd('.'),labels);

    static bool ProfileButton(string? name,string? css)=>name?.StartsWith("menu selected ",StringComparison.OrdinalIgnoreCase)==true&&
        css?.Split(' ').Contains("settings-select")==true;
    static bool ProfileButton(AutomationElement e)=>e.ControlType==ControlType.Button&&e.Patterns.ExpandCollapse.IsSupported&&
        ProfileButton(e.Name,e.Properties.ClassName.ValueOrDefault);
    sealed record Controls(AutomationElement Lighting,AutomationElement Profile);
    static Controls? Locate(AutomationElement window,int pid)
    {
        var elements=window.FindAllDescendants(cf=>cf.ByProcessId(pid).And(cf.ByControlType(ControlType.ComboBox)
            .Or(cf.ByControlType(ControlType.CheckBox)).Or(cf.ByControlType(ControlType.Button))));
        if(elements.Length>192)return null;
        var lighting=elements.Where(e=>(e.ControlType==ControlType.ComboBox||e.Patterns.Toggle.IsSupported)&&Labelled(e,pid,Lighting)).ToArray();
        var profile=elements.Where(e=>e.ControlType==ControlType.ComboBox&&Labelled(e,pid,Profile)).ToArray();
        if(profile.Length==0&&window.FindAllDescendants(cf=>cf.ByProcessId(pid).And(cf.ByControlType(ControlType.Text)).And(Labels(cf,Profile))).Count(e=>!e.IsOffscreen)==1)
            profile=elements.Where(e=>Available(e,pid)&&ProfileButton(e)).ToArray();
        return lighting.Length==1&&profile.Length==1 ? new(lighting[0],profile[0]) : null;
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
    static bool SettingsIcon(AutomationElement e)=>SettingsIcon(e.ControlType,e.Name,e.Properties.AutomationId.ValueOrDefault);
    static bool NavigateSettings(AutomationElement root,int pid,bool opened,Action guard,out bool general){
        general=false;
        var navigation=root.FindAllDescendants(cf=>cf.ByProcessId(pid).And(Labels(cf,
            [..Settings,..Gear,..General,..GeneralTitles,..HomeLabels,..UpdatePages])));
        if(navigation.Length>48)return false;
        var visible=navigation.Where(e=>!e.IsOffscreen&&!e.Properties.IsPassword.ValueOrDefault).ToArray();
        // The global settings icon and the General page heading share the same label.
        var content=visible.Where(e=>!SettingsIcon(e)).ToArray();
        var labels=SettingsTarget(content.Select(e=>e.Name).ToArray(),opened);
        var targets=content.Where(e=>e.ControlType is ControlType.Button or ControlType.TabItem or ControlType.ListItem)
            .Where(e=>Named(e.Name,labels)).ToArray();
        if(!opened&&labels.Length>0&&labels!=General&&targets.Length==0)
            targets=visible.Where(SettingsIcon).ToArray();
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
        foreach(var label in root.FindAllDescendants(cf=>cf.ByProcessId(pid).And(Labels(cf,None)))){
            var node=label;
            for(int depth=0;depth<4&&node!=null&&Available(node,pid)&&Named(node.Name,None);depth++,node=node.Parent){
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
                Thread.Sleep(2000);
                return true; // Caller re-reads the new settings button.
            }
            return false;
        }finally{
            if(popup.ExpandCollapseState.Value==ExpandCollapseState.Expanded){guard();popup.Collapse();}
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
        for(int i=0;i<6;i++){
            Thread.Sleep(350);
            if(toggle.ToggleState.Value==ToggleState.On)return true;
        }
        return false;
    }

    // Always invoked inside the isolated lighting worker. At most one mutation per option.
    internal static string Configure(int pid,long started,IntPtr hwnd,Func<bool> allowed,CancellationToken ct)
    {
        bool changed=false;
        try{
            using var self=Process.GetCurrentProcess();
            using var app=Process.GetProcessById(pid);
            void Guard(){
                ct.ThrowIfCancellationRequested();
                if(!allowed()||!LightingSetup.Interactive()||!ProcessMatches(app,self.SessionId)||app.StartTime.ToUniversalTime().Ticks!=started||
                    !MainWindow(hwnd,pid)||!IsWindowVisible(hwnd))throw new OperationCanceledException();
            }
            Guard();
            using var automation=new UIA3Automation();
            var root=automation.FromHandle(hwnd);
            if(!Available(root,pid)||!Title(root.Name)||UpdateDialog(root)||!Automation.FreeWindowPolicy.SafeRoot(root,pid))return "unsupported";
            var pair=Locate(root,pid);
            // The splash and the final page can share the same HWND.
            var wait=Stopwatch.StartNew();
            int moves=0;
            while(pair==null&&wait.Elapsed<TimeSpan.FromSeconds(moves==0?40:15)){
                Guard();
                if(moves<2&&NavigateSettings(root,pid,moves>0,Guard,out bool general)){
                    moves=general?2:moves+1;
                    wait.Restart();
                    Thread.Sleep(2000);
                }else Thread.Sleep(500);
                Guard();
                pair=Locate(root,pid);
            }
            if(pair==null)return "unsupported";
            Controls Current(){
                Guard();
                return Locate(root,pid)??throw new Automation.UiaSupport.UnsupportedOperation();
            }
            bool light=Enabled(pair.Lighting,pid,false,Guard);
            bool none=PersistentProfile(root,Current().Profile,pid,false,Guard);
            Guard();
            if(light&&none)return "ready";
            if(!none){
                changed=true;
                if(!PersistentProfile(root,Current().Profile,pid,true,Guard))return "uncertain";
            }
            if(!light){
                changed=true;
                if(!Enabled(Current().Lighting,pid,true,Guard))return "uncertain";
            }
            if(!Enabled(Current().Lighting,pid,false,Guard)||!PersistentProfile(root,Current().Profile,pid,false,Guard))return "uncertain";
            Guard();
            return "applied";
        }
        catch(OperationCanceledException){return changed?"uncertain":"blocked";}
        catch{return changed?"uncertain":"unsupported";}
    }

    internal static void SelfTest()
    {
        UpdateSelfTest();
        if(!OptionLabel("Управление игровой подсветкой.",Lighting)||!ProfileButton("menu selected Нет","dls-select settings-select")||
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
           Report("custom").Ok||Report("custom").Message.Contains("custom")||!Report("ready").Ok||!Report("applied").Ok)
            throw new InvalidOperationException("G HUB selector boundaries");
        Console.WriteLine("PASS: fixed Logitech G HUB options, window and result allowlist");
    }
}
