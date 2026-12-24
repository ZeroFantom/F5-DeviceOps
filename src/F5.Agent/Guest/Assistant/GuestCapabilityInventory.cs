using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using ToolIds = F5.Shared.DeviceOpsDefaults.Agent.GuestTools;
using System.Text.Json;

namespace F5.AgentInternal;

/// <summary>Статический инженерный инвентарь; не список фактически разрешённых действий.</summary>
internal static class GuestCapabilityInventory {
    // Snapshot of eligibility to propose an action, never a permission token.
    internal readonly record struct Availability(bool SessionReady,bool NetworkTools,bool UiReady,bool DisplayChanges,bool PeripheralChanges,bool BrowserPilot=false,bool RegionReady=false) {
        internal bool CanOffer(string name){
            if(!SessionReady||!RegionReady&&GuestMcp.RequiresRegion(name))return false;
            if(F5.Shared.GuestBrowserCommands.Pilot(name))return UiReady&&BrowserPilot;
            if(name==ToolIds.KeyboardRgb)return PeripheralChanges;
            if(GuestMcp.IsCatalogTool(name))return !GuestMcp.Network(name)||NetworkTools;
            return GuestPlanner.IsPlanned(name)&&UiReady&&
                (name!=GuestPlanner.DisplayPreview||DisplayChanges)&&
                (!GuestPlanner.IsPeripheral(name)||PeripheralChanges);
        }
    }
    internal static bool IsHelp(string text)=>text.Trim().TrimEnd('?','!','.').TrimEnd().ToLowerInvariant() is
        "возможности ai" or "возможности ии" or "что ты умеешь" or "какие инструменты доступны" or "какие у тебя есть инструменты" or "что ты можешь";
    static object Snapshot()=>new {
        schema=1,staticInventory=true,authorization=false,complete=false,
        capabilities=GuestMcp.CapabilityInventory().Concat(GuestPlanner.CapabilityInventory()).ToArray()
    };
    internal static void Export(TextWriter output)=>output.WriteLine(JsonSerializer.Serialize(Snapshot()));
    internal static void SelfTest(){
        var all=new Availability(true,true,true,true,true,RegionReady:true);
        var restricted=new Availability(true,false,true,false,false,RegionReady:true);
        var unavailable=all with{SessionReady=false};
        var noUi=all with{UiReady=false};
        if(!all.CanOffer("warp_connect")||!all.CanOffer(GuestPlanner.DisplayPreview)||
            !all.CanOffer(GuestPlanner.RgbBrightness)||!restricted.CanOffer("open_browser")||
            !all.CanOffer("rgb_keyboard")||restricted.CanOffer("rgb_keyboard")||
            restricted.CanOffer("warp_connect")||restricted.CanOffer(GuestPlanner.DisplayPreview)||
            restricted.CanOffer(GuestPlanner.PointerCheck)||!all.CanOffer(GuestPlanner.AudioCheck)||
            unavailable.CanOffer("open_browser")||noUi.CanOffer(GuestPlanner.AudioCheck)||
            all.CanOffer("browser_wiki_search")||!(all with{BrowserPilot=true}).CanOffer("browser_wiki_search")||
            (noUi with{BrowserPilot=true}).CanOffer("browser_wiki_search")||
            all.CanOffer(CommandId.RestartPc)||all.CanOffer("unknown"))
            throw new InvalidOperationException("Guest capability availability policy");
        var limited=GuestPlanner.AllowedSystem(restricted);
        var full=GuestPlanner.AllowedSystem(all with{BrowserPilot=true});
        if(!IsHelp("Что ты умеешь?")||IsHelp("Что ты умеешь? Открой сайт")||
            limited.Contains(GuestPlanner.PointerSet)||limited.Contains(GuestPlanner.DisplayPreview)||
            limited.Contains("browser_wiki_search")||limited.Contains("warp_connect")||
            !limited.Contains(GuestPlanner.AudioCheck)||!limited.Contains("open_browser")||
            limited.Contains("rgb_keyboard")||!full.Contains("rgb_keyboard")||!full.Contains("rgb_board")||!full.Contains("rgb_memory")||
            !full.Contains("browser_wiki_search")||!full.Contains("warp_connect")||
            GuestPlanner.AllowedSystem(all with{RegionReady=false}).Contains("warp_connect")||
            GuestPlanner.AllowedSystem(unavailable).Contains("open_browser")||
            !GuestProfile.Desktop.Fits(full,"Проверь микрофон",64,192)||
            !GuestProfile.Game.Fits(full,"Проверь микрофон",64,192))
            throw new InvalidOperationException("Guest planner permissions");
        using var buffer=new StringWriter();
        Export(buffer);
        using var doc=JsonDocument.Parse(buffer.ToString());
        var root=doc.RootElement;
        var entries=root.GetProperty("capabilities").EnumerateArray().ToArray();
        if(root.GetProperty("authorization").GetBoolean()||root.GetProperty("complete").GetBoolean()||
            entries.Length!=30||entries.Select(x=>x.GetProperty("name").GetString()).Distinct(StringComparer.Ordinal).Count()!=30||
            entries.Count(x=>x.GetProperty("mcpTool").GetBoolean())!=17||
            entries.Count(x=>x.GetProperty("transport").GetString()=="host-proposal")!=13||
            entries.Any(x=>x.GetProperty("confirmation").GetString()!="host-policy"))
            throw new InvalidOperationException("Guest capability inventory scope");
    }
}
