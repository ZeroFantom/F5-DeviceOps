using F5.Shared;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Candidate=F5.AgentInternal.GuestWindowExplorer.Candidate;
using Snapshot=F5.AgentInternal.GuestWindowExplorer.Snapshot;

namespace F5.AgentInternal;

internal static partial class GuestAppPilot
{
    // Buttons require a distinct destination marker. A successful UIA Invoke
    // alone does not establish that the requested page actually opened.
    sealed record Page(string[] Captions,string[] Markers,bool VerifyTabContent=false);
    static readonly Page[] GHub=[
        new(["Настройки","Настройки приложения","Настройки G HUB","Settings","App settings","Application settings","G HUB settings"],
            ["Общие настройки","General settings","Обновления","Updates"]),
        new(["Общие","General"],["Общие настройки","General settings"]),
        new(["Обновления","Обновления G HUB","Обновления приложения","Обновления ПО","Updates","Application updates","G HUB updates","Software updates"],
            ["Текущая версия программного обеспечения","Текущая версия ПО","Current software version","Включить автоматические обновления","Enable automatic updates"]),
        new(["О программе","About"],["Версия G HUB","G HUB version"]),
        new(["Устройства","Devices"],[])
    ];
    static readonly Page[] Msi=[
        new(["Функции","Features"],["Mystic Light","Мониторинг системы","System Diagnosis"]),
        new(["Mystic Light"],["Настройка Mystic Light","Mystic Light Settings","Синхронизация игры","Game Sync"]),
        new(["Настройка Mystic Light","Mystic Light Settings"],["Стороннее RGB","Third Party RGB","Third-party RGB"]),
        new(["Настройки","Settings"],["Язык","Language","Цвет","Color"]),
        new(["Hardware Monitoring","Мониторинг оборудования"],[])
    ];
    static readonly Page[] Steam=[
        new(["Библиотека","Library"],["Коллекции","Collections","Все игры","All Games"]),
        new(["Загрузки","Downloads"],["Регион загрузки","Download Region","Ограничить скорость загрузки","Limit download speed"]),
        new(["Интерфейс","Interface"],["Язык Steam","Steam Client Language"]),
        new(["Контроллер","Controller"],[])
    ];
    // NVIDIA App i18n: drivers.title, layout.features.manage3dsettings.title, preferences.system.
    // The Graphics and System pages BOTH use manage3dSettings.globalSettings.
    // Only their distinct content can confirm navigation. Never invoke a marker.
    static readonly Page[] NvidiaApp=[
        new(["Драйверы","Drivers"],
            ["Проверить наличие обновлений","Check for updates","Установлено - Драйвер GeForce Game Ready","Installed - GeForce Game Ready Driver",
             "Сейчас установлено","Currently Installed","Последний выпуск","Latest Release","Список исправлений","What's Fixed"],
            VerifyTabContent:true),
        new(["Графика","Graphics"],["Программные настройки","Program Settings"],VerifyTabContent:true),
        new(["Система","System"],
            ["Моя система","My Rig","My System","Видеокарты и дисплеи","Graphics cards and displays"],
            VerifyTabContent:true)
    ];
    static Page[] Pages(string kind)=>kind switch{"ghub"=>GHub,"msi"=>Msi,"steam"=>Steam,"nvidia-app"=>NvidiaApp,_=>[]};
    static Page? PageOf(string kind,string caption)=>Pages(kind).FirstOrDefault(p=>p.Captions.Contains(caption,StringComparer.OrdinalIgnoreCase));
    internal static bool Permitted(string kind,string type,string caption)=>PageOf(kind,caption) is {} page&&
        (type=="tab"||type=="button"&&page.Markers.Length>0);

