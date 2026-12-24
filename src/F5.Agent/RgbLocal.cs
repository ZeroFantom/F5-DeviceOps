using System.Diagnostics;
using System.Management;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using F5.Shared;
using Microsoft.Win32.SafeHandles;
namespace F5.AgentInternal;
internal static class RgbLocal {
    const string Central="MSI.CentralServer",FuryService="FURYControllerService";
    static readonly Dictionary<string,string[]> Names=new(){
        ["ghub"]=["lghub","lghub_agent","lghub_system_tray"],["msi"]=["MSI Center","MSICenter","DCv2","LEDKeeper2",Central,"Mystic_Light_Service"],["signalrgb"]=["SignalRgb","SignalRgbLauncher"],["fury-ctrl"]=["FURY CTRL","Kingston FURY CTRL","FURYCTRL","KingstonFURYCTRL",FuryService],["openrgb"]=["OpenRGB"]};
    [DllImport("kernel32.dll")]
    static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool QueryFullProcessImageNameW(SafeProcessHandle handle,uint flags,StringBuilder text,ref uint size);
    static bool BrokerIdentity(string? path,string pf,string x86,long created,long verified){
        // A known different image always wins over the service's previous observation.
        if(string.IsNullOrEmpty(path))return created>0&&verified==created;
        return new[]{pf,x86}.Any(root=>root.Length>0&&string.Equals(path,
            Path.Combine(root,"MSI","MSI Center",Central+".exe"),StringComparison.OrdinalIgnoreCase));
    }
    static long VerifiedBroker(int pid){
        var path=Path.Combine(OpenRgbMachine.Root,"msi-center-broker.json");
        if(!File.Exists(path))return 0;
        LauncherWorkflow.RequireOrdinaryFile(path);
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(input.Length is <2 or >2048)return 0;
        return JsonSerializer.Deserialize<Dictionary<int,long>>(input)?.GetValueOrDefault(pid)??0;
    }
    static bool Broker(string name,Process process){
        if(name!=Central||process.SessionId!=0)return false;
        int pid=process.Id;
        // A registered service or an ambiguous query always blocks handoff.
        using var query=new ManagementObjectSearcher($"SELECT ProcessId FROM Win32_Service WHERE ProcessId={pid}");
        query.Options.Timeout=TimeSpan.FromSeconds(2);
        using var owners=query.Get();
        if(owners.Count!=0)return false;
        using var handle=OpenProcess(0x1000,false,pid); // PROCESS_QUERY_LIMITED_INFORMATION
        var buffer=new StringBuilder(1024);uint size=(uint)buffer.Capacity;
        string? path=null;
        long created=0,verified=0;
        if(!handle.IsInvalid&&QueryFullProcessImageNameW(handle,0,buffer,ref size))path=buffer.ToString();
        else{
            using var details=new ManagementObjectSearcher($"SELECT ExecutablePath,CreationDate,SessionId,Name FROM Win32_Process WHERE ProcessId={pid}");
            details.Options.Timeout=TimeSpan.FromSeconds(2);
            using var rows=details.Get();
            if(rows.Count!=1)return false;
            using var row=rows.Cast<ManagementObject>().Single();
            if(row["SessionId"] is not uint session||session!=0||
                !string.Equals(row["Name"] as string,Central+".exe",StringComparison.OrdinalIgnoreCase))return false;
            path=row["ExecutablePath"] as string;
            if(string.IsNullOrEmpty(path)&&row["CreationDate"] is string date){
                created=ManagementDateTimeConverter.ToDateTime(date).ToUniversalTime().Ticks/10;
                verified=VerifiedBroker(pid);
            }
        }
        if(!BrokerIdentity(path,Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),created,verified))return false;
        if(!string.IsNullOrEmpty(path))LauncherWorkflow.RequireOrdinaryFile(path);
        return true;
    }
    static bool Relevant(string key,string name,Process process,int? session)=>
        (session==null||key=="fury-ctrl"||process.SessionId==session||key=="msi"&&process.SessionId==0)&&!Broker(name,process);
    internal static RgbWatch Observe(){
        using var self=Process.GetCurrentProcess();int session=self.SessionId;
        // MSI Center commonly leaves only its Windows services in session 0.
        return new(DateTimeOffset.UtcNow,Names.Select(x=>{
            try{foreach(var name in x.Value){var ps=Process.GetProcessesByName(name);try{if(ps.Any(p=>Relevant(x.Key,name,p,session)))return new RgbProcess(x.Key,"observed");}finally{foreach(var p in ps)p.Dispose();}}return new RgbProcess(x.Key,"not-observed");}catch{return new RgbProcess(x.Key,"unknown");}
        }).ToArray());
    }
    internal static bool OpenRgbExclusive(){if(OpenRgbProfile.Owned())return PcLighting.Exclusive();var w=Observe();if(!Seen(w,"openrgb"))return false;try{foreach(var key in Names.Keys.Where(k=>k!="openrgb"))foreach(var name in Names[key]){var ps=Process.GetProcessesByName(name);try{if(ps.Any(p=>Relevant(key,name,p,null)))return false;}finally{foreach(var p in ps)p.Dispose();}}return true;}catch{return false;}}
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
        try{var devices=await OpenRgbSdk.List();var observed=w with{OpenRgb=devices.Select(x=>x.Public with{Target=devices.Count(d=>d.Identity==x.Identity)==1?OpenRgbSdk.Target(x.Identity):null}).ToArray()};return RgbControllers.Valid(observed,DateTimeOffset.UtcNow)?observed:w;}catch{return w;}}
    static bool Seen(RgbWatch w,string key)=>w.Processes.Any(p=>p.Key==key&&p.State=="observed");
    static bool Clear(RgbWatch w,string key)=>w.Processes.Any(p=>p.Key==key&&p.State=="not-observed");
    // FURY CTRL owns DRAM, not the mouse, motherboard or graphics card.
    internal static bool ReserveMemory(RgbWatch watch)=>!Clear(watch,"fury-ctrl");
    static bool NativeAllowed(RgbWatch w,string key)=>key is ("msi" or "ghub")&&Clear(w,"signalrgb")&&(Clear(w,"openrgb")||key=="ghub"&&OpenRgbProfile.Owned());
    internal static async Task<string> Native(string key,Func<Task<string>> apply,string? sdk=null,Func<bool>? permitted=null,CancellationToken ct=default){
        CheckControllers(key);
        if(sdk!=null){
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
        const string pf="programs",x86="programs-x86";
        var broker=Path.Combine(x86,"MSI","MSI Center",Central+".exe");
        if(!BrokerIdentity(broker,pf,x86,0,0)||BrokerIdentity(broker.Replace("MSI Center","other"),pf,x86,11,11)||
           !BrokerIdentity(null,pf,x86,11,11)||BrokerIdentity(null,pf,x86,11,12)||BrokerIdentity("",pf,x86,0,0)||
           !Names["fury-ctrl"].Contains(FuryService)||!Names["msi"].Contains("Mystic_Light_Service")||
           Names["msi"].Contains("MSI_Center_Service"))
            throw new Exception("MSI broker identity or FURY controller detection");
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
