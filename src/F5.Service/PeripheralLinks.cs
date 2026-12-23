using F5.Shared;
using Microsoft.Win32;

// Only endpoint metadata is read. No access to sound, volume, input events or user sessions.
internal static class PeripheralLinks {
    const string Audio=@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\";
    const string Form="{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},0";
    const string Name="{a45c254e-df1c-4efd-8020-67d146a850e0},14";
    const string InterfaceName="{026e516e-b814-414b-83cd-856d6fef4822},2";
    const string Description="{a45c254e-df1c-4efd-8020-67d146a850e0},2";
    const string AdapterName="{b3f8fa53-0004-438e-9003-51a46e139bfc},6";
    const string AdapterInstance="{b3f8fa53-0004-438e-9003-51a46e139bfc},2";
    readonly record struct Endpoint(int State,int? Form,string Name,string Adapter="");
    static readonly string[] Headphones=["headphone","headset","earbud","earphone","наушник","гарнитур","hyperx cloud","arctis","blackshark","razer kraken"];
    static readonly string[] Software=["virtual","виртуальн","steam streaming","remote audio","oculus virtual","sonar -","voicemeeter","vb-audio","nvidia broadcast"];

    internal static bool Physical(string instance,string name){
        if(Software.Any(x=>name.Contains(x,StringComparison.OrdinalIgnoreCase)))return false;
        return !instance.StartsWith(@"ROOT\",StringComparison.OrdinalIgnoreCase)&&
            !instance.StartsWith(@"SWD\",StringComparison.OrdinalIgnoreCase)&&
            !instance.StartsWith(@"VMBUS\",StringComparison.OrdinalIgnoreCase)&&
            !PeripheralNames.SoftwareHid(instance)&&
            !instance.Contains("RDP_",StringComparison.OrdinalIgnoreCase)&&
            !instance.Contains("VIRTUAL",StringComparison.OrdinalIgnoreCase);
    }
    // This USB model reports the confirmed headset as generic speakers. Require
    // the live microphone on the very same USB interface, not just the same model.
    // This detects the USB unit, not an analog plug behind a compatible adapter.
    static bool PairedHeadset(Endpoint output,IEnumerable<Endpoint>? capture){
        const string model=@"{1}.USB\VID_0D8C&PID_0012&MI_00\";
        return output.Form==1&&output.Adapter.StartsWith(model,StringComparison.OrdinalIgnoreCase)&&
            output.Adapter.Length>model.Length&&!output.Adapter.AsSpan(model.Length).Contains('\\')&&
            capture!=null&&capture.Any(m=>m.State==1&&m.Form==4&&
                m.Adapter.Equals(output.Adapter,StringComparison.OrdinalIgnoreCase)&&Physical(m.Adapter,m.Name));
    }
    static (bool? Attached,bool Speakers) Classify(IEnumerable<Endpoint> devices,IEnumerable<Endpoint>? capture=null){
        bool speakers=false,known=false,unknown=false;
        foreach(var d in devices){
            var instance=d.Adapter.StartsWith("{1}.",StringComparison.Ordinal)?d.Adapter[4..]:d.Adapter;
            if(!Physical(instance,d.Name)||d.Form is 7 or 8 or 9||d.Name.Contains("HDMI",StringComparison.OrdinalIgnoreCase))continue;
            bool headset=d.Form is 3 or 5||Headphones.Any(x=>d.Name.Contains(x,StringComparison.OrdinalIgnoreCase));
            if(d.State==1&&(headset||PairedHeadset(d,capture)))return (true,false);
            if(d.State<0){unknown=true;continue;}
            // Stale MMDevices entries such as 0x10000008 are not a current unplug event.
            if(d.State==8&&headset)known=true;
            if(d.State==1&&d.Form is null or 0 or 1 or 2 or 10)speakers=true;
        }
        if(unknown)return (null,false);
        return speakers&&!known?(null,true):(false,false);
    }
    // Capture is enumerated lazily, only for a matching render candidate. The
    // adapter instance is used locally and never included in the station report.
    static IEnumerable<Endpoint> Endpoints(string direction){
        using var root=Registry.LocalMachine.OpenSubKey(Audio+direction)??throw new IOException("Missing audio endpoint list");
        foreach(string endpoint in root.GetSubKeyNames()){
            if(!Guid.TryParse(endpoint,out _))continue;
            using var key=root.OpenSubKey(endpoint);
            if(key?.GetValue("DeviceState") is not int state)throw new IOException("Missing audio endpoint state");
            if(state is not (1 or 8))continue;
            using var properties=key.OpenSubKey("Properties")??throw new IOException("Missing audio endpoint properties");
            var label=string.Join(" ",properties.GetValue(Name),properties.GetValue(InterfaceName),
                properties.GetValue(Description),properties.GetValue(AdapterName));
            yield return new(state,properties.GetValue(Form) as int?,label,properties.GetValue(AdapterInstance) as string??"");
        }
    }
    static (bool? Attached,bool Speakers) Headset(){
        try{return Classify(Endpoints("Render"),Endpoints("Capture"));}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){return (null,false);}
    }
    internal static PeripheralSignal Read(IEnumerable<PeripheralObservation> physical){
        var audio=Headset();
        bool? Connected(string kind){
            var matching=physical.Where(x=>x.Kind==kind);
            if(matching.Any(x=>x.ErrorCode is null or 0))return true;
            return matching.Any(x=>x.ErrorCode is not (24 or 45))?null:false;
        }
        return new(Connected("mouse"),Connected("keyboard"),Connected("monitor"),audio.Attached,audio.Speakers);
    }
    internal static void SelfTest(){
        if(!Physical(@"HID\VID_0123","Mouse")||Physical(@"ROOT\RDP_KBD","Keyboard")||Physical(@"DISPLAY\abc","Virtual Display")||
           Classify([new(1,9,"HDMI"),new(8,3,"Headphones")])!=(false,false)||Classify([new(1,5,"USB")])!=(true,false)||
           Classify([new(1,1,"Динамики (HyperX Cloud)")])!=(true,false)||Classify([new(1,3,"Steam Streaming Headphones")])!=(false,false)||
           Classify([new(1,1,"Динамики")])!=(null,true)||Classify([new(4,3,"Наушники")])!=(false,false))
            throw new Exception("Peripheral connection filters");
        const string usb=@"{1}.USB\VID_0D8C&PID_0012&MI_00\TEST";
        var speaker=new Endpoint(1,1,"Динамики USB Audio Device",usb);
        var microphone=new Endpoint(1,4,"Микрофон USB Audio Device",usb);
        var stale=new Endpoint(0x10000008,3,"Realtek HD Audio 2nd output");
        if(Classify([stale,speaker],[microphone with{Adapter=usb.ToLowerInvariant()}])!=(true,false)||
           Classify([stale,speaker])!=(null,true)||Classify([],[microphone])!=(false,false)||
           Classify([speaker with{State=0x10000001}],[microphone])!=(false,false)||
           Classify([speaker with{Form=9,Name="Headphones"}],[microphone])!=(false,false)||
           Classify([speaker with{Name="Virtual Headset"}],[microphone])!=(false,false)||
           Classify([speaker with{Adapter=@"{1}.ROOT\MEDIA\0000",Name="Headset"}],[microphone])!=(false,false))
            throw new Exception("USB headset presence");
        foreach(var other in new[]{microphone with{State=8},microphone with{State=0x10000001},
            microphone with{Form=2},microphone with{Name="Virtual Microphone"},microphone with{Adapter=usb+"2"}})
            if(Classify([speaker],[other])!=(null,true))throw new Exception("Nonmatching microphone");
        foreach(var adapter in new[]{"",usb.Replace("0012","1234"),usb.Replace("MI_00","MI_001"),"X"+usb,usb+@"\EXTRA"})
            if(Classify([speaker with{Adapter=adapter}],[microphone with{Adapter=adapter}])!=(null,true))
                throw new Exception("Unrecognized USB interface");
        Console.WriteLine("PASS: physical peripheral filters, headset endpoints, paired USB audio, generic speakers and stale outputs");
    }
}
