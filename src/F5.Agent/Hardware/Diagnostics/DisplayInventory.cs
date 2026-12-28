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
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="ChangeDisplaySettingsExW")]
    static extern int Change(string name,ref Mode mode,IntPtr hwnd,uint flags,IntPtr param);
    static DisplayDevice NewDevice()=>new(){Size=Marshal.SizeOf<DisplayDevice>()};
    // Only a single, physically identified, active primary display. Do not alter topology.
    static (string Name,string Id)? Single(){
        if(Marshal.SizeOf<Mode>()!=220)return null;
        var active=new List<DisplayDevice>();
        for(uint i=0;i<32;i++){var d=NewDevice();if(!Device(null,i,ref d,0))break;if((d.Flags&1)!=0)active.Add(d);}
        if(active.Count!=1)return null;
        var a=active[0];if((a.Flags&4)==0||(a.Flags&(8u|0x04000000u))!=0)return null;
        var monitors=new List<DisplayDevice>();
        for(uint i=0;i<16;i++){var m=NewDevice();if(!Device(a.Name,i,ref m,0))break;if((m.Flags&1)!=0)monitors.Add(m);}
        if(monitors.Count!=1||string.IsNullOrWhiteSpace(monitors[0].Id))return null;
        return (a.Name,monitors[0].Id);
    }
    static Mode? Current(string name){var m=new Mode{Size=(ushort)Marshal.SizeOf<Mode>()};return Settings(name,-1,ref m)?m:null;}
    /// <summary>Считывает фактический режим того же единственного монитора, который доступен для пробы.</summary>
    internal static F5.AgentInternal.GuestDisplayPreview.Mode? CurrentGuestMode(){
        if(!OperatingSystem.IsWindows()||Single() is not {} screen||Current(screen.Name) is not {} m||m.Frequency<=1)return null;
        return new((int)m.Width,(int)m.Height,(int)m.Frequency);
    }
    internal static F5.AgentInternal.GuestDisplayPreview.Mode? SavedGuestMode(){
        if(Single() is not {} screen)return null;
        var m=new Mode{Size=(ushort)Marshal.SizeOf<Mode>()};
        return Settings(screen.Name,-2,ref m)&&m.Frequency>1&&F5.AgentInternal.GuestDisplayPreview.Valid((int)m.Width,(int)m.Height,(int)m.Frequency)?new((int)m.Width,(int)m.Height,(int)m.Frequency):null;
    }
    internal static F5.AgentInternal.GuestDisplayPreview.Mode[] SupportedGuestModes(){
        if(Single() is not {} screen||Current(screen.Name) is not {} current)return [];
        var list=new HashSet<F5.AgentInternal.GuestDisplayPreview.Mode>();
        for(int i=0;i<4096;i++){
            var m=new Mode{Size=(ushort)Marshal.SizeOf<Mode>()};if(!Settings(screen.Name,i,ref m))break;
            if(m.Bits==current.Bits&&m.Flags==current.Flags&&m.Orientation==current.Orientation&&m.Frequency>1&&F5.AgentInternal.GuestDisplayPreview.Valid((int)m.Width,(int)m.Height,(int)m.Frequency))list.Add(new((int)m.Width,(int)m.Height,(int)m.Frequency));
        }
        return list.OrderBy(x=>x.Width).ThenBy(x=>x.Height).ThenByDescending(x=>x.Hz).Take(512).ToArray();
    }
    static bool Same(Mode a,Mode b)=>a.Width==b.Width&&a.Height==b.Height&&a.Frequency==b.Frequency&&a.Bits==b.Bits&&a.Flags==b.Flags&&a.Orientation==b.Orientation&&a.X==b.X&&a.Y==b.Y;
    static Mode ChangeFields(Mode mode){mode.Fields=0x00040000u|0x00080000u|0x00100000u|0x00200000u|0x00400000u;return mode;}
    // CDS_TEST = 2, flag 0 = temporary/dynamic mode, no registry update.
    internal static string Preview(int width,int height,int hz,Func<bool> allowed,Func<bool> confirm,Action ready){
        var identity=Single();if(identity==null||!allowed())return "unsupported";
        var screen=identity.Value;var previous=Current(screen.Name);if(previous is not {} old||old.Frequency<=1)return "unsupported";
        uint w=width==0?old.Width:(uint)width,h=height==0?old.Height:(uint)height,f=hz==0?old.Frequency:(uint)hz;
        if(!F5.AgentInternal.GuestDisplayPreview.Valid((int)w,(int)h,(int)f)||w<1024||h<720)return "unsupported";
        if(w==old.Width&&h==old.Height&&f==old.Frequency)return "unchanged";
        Mode? selected=null;
        for(int i=0;i<4096;i++){
            var m=new Mode{Size=(ushort)Marshal.SizeOf<Mode>()};
            if(!Settings(screen.Name,i,ref m))break;
            if(m.Width==w&&m.Height==h&&m.Frequency==f&&m.Bits==old.Bits&&m.Flags==old.Flags&&m.Orientation==old.Orientation){m.X=old.X;m.Y=old.Y;selected=m;break;}
        }
        if(selected is not {} target)return "unsupported";
        var change=ChangeFields(target);var restore=ChangeFields(old);
        if(Change(screen.Name,ref restore,IntPtr.Zero,2,IntPtr.Zero)!=0||Change(screen.Name,ref change,IntPtr.Zero,2,IntPtr.Zero)!=0)return "unsupported";
        if(!allowed()||Single()!=identity||Current(screen.Name) is not {} before||!Same(before,old))return "cancelled";
        return PreviewTransaction(
            ()=>Change(screen.Name,ref change,IntPtr.Zero,0,IntPtr.Zero)==0,
            ()=>Single()==identity&&Current(screen.Name) is {} after&&Same(after,target),
            ()=>Single()==identity&&Current(screen.Name) is {} after&&Same(after,old),
            ()=>Change(screen.Name,ref restore,IntPtr.Zero,0,IntPtr.Zero)==0,
            allowed,confirm,ready);
    }
    // Shared transaction for the real driver and fault-injection tests. A callback may throw.
    // The rollback path deliberately ignores permission revocation so it can undo its own action.
    internal static string PreviewTransaction(Func<bool> apply,Func<bool> target,Func<bool> original,Func<bool> restore,Func<bool> allowed,Func<bool> confirm,Action ready){
        bool kept=false,attempted=false;string result="failed";
        try{
            if(!allowed())return "cancelled";
            attempted=true;
            if(apply()&&target()){
                ready();
                if(confirm()&&allowed()&&target()){kept=true;result="kept";}
            }
        }catch{/* fall through to rollback */}
        finally{
            if(!kept&&attempted){
                try{
                    if(original())result="restored";
                    else if(target()&&restore()&&original())result="restored";
                    // A missing screen, different topology or externally changed mode is not safe to overwrite.
                }catch{/* no unverified rollback claim */}
            }
        }
        return result;
    }
    internal static void PreviewSelfTest(){
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("Guest display rollback contract failed");}
        int mode=60,restores=0,applies=0;
        bool Apply(){applies++;mode=144;return true;}
        bool Restore(){restores++;mode=60;return true;}
        bool Target()=>mode==144;bool Original()=>mode==60;
        string Run(Func<bool> confirm,Func<bool>? allowed=null,Action? ready=null)=>PreviewTransaction(Apply,Target,Original,Restore,allowed??(()=>true),confirm,ready??(()=>{}));
        Assert(Run(()=>false)=="restored"&&mode==60&&restores==1);
        Assert(Run(()=>throw new IOException("broken confirmation pipe"))=="restored"&&mode==60&&restores==2);
        Assert(Run(()=>true,ready:()=>throw new IOException("lost parent"))=="restored"&&mode==60&&restores==3);
        bool permit=true;
        Assert(Run(()=>{permit=false;return true;},()=>permit)=="restored"&&mode==60&&restores==4);
        Assert(Run(()=>true)=="kept"&&mode==144&&restores==4);
        mode=60;
        Assert(Run(()=>true,()=>false)=="cancelled"&&mode==60&&applies==5);
        mode=144;Assert(Run(()=>true,()=>false)=="cancelled"&&mode==144&&restores==4&&applies==5);mode=60;
        Assert(Run(()=>{mode=120;return false;})=="failed"&&mode==120&&restores==4);
        mode=60;
        Assert(PreviewTransaction(()=>{mode=144;return false;},Target,Original,Restore,()=>true,()=>false,()=>{})=="restored"&&mode==60&&restores==5);
        Assert(PreviewTransaction(Apply,Target,Original,()=>false,()=>true,()=>false,()=>{})=="failed"&&mode==144);
        Console.WriteLine("PASS: display rollback on timeout, revoked permission, broken pipe, failed apply, and external mode change");
    }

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
