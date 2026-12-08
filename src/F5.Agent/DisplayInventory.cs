using System.Runtime.InteropServices;
using F5.Shared;
internal static class DisplayInventory {
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct DisplayDevice{
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Id;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Key;
    }
    // DEVMODEW: display union occupies 16 bytes, followed by printer/display common fields.
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Mode {
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Device;
        public ushort Spec,Driver,Size,Extra;
        public uint Fields;
        public int X,Y;
        public uint Orientation,FixedOutput;
        public short Color,Duplex,YResolution,TTOption,Collate;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Form;
        public ushort LogPixels;
        public uint Bits,Width,Height,Flags,Frequency,ICMMethod,ICMIntent,MediaType,DitherType,Reserved1,Reserved2,PanningWidth,PanningHeight;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="EnumDisplayDevicesW")]
    [return:MarshalAs(UnmanagedType.Bool)]static extern bool Device(string? name,uint index,ref DisplayDevice device,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="EnumDisplaySettingsW")]
    [return:MarshalAs(UnmanagedType.Bool)]static extern bool Settings(string name,int index,ref Mode mode);
    static DisplayDevice NewDevice()=>new(){Size=Marshal.SizeOf<DisplayDevice>()};
    internal static DisplayMode[] Read(){
        var result=new List<DisplayMode>();
        if(Marshal.SizeOf<Mode>()!=220)return [];
        for(uint i=0;i<32&&result.Count<16;i++){
            var adapter=NewDevice();if(!Device(null,i,ref adapter,0))break;
            if((adapter.Flags&1)==0||(adapter.Flags&8)!=0)continue;
            var mode=new Mode{Size=(ushort)Marshal.SizeOf<Mode>()};
            if(!Settings(adapter.Name,-1,ref mode)||mode.Width is <1 or >32768||mode.Height is <1 or >32768)continue;
            var found=false;
            for(uint j=0;j<16&&result.Count<16;j++){
                var monitor=NewDevice();if(!Device(adapter.Name,j,ref monitor,0))break;
                if((monitor.Flags&1)==0)continue;
                found=true;var parts=(monitor.Id??"").Split('\\');
                var code=parts.Length>1&&parts[0].Equals("MONITOR",StringComparison.OrdinalIgnoreCase)?parts[1]:null;
                result.Add(new(monitor.Description??adapter.Name,code,(int)mode.Width,(int)mode.Height,mode.Frequency is >1 and <=1000?(int)mode.Frequency:null,(adapter.Flags&4)!=0));
            }
            if(!found)result.Add(new(adapter.Name,null,(int)mode.Width,(int)mode.Height,mode.Frequency is >1 and <=1000?(int)mode.Frequency:null,(adapter.Flags&4)!=0));
        }
        return result.ToArray();
    }
}
