using F5.Shared;
using Microsoft.Win32;

// Only endpoint metadata is read. No access to sound, volume, input events or user sessions.
internal static class PeripheralLinks {
    const string Render=@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render";
    const string Form="{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},0";
    const string Name="{a45c254e-df1c-4efd-8020-67d146a850e0},14";
    const string InterfaceName="{026e516e-b814-414b-83cd-856d6fef4822},2";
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
    // Render endpoints only. A microphone, HDMI audio, or an unplugged endpoint
    // left in the registry by a USB headset cannot establish current presence.
    internal static (bool? Attached,bool Speakers) Classify(IEnumerable<(int State,int? Form,string Name)> devices){
        bool speakers=false,known=false,unknown=false;
        foreach(var d in devices){
            if(Software.Any(x=>d.Name.Contains(x,StringComparison.OrdinalIgnoreCase)))continue;
            bool headset=d.Form is 3 or 5||Headphones.Any(x=>d.Name.Contains(x,StringComparison.OrdinalIgnoreCase));
            if(d.State==1&&headset)return (true,false);
            if(d.State<0){unknown=true;continue;}
            if((d.State&8)!=0&&headset)known=true;
            if(d.State==1&&d.Form is null or 0 or 1 or 2 or 10)speakers=true;
        }
        if(unknown)return (null,false);
        return speakers&&!known?(null,true):(false,false);
    }
    static (bool? Attached,bool Speakers) Headset(){
        try{
            using var render=Registry.LocalMachine.OpenSubKey(Render);
            if(render==null)return (null,false);
            var devices=new List<(int,int?,string)>();
            foreach(string endpoint in render.GetSubKeyNames()){
                if(!Guid.TryParse(endpoint,out _))continue;
                using var key=render.OpenSubKey(endpoint);
                if(key?.GetValue("DeviceState") is not int state)return (null,false);
                if(state!=1&&(state&8)==0)continue;
                using var properties=key.OpenSubKey("Properties");
                if(properties==null)return (null,false);
                devices.Add((state,properties.GetValue(Form) as int?,properties.GetValue(Name)+" "+properties.GetValue(InterfaceName)));
            }
            return Classify(devices);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){return (null,false);}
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
           Classify([(1,9,"HDMI"),(8,3,"Headphones")])!=(false,false)||Classify([(1,5,"USB")])!=(true,false)||
           Classify([(1,1,"Динамики (HyperX Cloud)")])!=(true,false)||Classify([(1,3,"Steam Streaming Headphones")])!=(false,false)||
           Classify([(1,1,"Динамики")])!=(null,true)||Classify([(4,3,"Наушники")])!=(false,false))
            throw new Exception("Peripheral connection filters");
        Console.WriteLine("PASS: physical peripheral filters, headset endpoints, generic speakers and disconnected outputs");
    }
}
