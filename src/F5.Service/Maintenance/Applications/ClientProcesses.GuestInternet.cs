using F5.Shared;
using System.Diagnostics;
using System.Runtime.InteropServices;

internal static partial class ClientProcesses
{
    [DllImport("wtsapi32.dll",EntryPoint="WTSQuerySessionInformationW",ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GuestInternetWtsQuery(IntPtr server,uint id,int info,out IntPtr data,out uint size);
    [DllImport("wtsapi32.dll",EntryPoint="WTSFreeMemory",ExactSpelling=true)]
    static extern void GuestInternetWtsFree(IntPtr buffer);

    /// <summary>Сверяет удерживаемый дескриптор установленного обычного Agent с токеном и текущим WTSInfoEx физической консоли. Прототип не используется для операций.</summary>
    internal static GuestDesktopStamp? ObserveGuestInternetDesktop(Process heldAgent){
        if(!OperatingSystem.IsWindowsVersionAtLeast(10)||!Environment.Is64BitProcess)return null;
        IntPtr data=IntPtr.Zero;
        try{
            var before=Read(heldAgent);var console=Current();
            var installed=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent",DeviceOpsDefaults.Station.AgentExecutable);
            // Default token only; a linked/elevated administrator token never qualifies.
            if(!Same.Equals(before.Image,installed)||before.Owner.Elevated||before.Owner.Admin||before.Owner.Type!=1||
                before.Owner.Session!=console.Session||before.Owner.Sid!=console.Sid)return null;
            if(!GuestInternetWtsQuery(IntPtr.Zero,(uint)console.Session,25,out data,out var size)||data==IntPtr.Zero||
                size!=Marshal.SizeOf<GuestInternetDesktopObservation>())return null;
            var observed=Marshal.PtrToStructure<GuestInternetDesktopObservation>(data);
            if(!observed.Eligible(WTSGetActiveConsoleSessionId(),DateTime.UtcNow.ToFileTimeUtc(),true)||
                observed.Session!=console.Session||before.Started<DateTime.FromFileTimeUtc(observed.Logon).Ticks)return null;
            if(Read(heldAgent)!=before||Current()!=console||WTSGetActiveConsoleSessionId()!=observed.Session)return null;
            return new(console.Session,observed.Logon,observed.Connected,observed.Disconnected,before.Pid,before.Started,before.Owner.Sid);
        }catch(Exception e) when(e is not OutOfMemoryException){return null;}
        finally{if(data!=IntPtr.Zero)GuestInternetWtsFree(data);}
    }
}
