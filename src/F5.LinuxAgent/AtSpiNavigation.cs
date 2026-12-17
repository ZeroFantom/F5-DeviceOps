using System.Runtime.InteropServices;
using System.Diagnostics;
using Item=F5.LinuxAgent.LinuxAppPilot.Item;
using Snapshot=F5.LinuxAgent.LinuxAppPilot.Snapshot;

namespace F5.LinuxAgent;

// The native bridge exists only in the short-lived AT-SPI process. We inspect
// navigation roles in one active frame, never document text or field values.
internal static class AtSpiNavigation
{
    const string Lib="libatspi.so.0";
    enum Role { Filler=20,Frame=23,LayeredPane=30,Tab=37,TabList=38,Panel=39,Password=40,Button=43,RootPane=46,Toolbar=63,Window=69,Section=85,Group=99 }
    enum State { Active=1,Busy=3,Defunct=6,Editable=7,Enabled=8,Selectable=22,Selected=23,Sensitive=24,Showing=25,Stale=27,Visible=30 }
    [DllImport(Lib)] static extern int atspi_init();
    [DllImport(Lib)] static extern void atspi_set_timeout(int normal,int startup);
    [DllImport(Lib)] static extern nint atspi_get_desktop(int i);
    [DllImport(Lib)] static extern int atspi_accessible_get_process_id(nint node,nint error=0);
    [DllImport(Lib)] static extern nint atspi_accessible_get_name(nint node,nint error=0);
    [DllImport(Lib)] static extern Role atspi_accessible_get_role(nint node,nint error=0);
    [DllImport(Lib)] static extern nint atspi_accessible_get_state_set(nint node);
    [DllImport(Lib)] static extern int atspi_state_set_contains(nint set,State state);
    [DllImport(Lib)] static extern int atspi_accessible_get_child_count(nint node,nint error=0);
    [DllImport(Lib)] static extern nint atspi_accessible_get_child_at_index(nint node,int i,nint error=0);
    [DllImport(Lib)] static extern nint atspi_accessible_get_selection_iface(nint node);
    [DllImport(Lib)] static extern int atspi_selection_select_child(nint selection,int index,nint error=0);
    [DllImport(Lib)] static extern nint atspi_accessible_get_action_iface(nint node);
    [DllImport(Lib)] static extern int atspi_action_get_n_actions(nint action,nint error=0);
    [DllImport(Lib)] static extern nint atspi_action_get_name(nint action,int i,nint error=0);
    [DllImport(Lib)] static extern int atspi_action_do_action(nint action,int i,nint error=0);
    [DllImport(Lib)] static extern void atspi_accessible_clear_cache(nint node);
    [DllImport("libgobject-2.0.so.0")] static extern void g_object_unref(nint obj);
    [DllImport("libglib-2.0.so.0")] static extern void g_free(nint ptr);
    [DllImport("libglib-2.0.so.0")] static extern int g_main_context_iteration(nint context,int block);
    [DllImport("libc")] static extern uint getuid();

