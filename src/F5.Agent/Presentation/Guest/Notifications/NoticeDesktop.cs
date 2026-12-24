using System.Runtime.InteropServices;

namespace F5.AgentInternal;

/// <summary>Follow an active Windows desktop with the temporary notice only. Never change desktops or system policy.</summary>
internal static class NoticeDesktop {
    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IManager {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(nint window,[MarshalAs(UnmanagedType.Bool)]out bool current);
        [PreserveSig] int GetWindowDesktopId(nint window,out Guid desktop);
        [PreserveSig] int MoveWindowToDesktop(nint window,in Guid desktop);
    }

    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window,out uint process);
    static bool OwnWindow(nint window)=>window!=0&&GetWindowThreadProcessId(window,out var process)!=0&&process==Environment.ProcessId;

    // Run the shell calls outside Avalonia's dispatcher. The caller bounds each probe and
    // tracks the overall lifetime separately, including when Explorer cannot answer.
    internal static Task<bool?> IsCurrentAsync(nint window){
        if(!OperatingSystem.IsWindowsVersionAtLeast(10)||!OwnWindow(window))return Task.FromResult<bool?>(null);
        long started=Environment.TickCount64;
        return Task.Run<bool?>(()=>{
            IManager? shell=null;
            try{
                var type=Type.GetTypeFromCLSID(new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A"));
                if(type==null||Activator.CreateInstance(type) is not IManager manager)return null;
                shell=manager;
                if(shell.IsWindowOnCurrentVirtualDesktop(window,out var current)<0)return null;
                if(current)return true;
                var foreground=GetForegroundWindow();
                if(foreground==0||foreground==window||
                    shell.GetWindowDesktopId(foreground,out var id)<0||id==Guid.Empty||
                    shell.IsWindowOnCurrentVirtualDesktop(foreground,out var live)<0||!live||
                    Environment.TickCount64-started>900||!OwnWindow(window))return false;
                return shell.MoveWindowToDesktop(window,in id)>=0&&
                    shell.IsWindowOnCurrentVirtualDesktop(window,out current)>=0&&current;
            }catch(Exception e) when(e is COMException or TypeLoadException or InvalidCastException or UnauthorizedAccessException or System.Reflection.TargetInvocationException){
                return null;
            }finally{
                if(shell!=null)Marshal.ReleaseComObject(shell);
            }
        });
    }
}
