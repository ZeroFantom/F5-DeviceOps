using System.Diagnostics;
using System.Runtime.InteropServices;
namespace F5.AgentInternal.Automation;

internal static class ProcessTree {
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct Entry{public uint Size,Usage,Pid;public UIntPtr Heap;public uint Module,Threads,Parent;public int Priority;public uint Flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Exe;}
    [DllImport("kernel32.dll",SetLastError=true)]static extern IntPtr CreateToolhelp32Snapshot(uint flags,uint pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool Process32First(IntPtr h,ref Entry e);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool Process32Next(IntPtr h,ref Entry e);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr h);
    internal static DateTime? Start(int pid){try{using var p=Process.GetProcessById(pid);return p.SessionId==Process.GetCurrentProcess().SessionId?p.StartTime.ToUniversalTime():null;}catch{return null;}}
    static List<(int Pid,int Parent)> Snapshot(){
        var h=CreateToolhelp32Snapshot(2,0);if(h==new IntPtr(-1))throw new IOException("Process snapshot failed");var rows=new List<(int Pid,int Parent)>();
        try{var e=new Entry{Size=(uint)Marshal.SizeOf<Entry>()};if(Process32First(h,ref e)){do{rows.Add(((int)e.Pid,(int)e.Parent));}while(Process32Next(h,ref e));}}finally{CloseHandle(h);}
        return rows;
    }
    internal static bool HasParent(int pid,int parent)=>Snapshot().Contains((pid,parent));
    internal static HashSet<int> Update(Dictionary<int,DateTime> tracked)=>UpdateCore(tracked,int.MaxValue,false);
    // Game observation is passive and bounded. Existing automation callers retain their original semantics.
    internal static HashSet<int> UpdateBounded(Dictionary<int,DateTime> tracked,int maximum)=>UpdateCore(tracked,maximum,true);
    static HashSet<int> UpdateCore(Dictionary<int,DateTime> tracked,int maximum,bool strict)=>Expand(tracked,Snapshot(),Start,maximum,strict);
    static HashSet<int> Expand(Dictionary<int,DateTime> tracked,IReadOnlyList<(int Pid,int Parent)> rows,Func<int,DateTime?> startOf,int maximum,bool strict){
        if(tracked.Count>maximum)throw new IOException("Process lineage limit");
        var living=tracked.Where(x=>startOf(x.Key)==x.Value).Select(x=>x.Key).ToHashSet();
        // Only expand currently verified ancestors; if a bootstrapper exits before discovery, fail closed.
        bool changed;do{changed=false;foreach(var row in rows){
            if(living.Contains(row.Pid)||!living.Contains(row.Parent)||!tracked.TryGetValue(row.Parent,out var parentStart)||startOf(row.Parent)!=parentStart)continue;
            var child=startOf(row.Pid);if(child is not {} t||t<parentStart)continue;
            Record(tracked,row.Pid,t,maximum,strict);living.Add(row.Pid);changed=true;
        }}while(changed);
        return living;
    }
    static void Record(Dictionary<int,DateTime> tracked,int pid,DateTime started,int maximum,bool strict){
        if(strict&&tracked.TryGetValue(pid,out var previous)&&previous!=started)throw new IOException("Reused process identity");
        if(!tracked.ContainsKey(pid)&&tracked.Count>=maximum)throw new IOException("Process lineage limit");
        tracked[pid]=started;
    }
    internal static void BoundedSelfTest(){
        var at=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);var tracked=new Dictionary<int,DateTime>{{1,at}};
        Record(tracked,2,at.AddSeconds(1),2,true);
        void Reject(Action attempt){try{attempt();}catch(IOException){return;}throw new Exception("Unbounded or reused process identity accepted");}
        Reject(()=>Record(tracked,2,at.AddSeconds(2),2,true));Reject(()=>Record(tracked,3,at.AddSeconds(3),2,true));
        if(tracked.Count!=2||tracked[2]!=at.AddSeconds(1))throw new Exception("Bounded lineage changed captured identity");
        var graph=new List<(int Pid,int Parent)>{(2,1),(3,2),(4,9)};
        var live=new Dictionary<int,DateTime>{{1,at},{2,at.AddSeconds(1)},{3,at.AddSeconds(2)},{4,at.AddSeconds(1)},{9,at}};
        DateTime? Read(int pid)=>live.TryGetValue(pid,out var seen)?seen:null;
        var lineage=new Dictionary<int,DateTime>{{1,at}};
        if(!Expand(lineage,graph,Read,4,true).SetEquals([1,2,3])||lineage.ContainsKey(4))throw new Exception("Foreign process adopted");
        live.Remove(1);var missed=new Dictionary<int,DateTime>{{1,at}};
        if(Expand(missed,graph,Read,4,true).Count!=0||missed.Count!=1)throw new Exception("Unobserved child of exited root adopted");
        if(!Expand(lineage,graph,Read,4,true).SetEquals([2,3]))throw new Exception("Previously captured legitimate descendant lost after parent exit");
        live[2]=at.AddSeconds(3);if(Expand(lineage,[(3,2)],Read,4,true).Contains(2))throw new Exception("Reused captured PID treated as live");
    }
}
