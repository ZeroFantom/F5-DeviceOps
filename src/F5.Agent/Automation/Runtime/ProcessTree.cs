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
    internal static HashSet<int> Update(Dictionary<int,DateTime> tracked){
        var rows=Snapshot();
        var living=tracked.Where(x=>Start(x.Key)==x.Value).Select(x=>x.Key).ToHashSet();
        // Only expand currently verified ancestors; if a bootstrapper exits before discovery, fail closed.
        bool changed;do{changed=false;foreach(var row in rows){if(living.Contains(row.Pid)||!living.Contains(row.Parent)||!tracked.TryGetValue(row.Parent,out var parentStart)||Start(row.Parent)!=parentStart)continue;var child=Start(row.Pid);if(child is {} t&&t>=parentStart){tracked[row.Pid]=t;living.Add(row.Pid);changed=true;}}}while(changed);
        return living;
    }
}