    // Public x64 AtspiObject/AtspiApplication layout. Bind approval to the actual
    // accessible object on its original bus, not just its ordinal or caption.
    [StructLayout(LayoutKind.Sequential)] struct GObject { public nint Type;public uint RefCount;public nint Data; }
    [StructLayout(LayoutKind.Sequential)] struct Accessible { public GObject Object;public nint App,Path; }
    [StructLayout(LayoutKind.Sequential)] struct App { public GObject Object;public nint Hash,BusName; }
    static string Identity(nint node)
    {
        if(nint.Size!=8)throw new NotSupportedException();
        var obj=Marshal.PtrToStructure<Accessible>(node);
        var app=Marshal.PtrToStructure<App>(obj.App);
        var bus=Marshal.PtrToStringUTF8(app.BusName);
        var path=Marshal.PtrToStringUTF8(obj.Path);
        if(bus is not {Length:>0 and <=128}||path is not {Length:>0 and <=512}||!path.StartsWith('/'))throw new InvalidDataException();
        return bus+"|"+path;
    }
    static string Text(nint value)
    {
        try{return Marshal.PtrToStringUTF8(value)??"";}
        finally{if(value!=0)g_free(value);}
    }
    static bool Visible(nint node,bool active=false)
    {
        var set=atspi_accessible_get_state_set(node);
        if(set==0)return false;
        bool Has(State state)=>atspi_state_set_contains(set,state)!=0;
        try{return Has(State.Showing)&&Has(State.Visible)&&Has(State.Enabled)&&Has(State.Sensitive)&&
            !Has(State.Busy)&&!Has(State.Defunct)&&!Has(State.Stale)&&!Has(State.Editable)&&(!active||Has(State.Active));}
        finally{g_object_unref(set);}
    }
    static bool Has(nint node,State state)
    {
        var set=atspi_accessible_get_state_set(node);
        if(set==0)return false;
        try{return atspi_state_set_contains(set,state)!=0;}finally{g_object_unref(set);}
    }
    static bool PathAllowed(string kind,string? exe,string home)=>kind switch{
        "audio"=>exe=="/usr/bin/pavucontrol",
        "steam"=>exe is "/usr/lib/steam/steam" or "/usr/lib/steam/steamwebhelper"||
            home.StartsWith('/')&&new[]{".local/share/Steam",".steam/debian-installation"}.Any(root=>
                exe==Path.Combine(home,root,"ubuntu12_32/steam")||exe==Path.Combine(home,root,"ubuntu12_64/steamwebhelper")),
        _=>false};
    static string? ProcessKey(string kind,int pid)
    {
        if(pid<=1)return null;
        try{
            var path="/proc/"+pid+"/";
            var exe=new FileInfo(path+"exe").LinkTarget;
            if(!PathAllowed(kind,exe,Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))return null;
            var status=File.ReadAllLines(path+"status");
            var expected=Enumerable.Repeat(getuid().ToString(),4);
            var ids=status.Single(s=>s.StartsWith("Uid:",StringComparison.Ordinal)).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(!ids.Skip(1).SequenceEqual(expected)||!status.Any(s=>s.StartsWith("CapEff:",StringComparison.Ordinal)&&s[7..].Trim()=="0000000000000000"))return null;
            var stat=File.ReadAllText(path+"stat");
            var start=stat[(stat.LastIndexOf(')')+2)..].Split(' ')[19];
            return pid+"|"+start+"|"+exe;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidOperationException){return null;}
    }
    static bool Title(string kind,string text)=>kind switch{
        "audio"=>text is "Volume Control" or "PulseAudio Volume Control" or "Регулятор громкости PulseAudio" or "Громкость",
        "steam"=>text is "Steam" or "Steam Settings" or "Настройки Steam",
        _=>false};

