using System.Runtime.InteropServices;
using Avalonia;

namespace F5.AgentInternal;

/// <summary>Follow an active Windows desktop with the temporary notice only. Never change desktops or system policy.</summary>
internal static class NoticeDesktop {
    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IManager {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(nint window,[MarshalAs(UnmanagedType.Bool)]out bool current);
        [PreserveSig] int GetWindowDesktopId(nint window,out Guid desktop);
        [PreserveSig] int MoveWindowToDesktop(nint window,in Guid desktop);
    }

    [StructLayout(LayoutKind.Sequential)] struct NativeRect {public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo {public uint Size;public NativeRect Monitor,Work;public uint Flags;}
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window,out uint process);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)] static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)] static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint window,uint flags);
    [DllImport("user32.dll", EntryPoint="GetMonitorInfoW")]
    [return:MarshalAs(UnmanagedType.Bool)] static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
    [DllImport("user32.dll")]
    [return:MarshalAs(UnmanagedType.Bool)] static extern bool SetWindowPos(nint window,nint after,int x,int y,int width,int height,uint flags);
    static bool OwnWindow(nint window)=>window!=0&&GetWindowThreadProcessId(window,out var process)!=0&&process==Environment.ProcessId;

    /// <summary>Pick the monitor containing the largest part of the foreground window, including negative screen coordinates.</summary>
    internal static PixelPoint? CenterOfMonitor(int left,int top,int right,int bottom)=>
        right>left&&bottom>top?new PixelPoint(left+(right-left)/2,top+(bottom-top)/2):null;
    /// <summary>Возвращает точку монитора активного окна до показа собственного уведомления; null означает, что Windows не предоставила сведения.</summary>
    internal static PixelPoint? ForegroundMonitorPoint(){
        if(!OperatingSystem.IsWindows())return null;
        var foreground=GetForegroundWindow();
        if(foreground==0)return null;
        var monitor=MonitorFromWindow(foreground,2); // MONITOR_DEFAULTTONEAREST
        if(monitor==0)return null;
        var info=new MonitorInfo{Size=(uint)Marshal.SizeOf<MonitorInfo>()};
        return GetMonitorInfo(monitor,ref info)?
            CenterOfMonitor(info.Monitor.Left,info.Monitor.Top,info.Monitor.Right,info.Monitor.Bottom):null;
    }

    /// <summary>Подтверждает принадлежность окна текущему процессу, его видимость, передний план и отсутствие сворачивания.</summary>
    /// <param name="window">Проверяемый дескриптор окна; чужое окно не подходит.</param>
    internal static bool IsOwnForegroundVisible(nint window)=>OperatingSystem.IsWindows()&&OwnWindow(window)&&
        GetForegroundWindow()==window&&IsWindowVisible(window)&&!IsIconic(window);

    /// <summary>Raise only our own temporary window, without any foreground or desktop-wide input bypass.</summary>
    internal static bool RaiseOwnNotice(nint window){
        if(!OperatingSystem.IsWindows()||!OwnWindow(window))return false;
        const uint noSize=0x0001,noMove=0x0002,noActivate=0x0010,noOwnerZOrder=0x0200;
        return SetWindowPos(window,new nint(-1),0,0,0,0,noSize|noMove|noActivate|noOwnerZOrder);
    }

    /// <summary>Проверяет виртуальный рабочий стол уведомления вне диспетчера Avalonia и при допустимых условиях перемещает только собственное временное окно.</summary>
    /// <param name="window">Собственный дескриптор уведомления.</param>
    /// <returns>True при подтверждённой принадлежности текущему столу, false при неподтверждённом перемещении, null при отсутствии доступного API или сведений.</returns>
    /// <remarks>Вызывающий код ограничивает время проверки отдельно, в том числе если Explorer не отвечает.</remarks>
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
