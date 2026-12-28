using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using F5.Shared;
using System.Globalization;

namespace F5.AgentInternal;

internal static partial class MsiSettings {
    static readonly string[] Steady=["Постоянное свечение","Steady","No animation","NoAnimation","Static","Steady On"];

    static readonly string[] AllSync=["All Sync","Sync all","Sync all devices","Device sync","Синхронизация устройств",
        "Синхронизировать все","Синхронизировать все устройства","Общая синхронизация"];
    sealed class ZoneConflict(string code):InvalidOperationException {
        internal string Code {get;}=code;
    }

    /// <summary>Разрешает запись в одну зону только после подтверждения независимого управления платой и памятью.</summary>
    internal static string? ZoneBlock(bool bothSelected,ToggleState?[] switches){
        if(bothSelected||switches.Contains(ToggleState.On))return "zone-linked";
        return switches is [ToggleState.Off]?null:"zone-unknown";
    }
    static void RequireSeparateZones(AutomationElement root,int pid){
        var controls=root.FindAllDescendants(cf=>cf.ByProcessId(pid)
            .And(cf.ByControlType(ControlType.Button).Or(cf.ByControlType(ControlType.CheckBox))))
            .Where(e=>!e.IsOffscreen&&!e.Properties.IsPassword.ValueOrDefault).ToArray();
        static ToggleState? Read(AutomationElement e)=>e.IsEnabled&&e.Patterns.Toggle.IsSupported?
            e.Patterns.Toggle.Pattern.ToggleState.Value:null;
        bool On(string name)=>controls.Any(e=>Named(e.Name,[name])&&Read(e)==ToggleState.On);
        var toggles=controls.Where(e=>Named(e.Name,AllSync)).Select(Read).ToArray();
        if(ZoneBlock(On("Switch motherboard setting")&&On("Switch DRAM setting"),toggles) is {} issue)
            throw new ZoneConflict(issue);
    }

    static string ApplyColor(AutomationElement root,int pid,string hex,Action guard,bool memory=false){
        var target=memory?"Switch DRAM setting":"Switch motherboard setting";
        void Check(){
            guard();
            if(memory?!Lighting.MsiMemoryAllowed():!Lighting.MsiBoardAllowed())throw new OperationCanceledException();
        }
        if(!MaintenanceJobs.Valid(CommandId.RgbPc,hex)||!Automation.FreeWindowPolicy.SafeRoot(root,pid))return "unsupported";
        bool Visible(AutomationElement e)=>e.Properties.ProcessId.ValueOrDefault==pid&&!e.IsOffscreen&&!e.Properties.IsPassword.ValueOrDefault;
        AutomationElement[] All(ControlType type)=>root.FindAllDescendants(cf=>cf.ByProcessId(pid).And(cf.ByControlType(type)))
            .Where(Visible).ToArray();
        AutomationElement? One(ControlType type,string id)=>All(type).SingleOrDefault(e=>e.Properties.AutomationId.ValueOrDefault==id);
        bool GlobalOn()=>One(ControlType.CheckBox,"cb_MysticLight_OnOff")?.Patterns.Toggle.Pattern.ToggleState.Value==ToggleState.On;
        bool OnDevice(){
            var mb=All(ControlType.Button).SingleOrDefault(e=>Named(e.Name,[target]));
            return mb!=null&&mb.Patterns.Toggle.IsSupported&&mb.Patterns.Toggle.Pattern.ToggleState.Value==ToggleState.On;
        }

        Check();
        if(!GlobalOn())return "main";
        var board=All(ControlType.Button).SingleOrDefault(e=>Named(e.Name,[target]));
        if(memory&&board==null)return "absent";
        if(board==null||!board.IsEnabled||!board.Patterns.Toggle.IsSupported)return "profile";
        bool Ready()=>OnDevice()&&One(ControlType.ComboBox,"ComboBox_Style")!=null&&
            (One(ControlType.ComboBox,"ComboBox_Device")==null)==memory&&One(ControlType.Edit,"Text_ColorR")!=null;
        if(!Ready()){
            if(!SelectDevice(root,board,pid,Check))return "selector";
            Thread.Sleep(2000);
        }
        for(int i=0;i<20&&!Ready();i++){Check();Thread.Sleep(500);}
        if(!Ready())return "profile";
        bool Choose(string id,string[] labels,bool change){
            var box=One(ControlType.ComboBox,id);
            if(box==null||!box.IsEnabled||!box.Patterns.Selection.IsSupported)return false;
            bool Selected(){
                var selected=box.Patterns.Selection.Pattern.Selection.Value;
                return selected.Length==1&&selected[0].Properties.ProcessId.ValueOrDefault==pid&&Named(selected[0].Name,labels);
            }
            if(Selected())return true;
            if(!change||!box.Patterns.ExpandCollapse.IsSupported)return false;
            var popup=box.Patterns.ExpandCollapse.Pattern;
            if(popup.ExpandCollapseState.Value!=ExpandCollapseState.Collapsed)return false;
            Check();
            popup.Expand();
            try{
                Thread.Sleep(320);
                var item=box.FindAllDescendants(cf=>cf.ByProcessId(pid).And(cf.ByControlType(ControlType.ListItem)))
                    .SingleOrDefault(e=>Named(e.Name,labels));
                if(item==null||!item.IsEnabled||!item.Patterns.SelectionItem.IsSupported)return false;
                Check();
                if(!Named(item.Name,labels)||!OnDevice())return false;
                item.Patterns.SelectionItem.Pattern.Select();
                Thread.Sleep(320);
            }finally{
                if(popup.ExpandCollapseState.Value==ExpandCollapseState.Expanded){Check();popup.Collapse();}
            }
            return Selected();
        }

        string[] all=["SELECT ALL","Выбрать все","Все"];
        // On DRAM the device is a fixed model label (e.g. FURY Beast DDR5 RGB).
        // SELECT ALL is a motherboard-only selector.
        if(!memory&&!Choose("ComboBox_Device",all,true))return "profile";
        if(!Choose("ComboBox_Style",Steady,true))return "style";
        var channels=new[]{"Text_ColorR","Text_ColorG","Text_ColorB"};
        var values=Convert.FromHexString(hex[1..]).Select(v=>v.ToString(CultureInfo.InvariantCulture)).ToArray();
        AutomationElement? Field(int index){
            var field=One(ControlType.Edit,channels[index]);
            return field!=null&&field.IsEnabled&&field.Patterns.Value.IsSupported&&!field.Patterns.Value.Pattern.IsReadOnly.Value?field:null;
        }
        bool Matches()=>OnDevice()&&GlobalOn()&&(memory||Choose("ComboBox_Device",all,false))&&Choose("ComboBox_Style",Steady,false)&&
            Enumerable.Range(0,3).All(i=>Field(i)?.Patterns.Value.Pattern.Value.Value==values[i]);
        if(Enumerable.Range(0,3).Any(i=>Field(i)==null))return "fields";
        for(int i=0;i<3;i++){
            Check();
            if(!OnDevice()||Field(i) is not {} field)return "fields";
            field.Patterns.Value.Pattern.SetValue(values[i]);
            Thread.Sleep(150);
        }
        Check();
        var apply=One(ControlType.Button,"Button_Apply");
        if(apply==null||!apply.IsEnabled||!apply.Patterns.Invoke.IsSupported||!Matches())return "fields";
        Check();
        apply.Patterns.Invoke.Pattern.Invoke();
        Thread.Sleep(2000);
        Check();
        return Matches()?"applied":"uncertain";
    }
}
