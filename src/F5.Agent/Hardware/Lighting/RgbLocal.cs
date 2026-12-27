using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using F5.Shared;
namespace F5.AgentInternal;
internal static class RgbLocal {
    const string Central="MSI.CentralServer",FuryService="FURYControllerService";
    static readonly Dictionary<string,string[]> Names=new(){
        ["ghub"]=["lghub","lghub_agent","lghub_system_tray"],["msi"]=["MSI Center","MSICenter","DCv2","LEDKeeper2",Central,"Mystic_Light_Service","MSI_Center_Service"],["signalrgb"]=["SignalRgb","SignalRgbLauncher"],["fury-ctrl"]=["FURY CTRL","Kingston FURY CTRL","FURYCTRL","KingstonFURYCTRL",FuryService],["openrgb"]=["OpenRGB"]};
    // A session-0 broker can restart Mystic Light even when it has no service owner.
    // Every MSI Center process must be gone before the OpenRGB tray server starts.
    static bool Relevant(string key,Process process,int? session)=>
        session==null||key is "fury-ctrl" or "msi"||process.SessionId==session;
    internal static RgbWatch Observe(){
        using var self=Process.GetCurrentProcess();int session=self.SessionId;
        // MSI Center commonly leaves only its Windows services in session 0.
        return new(DateTimeOffset.UtcNow,Names.Select(x=>{
            try{foreach(var name in x.Value){var ps=Process.GetProcessesByName(name);try{if(ps.Any(p=>Relevant(x.Key,p,session)))return new RgbProcess(x.Key,"observed");}finally{foreach(var p in ps)p.Dispose();}}return new RgbProcess(x.Key,"not-observed");}catch{return new RgbProcess(x.Key,"unknown");}
        }).ToArray());
    }
    internal static bool OpenRgbExclusive(){if(OpenRgbProfile.Owned())return PcLighting.Exclusive();var w=Observe();if(!Seen(w,"openrgb"))return false;try{foreach(var key in Names.Keys.Where(k=>k!="openrgb"))foreach(var name in Names[key]){var ps=Process.GetProcessesByName(name);try{if(ps.Any(p=>Relevant(key,p,null)))return false;}finally{foreach(var p in ps)p.Dispose();}}return true;}catch{return false;}}
    static readonly SemaphoreSlim sdkReader=new(1,1);
    static async Task<RgbSdkReport[]?> ReadSdk(){
        if(!await sdkReader.WaitAsync(0))return null;
        try{
            var work=Task.Run(()=>{
                try{return RgbSdkProvisioning.Report();}
                catch(Exception e) when(e is not OutOfMemoryException){return null;}
                finally{sdkReader.Release();}
            });
            return await work.WaitAsync(TimeSpan.FromSeconds(4));
        }catch(TimeoutException){return null;}
    }
    internal static async Task<RgbWatch> ObserveWithSdk(){
        // A locked DLL or an unavailable SDK must not erase the process sample.
        var w=Observe() with{Sdks=await ReadSdk(),SetupAvailable=true,PcLighting=PcLighting.Report()};
        if(!Seen(w,"openrgb"))return w;
        try{
            var devices=await OpenRgbSdk.List();
            var observed=w with{OpenRgb=devices.Select(x=>x.Public with{
                Target=devices.Count(d=>d.Identity==x.Identity)==1?OpenRgbSdk.Target(x.Identity):null
            }).ToArray()};
            observed=OpenRgbSdk.WithPeripheralColors(observed,devices);
            return RgbControllers.Valid(observed,DateTimeOffset.UtcNow)?observed:w;
        }catch{return w;}
    }

