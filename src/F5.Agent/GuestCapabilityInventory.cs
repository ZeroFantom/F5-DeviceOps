using System.Text.Json;

namespace F5.AgentInternal;

/// <summary>Статический инженерный инвентарь; не список фактически разрешённых действий.</summary>
internal static class GuestCapabilityInventory {
    // Snapshot of eligibility to propose an action, never a permission token.
    internal readonly record struct Availability(bool SessionReady,bool Gaming,bool NetworkTools,bool UiReady,bool DisplayChanges,bool PeripheralChanges,bool BrowserPilot=false) {
        internal bool CanOffer(string name){
            if(!SessionReady)return false;
            if(F5.Shared.GuestBrowserCommands.Pilot(name))return UiReady&&!Gaming&&BrowserPilot;
            if(GuestMcp.IsCatalogTool(name))return !GuestMcp.Network(name)||NetworkTools&&!Gaming;
            return GuestPlanner.IsPlanned(name)&&UiReady&&!Gaming&&
                (name!=GuestPlanner.DisplayPreview||DisplayChanges)&&
                (!GuestPlanner.IsPeripheral(name)||PeripheralChanges);
        }
    }
    static object Snapshot()=>new {
        schema=1,staticInventory=true,authorization=false,complete=false,
        capabilities=GuestMcp.CapabilityInventory().Concat(GuestPlanner.CapabilityInventory()).ToArray()
    };
    internal static void Export(TextWriter output)=>output.WriteLine(JsonSerializer.Serialize(Snapshot()));
    internal static void SelfTest(){
        var all=new Availability(true,false,true,true,true,true);
        var restricted=new Availability(true,false,false,true,false,false);
        var gaming=all with{Gaming=true};
        var unavailable=all with{SessionReady=false};
        var noUi=all with{UiReady=false};
        if(!all.CanOffer("warp_connect")||!all.CanOffer(GuestPlanner.DisplayPreview)||
            !all.CanOffer(GuestPlanner.RgbBrightness)||!restricted.CanOffer("open_browser")||
            restricted.CanOffer("warp_connect")||restricted.CanOffer(GuestPlanner.DisplayPreview)||
            restricted.CanOffer(GuestPlanner.PointerCheck)||gaming.CanOffer("warp_connect")||
            gaming.CanOffer(GuestPlanner.AudioCheck)||!gaming.CanOffer("open_browser")||
            unavailable.CanOffer("open_browser")||noUi.CanOffer(GuestPlanner.AudioCheck)||
            all.CanOffer("browser_wiki_search")||!(all with{BrowserPilot=true}).CanOffer("browser_wiki_search")||(gaming with{BrowserPilot=true}).CanOffer("browser_wiki_search")||
            all.CanOffer("restart-pc")||all.CanOffer("unknown"))
            throw new InvalidOperationException("Guest capability availability policy");
        using var buffer=new StringWriter();
        Export(buffer);
        using var doc=JsonDocument.Parse(buffer.ToString());
        var root=doc.RootElement;
        var entries=root.GetProperty("capabilities").EnumerateArray().ToArray();
        if(root.GetProperty("authorization").GetBoolean()||root.GetProperty("complete").GetBoolean()||
            entries.Length!=27||entries.Select(x=>x.GetProperty("name").GetString()).Distinct(StringComparer.Ordinal).Count()!=27||
            entries.Count(x=>x.GetProperty("mcpTool").GetBoolean())!=14||
            entries.Count(x=>x.GetProperty("transport").GetString()=="host-proposal")!=13||
            entries.Any(x=>x.GetProperty("confirmation").GetString()!="host-policy"))
            throw new InvalidOperationException("Guest capability inventory scope");
    }
}