    // One finite set of owned references per pass. The chosen set survives until
    // activation or worker exit. Waiting for focus never retains previous trees.
    sealed class References:IDisposable
    {
        readonly List<nint> refs=[];
        internal nint Own(nint ptr){if(ptr!=0)refs.Add(ptr);return ptr;}
        internal IEnumerable<(nint Node,int Index)> Children(nint parent,int max)
        {
            int count=atspi_accessible_get_child_count(parent);
            if(count<0||count>max)throw new InvalidDataException();
            for(int i=0;i<count;i++){
                var child=Own(atspi_accessible_get_child_at_index(parent,i));
                if(child==0)throw new InvalidDataException();
                yield return(child,i);
            }
        }
        public void Dispose(){foreach(var ptr in refs)g_object_unref(ptr);refs.Clear();}
    }
    internal sealed record Target(nint Node,nint Parent,nint Interface,int Index);
    internal sealed record Scan(Snapshot View,nint Frame,Target[] Targets,IDisposable References):IDisposable
    {
        public void Dispose()=>References.Dispose();
    }
    static Scan? ScanWindow(References refs,string kind,nint frame,int pid,string process)
    {
        if(!Title(kind,Text(atspi_accessible_get_name(frame))))return null;
        var items=new List<Item>();
        var targets=new List<Target>();
        int visited=0;
        void Walk(nint parent,int depth)
        {
            if(depth>12)throw new InvalidDataException();
            var group=atspi_accessible_get_role(parent);
            foreach(var (node,index) in refs.Children(parent,96)){
                if(++visited>240)throw new InvalidDataException();
                if(atspi_accessible_get_process_id(node)!=pid)continue;
                var role=atspi_accessible_get_role(node);
                if(role==Role.Password&&Has(node,State.Showing))throw new InvalidDataException();
                if(!Visible(node))continue;
                if(role is Role.Filler or Role.TabList or Role.Panel or Role.Toolbar or Role.Section or Role.Group or Role.RootPane or Role.LayeredPane){
                    Walk(node,depth+1);
                    continue;
                }
                bool tab=role==Role.Tab&&group==Role.TabList&&Has(node,State.Selectable);
                if(!tab&&(kind!="steam"||role!=Role.Button||group!=Role.Toolbar))continue;
                var type=tab?"tab":"button";
                var caption=LinuxAppPilot.PublicName(kind,type,Text(atspi_accessible_get_name(node)));
                if(caption==null)continue;
                var iface=refs.Own(tab?atspi_accessible_get_selection_iface(parent):atspi_accessible_get_action_iface(node));
                if(iface==0||!tab&&(atspi_action_get_n_actions(iface)!=1||Text(atspi_action_get_name(iface,0)) is not ("click" or "press" or "activate")))continue;
                var key=LinuxAppPilot.Digest(Identity(parent)+"|"+index+"|"+Identity(node));
                items.Add(new(items.Count+1,caption,type,Has(node,State.Selected),key));
                targets.Add(new(node,parent,iface,index));
            }
        }
        Walk(frame,0);
        if(!Visible(frame,true)||ProcessKey(kind,pid)!=process)return null;
        return new(new(kind,LinuxAppPilot.Digest(process+"|"+Identity(frame)),[..items]),frame,[..targets],refs);
    }
    static bool initialized;
    internal static Scan? Read(string kind,int waitMs)
    {
        if(!initialized){
            atspi_set_timeout(600,1500);
            if(atspi_init()!=0)return null;
            initialized=true;
        }
        var watch=Stopwatch.StartNew();
        do{
            for(int i=0;i<32&&g_main_context_iteration(0,0)!=0;i++){}
            var refs=new References();
            Scan? scan=null;
            try{
                var desktop=refs.Own(atspi_get_desktop(0));
                if(desktop==0)return null;
                foreach(var (app,_) in refs.Children(desktop,128)){
                    var pid=atspi_accessible_get_process_id(app);
                    if(ProcessKey(kind,pid) is not {} process)continue;
                    atspi_accessible_clear_cache(app);
                    foreach(var (frame,_) in refs.Children(app,32)){
                        if(atspi_accessible_get_process_id(frame)!=pid||!Visible(frame,true))continue;
                        if(scan!=null||atspi_accessible_get_role(frame) is not (Role.Frame or Role.Window))return null;
                        scan=ScanWindow(refs,kind,frame,pid,process);
                        if(scan==null)return null;
                    }
                }
                if(scan!=null)return scan;
            }finally{if(scan==null)refs.Dispose();}
            if(waitMs>0)Thread.Sleep(160);
        }while(watch.ElapsedMilliseconds<waitMs);
        return null;
    }
    internal static bool Activate(Scan scan,int id)
    {
        var item=scan.View.Items[id-1];
        var target=scan.Targets[id-1];
        atspi_accessible_clear_cache(scan.Frame);
        // AT-SPI selects a tab by child index. A toolbar or notebook may have
        // reordered its children since the last scan even if the labels match.
        using var refs=new References();
        var current=refs.Own(atspi_accessible_get_child_at_index(target.Parent,target.Index));
        if(current==0||Identity(current)!=Identity(target.Node)||!Visible(target.Node)||Has(target.Node,State.Selected)||
            LinuxAppPilot.PublicName(scan.View.Kind,item.Kind,Text(atspi_accessible_get_name(target.Node)))!=item.Caption||
            !Visible(scan.Frame,true))return false;
        if((item.Kind=="tab"?atspi_selection_select_child(target.Interface,target.Index):atspi_action_do_action(target.Interface,0))==0)return false;
        for(int i=0;i<8;i++){
            Thread.Sleep(100);
            using var next=Read(scan.View.Kind,0);
            if(next==null||next.View.Window!=scan.View.Window)return false;
            if(next.View.Items.Any(x=>x==item with{Selected=true}))return true;
        }
        return false;
    }
    internal static void SelfTest()
    {
        if(!PathAllowed("audio","/usr/bin/pavucontrol","")||PathAllowed("audio","/tmp/pavucontrol","")||
            !PathAllowed("steam","/home/f5/.local/share/Steam/ubuntu12_64/steamwebhelper","/home/f5")||
            PathAllowed("steam","/home/other/.local/share/Steam/ubuntu12_64/steamwebhelper","/home/f5")||
            Title("steam","Steam — Войти")||!Title("audio","Громкость"))throw new InvalidOperationException("AT-SPI identity contract");
    }
}