    /// <summary>Merge live native state into a heartbeat copy, leaving the cached OpenRGB scan intact.</summary>
    internal static RgbWatch WithNativeColors(RgbWatch watch, PeripheralLight? mouse, string? keyboard) =>
        watch with {
            Mouse = mouse != null && Seen(watch, "ghub") ? mouse : watch.Mouse,
            Keyboard = keyboard == null ? watch.Keyboard : new PeripheralLight("ucal", keyboard)
        };
    static bool Seen(RgbWatch w,string key)=>w.Processes.Any(p=>p.Key==key&&p.State=="observed");
    static bool Clear(RgbWatch w,string key)=>w.Processes.Any(p=>p.Key==key&&p.State=="not-observed");
    // FURY CTRL owns DRAM, not the mouse, motherboard or graphics card.
    internal static bool ReserveMemory(RgbWatch watch)=>!Clear(watch,"fury-ctrl");
    static bool NativeAllowed(RgbWatch w,string key)=>key is ("msi" or "ghub")&&Clear(w,"signalrgb")&&(Clear(w,"openrgb")||key=="ghub"&&OpenRgbProfile.Owned());
    internal static async Task<string> Native(string key,Func<Task<string>> apply,string? sdk=null,Func<bool>? permitted=null,CancellationToken ct=default,bool guest=false){
        if(key=="ghub"&&permitted!=null)await PcLighting.PreparePeripheral(permitted,ct,guest);
        CheckControllers(key);
        if(sdk!=null&&!guest){
            await RgbSdkProvisioning.Ensure(sdk,permitted,cancellation:ct);
            // Downloads can take up to a minute. Check the live session again before touching hardware.
            if(permitted?.Invoke()==false)throw new OperationCanceledException("Разрешение RGB отозвано.");
            CheckControllers(key);
        }
        return await apply();
    }
    internal static RgbWatch CheckControllers(string key){
        var watch=Observe();
        if(NativeAllowed(watch,key))return watch;
        var conflicts=watch.Processes.Where(p=>p.Key is ("signalrgb" or "openrgb")&&p.State!="not-observed")
            .Select(p=>(p.Key=="signalrgb"?"SignalRGB":"OpenRGB")+(p.State=="unknown"?" (нет данных)":""));
        throw new InvalidOperationException("Проверьте и закройте контроллер общей подсветки: "+string.Join(", ",conflicts)+".");
    }
    static readonly HttpClient Http=new(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=new Uri("http://127.0.0.1:16038/api/v1/"),Timeout=TimeSpan.FromSeconds(4),MaxResponseContentBufferSize=65536};
    static async Task<JsonDocument> Read(HttpResponseMessage response){
        if(response.StatusCode==System.Net.HttpStatusCode.Forbidden)throw new InvalidOperationException("SignalRGB API: доступ запрещён (проверьте Pro и локальные настройки).");
        response.EnsureSuccessStatusCode();var doc=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());if(!doc.RootElement.TryGetProperty("status",out var status)||status.GetString()!="ok"){doc.Dispose();throw new InvalidOperationException("SignalRGB API не подтвердил операцию.");}return doc;
    }
    internal static async Task<string> Signal(string mode,int value,Func<bool>? permitted=null,CancellationToken ct=default){
        bool Allowed()=>!ct.IsCancellationRequested&&(permitted?.Invoke()??true);
        if(!Allowed())throw new OperationCanceledException();
        var watch=Observe();if(!Seen(watch,"signalrgb")||Names.Keys.Where(k=>k!="signalrgb").Any(k=>!Clear(watch,k)))throw new InvalidOperationException("SignalRGB не обнаружен или возможен конфликт с другим контроллером.");
        if(mode is not ("brightness" or "on" or "off")||value is <0 or >100)throw new InvalidOperationException("Некорректная операция SignalRGB.");
        using var beforeResponse=await Http.GetAsync("lighting",ct);using var before=await Read(beforeResponse);
        var attribute=mode=="brightness"?"global_brightness":"enabled";object expected=mode=="brightness"?(object)value:mode=="on";
        var latest=Observe();if(!Allowed()||!Seen(latest,"signalrgb")||Names.Keys.Where(k=>k!="signalrgb").Any(k=>!Clear(latest,k)))throw new InvalidOperationException("SignalRGB: разрешение или единственный контроллер не подтверждены.");
        using var patch=new HttpRequestMessage(HttpMethod.Patch,"lighting/"+attribute){Content=JsonContent.Create(new Dictionary<string,object>{{attribute,expected}})};
        using var response=await Http.SendAsync(patch,ct);using var applied=await Read(response);
        using var afterResponse=await Http.GetAsync("lighting",ct);using var after=await Read(afterResponse);
        if(!Allowed())throw new OperationCanceledException("Разрешение отозвано до подтверждения результата SignalRGB; изменение могло быть применено.");
        var actual=after.RootElement.GetProperty("data").GetProperty("attributes").GetProperty(attribute);
        if(mode=="brightness"?actual.GetInt32()!=value:actual.GetBoolean()!=(mode=="on"))throw new InvalidOperationException("SignalRGB: новое состояние не подтверждено чтением.");
        return "SignalRGB API подтвердил "+(mode=="brightness"?"яркость "+value+"%":mode=="on"?"включение":"выключение")+" для всех управляемых устройств. Проверьте визуально.";
    }
    internal static void SelfTest(){
        if(!Names["fury-ctrl"].Contains(FuryService)||!Names["msi"].Contains("Mystic_Light_Service")||
           !Names["msi"].Contains(Central)||!Names["msi"].Contains("MSI_Center_Service"))
            throw new Exception("MSI broker or FURY controller detection");
        RgbWatch W(string? active)=>new(DateTimeOffset.UtcNow,RgbControllers.Keys.Select(k=>new RgbProcess(k,k==active?"observed":"not-observed")).ToArray());
        if(!NativeAllowed(W("ghub"),"ghub")||NativeAllowed(W("signalrgb"),"ghub")||NativeAllowed(W("openrgb"),"msi")||!NativeAllowed(W("fury-ctrl"),"msi")||!RgbControllers.Valid(W(null),DateTimeOffset.UtcNow))throw new Exception("RGB conflict policy failed");
        var now=DateTimeOffset.UtcNow;
        var report=W("ghub") with{GhubSettings=new("ready",now)};
        if(!RgbControllers.Valid(report,now)||RgbControllers.Valid(report with{GhubSettings=new("untrusted",now)},now)||
            RgbControllers.Valid(report with{GhubSettings=new("waiting",now.AddHours(1))},now))
            throw new Exception("G HUB settings status");
        var combined=W("ghub");
        foreach(var state in new[]{"observed","unknown"}){
            var watch=combined with{Processes=combined.Processes.Select(p=>p.Key=="fury-ctrl"?p with{State=state}:p).ToArray()};
            if(!NativeAllowed(watch,"ghub")||!NativeAllowed(watch,"msi")||!ReserveMemory(watch)||ReserveMemory(combined))
                throw new Exception("FURY isolation failed");
        }
    }
}