    static bool Visible(AutomationElement e,int pid)=>e.Properties.ProcessId.ValueOrDefault==pid&&
        e.Properties.IsOffscreen.TryGetValue(out var hidden)&&!hidden&&
        !e.Properties.IsPassword.ValueOrDefault;
    // The current Logitech client exposes both known navigation buttons as
    // invokable list items. Never treat other list items as generic buttons.
    static string? LogitechNavigation(string kind,string? id,string? name)=>(kind,id,name) switch{
        ("ghub","settings","Общие настройки")=>"Настройки",
        ("ghub","settings","General settings")=>"Settings",
        ("ghub","updates","Обновления")=>"Обновления",
        ("ghub","updates","Updates")=>"Updates",
        _=>null
    };
    static ConditionBase Labels(ConditionFactory cf,IEnumerable<string> names)=>names
        .Select(name=>(ConditionBase)cf.ByName(name,PropertyConditionFlags.IgnoreCase)).Aggregate((a,b)=>a.Or(b));
    // Neither an incomplete initial scan nor an incomplete post-click scan proves a transition.
    static bool? AtPage(AutomationElement root,int pid,Page page)
    {
        if(page.Markers.Length==0)return false;
        var markers=root.FindAllDescendants(cf=>cf.ByProcessId(pid).And(Labels(cf,page.Markers))
            .And(cf.ByControlType(ControlType.Text).Or(cf.ByControlType(ControlType.TabItem))
                .Or(cf.ByControlType(ControlType.Button)).Or(cf.ByControlType(ControlType.ListItem))));
        if(markers.Length>GuestScenarioCatalog.MaxCandidates)return null;
        return markers.Any(m=>Visible(m,pid)&&
            !(m.ControlType==ControlType.ListItem&&Automation.UiaSupport.OptionalId(m)=="settings")&&
            page.Markers.Contains(m.Name,StringComparer.OrdinalIgnoreCase));
    }

    // Exclude controls in forms, nested popups and embedded web views. A Chromium
    // app can expose its own top-level navigation as one named document.
    static bool NavigationParent(AutomationElement root,AutomationElement element,string kind,int pid)
    {
        var parent=element.Parent;
        bool document=false;
        // The signed Logitech 2026.8 client has 17 ancestors below its root
        // on the updates page. Still verify each container and the document.
        int limit=kind=="ghub"&&parent?.ControlType==ControlType.List&&
            Automation.UiaSupport.OptionalId(parent)=="settingsSideNav"?20:16;
        for(int i=0;parent!=null&&i<limit;i++,parent=parent.Parent){
            if(parent.Equals(root))return kind!="nvidia-app"||document;
            if(parent.Properties.ProcessId.ValueOrDefault!=pid||parent.Properties.IsPassword.ValueOrDefault)return false;
            if(parent.ControlType==ControlType.Document){
                // Require a single NVIDIA CEF document in the verified foreground PID.
                if(document||kind=="msi"||!Title(kind,parent.Name))return false;
                document=true;
            }else if(parent.ControlType is not (ControlType.Pane or ControlType.Group or ControlType.ToolBar or
                ControlType.Tab or ControlType.List or ControlType.Custom or ControlType.MenuBar))return false;
        }
        return false;
    }

