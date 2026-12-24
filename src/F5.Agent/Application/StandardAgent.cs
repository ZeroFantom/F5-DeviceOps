using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace F5.AgentInternal;

// A task registered with RunLevel=0 may still receive an administrator token
// (for example the built-in Administrator). Reduce only our own client process.
// Never read another process's token, change account/session, or relay arbitrary arguments.
internal static class StandardAgent {
    const uint Machine=1, NormalUser=0x20000, Open=1;
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool SaferCreateLevel(uint scope,uint level,uint flags,out IntPtr handle,IntPtr reserved);
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool SaferComputeTokenFromLevel(IntPtr level,IntPtr current,out SafeAccessTokenHandle token,uint flags,IntPtr reserved);
    [DllImport("advapi32.dll")] static extern bool SaferCloseLevel(IntPtr level);
    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfo {
        public int Size;
        public IntPtr Reserved,Desktop,Title;
        public int X,Y,Width,Height,CharsX,CharsY,Attributes,Flags;
        public short Show,ReservedSize;
        public IntPtr ReservedBytes,Input,Output,Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo {
        public IntPtr Process,Thread;
        public uint ProcessId,ThreadId;
    }
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcessAsUserW(SafeAccessTokenHandle token,string application,StringBuilder command,
        IntPtr processAttributes,IntPtr threadAttributes,bool inheritHandles,uint flags,IntPtr environment,
        string folder,ref StartupInfo startup,out ProcessInfo process);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    [DllImport("kernel32.dll")] static extern uint GetProcessId(SafeProcessHandle process);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(SafeProcessHandle process,out uint code);

    static bool Admin(WindowsIdentity identity)=>new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    static string? Arguments(string[] args)=>args switch{
        []=>"",["--tray"]=>" --tray",["--managed"]=>" --managed",
        ["--tray","--managed"] or ["--managed","--tray"]=>" --tray --managed",
        _=>null
    };

    static SafeProcessHandle Start(string image,WindowsIdentity owner,string suffix){
        if(!SaferCreateLevel(Machine,NormalUser,Open,out var level,IntPtr.Zero))throw new Win32Exception();
        try{
            if(!SaferComputeTokenFromLevel(level,IntPtr.Zero,out var token,0,IntPtr.Zero))throw new Win32Exception();
            using(token){
                using var limited=new WindowsIdentity(token.DangerousGetHandle());
                if(owner.User==null||limited.User!=owner.User||Admin(limited))
                    throw new UnauthorizedAccessException("Windows не предоставила обычный сеанс для этого пользователя.");
                var info=new StartupInfo{Size=Marshal.SizeOf<StartupInfo>()};
                var line=new StringBuilder("\""+image+"\""+suffix);
                if(!CreateProcessAsUserW(token,image,line,IntPtr.Zero,IntPtr.Zero,false,0,IntPtr.Zero,
                    Path.GetDirectoryName(image)!,ref info,out var child))throw new Win32Exception();
                CloseHandle(child.Thread);
                return new SafeProcessHandle(child.Process,true);
            }
        }finally{SaferCloseLevel(level);}
    }

    internal static bool Relaunched(string[] args){
        if(!OperatingSystem.IsWindows()||Arguments(args) is not {} suffix)return false;
        var installed=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent",StationFiles.AgentExecutable);
        if(!string.Equals(installed,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase))return false;
        try{
            using var self=Process.GetCurrentProcess();
            using var owner=WindowsIdentity.GetCurrent();
            if(self.SessionId==0||owner.IsSystem||!Admin(owner))return false;
            using var child=Start(installed,owner,suffix);
            // Only in a managed console which Windows started as administrator.
            // No change to the scheduled task, account, UAC or the interactive tray.
            if(suffix==" --tray --managed"){
                try{ManagedInstallerSession.Attend(GetProcessId(child),()=>WaitForSingleObject(child,1000)!=258);}
                catch(Exception e) when(e is not OutOfMemoryException){Console.Error.WriteLine("F5 installer session: "+e.GetType().Name);}
            }
            return true;
        }catch(Exception e) when(e is Win32Exception or UnauthorizedAccessException or System.Security.SecurityException or
            ArgumentException or DllNotFoundException or EntryPointNotFoundException){
            // Preserve the restricted Explorer handoff when Windows cannot issue a normal token.
            Console.Error.WriteLine("F5 Agent: Windows не предоставила обычный сеанс. "+e.GetType().Name+" "+e.HResult);
            return false;
        }
    }

    internal static int VerifyChild(){
        using var current=WindowsIdentity.GetCurrent();
        return Admin(current)?3:0;
    }
    internal static void SelfTest(){
        ManagedInstallerSession.SelfTest();
        if(Arguments(["--tray","--managed"])!=" --tray --managed"||Arguments(["--managed","--tray"])!=" --tray --managed"||
           Arguments(["--tray","--setup"])!=null||Arguments(["--worker"])!=null||Arguments(["--tray","--tray"])!=null)
            throw new Exception("Client mode isolation");
        if(!OperatingSystem.IsWindows()||Environment.ProcessPath is not {} image||
           !string.Equals(Path.GetFileName(image),StationFiles.AgentExecutable,StringComparison.OrdinalIgnoreCase))return;
        using var owner=WindowsIdentity.GetCurrent();
        if(!Admin(owner)||owner.IsSystem)return;
        using var probe=Start(image,owner," --standard-client-check");
        if(WaitForSingleObject(probe,30000)!=0||!GetExitCodeProcess(probe,out var result)||result!=0)
            throw new Exception("Standard client self-test failed");
        Console.WriteLine("PASS: standard user Agent under elevated host");
    }
}
