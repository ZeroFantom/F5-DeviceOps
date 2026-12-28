using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace F5.Shared;

/// <summary>Resolve Windows peripheral labels locally. No device instance path, serial or HID reports leave this resolver.</summary>
public static partial class PeripheralNames {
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
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint CM_Get_Device_Interface_PropertyW(string path,ref PropertyKey property,out uint type,[Out] byte[] buffer,ref uint size,uint flags);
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
    [StructLayout(LayoutKind.Sequential)]
    struct HidAttributes {public uint Size;public ushort Vendor,Product,Revision;}
    [DllImport("hid.dll",ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_GetAttributes(SafeFileHandle h,ref HidAttributes attributes);

    static readonly Regex HardwareId=new(@"(?:^|[\\&])VID_([0-9A-F]{4})&PID_([0-9A-F]{4})(?:[\\&]|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static string? Id(string value){
        var m=HardwareId.Match(value);
        return m.Success?(m.Groups[1].Value+":"+m.Groups[2].Value).ToUpperInvariant():null;
    }
    // Group composite collections locally only. A missing or computer-wide
    // container must never merge unrelated physical keyboards.
    /// <summary>Возвращает пригодный для локальной группировки идентификатор физического устройства Windows.</summary>
    public static Guid? ContainerId(string? instance){
        if(!OperatingSystem.IsWindows()||instance is not {Length:>0 and <=512}||instance.Any(char.IsControl))return null;
        try{
            if(CM_Locate_DevNodeW(out var node,instance,0)!=0)return null;
            var key=new PropertyKey(new("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"),2);
            var bytes=new byte[16];uint size=16;
            if(CM_Get_DevNode_PropertyW(node,ref key,out var type,bytes,ref size,0)!=0||type!=13||size!=16)return null;
            var id=new Guid(bytes);
            return id==Guid.Empty||id==new Guid("00000000-0000-0000-ffff-ffffffffffff")?null:id;
        }catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or ArgumentException or UnauthorizedAccessException){return null;}
    }
    // Exclude only verified secondary HID collections. A receiver can still be
    // the mouse, and the primary interface of a composite keyboard still counts.
    /// <summary>Распознаёт дополнительные HID-интерфейсы, которые не следует считать отдельной клавиатурой или мышью.</summary>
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
    // This keyboard exposes a mouse collection even when the separate mouse is unplugged.
    // The Windows class label alone is insufficient. Match the resolved HID product AND
    // the hardware portion of this collection's own instance, never a sibling's VID/PID.
    /// <summary>Определяет мышиный интерфейс клавиатуры по модели и аппаратным данным того же интерфейса.</summary>
    public static bool KeyboardMouse(string? kind,string? instance,string? product){
        if(!string.Equals(kind,"Mouse",StringComparison.OrdinalIgnoreCase)||
           !string.Equals(product?.Trim(),"Gaming Keyboard",StringComparison.OrdinalIgnoreCase)||
           instance is not {Length:>0 and <=1024})return false;
        if(instance.StartsWith(@"\\?\HID#",StringComparison.OrdinalIgnoreCase))instance=instance[4..].Replace('#','\\');
        return KeyboardId(instance)=="258A:0049";
    }
    static bool Generic(string label)=>Regex.IsMatch(label,@"^(?:HID[- ]|USB (?:Composite|Input|Audio Device|Root Hub|PnP Sound Device)|Generic |Стандартн|Составное USB|Устройство (?:ввода USB|HID)|Клавиатура HID|USB-устройство|Корневой USB|HID$|Mouse$|Keyboard$|Мышь$|Клавиатура$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static string? Label(byte[] bytes,int size){
        var label=Encoding.Unicode.GetString(bytes,0,size).TrimEnd('\0').Trim();
        if(label.Length is <2 or >100||label.Contains('\\')||label.Any(c=>char.IsControl(c)||char.IsSurrogate(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)||Generic(label))return null;
        return label;
    }
    /// <summary>Читает название модели HID из строки продукта уже открытого устройства.</summary>
    public static string? ReadHidModel(SafeFileHandle handle){
        var bytes=new byte[512];
        return HidD_GetProductString(handle,bytes,(uint)bytes.Length)?Label(bytes,bytes.Length):null;
    }
    static IEnumerable<string> HidInterfaces(string instance){
        var hid=new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");
        if(CM_Get_Device_Interface_List_SizeW(out var size,ref hid,instance,0)!=0||size is <2 or >16384)yield break;
        var list=new char[size];
        if(CM_Get_Device_Interface_ListW(ref hid,instance,list,size,0)!=0)yield break;
        foreach(var path in new string(list).Split('\0',StringSplitOptions.RemoveEmptyEntries).Take(8)){
            if(!path.StartsWith(@"\\?\hid#",StringComparison.OrdinalIgnoreCase))continue;
            yield return path;
        }
    }
    static string? HidModel(string instance)=>HidModel(instance,null,out _);
    static string? HidModel(string instance,string? keyboardId,out ushort revision){
        revision=0;
        foreach(var path in HidInterfaces(instance)){
            // Request no data access. This handle is used for descriptor metadata only.
            using var handle=CreateFileW(path,0,3,IntPtr.Zero,3,0,IntPtr.Zero);
            if(handle.IsInvalid)continue;
            if(keyboardId!=null){
                var attr=new HidAttributes{Size=(uint)Marshal.SizeOf<HidAttributes>()};
                if(HidD_GetAttributes(handle,ref attr)){
                    if($"{attr.Vendor:X4}:{attr.Product:X4}"!=keyboardId)continue;
                    revision=attr.Revision;
                }
            }
            if(ReadHidModel(handle) is {} name)return name;
        }
        return null;
    }
    static string? Property(uint node,PropertyKey key){
        var bytes=new byte[1024];uint size=(uint)bytes.Length;
        if(CM_Get_DevNode_PropertyW(node,ref key,out var type,bytes,ref size,0)!=0||type!=18||size is <4 or >1024||size%2!=0)return null;
        return Label(bytes,(int)size);
    }
    static bool GenericKeyboard(string? name)=>string.IsNullOrWhiteSpace(name)||Generic(name)||
        Regex.IsMatch(name.Trim(),@"^(?:(?:(?:USB|HID|RGB|GAMING|MECHANICAL|WIRED|WIRELESS|MULTIMEDIA)[ -]+)*KEYBOARD(?: DEVICE)?|USB DEVICE|(?:(?:ИГРОВАЯ|МЕХАНИЧЕСКАЯ|USB)[ -]+)*КЛАВИАТУРА)$",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static bool PrivateLabel(string name)=>name.Length>100||name.Any(c=>char.IsControl(c)||char.IsSurrogate(c)||
        char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)||name.Contains('\\')||
        Regex.IsMatch(name,@"\b(?:(?:SERIAL(?: NUMBER)?|S/N|SN|СЕРИЙНЫЙ НОМЕР)[ :=#_-]+\w|VID_|PID_)|\b[0-9A-F]{12,}\b",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static string? KeyboardId(string instance){
        if(!instance.StartsWith(@"HID\VID_",StringComparison.OrdinalIgnoreCase)&&
           !instance.StartsWith(@"USB\VID_",StringComparison.OrdinalIgnoreCase))return null;
        return Id(instance.Split('\\',3)[1]);
    }
    static ushort HardwareRevision(string id,IEnumerable<string> ids){
        ushort found=0;
        foreach(var hardware in ids){
            if(KeyboardId(hardware)!=id)continue;
            var revision=Regex.Match(hardware,@"\A(?:USB|HID)\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}&REV_([0-9A-F]{4})(?:&[A-Z0-9_]+)*\z",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            if(!revision.Success)continue;
            var value=Convert.ToUInt16(revision.Groups[1].Value,16);
            if(value is 0 or ushort.MaxValue)continue;
            if(found!=0&&found!=value)return 0;
            found=value;
        }
        return found;
    }
    static ushort NodeRevision(uint node,string id){
        // DEVPKEY_Device_HardwareIds is a MULTI_SZ. Only return an unambiguous
        // revision from the matching device, never its raw hardware strings.
        var key=new PropertyKey(new("a45c254e-df1c-4efd-8020-67d146a850e0"),3);
        var buffer=new byte[4096];uint size=(uint)buffer.Length;
        if(CM_Get_DevNode_PropertyW(node,ref key,out var type,buffer,ref size,0)!=0||
            type!=0x2012||size is <4 or >4096||size%2!=0)return 0;
        return HardwareRevision(id,Encoding.Unicode.GetString(buffer,0,(int)size).Split('\0',StringSplitOptions.RemoveEmptyEntries));
    }
    static IEnumerable<(string Instance,string? Bus,string? Friendly)> Ancestors(string instance,string id,Action<ushort>? revision=null){
        if(CM_Locate_DevNodeW(out var node,instance,0)!=0)yield break;
        for(int depth=0;depth<6;depth++){
            if(KeyboardId(instance)!=id)yield break;
            if(revision!=null&&NodeRevision(node,id) is >0 and var rev){
                revision(rev);
                revision=null;
            }
            yield return (instance,Property(node,new(new("540b947e-8b40-45bc-a8a2-6a0b894cbda2"),4)),
                Property(node,new(new("a45c254e-df1c-4efd-8020-67d146a850e0"),14)));
            if(CM_Get_Parent(out var parent,node,0)!=0)yield break;
            var text=new StringBuilder(512);
            if(CM_Get_Device_IDW(parent,text,512,0)!=0)yield break;
            instance=text.ToString();
            node=parent;
        }
    }
    // A generic HID string must not mask a more specific USB description.
    // Only inspect the same device's chain, stopping before any upstream hub.
    static string? ParentKeyboard(string id,IEnumerable<(string Instance,string? Bus,string? Friendly)> chain){
        foreach(var (instance,bus,friendly) in chain){
            if(KeyboardId(instance)!=id)break;
            foreach(var label in new[]{bus,friendly}){
                if(label==null||GenericKeyboard(label)||PrivateLabel(label))continue;
                return label;
            }
            if(instance.StartsWith(@"USB\",StringComparison.OrdinalIgnoreCase)&&
                !instance.Split('\\',3)[1].Contains("&MI_",StringComparison.OrdinalIgnoreCase))break;
        }
        return null;
    }
    // Public descriptor path for the local layout detector. The symbolic link
    // is opaque: ask Configuration Manager for its instance, never parse a serial.
    /// <summary>Уточняет модель клавиатуры по локальному интерфейсу, кодам производителя и продукта.</summary>
    public static string? KeyboardModel(string interfacePath,ushort vendor,ushort product,string? reported){
        if(reported!=null&&PrivateLabel(reported))reported=null;
        if(!GenericKeyboard(reported)||!OperatingSystem.IsWindows()||vendor==0||product==0||
           interfacePath is not {Length:>0 and <=1024}||!interfacePath.StartsWith(@"\\?\hid#",StringComparison.OrdinalIgnoreCase))return reported;
        try{
            var key=new PropertyKey(new("78c34fc8-104a-4aca-9ea4-524d52996e57"),256);
            var bytes=new byte[1024];uint size=(uint)bytes.Length;
            if(CM_Get_Device_Interface_PropertyW(interfacePath,ref key,out var type,bytes,ref size,0)!=0||
                type!=18||size is <4 or >1024||size%2!=0)return reported;
            var instance=Encoding.Unicode.GetString(bytes,0,(int)size).TrimEnd('\0');
            var id=$"{vendor:X4}:{product:X4}";
            if(KeyboardId(instance)!=id||instance.Any(char.IsControl)||AuxiliaryHid("keyboard",instance))return reported;
            return ParentKeyboard(id,Ancestors(instance,id))??UcalModel(instance)??reported;
        }catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or ArgumentException or IOException or UnauthorizedAccessException){return reported;}
    }
    static string KeyboardLabel(string fallback,string? product,string id,ushort revision){
        if(product!=null&&!GenericKeyboard(product)&&!PrivateLabel(product))return Display("Keyboard",fallback,product,id);
        var label=string.IsNullOrWhiteSpace(fallback)||PrivateLabel(fallback)?"Клавиатура":fallback.Trim();
        if(product!=null&&!PrivateLabel(product)&&!Generic(product)&&GenericKeyboard(product))label=product;
        var text=Display("Keyboard",label,null,id);
        if(text==label)text+=$" · USB {id}";
        return revision is 0 or ushort.MaxValue?text:$"{text} · REV {revision:X4}";
    }
    static string ResolveKeyboard(string instance,string fallback,string id){
        string? product=null;ushort revision=0;
        try{
            if(instance.StartsWith(@"HID\",StringComparison.OrdinalIgnoreCase))
                product=HidModel(instance,id,out revision);
            if(product==null||GenericKeyboard(product)||PrivateLabel(product)){
                Action<ushort>? setRevision=revision is 0 or ushort.MaxValue?value=>revision=value:null;
                product=ParentKeyboard(id,Ancestors(instance,id,setRevision))??UcalModel(instance)??product;
            }
        }catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or ArgumentException or IOException or UnauthorizedAccessException){}
        return ElfIdentity(instance,product)??KeyboardLabel(fallback,product,id,revision);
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
    /// <summary>Проверяет цепочку устройств Windows, чтобы отличить программный HID от физической периферии.</summary>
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
    /// <summary>Выбирает наиболее информативное название модели для отображения в описи периферии.</summary>
    public static string Resolve(string? kind,string? instance,string? name){
        var fallback=name??"";
        if(kind?.ToUpperInvariant() is not ("MOUSE" or "KEYBOARD" or "AUDIOENDPOINT" or "MEDIA" or "HIDCLASS")||
            instance is not {Length:>0 and <=512}||!OperatingSystem.IsWindows())return fallback;
        if(kind.Equals("Keyboard",StringComparison.OrdinalIgnoreCase)&&KeyboardId(instance) is {} keyboardId&&
           (GenericKeyboard(fallback)||PrivateLabel(fallback)))return ResolveKeyboard(instance,fallback,keyboardId);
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
    /// <summary>Проверяет распознавание моделей и исключение служебных интерфейсов составных устройств.</summary>
    public static void SelfTest(){
        UsbIdentityTests();
        UcalSelfTest();
        ElfTest();
        const string compositeMouse=@"HID\VID_258A&PID_0049&MI_01&COL02\TEST";
        if(!KeyboardMouse("Mouse",compositeMouse,"Gaming Keyboard")||
           !KeyboardMouse("mouse",@"\\?\hid#vid_258a&pid_0049&mi_02#test"," GAMING KEYBOARD ")||
           KeyboardMouse("Keyboard",compositeMouse,"Gaming Keyboard")||
           KeyboardMouse("Mouse",compositeMouse,"2.4G Wireless Receiver")||
           KeyboardMouse("Mouse",compositeMouse,"HID-compliant mouse")||
           KeyboardMouse("Mouse",compositeMouse,null)||
           KeyboardMouse("Mouse",@"HID\VID_258A&PID_0048&MI_01\TEST","Gaming Keyboard")||
           KeyboardMouse("Mouse",@"HID\VID_258A&PID_00490\TEST","Gaming Keyboard")||
           KeyboardMouse("Mouse",@"HID\VID_046D&PID_C08F\VID_258A&PID_0049","Gaming Keyboard"))
            throw new InvalidOperationException("Keyboard mouse collection scope");
        const string keyboard=@"HID\VID_258A&PID_010C&MI_00\private";
        const string composite=@"USB\VID_258A&PID_010C&MI_00\private";
        const string physical=@"USB\VID_258A&PID_010C\private";
        const string mismatch=@"USB\VID_046D&PID_C08F\private";
        const string k="258A:010C",generic="Gaming Keyboard",specific="Redragon K673RGB-PRO";
        if(Marshal.SizeOf<HidAttributes>()!=12||ContainerId(null)!=null||KeyboardId(keyboard)!=k||
           ParentKeyboard(k,[(keyboard,generic,null),(composite,"USB Gaming Keyboard",null),(physical,specific,null)])!=specific||
           ParentKeyboard(k,[(keyboard,null,null),(physical,generic,specific)])!=specific||
           ParentKeyboard(k,[(keyboard,null,null),(physical,generic,null),(physical,specific,null)])!=null||
           ParentKeyboard(k,[(keyboard,generic,null),(mismatch,specific,null)])!=null||
           ParentKeyboard(k,[(physical,"S/N: private-number",null)])!=null||
           ParentKeyboard(k,[(physical,"Gaming Keyboard",null)])!=null||
           KeyboardLabel(generic,generic,k,0x0102)!="Gaming Keyboard · USB 258A:010C · REV 0102"||
           HardwareRevision(k, [@"USB\VID_258A&PID_010C&REV_022F&MI_00",mismatch])!=0x022F||
           HardwareRevision(k, [@"USB\VID_046D&PID_C08F&REV_0001",@"USB\VID_258A&PID_010C&REV_022F\private"])!=0||
           HardwareRevision(k, [@"USB\VID_258A&PID_010C&REV_0001",@"USB\VID_258A&PID_010C&REV_0002"])!=0||
           KeyboardLabel(generic,null,k,0)!="Gaming Keyboard · USB 258A:010C"||
           KeyboardLabel(generic,specific,k,0x0102)!=specific||
           KeyboardModel("",0x258A,0x010C,generic)!=generic||KeyboardModel("",0x258A,0x010C,"S/N: private-number")!=null||
           Display("Mouse","HID-compliant mouse",generic,k)!=generic)
            throw new InvalidOperationException("Keyboard USB parent scope, fallback and privacy");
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