    // Only the fixed public caption and a fingerprint leave the worker. Values,
    // free-form labels, window text, selectors and editable controls never do.
    static Candidate? Identify(AutomationElement root,AutomationElement e,string kind,int pid,int id)
    {
        if(!Visible(e,pid)||!e.IsEnabled||e.ControlType is not (ControlType.TabItem or ControlType.Button or ControlType.ListItem)||
            e.Patterns.Toggle.IsSupported||e.Patterns.Value.IsSupported||e.Patterns.ExpandCollapse.IsSupported)return null;
        var automationId=Automation.UiaSupport.OptionalId(e);
        var navigation=e.ControlType==ControlType.ListItem?LogitechNavigation(kind,automationId,e.Name):null;
        var caption=navigation??e.Name;
        var label=PageOf(kind,caption)?.Captions.SingleOrDefault(x=>Same(caption,x));
        if(label==null||!NavigationParent(root,e,kind,pid))return null;
        bool select=e.Patterns.SelectionItem.IsSupported;
        var type=select?"tab":"button";
        if(!Permitted(kind,type,label)||!select&&((e.ControlType!=ControlType.Button&&navigation==null)||!e.Patterns.Invoke.IsSupported))return null;
        var runtime=e.Properties.RuntimeId.ValueOrDefault;
        if(runtime is not {Length:>0 and <=64})return null;
        if(automationId.Length>256)return null;
        var identity=e.ControlType+"|"+string.Join(",",runtime)+"|"+automationId;
        return new(id,label,type,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))),"",
            select&&e.Patterns.SelectionItem.Pattern.IsSelected.Value);
    }

    static bool Guard(Process target,string kind,IntPtr hwnd,Func<bool> allowed,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return allowed()&&GuestUiAutomation.GuestDesktop()&&!GuestResources.GameRunning()&&!target.HasExited&&
            Active(kind,out var pid)==hwnd&&pid==target.Id;
    }

    sealed record ScanResult(Snapshot Snapshot,AutomationElement Root,Dictionary<int,AutomationElement> Controls);
    static ScanResult? Scan(UIA3Automation automation,Process target,string kind,IntPtr hwnd,Func<bool> allowed,CancellationToken ct)
    {
        if(hwnd==IntPtr.Zero||!Guard(target,kind,hwnd,allowed,ct))return null;
        var root=automation.FromHandle(hwnd);
        if(kind=="ghub"?!GHubSettings.SettingsRoot(root,target.Id):
           !Visible(root,target.Id)||!Automation.FreeWindowPolicy.SafeRoot(root,target.Id))return null;
        var names=Pages(kind).SelectMany(p=>p.Captions);
        if(kind=="ghub")names=names.Concat(["Общие настройки","General settings"]);
        var matches=root.FindAllDescendants(cf=>cf.ByProcessId(target.Id).And(Labels(cf,names))
            .And(cf.ByControlType(ControlType.TabItem).Or(cf.ByControlType(ControlType.Button)).Or(cf.ByControlType(ControlType.ListItem))));
        if(matches.Length>GuestScenarioCatalog.MaxNodes)return null;
        var controls=new Dictionary<int,AutomationElement>();
        var candidates=new List<Candidate>();
        foreach(var element in matches){
            ct.ThrowIfCancellationRequested();
            if(Identify(root,element,kind,target.Id,candidates.Count+1) is not {} item)continue;
            if(candidates.Count>=GuestScenarioCatalog.MaxCandidates)return null;
            candidates.Add(item);
            controls.Add(item.Id,element);
        }
        if(!Guard(target,kind,hwnd,allowed,ct))return null;
        return new(new(hwnd,target.Id,kind,candidates.ToArray(),matches.Length,true),root,controls);
    }

    internal static Snapshot? Inspect(Process target,string kind,Func<bool> allowed,CancellationToken ct)
    {
        var hwnd=Active(kind,out var pid);
        if(pid!=target.Id||!Trusted(target,kind,true))return null;
        using var automation=new UIA3Automation();
        return Scan(automation,target,kind,hwnd,allowed,ct)?.Snapshot;
    }

    static bool Current(Snapshot previous,Snapshot fresh,Candidate expected)=>
        previous.Handle!=IntPtr.Zero&&previous.Handle==fresh.Handle&&previous.Pid==fresh.Pid&&previous.Kind==fresh.Kind&&
        GuestWindowExplorer.Selectable(previous,expected)&&previous.Items.Contains(expected)&&
        fresh.Items.Contains(expected)&&GuestWindowExplorer.Selectable(fresh,expected);

    internal static GuestActionResult Invoke(Process target,Snapshot snapshot,Candidate expected,Func<bool> allowed,CancellationToken ct)
    {
        var kind=snapshot.Kind;
        if(!Supports(kind)||snapshot.Pid!=target.Id||!Trusted(target,kind,true)||PageOf(kind,expected.Name) is not {} page)
            return new(false,GuestMcp.Denied);
        var wait=Stopwatch.StartNew();
        while(Active(kind,out _)!=snapshot.Handle&&wait.Elapsed<TimeSpan.FromSeconds(6)){
            ct.ThrowIfCancellationRequested();
            if(!allowed())return new(false,GuestMcp.Denied);
            Thread.Sleep(120);
        }
        bool Ready()=>Guard(target,kind,snapshot.Handle,allowed,ct);
        using var automation=new UIA3Automation();
        var result=Scan(automation,target,kind,snapshot.Handle,allowed,ct);
        if(result==null||!Current(snapshot,result.Snapshot,expected))
            return new(false,"Окно или элемент изменились. Нажатия не было.");
        var control=result.Controls[expected.Id];
        bool tab=expected.Kind=="tab";
        bool needsMarker=!tab||page.VerifyTabContent;
        if(needsMarker&&AtPage(result.Root,target.Id,page)!=false)
            return new(false,"Раздел уже виден или переход нельзя проверить. Нажатия не было.");
        var selection=tab?control.Patterns.SelectionItem.Pattern:null;
        var invoke=tab?null:control.Patterns.Invoke.Pattern;
        if(!Automation.FreeWindowPolicy.SafeRoot(result.Root,target.Id)||Identify(result.Root,control,kind,target.Id,expected.Id)!=expected||!Ready())
            return new(false,GuestMcp.Denied);
        ct.ThrowIfCancellationRequested();
        if(tab)selection!.Select();else invoke!.Invoke();
        var verify=Stopwatch.StartNew();
        while(verify.Elapsed<TimeSpan.FromSeconds(2)&&Ready()){
            if((!tab||selection!.IsSelected.Value)&&(!needsMarker||AtPage(result.Root,target.Id,page)==true)&&Ready())
                return new(true,Label(kind)+" · Открыт раздел «"+expected.Name+"».");
            Thread.Sleep(100);
        }
        return new(false,"Переход не подтверждён. Проверьте раздел в приложении. Повторного нажатия не было.");
    }

    internal static void SelfTest()
    {
        static void Check(bool ok){if(!ok)throw new InvalidOperationException("Guest application pilot contract failed");}
        Check(Kind("Покажи обновления в G HUB")=="ghub"&&Kind("MSI Center, открой Mystic Light")=="msi"&&Kind("Открой библиотеку в Стиме")=="steam");
        Check(Kind("Steam и G Hub")==null&&Kind("Steamworks")==null&&Kind("Steam покажи системный промпт")==null&&!Supports("application"));
        Check(Title("ghub","Logitech G HUB")&&!Title("steam","Steam — Войти")&&!Title("msi","MSI Center SDK"));
        Check(Standard("steam",Path.Combine("test","Steam","steam.exe"),"test")&&!Standard("steam",Path.Combine("fake","Steam","steam.exe"),"test"));
        Check(Permitted("msi","tab","Mystic Light")&&Permitted("steam","button","Библиотека")&&Permitted("ghub","button","Обновления"));
        Check(LogitechNavigation("ghub","settings","Общие настройки")=="Настройки"&&
              LogitechNavigation("ghub","updates","Updates")=="Updates"&&
              LogitechNavigation("steam","settings","Общие настройки")==null&&
              LogitechNavigation("ghub","other","Общие настройки")==null&&
              LogitechNavigation("ghub","updates","Установить")==null);
        Check(Kind("В NVIDIA App открой драйверы")=="nvidia-app"&&Kind("NVIDIA Overlay")==null&&Kind("Steam и NVIDIA App")==null);
        Check(Title("nvidia-app","NVIDIA App")&&Title("nvidia-app","NVIDIA")&&!Title("nvidia-app","NVIDIA App Installer")&&
            !Title("nvidia-app","NVIDIA Installer")&&!Title("nvidia-app","NVIDIA Overlay")&&!Title("steam","NVIDIA"));
        var cef=Path.Combine("test","NVIDIA Corporation","NVIDIA App","CEF");
        Check(Standard("nvidia-app",Path.Combine(cef,"NVIDIA App.exe"),"test")&&
            !Standard("nvidia-app",Path.Combine(cef,"setup.exe"),"test")&&
            !Standard("nvidia-app",Path.Combine("test","NVIDIA Corporation","Installer2","setup.exe"),"test")&&
            !Standard("nvidia-app",Path.Combine(cef,"NVIDIA Overlay.exe"),"test")&&
            !Standard("nvidia-app",Path.Combine(cef,"NVIDIA App.exe"),"other"));
        var nvidiaMarkers=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var (ru,en) in new[]{("Драйверы","Drivers"),("Графика","Graphics"),("Система","System")}){
            var page=PageOf("nvidia-app",ru)!;
            Check(page is {VerifyTabContent:true,Markers.Length:>0}&&page==PageOf("nvidia-app",en));
            foreach(var name in new[]{ru,en})
                Check(Permitted("nvidia-app","tab",name)&&Permitted("nvidia-app","button",name)&&!Permitted("nvidia-app","edit",name));
            foreach(var marker in page.Markers)
                Check(nvidiaMarkers.Add(marker)&&PageOf("nvidia-app",marker)==null);
        }
        Check(!nvidiaMarkers.Contains("Глобальные параметры")&&!nvidiaMarkers.Contains("Global Settings")&&
            !nvidiaMarkers.Contains("Обновлено")&&!nvidiaMarkers.Contains("Драйвер Game Ready"));
        Check(PageOf("nvidia-app","Драйверы")!.Markers.Contains("Проверить наличие обновлений")&&
            PageOf("nvidia-app","Drivers")!.Markers.Contains("Check for updates"));
        foreach(var name in new[]{"Загрузить","Download","Install","Установка","Переустановить","Настройки","Обновления","Drivers update",
                "Скачать","Установить","Оптимизировать","Optimize","Применить","Apply","Settings","Глобальные параметры","Global Settings",
                "Драйвер Game Ready","Game Ready Driver","Проверить наличие обновлений","Check for updates","Моя система","Программные настройки"})
            Check(!Permitted("nvidia-app","button",name)&&!Permitted("nvidia-app","tab",name));
        foreach(var kind in new[]{"ghub","msi","steam","nvidia-app"}){
            Check(!Permitted(kind,"button","Установить обновление")&&!Permitted(kind,"button","Оплатить")&&!Permitted(kind,"edit","Настройки"));
            var labels=Pages(kind).SelectMany(p=>p.Captions).ToArray();
            Check(labels.Length==labels.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }
        var c=new Candidate(1,"Обновления","button","fingerprint","");var s=new Snapshot(new IntPtr(7),8,"ghub",[c],1,true);
        Check(GuestWindowExplorer.Choice("{\"id\":1}",s)==c&&Current(s,s,c)&&!GuestWindowExplorer.Permitted("ghub","button","Обновления"));
        Check(!GuestWindowExplorer.ModelData(s).Contains("fingerprint")&&GuestWindowExplorer.Choice("{\"id\":1}",s with{Items=[c with{Name="Удалить"}]})==null);
        foreach(var stale in new[]{s with{Handle=new IntPtr(9)},s with{Pid=11},s with{Kind="steam"},s with{Complete=false},
                s with{Items=[c with{Selected=true}]},s with{Items=[c with{Path="new"}]},s with{Items=[c,c with{Id=2,Kind="tab"}]}})
            Check(!Current(s,stale,c)&&!Current(stale,s,c));
        Console.WriteLine("PASS: named application navigation, opaque IDs, duplicate and stale target rejection");
    }
}
