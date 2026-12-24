namespace F5.Shared;

/// <summary>Явный каталог MaintenanceJobs; метаданные не предоставляют разрешения на исполнение.</summary>
public static class MaintenanceCommandCatalog {
    public sealed record Descriptor(string Kind,string Executor,string Argument,string Route,int MaxTargets,int QueueMinutes,string Confirmation,bool Legacy=false);
    static Descriptor Agent(string kind,string argument="none",int targets=100,int minutes=30,string route="batch",bool legacy=false)
        =>new(kind,"agent",argument,route,targets,minutes,"host-policy",legacy);
    static Descriptor Service(string kind,string confirmation="host-policy",int targets=100,int minutes=30,string route="batch",string argument="none",bool legacy=false)
        =>new(kind,"service",argument,route,targets,minutes,confirmation,legacy);
    static readonly Descriptor[] Entries=[
        Agent("inventory",legacy:true),Agent("device-test",legacy:true),Agent("device-test-local",targets:1),
        Agent(BrowserAutomation.Verify,minutes:2),Agent(BrowserAutomation.YouTube,minutes:2),
        Agent(BrowserAutomation.Steam,minutes:2),Agent(BrowserAutomation.Discord,minutes:2),
        Agent("agent-fullscreen",minutes:2),Agent("rgb-pc","rgb"),Agent(OpenRgbMachine.Command,"rgb"),Agent(OpenRgbMachine.Board,"rgb"),Agent("rgb-mouse","rgb"),
        Agent(OpenRgbMachine.Ram,"rgb"),Agent(OpenRgbMachine.Both,"rgb"),
        Agent(MaintenanceJobs.MsiBoard,"rgb"),Agent(MaintenanceJobs.MsiRam,"rgb"),Agent(MaintenanceJobs.MsiBoth,"rgb"),
        Agent("rgb-setup-ghub",targets:1,minutes:3),Agent("rgb-setup-msi",targets:1,minutes:3),
        Agent("rgb-keyboard","rgb",1,2),Agent("rgb-keyboard-persist","rgb",minutes:2),Agent("rgb-keyboard-restore",targets:1,minutes:2),
        Agent("rgb-signal-on",targets:1,route:"signal-rgb"),Agent("rgb-signal-off",targets:1,route:"signal-rgb"),
        Agent("rgb-signal-brightness","brightness",targets:1,route:"signal-rgb"),
        Service("restart-pc","restart",minutes:2),Service("restart-firmware","restart",targets:1,minutes:2),
        Service("usb-reconnect-headset","servicing",1,2),Service("usb-reconnect-mouse","servicing",1,2),
        Service("usb-reconnect-keyboard","servicing",1,2),
        Service("update-keyboard-check","servicing",1,2),Service("update-keyboard-cache","servicing",1,2),
        Service(MaintenanceJobs.KeyboardInstall,"installation",1,2),
        Service("fix-boot-diagnose"),Service("fix-storage-health"),Service("fix-windows-diagnose"),
        Service("fix-windows-chkdsk-read","servicing",1,2),Service("fix-windows-sfc-verify","servicing",1,2),
        Service("fix-windows-dism-check","servicing",1,2),Service("fix-windows-dism-scan","servicing",1,2),
        Service("fix-windows-dism-restore","servicing",1,2),Service("fix-windows-sfc-repair","servicing",1,2),
        Service("network-stop-zapret","network",minutes:2),Service("network-stop-warp","network",minutes:2),Service("network-stop-both","network",minutes:2),
        Service("fix-apex-warp","network"),Service("fix-network-stage-zapret","installation"),Service("fix-apex-network","network"),
        Service("fix-apex-network-restart","network"),Service("fix-browser-privacy"),Service("fix-apex-diagnose"),Service("fix-game-network-diagnose"),
        Service("fix-browser-privacy-rollback","host-policy",1,2,"browser-privacy/rollback","guid"),
        Service("preparation-recheck",targets:1,route:"preparation-recheck"),
        Service(BrowserModes.OverrideCommand),Service("browser-normal",legacy:true),Service("browser-private",legacy:true),Service("browser-no-private",legacy:true),
        Service("update-ghub"),Service("update-nvidia-app"),Service("update-nvidia-driver"),Service("update-nvidia-check"),Service("update-software-scan"),
        Service(MaintenanceJobs.Faceit,"installation",1,minutes:3),
        Service(RgbSdkProvisioning.Command,"installation",1),
        Service("update-steam","installation",1,legacy:true),
        ..DesktopApps.Kinds.Select(k=>Service(k,DesktopApps.Network(k)?"network":DesktopApps.Upgrade(k)?"installation":"host-policy",1,2)),
        ..LauncherWorkflow.Products.Select(x=>Service("update-launcher-"+x.Key,"installation",1)),
        ..BrowserModes.Browsers.Select(x=>x.Key).Append("all").SelectMany(x=>new[]{Service("browser-"+x+"-force"),Service("browser-"+x+"-normal")})
    ];
    static readonly Dictionary<string,Descriptor> ByKind=Entries.ToDictionary(x=>x.Kind,StringComparer.Ordinal);
    public static Descriptor? Find(string? kind)=>kind==null?null:ByKind.GetValueOrDefault(kind);
    public static Descriptor[] List()=>Entries.ToArray();
    public static bool Valid(string? kind,string? argument)=>Find(kind)?.Argument switch{
        "none"=>argument==null,
        "guid"=>Guid.TryParseExact(argument,"N",out _),
        "rgb"=>argument is {Length:7}&&argument[0]=='#'&&argument.Skip(1).All(Uri.IsHexDigit),
        "brightness"=>int.TryParse(argument,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var brightness)&&brightness is >=0 and <=100,
        _=>false
    };
}
