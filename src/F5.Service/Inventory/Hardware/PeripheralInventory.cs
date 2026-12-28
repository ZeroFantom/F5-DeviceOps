using System.Management;
using System.Security.Cryptography;
using System.Text;
using F5.Shared;
using Microsoft.Extensions.Logging;

/// <summary>Только PnP-инвентаризация Windows: не подписывается на ввод и не открывает аудиопотоки.</summary>
internal static partial class PeripheralInventory {
    static string? Kind(string? value)=>value?.ToUpperInvariant() switch{"MOUSE"=>"mouse","KEYBOARD"=>"keyboard","MONITOR"=>"monitor","AUDIOENDPOINT"=>"audio-endpoint",_=>null};
    internal static string Instance(string station,string pnpId)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("F5-PNP-v1:"+station.ToUpperInvariant()+":"+pnpId.ToUpperInvariant()))).ToLowerInvariant();
    internal static PeripheralObservation? Project(string station,string? pnpClass,string? id,string? name,int? error){
        if(Kind(pnpClass) is not {} kind||string.IsNullOrWhiteSpace(id)||id.Length>512||id.Any(char.IsControl))return null;
        var clean=new string((name??"").Where(c=>!char.IsControl(c)&&!char.IsSurrogate(c)&&char.GetUnicodeCategory(c)!=System.Globalization.UnicodeCategory.Format).Take(120).ToArray()).Trim();
        if(clean.Length==0)clean=kind;
        return new(Instance(station,id),kind,clean,error is >=0 and <=65535?error:null);
    }
    // The container selects a representative of a composite keyboard locally.
    // The server keeps the original station-scoped instance hash. Neither the
    // container nor a raw instance path is sent or used as a new identity.
    readonly record struct Candidate(PeripheralObservation Device,string PnpId,Guid? Container);
    static PeripheralObservation[] Visible(IEnumerable<Candidate> candidates){
        var seen=new HashSet<Guid>();
        return candidates.Where(c=>!PeripheralNames.KeyboardMouse(c.Device.Kind,c.PnpId,c.Device.Name))
            .OrderBy(c=>c.Device.ErrorCode!=0).ThenBy(c=>c.PnpId,StringComparer.OrdinalIgnoreCase)
            .Where(c=>c.Device.Kind!="keyboard"||c.Device.ErrorCode is >0||c.Container is not Guid id||
                id==Guid.Empty||id==new Guid("00000000-0000-0000-ffff-ffffffffffff")||seen.Add(id))
            .Select(c=>c.Device).OrderBy(x=>x.Instance,StringComparer.Ordinal).ToArray();
    }
    static PeripheralPresenceSample Read(string station,string club,CancellationToken ct){
        var rows=new List<Candidate>();
        var monitors=MonitorIdentities(club,ct);
        var playback=PeripheralLinks.HeadsetPlayback();
        using var search=new ManagementObjectSearcher(new ManagementScope("root\\CIMV2"),new ObjectQuery("SELECT PNPDeviceID,PNPClass,Name,ConfigManagerErrorCode,Present FROM Win32_PnPEntity WHERE Present=TRUE AND (PNPClass='Mouse' OR PNPClass='Keyboard' OR PNPClass='AudioEndpoint' OR PNPClass='Monitor')"),new System.Management.EnumerationOptions{Timeout=TimeSpan.FromSeconds(10),ReturnImmediately=true,Rewindable=false});
        using var result=search.Get();
        foreach(ManagementObject item in result){using(item){
            ct.ThrowIfCancellationRequested();
            if(item["Present"] is not true)throw new InvalidDataException("PnP presence unconfirmed");
            int? error=item["ConfigManagerErrorCode"] is uint n&&n<=65535?(int)n:null;
            var kind=item["PNPClass"] as string;
            var instance=item["PNPDeviceID"] as string;
            if(error is 24 or 45||PeripheralNames.AuxiliaryHid(kind,instance))continue;
            if(instance!=null&&Kind(kind)=="audio-endpoint"&&!PeripheralLinks.ActiveAudioEndpoint(instance))continue;
            var projected=Project(station,kind,instance,PeripheralNames.Resolve(kind,instance,item["Name"] as string),error);
            if(projected==null||rows.Count>=500)throw new InvalidDataException("Incomplete peripheral inventory");
            if(projected.Kind!="audio-endpoint"&&!PeripheralLinks.Physical(instance!,projected.Name))continue;
            if(projected.Kind is "keyboard" or "mouse")
                projected=projected with{UsbIdentity=PeripheralNames.UsbIdentity(club,instance!,projected.Kind)};
            else if(projected.Kind=="monitor"&&monitors.TryGetValue(instance!,out var monitor))
                projected=projected with{UsbIdentity=monitor};
            else if(projected.Kind=="audio-endpoint"&&playback.TryGetValue(instance!,out var adapter))
                projected=projected with{UsbHeadset=true,UsbIdentity=PeripheralNames.UsbIdentity(club,adapter,"headset")};
            rows.Add(new(projected,instance!,projected.Kind=="keyboard"?PeripheralNames.ContainerId(instance):null));
        }}
        // A keyboard mouse collection must neither appear in inventory nor keep the mouse badge green.
        var devices=Visible(rows);
        var sample=new PeripheralPresenceSample(DateTimeOffset.UtcNow,devices,PeripheralLinks.Read(devices),RegistrationReady:true);
        if(!PeripheralPresencePolicy.Valid(sample,sample.At))throw new InvalidDataException("Invalid peripheral inventory");
        return sample;
    }
    internal static async Task Run(string station,string club,Func<bool> connected,Func<string,object,Task<HttpResponseMessage>> post,ILogger log,CancellationToken ct){
        await Task.Yield();
        using var wake=new SemaphoreSlim(0,1);
        using var watch=new ManagementEventWatcher(new WqlEventQuery("SELECT * FROM Win32_DeviceChangeEvent WHERE EventType=2 OR EventType=3"));
        watch.EventArrived+=(_,_)=>{
            try{wake.Release();}catch(Exception e) when(e is SemaphoreFullException or ObjectDisposedException){}
        };
        try{watch.Start();}catch(Exception e){log.LogInformation("Peripheral notifications unavailable: {Type}",e.GetType().Name);}
        PeripheralSignal? sent=null;
        while(!ct.IsCancellationRequested){
            try{
                if(connected()){
                    var sample=await Task.Run(()=>Read(station,club,ct),ct);
                    // A composite USB device can vanish briefly during re-enumeration.
                    if(sample.Connections!=sent){
                        await Task.Delay(1500,ct);
                        sample=await Task.Run(()=>Read(station,club,ct),ct);
                    }
                    using var response=await post("peripheral-presence",sample);
                    response.EnsureSuccessStatusCode();
                    sent=sample.Connections;
                }
            }catch(OperationCanceledException) when(ct.IsCancellationRequested){return;}
            catch(Exception e){log.LogWarning("Peripheral inventory unavailable: {Type}",e.GetType().Name);}
            try{
                if(await wake.WaitAsync(TimeSpan.FromSeconds(connected()?15:2),ct))await Task.Delay(750,ct);
            }catch(OperationCanceledException){return;}
        }
    }
    internal static void SelfTest(){
        KeyboardContainerSelfTest();
        KeyboardMouseSelfTest();
        PeripheralNames.SelfTest();
        PeripheralLinks.SelfTest();
        UsbReconnect.SelfTest();
        var x=Project("a","Mouse",@"HID\VID_1234&PID_5678\1","Mouse\nTest",0);
        if(x==null||x.Kind!="mouse"||x.Name!="MouseTest"||x.Instance.Length!=64||Instance("A",@"hid\vid_1234&pid_5678\1")!=x.Instance||
            Instance("b",@"HID\VID_1234&PID_5678\1")==x.Instance||Instance("a",@"HID\VID_1234&PID_5678\2")==x.Instance||
            Project("a","DiskDrive","id","Disk",0)!=null||Project("a","Keyboard",null,"K",0)!=null)throw new Exception("Peripheral projection");
        Console.WriteLine("PASS: station-scoped PnP identity and bounded peripheral projection");
    }
    static void KeyboardMouseSelfTest(){
        static Candidate Row(string kind,string id,string name)=>new(Project("TEST",kind,id,name,0)!,id,null);
        var keyboard=Row("Keyboard",@"HID\VID_258A&PID_0049&MI_00\A","Gaming Keyboard · USB 258A:0049 · REV 0105");
        var auxiliary=Row("Mouse",@"HID\VID_258A&PID_0049&MI_01&COL02\A","Gaming Keyboard");
        var mouse=Row("Mouse",@"HID\VID_046D&PID_C08F&MI_00\B","Logitech G403 HERO");
        var receiver=Row("Mouse",@"HID\VID_1234&PID_5678&MI_01\C","2.4G Wireless Receiver");
        var plugged=Visible([keyboard,auxiliary,mouse]);
        var removed=Visible([auxiliary,keyboard]);
        if(plugged.Length!=2||!plugged.Contains(mouse.Device)||PeripheralLinks.Connected(plugged,"mouse")!=true||
           !removed.SequenceEqual([keyboard.Device])||PeripheralLinks.Connected(removed,"mouse")!=false||
           PeripheralLinks.Connected(removed,"keyboard")!=true||
           PeripheralLinks.Connected(Visible([receiver,auxiliary]),"mouse")!=true||
           !Visible([mouse,auxiliary,keyboard]).SequenceEqual(plugged))
            throw new Exception("Mouse unplug, replug and keyboard mouse collection");
    }
    static void KeyboardContainerSelfTest(){
        var a=Guid.Parse("11111111-2222-3333-4444-555555555555");
        var b=Guid.Parse("11111111-2222-3333-4444-666666666666");
        static Candidate Row(string id,Guid? group,int? code=0,string kind="Keyboard")=>
            new(Project("TEST",kind,id,"Same name",code)!,id,group);
        var primary=Row(@"HID\VID_1234&PID_5678&MI_00\A",a);
        var alias=Row(@"HID\VID_1234&PID_5678&MI_02\A",a);
        var other=Row(@"HID\VID_1234&PID_5678&MI_00\B",b);
        var fault=Row(@"HID\VID_1234&PID_5678&MI_03\A",a,43);
        var mouse=Row(@"HID\VID_1234&PID_5678&MI_04\A",a,0,"Mouse");
        var result=Visible([alias,other,mouse,primary,fault]);
        if(result.Length!=4||!result.Contains(primary.Device)||!result.Contains(other.Device)||
           !result.Contains(fault.Device)||!result.Contains(mouse.Device)||
           !result.SequenceEqual(Visible([primary,alias,mouse,fault,other]))||
           Visible([Row(primary.PnpId,a,null),alias]).Single()!=alias.Device||
           Visible([alias]).Single().Instance!=Instance("TEST",alias.PnpId))
            throw new Exception("Physical keyboard interface selection or identity");
        foreach(var group in new Guid?[]{null,Guid.Empty,Guid.Parse("00000000-0000-0000-ffff-ffffffffffff")})
            if(Visible([primary with{Container=group},alias with{Container=group}]).Length!=2)
                throw new Exception("Unconfirmed keyboard group");
    }
}
