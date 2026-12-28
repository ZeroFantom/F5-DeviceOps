using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace F5.AgentInternal;

// A private, unnamed job per launch. Only the process created here is assigned.
// Closing the agent (including an unexpected exit) also terminates its job.
internal sealed class OwnedProcessJob : IDisposable {
    [StructLayout(LayoutKind.Sequential)] struct Limits {
        public long ProcessTime,JobTime;public uint Flags;public nuint Min,Max;public uint Active;
        public nuint Affinity;public uint Priority,Scheduling;
        public ulong Read,Write,Other,ReadBytes,WriteBytes,OtherBytes;
        public nuint ProcessMemory,JobMemory,PeakProcess,PeakJob;
    }
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern SafeFileHandle CreateJobObjectW(IntPtr attributes,IntPtr name);
    [DllImport("kernel32.dll")]
    static extern bool SetInformationJobObject(SafeFileHandle job,int kind,ref Limits limits,uint length);
    [DllImport("kernel32.dll")]
    static extern bool AssignProcessToJobObject(SafeFileHandle job,SafeProcessHandle process);

    [StructLayout(LayoutKind.Sequential)] struct Accounting {
        public long UserTime,KernelTime,LastUserTime,LastKernelTime;
        public uint PageFaults,TotalProcesses,ActiveProcesses,TerminatedProcesses;
    }
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool QueryInformationJobObject(SafeFileHandle job,int kind,out Accounting info,uint length,out uint returned);

    readonly SafeFileHandle handle=CreateJobObjectW(IntPtr.Zero,IntPtr.Zero);

    /// <summary>Проверяет только этот закрытый Job Object. При отсутствии достоверных данных возвращает null.</summary>
    internal bool? EmptyAfterStart(){
        const int basicAccounting=1;
        var size=(uint)Marshal.SizeOf<Accounting>();
        if(!QueryInformationJobObject(handle,basicAccounting,out var info,size,out var returned)||
           returned!=size||info.TotalProcesses==0||info.ActiveProcesses>info.TotalProcesses)return null;
        return info.ActiveProcesses==0;
    }

    internal OwnedProcessJob(){
        var limits=new Limits{Flags=0x2000}; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if(!handle.IsInvalid&&SetInformationJobObject(handle,9,ref limits,(uint)Marshal.SizeOf<Limits>()))return;
        handle.Dispose();
        throw new IOException("Cannot create child process job.");
    }
    internal Process Start(ProcessStartInfo start){
        if(handle.IsClosed||start.UseShellExecute)throw new InvalidOperationException();
        var child=Process.Start(start)??throw new IOException("Cannot start child process.");
        try{
            if(!AssignProcessToJobObject(handle,child.SafeHandle))throw new IOException("Cannot contain child process.");
            return child;
        }catch{
            using(child)if(!child.HasExited){child.Kill(entireProcessTree:false);child.WaitForExit(3000);}
            throw;
        }
    }
    public void Dispose()=>handle.Dispose();
}
