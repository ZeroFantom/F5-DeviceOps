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
    static List<(int Pid,int Parent)> Snapshot(bool strict=false){
        var h=CreateToolhelp32Snapshot(2,0);if(h==new IntPtr(-1))throw new IOException("Process snapshot failed");var rows=new List<(int Pid,int Parent)>();
        try{var e=new Entry{Size=(uint)Marshal.SizeOf<Entry>()};if(Process32First(h,ref e)){do{rows.Add(((int)e.Pid,(int)e.Parent));}while(Process32Next(h,ref e));
                if(strict&&Marshal.GetLastWin32Error()!=18)throw new IOException("Incomplete process snapshot");
            }else if(strict)throw new IOException("Empty process snapshot");}finally{CloseHandle(h);}
        return rows;
    }
    internal static bool HasParent(int pid,int parent)=>Snapshot().Contains((pid,parent));
    internal static HashSet<int> Update(Dictionary<int,DateTime> tracked)=>UpdateCore(tracked,int.MaxValue,false);
    // Game observation is passive and bounded. Existing automation callers retain their original semantics.
    internal static HashSet<int> UpdateBounded(Dictionary<int,DateTime> tracked,int maximum)=>UpdateCore(tracked,maximum,true);
    static HashSet<int> UpdateCore(Dictionary<int,DateTime> tracked,int maximum,bool strict){
        // A Toolhelp row is not a process identity. Reject anything created after the
        // first snapshot began, and corroborate the edge while holding the child handle.
        var before=DateTime.UtcNow;
        return Expand(tracked,Snapshot(strict),Start,maximum,strict,strict?(row,start,parent)=>VerifyEdge(row,start,parent,before):null);
    }
    static bool VerifyEdge((int Pid,int Parent) row,DateTime start,DateTime parentStart,DateTime before){
        try{
            using var child=Process.GetProcessById(row.Pid);_=child.SafeHandle;
            using var parent=Process.GetProcessById(row.Parent);_=parent.SafeHandle;
            using var current=Process.GetCurrentProcess();int session=current.SessionId;
            bool Same()=>!child.HasExited&&!parent.HasExited&&child.SessionId==session&&parent.SessionId==session&&
                child.StartTime.ToUniversalTime()==start&&parent.StartTime.ToUniversalTime()==parentStart;
            return Same()&&Corroborated(row,start,parentStart,before,Snapshot(true))&&Same();
        }catch(Exception e) when(e is not OutOfMemoryException){return false;}
    }
    static bool Corroborated((int Pid,int Parent) row,DateTime start,DateTime parentStart,DateTime before,
        IReadOnlyList<(int Pid,int Parent)> fresh)=>start>=parentStart&&start<=before&&fresh.Count(x=>x.Pid==row.Pid)==1&&fresh.Contains(row);
    static HashSet<int> Expand(Dictionary<int,DateTime> tracked,IReadOnlyList<(int Pid,int Parent)> rows,Func<int,DateTime?> startOf,int maximum,bool strict,
        Func<(int Pid,int Parent),DateTime,DateTime,bool>? corroborate=null){
        if(tracked.Count>maximum)throw new IOException("Process lineage limit");
        var living=new HashSet<int>();
        foreach(var pair in tracked){
            var started=startOf(pair.Key);
            // A previously proven PID in the actual snapshot whose identity cannot be
            // read is uncertainty, not absence. Never classify it as a dead intermediary.
            if(strict&&started==null&&rows.Any(row=>row.Pid==pair.Key))throw new IOException("Tracked process identity unreadable");
            if(started==pair.Value)living.Add(pair.Key);
        }
        // Only expand currently verified ancestors; if a bootstrapper exits before discovery, fail closed.
        bool changed;do{changed=false;foreach(var row in rows){
            if(living.Contains(row.Pid)||!living.Contains(row.Parent)||!tracked.TryGetValue(row.Parent,out var parentStart)||startOf(row.Parent)!=parentStart)continue;
            var child=startOf(row.Pid);if(child is not {} t||t<parentStart)continue;
            if(strict&&(rows.Count(x=>x.Pid==row.Pid)!=1||corroborate!=null&&!corroborate(row,t,parentStart)))throw new IOException("Unverified process lineage edge");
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
        // The PID was first seen in the Toolhelp row, but was reused before reading its creation time.
        var reused=new Dictionary<int,DateTime>{{1,at}};
        bool Verify((int Pid,int Parent) row,DateTime start,DateTime parent)=>Corroborated(row,start,parent,at.AddMilliseconds(500),[(2,9)]);
        Reject(()=>Expand(reused,[(2,1)],Read,4,true,Verify));
        if(reused.Count!=1||Corroborated((2,1),at.AddSeconds(1),at,at.AddMilliseconds(500),[(2,1)])||
            Corroborated((2,1),at.AddSeconds(1),at,at.AddSeconds(2),[(2,1),(2,9)])||
            !Corroborated((2,1),at.AddSeconds(1),at,at.AddSeconds(2),[(2,1)]))
            throw new Exception("First-observed reused/ambiguous PID accepted");
        live.Remove(1);var missed=new Dictionary<int,DateTime>{{1,at}};
        if(Expand(missed,graph,Read,4,true).Count!=0||missed.Count!=1)throw new Exception("Unobserved child of exited root adopted");
        if(!Expand(lineage,graph,Read,4,true).SetEquals([2,3]))throw new Exception("Previously captured legitimate descendant lost after parent exit");
        live[2]=at.AddSeconds(3);if(Expand(lineage,[(3,2)],Read,4,true).Contains(2))throw new Exception("Reused captured PID treated as live");
        // The confirmed engine has left, but a formerly proven intermediary still has a
        // Toolhelp row; inability to read its identity cannot justify resetting save slots.
        live.Remove(2);live.Remove(3);
        Reject(()=>Expand(lineage,[(2,1)],Read,4,true));
        if(Expand(lineage,[],Read,4,true).Count!=0)throw new Exception("Genuinely absent tracked processes remain live");
    }
}
