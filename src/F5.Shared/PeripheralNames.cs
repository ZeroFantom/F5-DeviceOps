using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace F5.Shared;

/// <summary>Resolve Windows peripheral labels locally. No device instance path, serial or HID reports leave this resolver.</summary>
public static class PeripheralNames {
    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey(Guid format,uint id){public Guid Format=format;public uint Id=id;}
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint CM_Locate_DevNodeW(out uint node,string id,uint flags);
    [DllImport("cfgmgr32.dll",ExactSpelling=true)]
    static extern uint CM_Get_Parent(out uint parent,uint node,uint flags);
    [DllImport("cfgmgr32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    static extern uint CM_Get_Device_IDW(uint node,StringBuilder id,uint length,uint flags);
    [DllImport("cfgmgr32.dll",ExactSpelling=true)]
    static extern uint CM_Get_DevNode_PropertyW(uint node,ref PropertyKey property,out uint type,[Out] byte[] buffer,ref uint size,uint flags);
    [DllImport("cfgmgr32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    static extern uint CM_Get_Device_Interface_List_SizeW(out uint length,ref Guid kind,string instance,uint flags);
    [DllImport("cfgmgr32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    static extern uint CM_Get_Device_Interface_ListW(ref Guid kind,string instance,
        [Out,MarshalAs(UnmanagedType.LPArray,ArraySubType=UnmanagedType.U2,SizeParamIndex=3)]char[] list,uint length,uint flags);
    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("hid.dll",ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_GetProductString(SafeFileHandle h,[Out] byte[] text,uint size);

    static readonly Regex HardwareId=new(@"(?:^|[\\&])VID_([0-9A-F]{4})&PID_([0-9A-F]{4})(?:[\\&]|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static string? Id(string value){
        var m=HardwareId.Match(value);
        return m.Success?(m.Groups[1].Value+":"+m.Groups[2].Value).ToUpperInvariant():null;
    }
    // Exclude only verified secondary HID collections. A receiver can still be
    // the mouse, and the primary interface of a composite keyboard still counts.
    public static bool AuxiliaryHid(string? kind,string? instance){
        var role=kind?.ToUpperInvariant();
        if(role is not ("MOUSE" or "KEYBOARD" or "HIDCLASS")||instance is not {Length:>0 and <=1024})return false;
        if(instance.StartsWith(@"\\?\HID#",StringComparison.OrdinalIgnoreCase))instance=instance[4..].Replace('#','\\');
        if(!instance.StartsWith(@"HID\",StringComparison.OrdinalIgnoreCase)&&!instance.StartsWith(@"USB\",StringComparison.OrdinalIgnoreCase))return false;
        var device=instance.Split('\\',3)[1];
        var id=Id(device);
        if(id is "046D:C231" or "046D:C232")return true;
        if(role=="HIDCLASS")return false;
        if(id=="3554:FA09")return role=="KEYBOARD";
        return device.Split('&').Contains("MI_01",StringComparer.OrdinalIgnoreCase)&&
            (id=="258A:010C"||id=="046D:C08F"&&role=="KEYBOARD");
    }
    static bool Generic(string label)=>Regex.IsMatch(label,@"^(?:HID[- ]|USB (?:Composite|Input|Audio Device|Root Hub|PnP Sound Device)|Generic |Стандартн|Составное USB|Устройство (?:ввода USB|HID)|Клавиатура HID|USB-устройство|Корневой USB|HID$|Mouse$|Keyboard$|Мышь$|Клавиатура$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static string? Label(byte[] bytes,int size){
        var label=Encoding.Unicode.GetString(bytes,0,size).TrimEnd('\0').Trim();
        if(label.Length is <2 or >100||label.Contains('\\')||label.Any(c=>char.IsControl(c)||char.IsSurrogate(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)||Generic(label))return null;
        return label;
    }
    public static string? ReadHidModel(SafeFileHandle handle){
        var bytes=new byte[512];
        return HidD_GetProductString(handle,bytes,(uint)bytes.Length)?Label(bytes,bytes.Length):null;
    }
    static string? HidModel(string instance){
        var hid=new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");
        if(CM_Get_Device_Interface_List_SizeW(out var size,ref hid,instance,0)!=0||size is <2 or >16384)return null;
        var list=new char[size];
        if(CM_Get_Device_Interface_ListW(ref hid,instance,list,size,0)!=0)return null;
        foreach(var path in new string(list).Split('\0',StringSplitOptions.RemoveEmptyEntries).Take(8)){
            if(!path.StartsWith(@"\\?\hid#",StringComparison.OrdinalIgnoreCase))continue;
            // Request no data access. This handle is used for descriptor metadata only.
            using var handle=CreateFileW(path,0,3,IntPtr.Zero,3,0,IntPtr.Zero);
            if(!handle.IsInvalid&&ReadHidModel(handle) is {} name)return name;
        }
        return null;
    }
    static string? Property(uint node,PropertyKey key){
        var bytes=new byte[1024];uint size=(uint)bytes.Length;
        if(CM_Get_DevNode_PropertyW(node,ref key,out var type,bytes,ref size,0)!=0||type!=18||size is <4 or >1024||size%2!=0)return null;
        return Label(bytes,(int)size);
    }
    static string Display(string kind,string fallback,string? product,string? id){
        if(!string.IsNullOrEmpty(product)){
            if(id?.StartsWith("046D:")==true&&!product.Contains("Logitech",StringComparison.OrdinalIgnoreCase))
                product="Logitech "+product;
            if(kind.Equals("AudioEndpoint",StringComparison.OrdinalIgnoreCase)&&fallback.Length>0){
                if(fallback.Contains(product,StringComparison.OrdinalIgnoreCase))return fallback;
                // Keep the speaker and microphone distinction, even on a shared headset.
                return fallback+" · "+product;
            }
            return product;
        }
        if(id==null||!Generic(fallback)&&!fallback.Contains("USB Audio",StringComparison.OrdinalIgnoreCase))return fallback;
        var vendor=id[..4] switch{"046D"=>"Logitech","0951"=>"Kingston","1532"=>"Razer","1038"=>"SteelSeries","03F0"=>"HP","1B1C"=>"Corsair",_=>"USB"};
        return $"{fallback} · {vendor} {id}";
    }
    // A vendor can expose a virtual mouse and keyboard even with the USB cable removed.
    // Follow only the local device tree, stopping at a known physical bus or software root.
    public static bool SoftwareHid(string instance){
        if(!OperatingSystem.IsWindows()||!instance.StartsWith(@"HID\",StringComparison.OrdinalIgnoreCase))return false;
        try{
            if(CM_Locate_DevNodeW(out var node,instance,0)!=0)return false;
            for(int depth=0;depth<8;depth++){
                if(CM_Get_Parent(out var parent,node,0)!=0)return false;
                var text=new StringBuilder(512);
                if(CM_Get_Device_IDW(parent,text,512,0)!=0)return false;
                string bus=text.ToString().Split('\\',2)[0].ToUpperInvariant();
                if(bus is "USB" or "BTHENUM" or "BTHLEDEVICE" or "BTH" or "I2C" or "ACPI" or "PCI")return false;
                if(bus is "ROOT" or "SWD" or "VMBUS")return true;
                node=parent;
            }
        }catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or ArgumentException){}
        return false;
    }
    public static string Resolve(string? kind,string? instance,string? name){
        var fallback=name??"";
        if(kind?.ToUpperInvariant() is not ("MOUSE" or "KEYBOARD" or "AUDIOENDPOINT" or "MEDIA" or "HIDCLASS")||
            instance is not {Length:>0 and <=512}||!OperatingSystem.IsWindows())return fallback;
        // A manufacturer-provided label is usually more specific than the generic USB receiver.
        if(fallback.Length>0&&!Generic(fallback)&&!fallback.Contains("USB Audio",StringComparison.OrdinalIgnoreCase)&&
           !fallback.Contains("USB PnP",StringComparison.OrdinalIgnoreCase))return fallback;
        var id=Id(instance);
        string? product=null;
        try{
            if(instance.StartsWith(@"HID\",StringComparison.OrdinalIgnoreCase))product=HidModel(instance);
            if(product==null&&CM_Locate_DevNodeW(out var node,instance,0)==0){
                // Stop at the physical USB device. Never attribute a hub's model to a peripheral.
                for(int depth=0;depth<6;depth++){
                    var current=Id(instance);
                    if(id!=null&&current!=null&&current!=id)break;
                    id??=current;
                    product=Property(node,new(new("540b947e-8b40-45bc-a8a2-6a0b894cbda2"),4));
                    if(product==null&&depth>0&&current!=null)product=Property(node,new(new("a45c254e-df1c-4efd-8020-67d146a850e0"),14));
                    if(product!=null||instance.StartsWith(@"USB\",StringComparison.OrdinalIgnoreCase)&&!instance.Contains("&MI_",StringComparison.OrdinalIgnoreCase))break;
                    if(CM_Get_Parent(out var parent,node,0)!=0)break;
                    var next=new StringBuilder(512);
                    if(CM_Get_Device_IDW(parent,next,512,0)!=0)break;
                    instance=next.ToString();
                    if(!instance.StartsWith(@"USB\VID_",StringComparison.OrdinalIgnoreCase)&&!instance.StartsWith(@"HID\VID_",StringComparison.OrdinalIgnoreCase))break;
                    node=parent;
                }
            }
        }catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or ArgumentException or IOException or UnauthorizedAccessException){ }
        return Display(kind,fallback,product,id);
    }
    public static void SelfTest(){
        if(!AuxiliaryHid("keyboard",@"HID\VID_3554&PID_FA09&MI_01&COL01\TEST")||
           AuxiliaryHid("mouse",@"HID\VID_3554&PID_FA09&MI_00\TEST")||
           !AuxiliaryHid("Keyboard",@"HID\VID_046D&PID_C08F&MI_01\TEST")||
           AuxiliaryHid("Mouse",@"HID\VID_046D&PID_C08F&MI_00\TEST")||
           !AuxiliaryHid("mouse",@"\\?\hid#vid_258a&pid_010c&mi_01&col02#test")||
           !AuxiliaryHid("Keyboard",@"HID\VID_258A&PID_010C&MI_01\TEST")||
           AuxiliaryHid("Keyboard",@"HID\VID_258A&PID_010C&MI_00\TEST")||
           AuxiliaryHid("Keyboard",@"HID\VID_258A&PID_010C&MI_010\TEST")||
           !AuxiliaryHid("Mouse",@"HID\VID_046D&PID_C231\TEST")||
           !AuxiliaryHid("Keyboard",@"HID\VID_046D&PID_C232\TEST"))
            throw new InvalidOperationException("Physical HID roles and secondary interfaces");
        var id=Id(@"HID\VID_046D&PID_C08b&MI_00\secret");
        if(id!="046D:C08B"||Display("Mouse","HID-compliant mouse","G502",id)!="Logitech G502"||
            Display("Keyboard","Клавиатура HID",null,id)!="Клавиатура HID · Logitech 046D:C08B"||
            Display("AudioEndpoint","Микрофон (USB Audio Device)","Cloud II",null)!="Микрофон (USB Audio Device) · Cloud II"||
            Display("Mouse","Razer Basilisk",null,id)!="Razer Basilisk"||
            Label(Encoding.Unicode.GetBytes("ID\\SN"),10)!=null||Label(Encoding.Unicode.GetBytes("A\0B"),6)!=null)
            throw new InvalidOperationException("Peripheral display model contract");
        Console.WriteLine("PASS: HID/USB names, audio roles, generic fallback and instance privacy");
    }
}
