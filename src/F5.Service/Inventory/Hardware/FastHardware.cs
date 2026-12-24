using System.Runtime.InteropServices;
using F5.Shared;

// Cheap Windows counters: no shell or WMI for CPU, RAM, logical volumes.
sealed class FastHardware {
    [StructLayout(LayoutKind.Sequential)] struct FileTime { public uint Low, High; public readonly ulong Value => ((ulong)High << 32) | Low; }
    [StructLayout(LayoutKind.Sequential)] struct MemoryStatus { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual; }
    [DllImport("kernel32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool GetSystemTimes(out FileTime idle,out FileTime kernel,out FileTime user);
    [DllImport("kernel32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    (ulong Idle,ulong Kernel,ulong User)? previous;
    public double? Cpu(){
        if(!GetSystemTimes(out var idle,out var kernel,out var user)){previous=null;return null;}
        var current=(Idle:idle.Value,Kernel:kernel.Value,User:user.Value);var old=previous;previous=current;
        if(old is not {} p||current.Idle<p.Idle||current.Kernel<p.Kernel||current.User<p.User)return null;
        double total=(double)(current.Kernel-p.Kernel)+(current.User-p.User);double free=current.Idle-p.Idle;
        return total>0&&free<=total?100*(total-free)/total:null;
    }
    public static (long? Total,long? Free) Memory(){var m=new MemoryStatus{Length=(uint)Marshal.SizeOf<MemoryStatus>()};return GlobalMemoryStatusEx(ref m)&&m.TotalPhys>0&&m.TotalPhys<=long.MaxValue&&m.AvailPhys<=m.TotalPhys?((long)m.TotalPhys,(long)m.AvailPhys):(null,null);}
    public static VolumeMetric[] Volumes(){var result=new List<VolumeMetric>();foreach(var d in DriveInfo.GetDrives()){try{if(d.DriveType!=DriveType.Fixed||!d.IsReady)continue;var total=d.TotalSize;var free=d.TotalFreeSpace;if(total>0&&free>=0&&free<=total)result.Add(new(d.Name,total,free));}catch(IOException){}catch(UnauthorizedAccessException){}}return result.Take(32).ToArray();}
}
