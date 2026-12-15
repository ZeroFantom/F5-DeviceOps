using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace F5.AgentInternal;

internal static partial class GHubSettings
{
    static readonly string[] Settings=["Настройки приложения","Настройки G HUB","App settings","Application settings","G HUB settings"];
    static readonly string[] Lighting=["Управление игровой подсветкой","Разрешить играм и приложениям управлять подсветкой",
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
        if(text!=null)return text.Properties.ProcessId.ValueOrDefault==pid&&text.ControlType==ControlType.Text&&Named(text.Name,labels);
        return Named(e.Name,labels);
    }

    sealed record Controls(AutomationElement Lighting,AutomationElement Profile);
    static Controls? Locate(AutomationElement window,int pid)
    {
        var elements=window.FindAllDescendants(cf=>cf.ByProcessId(pid).And(cf.ByControlType(ControlType.ComboBox)
            .Or(cf.ByControlType(ControlType.CheckBox)).Or(cf.ByControlType(ControlType.Button))));
        if(elements.Length>192)return null;
        var lighting=elements.Where(e=>(e.ControlType==ControlType.ComboBox||e.Patterns.Toggle.IsSupported)&&Labelled(e,pid,Lighting)).ToArray();
        var profile=elements.Where(e=>e.ControlType==ControlType.ComboBox&&Labelled(e,pid,Profile)).ToArray();
        return lighting.Length==1&&profile.Length==1 ? new(lighting[0],profile[0]) : null;
    }

    // Query only the named target beneath this ComboBox. Never enumerate account contents or profile names.
    static bool Choice(AutomationElement box,int pid,string[] labels,string[] target,bool apply,Action guard)
    {
        var expand=box.Patterns.ExpandCollapse.Pattern;
        if(expand.ExpandCollapseState.Value!=ExpandCollapseState.Collapsed)throw new Automation.UiaSupport.UnsupportedOperation();
        guard();
        if(!Labelled(box,pid,labels))throw new Automation.UiaSupport.UnsupportedOperation();
        expand.Expand();
        try{
            for(int i=0;i<6;i++){
                Thread.Sleep(65);
                var items=box.FindAllDescendants(cf=>cf.ByProcessId(pid).And(cf.ByControlType(ControlType.ListItem)).And(Labels(cf,target)));
                if(items.Length==0)continue;
                if(items.Length!=1||!Available(items[0],pid)||!Named(items[0].Name,target)||!items[0].Patterns.SelectionItem.IsSupported)break;
                var selection=items[0].Patterns.SelectionItem.Pattern;
                if(selection.IsSelected.Value)return true;
                if(!apply)return false;
                guard();
                if(!Labelled(box,pid,labels)||!Available(items[0],pid)||!Named(items[0].Name,target))break;
                selection.Select();
                for(int wait=0;wait<6;wait++){
                    Thread.Sleep(65);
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
            Thread.Sleep(65);
            if(toggle.ToggleState.Value==ToggleState.On)return true;
        }
        return false;
    }

    // Always invoked inside the isolated 12-second worker. At most one mutation per option.
    internal static string Configure(int pid,long started,IntPtr hwnd,Func<bool> allowed,CancellationToken ct)
    {
        bool changed=false;
        try{
            using var self=Process.GetCurrentProcess();
            using var app=Process.GetProcessById(pid);
            void Guard(){
                ct.ThrowIfCancellationRequested();
                if(!allowed()||!Idle()||!ProcessMatches(app,self.SessionId)||app.StartTime.ToUniversalTime().Ticks!=started||
                    !MainWindow(hwnd,pid)||!IsWindowVisible(hwnd))throw new OperationCanceledException();
            }
            Guard();
            using var automation=new UIA3Automation();
            var root=automation.FromHandle(hwnd);
            if(!Available(root,pid)||!Title(root.Name))return "unsupported";
            var pair=Locate(root,pid);
            if(pair==null){
                var buttons=root.FindAllDescendants(cf=>cf.ByProcessId(pid).And(cf.ByControlType(ControlType.Button)).And(Labels(cf,Settings)));
                if(buttons.Length!=1)return "unsupported";
                var button=buttons[0];
                Guard();
                if(!Available(button,pid)||!Named(button.Name,Settings)||!button.Patterns.Invoke.IsSupported)return "unsupported";
                button.Patterns.Invoke.Pattern.Invoke();
                for(int i=0;i<8&&pair==null;i++){
                    Thread.Sleep(170);
                    Guard();
                    pair=Locate(root,pid);
                }
            }
            if(pair==null)return "unsupported";
            Controls Current(){
                Guard();
                return Locate(root,pid)??throw new Automation.UiaSupport.UnsupportedOperation();
            }
            bool light=Enabled(pair.Lighting,pid,false,Guard);
            bool none=Choice(Current().Profile,pid,Profile,None,false,Guard);
            Guard();
            if(light&&none)return "ready";
            if(!none){
                changed=true;
                if(!Choice(Current().Profile,pid,Profile,None,true,Guard))return "uncertain";
            }
            if(!light){
                changed=true;
                if(!Enabled(Current().Lighting,pid,true,Guard))return "uncertain";
            }
            if(!Enabled(Current().Lighting,pid,false,Guard)||!Choice(Current().Profile,pid,Profile,None,false,Guard))return "uncertain";
            Guard();
            return "applied";
        }
        catch(OperationCanceledException){return changed?"uncertain":"blocked";}
        catch{return changed?"uncertain":"unsupported";}
    }

    internal static void SelfTest()
    {
        UpdateSelfTest();
        if(!Title("Logitech G HUB")||Title("Logitech G HUB Installer")||Title("G HUB Settings - Web")||
           !Named("УПРАВЛЕНИЕ ИГРОВОЙ ПОДСВЕТКОЙ",Lighting)||!Named("Allow games & applications to control illumination",Lighting)||
           !Named("Постоянный профиль",Profile)||!Named("PERSISTENT PROFILE",Profile)||Named("Активный профиль",Profile)||
           !Named("ДА",Yes)||Named("Нет",Yes)||!Named("None",None)||Named("Имя · None",None)||Named("Settings",Settings)||
           Report("custom").Ok||Report("custom").Message.Contains("custom")||!Report("ready").Ok||!Report("applied").Ok)
            throw new InvalidOperationException("G HUB selector boundaries");
        Console.WriteLine("PASS: fixed Logitech G HUB options, window and result allowlist");
    }
}
