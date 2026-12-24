using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;

namespace F5.Shared;

public static partial class PeripheralNames {
    // The 010C family shares a USB product ID. Only the vendor-defined identity
    // report distinguishes the two profiles in Redragon's K673RGB-PRO 2.0 KB.ini.
    // https://redragon.ru/product/ucal-pro · Dev/kb/{PRO,PRO-MAX}/KB.ini
    // Protocol reference: OpenRGB DetectSinowealthKeyboard10c, command 82.
    // No input reports, LED commands, firmware, settings or serial numbers.
    const int ReportSize=520;
    const string MainKeyboard=@"HID\VID_258A&PID_010C&MI_00\";
    const string ModelCollection=@"HID\VID_258A&PID_010C&MI_01&COL06\";
    static ReadOnlySpan<byte> IdentityHeader=>[6,0x82,1,0,1,0,6,0];
    static string? DecodeUcal(ReadOnlySpan<byte> reply){
        if(reply.Length!=ReportSize||!reply[..8].SequenceEqual(IdentityHeader))return null;
        return reply[8..14] switch {
            [3,0,0,0,0,0x73]=>"Redragon Ucal Pro · K673RGB-PRO",
            [3,0,0,0,0,0xba]=>"Redragon Ucal Pro · K673RGB-PRO-MAX",
            _=>null
        };
    }
    [DllImport("hid.dll",ExactSpelling=true)][return:MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_GetPreparsedData(SafeFileHandle handle,out IntPtr data);
    [DllImport("hid.dll",ExactSpelling=true)][return:MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll",ExactSpelling=true)]
    static extern int HidP_GetCaps(IntPtr data,[Out] ushort[] caps);
    [DllImport("hid.dll",ExactSpelling=true)][return:MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_SetFeature(SafeFileHandle handle,byte[] data,uint length);
    [DllImport("hid.dll",ExactSpelling=true)][return:MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_GetFeature(SafeFileHandle handle,[In,Out] byte[] data,uint length);
    [DllImport("cfgmgr32.dll",EntryPoint="CM_Get_Device_Interface_List_SizeW",ExactSpelling=true)]
    static extern uint SizeOfConnectedHid(out uint size,ref Guid hid,IntPtr filter,uint flags);
    [DllImport("cfgmgr32.dll",EntryPoint="CM_Get_Device_Interface_ListW",ExactSpelling=true)]
    static extern uint ConnectedHid(ref Guid hid,IntPtr filter,[Out] ushort[] list,uint size,uint flags);
    static string? CollectionInstance(string path){
        var key=new PropertyKey(new("78c34fc8-104a-4aca-9ea4-524d52996e57"),256);
        var data=new byte[1024];uint size=(uint)data.Length;
        if(CM_Get_Device_Interface_PropertyW(path,ref key,out var type,data,ref size,0)!=0||
           type!=18||size is <4 or >1024||size%2!=0)return null;
        var id=Encoding.Unicode.GetString(data,0,(int)size).TrimEnd('\0');
        return id.StartsWith(ModelCollection,StringComparison.OrdinalIgnoreCase)&&!id.Any(char.IsControl)?id:null;
    }
    static string[] HidPaths(){
        var hid=new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");
        if(SizeOfConnectedHid(out var size,ref hid,IntPtr.Zero,0)!=0||size is <2 or >262144)return [];
        var list=new ushort[size];
        if(ConnectedHid(ref hid,IntPtr.Zero,list,size,0)!=0)return [];
        return new string(MemoryMarshal.Cast<ushort,char>(list)).Split('\0',StringSplitOptions.RemoveEmptyEntries);
    }
    // Caller holds the shared reservation through the end of the optional stream.
    static string? ReadUcal(string main,Guid container,CancellationToken token,Action<SafeFileHandle,string>? connected=null){
        token.ThrowIfCancellationRequested();
        string? target=null;
        foreach(var path in HidPaths()){
            if(!path.StartsWith(@"\\?\HID#VID_258A&PID_010C&MI_01&COL06#",StringComparison.OrdinalIgnoreCase)||
               CollectionInstance(path) is not {} current||ContainerId(current)!=container)continue;
            if(target!=null)return null;
            target=path;
        }
        if(target==null||ContainerId(main)!=container)return null;
        token.ThrowIfCancellationRequested();
        using var handle=CreateFileW(target,0,3,IntPtr.Zero,3,0,IntPtr.Zero);
        var attr=new HidAttributes{Size=(uint)Marshal.SizeOf<HidAttributes>()};
        if(handle.IsInvalid||!HidD_GetAttributes(handle,ref attr)||attr.Vendor!=0x258a||attr.Product!=0x010c||
           !HidD_GetPreparsedData(handle,out var data))return null;
        try{
            var caps=new ushort[32];
            if(HidP_GetCaps(data,caps)!=0x110000||caps is not [1,0xff00,8,0,ReportSize,..])return null;
        }finally{HidD_FreePreparsedData(data);}
        if(ContainerId(CollectionInstance(target))!=container)return null;
        var request=new byte[ReportSize];IdentityHeader.CopyTo(request);
        var reply=new byte[ReportSize];reply[0]=6;
        token.ThrowIfCancellationRequested();
        if(!HidD_SetFeature(handle,request,ReportSize)||!HidD_GetFeature(handle,reply,ReportSize)||
           ContainerId(main)!=container)return null;
        token.ThrowIfCancellationRequested();
        var model=DecodeUcal(reply);
        if(model!=null&&connected!=null){
            using var active=UcalControl.Shared.DisplayWhileConnected(container,model);
            connected(handle,model);
        }
        return model;
    }
    internal static string? WithVerifiedUcal(Action<SafeFileHandle,string> use,CancellationToken token){
        if(!OperatingSystem.IsWindows())return null;
        using var lease=UcalControl.Shared.ForStream(token);
        var main=HidPaths().Where(x=>x.StartsWith(@"\\?\hid#vid_258a&pid_010c&mi_00#",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(main.Length!=1)return null;
        var key=new PropertyKey(new("78c34fc8-104a-4aca-9ea4-524d52996e57"),256);
        var bytes=new byte[1024];uint size=(uint)bytes.Length;
        if(CM_Get_Device_Interface_PropertyW(main[0],ref key,out var type,bytes,ref size,0)!=0||
            type!=18||size is <4 or >1024||size%2!=0)return null;
        var instance=Encoding.Unicode.GetString(bytes,0,(int)size).TrimEnd('\0');
        if(!instance.StartsWith(MainKeyboard,StringComparison.OrdinalIgnoreCase)||ContainerId(instance) is not {} id||
            id==Guid.Empty||id==new Guid("00000000-0000-0000-ffff-ffffffffffff"))return null;
        return ReadUcal(instance,id,token,use);
    }
    // Keep the inventory loop responsive even if an unplugged HID miniport stalls.
    // A cache entry applies only to an observed container and never authorizes a download.
    /// <summary>Уточняет вариант клавиатуры Ucal по идентификатору устройства с возможностью обновления кэша.</summary>
    public static string? UcalModel(string? instance,bool refresh=false)=>UcalModel(instance,refresh,default);
    /// <summary>Отличает варианты Ucal с общим USB-кодом по ответу устройства с учётом отмены запроса.</summary>
    public static string? UcalModel(string? instance,bool refresh,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(!OperatingSystem.IsWindows()||instance==null||!instance.StartsWith(MainKeyboard,StringComparison.OrdinalIgnoreCase)||
           ContainerId(instance) is not {} container||container==Guid.Empty||container==new Guid("00000000-0000-0000-ffff-ffffffffffff"))return null;
        var model=UcalControl.Shared.Probe(container,refresh,ct=>ReadUcal(instance,container,ct),token);
        return model!=null&&ContainerId(instance)==container?model:null;
    }
    static void UcalSelfTest(){
        UcalLighting.SelfTest();
        UcalControl.SelfTest();
        var data=new byte[ReportSize];IdentityHeader.CopyTo(data);data[8]=3;data[13]=0xba;
        if(DecodeUcal(data)!="Redragon Ucal Pro · K673RGB-PRO-MAX"||DecodeUcal(data.AsSpan(0,14))!=null)
            throw new InvalidOperationException("K673 Pro Max profile");
        data[13]=0x73;
        if(DecodeUcal(data)!="Redragon Ucal Pro · K673RGB-PRO")throw new InvalidOperationException("K673 Pro profile");
        foreach(int index in Enumerable.Range(0,14)){
            data[index]^=1;
            if(DecodeUcal(data)!=null)throw new InvalidOperationException("Unexpected keyboard profile");
            data[index]^=1;
        }
    }
}
