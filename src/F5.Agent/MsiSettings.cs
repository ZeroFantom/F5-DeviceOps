using System.Diagnostics;
using F5.Shared;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace F5.AgentInternal;

// This runs only inside the time-limited recovery UIA worker.
internal static partial class MsiSettings {
    static readonly string[] Master=["Mystic Light","Mystic Light main switch","Включить Mystic Light"];
    static readonly string[] Overwrite=["Стороннее RGB","Third party RGB","Third-party RGB",
        "Функция Mystic light выполняет перезапись стороннего ПО RGB после перезапуска системы",
        "Mystic Light will overwrite third party RGB software after system restart"];
    static readonly string[] Tab=["Tab Mystic Light Setting","Настройка Mystic Light","Настройки Mystic Light","Mystic Light Setting","Mystic Light Settings"];
    static bool Named(string? label,string[] names)=>label!=null&&names.Contains(label.ReplaceLineEndings(" ").Trim().TrimEnd('.'),StringComparer.OrdinalIgnoreCase);
    internal static string Configure(int pid,long started,IntPtr hwnd,Func<bool> allowed,CancellationToken ct,bool tray,string? color=null,string? targetKind=null){
        try{
            using var app=Process.GetProcessById(pid);
            if(!GuestAppPilot.Trusted(app,"msi",true))return "unsupported";
            bool background=MaintenanceJobs.MsiBackground(targetKind);
            targetKind=MaintenanceJobs.MsiZone(targetKind);
            void Guard(){
                ct.ThrowIfCancellationRequested();
                if(!allowed()||background&&!BackgroundWindow(hwnd,pid)||app.HasExited||app.StartTime.ToUniversalTime().Ticks!=started||
                    (GuestAppPilot.Active("msi",out var owner)!=hwnd||owner!=pid)&&!GuestAppPilot.MsiWindow(hwnd,pid))throw new OperationCanceledException();
            }
            Guard();
            using var automation=new UIA3Automation();
            var root=automation.FromHandle(hwnd);
            bool Matches(AutomationElement e,string[] labels,bool toggle){
                if(e.Properties.ProcessId.ValueOrDefault!=pid||!e.IsEnabled||!background&&e.IsOffscreen||e.Properties.IsPassword.ValueOrDefault||
                   toggle!=e.Patterns.Toggle.IsSupported)return false;
                if(!toggle&&!e.Patterns.SelectionItem.IsSupported&&!e.Patterns.Invoke.IsSupported)return false;
                if(labels==Master&&e.Properties.AutomationId.ValueOrDefault=="cb_MysticLight_OnOff"&&Named(e.Name,["Global switch"]))return true;
                var text=e.Properties.LabeledBy.ValueOrDefault;
                return Named(e.Name,labels)||text!=null&&text.Properties.ProcessId.ValueOrDefault==pid&&Named(text.Name,labels);
            }
            AutomationElement? Find(string[] labels,bool toggle){
                var controls=root.FindAllDescendants(cf=>cf.ByProcessId(pid)).Where(e=>Matches(e,labels,toggle)).Take(2).ToArray();
                return controls.Length==1?controls[0]:null;
            }
            bool Navigate(string[] names){
                var e=Find(names,false);
                if(e==null)return false;
                Guard();
                if(!Matches(e,names,false))return false;
                if(e.Patterns.SelectionItem.IsSupported)e.Patterns.SelectionItem.Pattern.Select();
                else e.Patterns.Invoke.Pattern.Invoke();
                Thread.Sleep(2000);
                return true;
            }
            bool changed=false;
            bool Set(string[] labels,ToggleState desired){
                var e=Find(labels,true);
                if(e==null)return false;
                var toggle=e.Patterns.Toggle.Pattern;
                var before=toggle.ToggleState.Value;
                if(before==desired)return true;
                if(before==ToggleState.Indeterminate)return false;
                Guard();
                if(!Matches(e,labels,true)||toggle.ToggleState.Value!=before)return false;
                toggle.Toggle();
                changed=true;
                for(int i=0;i<8;i++){
                    Thread.Sleep(120);
                    Guard();
                    if(Find(labels,true)?.Patterns.Toggle.Pattern.ToggleState.Value==desired)return true;
                }
                return false;
            }
            if(tray){
                string[] minimize=["Кнопка «Закрыть» должна свернуть MSI Center на панель задач",
                    "Кнопка «Закрыть» должна свернуть MSI Center на панель задач.",
                    "Minimize MSI Center to system tray when closing","Minimize MSI Center to tray when closing"];
                if(Find(minimize,true)==null)Navigate(["Настройки","Settings"]);
                if(!Set(minimize,ToggleState.On))return "unsupported";
                Guard();
                return "ready";
            }
            bool Wait(Func<bool> ready){
                for(int i=0;i<24;i++){Guard();root=automation.FromHandle(hwnd);if(ready())return true;Thread.Sleep(500);}
                return false;
            }
            string[] features=["Функции","Features"];
            if(!Wait(()=>Find(Master,true)!=null||Find(features,false)!=null))
                return root.FindFirstDescendant(cf=>cf.ByProcessId(pid))==null?"empty-tree":"navigation";
            if(Find(Master,true)==null){
                if(!Navigate(features)||!Wait(()=>Find(Master,true)!=null||Find(["Mystic Light"],false)!=null))return "features";
                if(Find(Master,true)==null&&!Navigate(["Mystic Light"]))return "features";
                if(!Wait(()=>Find(Master,true)!=null))return "module";
            }
            if(color!=null){
                if(Find(Master,true)?.Patterns.Toggle.Pattern.ToggleState.Value!=ToggleState.On)return "main";
                bool TabsReady()=>Find(["Switch motherboard setting"],true)!=null||Find(["Switch DRAM setting"],true)!=null;
                if(!TabsReady()&&(!Navigate(["Profile 1","Профиль 1"])||!Wait(TabsReady)))return "tabs";
                if(targetKind==MaintenanceJobs.MsiRam){
                    if(!Lighting.MsiMemoryAllowed())return "memory-locked";
                    var ram=ApplyColor(root,pid,color,Guard,background,true);
                    return ram=="applied"?"memory":ram;
                }
                if(!Lighting.MsiBoardAllowed())return "board-locked";
                var result=ApplyColor(root,pid,color,Guard,background);
                if(result!="applied")return result;
                if(targetKind==MaintenanceJobs.MsiBoard)return "board";
                if(!Lighting.MsiMemoryAllowed())return "board-only";
                try{
                    return ApplyColor(root,pid,color,Guard,background,true) switch{
                        "applied"=>"board-memory","absent"=>"board-absent",_=>"board-incomplete"
                    };
                }catch{return "board-incomplete";}
            }
            if(!Set(Master,ToggleState.On))return "main";
            if(Find(Overwrite,true)==null&&Navigate(Tab))Wait(()=>Find(Overwrite,true)!=null);
            if(!Set(Overwrite,ToggleState.Off))return "overwrite";
            Guard();
            if(Find(Master,true)?.Patterns.Toggle.Pattern.ToggleState.Value!=ToggleState.On)return "main";
            return changed?"applied":"ready";
        }catch{return "uncertain";}
    }
}
