using System.Management;
using System.Security.Cryptography;
using System.Text;
using F5.Shared;
using Microsoft.Extensions.Logging;

/// <summary>Только PnP-инвентаризация Windows: не подписывается на ввод и не открывает аудиопотоки.</summary>
internal static class PeripheralInventory {
    static string? Kind(string? value)=>value?.ToUpperInvariant() switch{"MOUSE"=>"mouse","KEYBOARD"=>"keyboard","MONITOR"=>"monitor","AUDIOENDPOINT"=>"audio-endpoint",_=>null};
    internal static string Instance(string station,string pnpId)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("F5-PNP-v1:"+station.ToUpperInvariant()+":"+pnpId.ToUpperInvariant()))).ToLowerInvariant();
    internal static PeripheralObservation? Project(string station,string? pnpClass,string? id,string? name,int? error){
        if(Kind(pnpClass) is not {} kind||string.IsNullOrWhiteSpace(id)||id.Length>512||id.Any(char.IsControl))return null;
        var clean=new string((name??"").Where(c=>!char.IsControl(c)&&!char.IsSurrogate(c)&&char.GetUnicodeCategory(c)!=System.Globalization.UnicodeCategory.Format).Take(120).ToArray()).Trim();
        if(clean.Length==0)clean=kind;
        return new(Instance(station,id),kind,clean,error is >=0 and <=65535?error:null);
    }
    static PeripheralPresenceSample Read(string station,CancellationToken ct){
        var rows=new List<PeripheralObservation>();var physical=new List<PeripheralObservation>();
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
            if(projected==null||rows.Count>=128)throw new InvalidDataException("Incomplete peripheral inventory");
            if(projected.Kind!="audio-endpoint"){
                if(!PeripheralLinks.Physical(instance!,projected.Name))continue;
                physical.Add(projected);
            }
            rows.Add(projected);
        }}
        var sample=new PeripheralPresenceSample(DateTimeOffset.UtcNow,rows.OrderBy(x=>x.Instance,StringComparer.Ordinal).ToArray(),PeripheralLinks.Read(physical));
        if(!PeripheralPresencePolicy.Valid(sample,sample.At))throw new InvalidDataException("Invalid peripheral inventory");
        return sample;
    }
    internal static async Task Run(string station,Func<bool> connected,Func<string,object,Task<HttpResponseMessage>> post,ILogger log,CancellationToken ct){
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
                    var sample=await Task.Run(()=>Read(station,ct),ct);
                    // A composite USB device can vanish briefly during re-enumeration.
                    if(sample.Connections!=sent){
                        await Task.Delay(1500,ct);
                        sample=await Task.Run(()=>Read(station,ct),ct);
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
        PeripheralNames.SelfTest();
        PeripheralLinks.SelfTest();
        UsbReconnect.SelfTest();
        var x=Project("a","Mouse",@"HID\VID_1234&PID_5678\1","Mouse\nTest",0);
        if(x==null||x.Kind!="mouse"||x.Name!="MouseTest"||x.Instance.Length!=64||Instance("A",@"hid\vid_1234&pid_5678\1")!=x.Instance||
            Instance("b",@"HID\VID_1234&PID_5678\1")==x.Instance||Instance("a",@"HID\VID_1234&PID_5678\2")==x.Instance||
            Project("a","DiskDrive","id","Disk",0)!=null||Project("a","Keyboard",null,"K",0)!=null)throw new Exception("Peripheral projection");
        Console.WriteLine("PASS: station-scoped PnP identity and bounded peripheral projection");
    }
}
