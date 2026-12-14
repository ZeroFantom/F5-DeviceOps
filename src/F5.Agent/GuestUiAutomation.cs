using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace F5.AgentInternal;

// Only the fixed Windows Sound control panel, in the guest's own unelevated desktop.
// No input injection, arbitrary selector, keyboard, clipboard, window content or admin worker.
internal static class GuestUiAutomation {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,StringBuilder name,int max);
    static string HostPath=>Path.Combine(Environment.SystemDirectory,"rundll32.exe");
    internal static int ForegroundPid(){GetWindowThreadProcessId(GetForegroundWindow(),out var pid);return (int)pid;}
    internal static bool GuestDesktop(){
        try{using var identity=WindowsIdentity.GetCurrent();return !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)&&Automation.Program.DesktopReady();}catch{return false;}
    }
    internal static Process Start(){
        if(!GuestDesktop()||GuestResources.GameRunning())throw new InvalidOperationException("Гостевой рабочий стол недоступен.");
        var info=new ProcessStartInfo(HostPath){UseShellExecute=false,WorkingDirectory=Environment.SystemDirectory};
        info.ArgumentList.Add("shell32.dll,Control_RunDLL");info.ArgumentList.Add(Path.Combine(Environment.SystemDirectory,"mmsys.cpl"));
        return Process.Start(info)??throw new IOException("Окно звука не запущено.");
    }
    static string[] Names(string action)=>action switch{GuestPlanner.Recording=>["Recording","Запись"],GuestPlanner.Playback=>["Playback","Воспроизведение"],_=>[]};
    static bool Trusted(Process process){
        try{using var self=Process.GetCurrentProcess();return !process.HasExited&&process.SessionId==self.SessionId&&string.Equals(process.MainModule?.FileName,HostPath,StringComparison.OrdinalIgnoreCase);}catch{return false;}
    }
    static bool Dialog(IntPtr handle,int pid){
        GetWindowThreadProcessId(handle,out var actual);var name=new StringBuilder(128);GetClassName(handle,name,name.Capacity);
        return handle!=IntPtr.Zero&&actual==(uint)pid&&name.ToString()=="#32770";
    }
    internal static GuestActionResult Select(Process process,string action,Func<bool> allowed,CancellationToken ct){
        var names=Names(action);if(names.Length==0)return new(false,GuestMcp.Denied);
        var until=Stopwatch.StartNew();
        try{
            using var automation=new UIA3Automation();
            while(until.Elapsed<TimeSpan.FromSeconds(8)){
                ct.ThrowIfCancellationRequested();if(!allowed()||!GuestDesktop()||!Trusted(process))break;
                var h=GetForegroundWindow();if(!Dialog(h,process.Id)){Thread.Sleep(100);continue;}
                var root=automation.FromHandle(h);
                if(root.Properties.ProcessId.ValueOrDefault!=process.Id||root.Name is not ("Sound" or "Звук"))break;
                var tabs=root.FindAllDescendants(cf=>cf.ByControlType(ControlType.Tab));
                if(tabs.Length!=1)break;
                var items=tabs[0].FindAllChildren(cf=>cf.ByControlType(ControlType.TabItem)).Where(x=>x.Properties.ProcessId.ValueOrDefault==process.Id&&names.Contains(x.Name,StringComparer.OrdinalIgnoreCase)&&x.IsEnabled&&!x.IsOffscreen&&x.Patterns.SelectionItem.IsSupported).ToArray();
                if(items.Length!=1){Thread.Sleep(100);continue;}
                // Recheck the exact foreground HWND and current policy immediately before the single selection.
                if(!allowed()||!GuestDesktop()||GuestResources.GameRunning()||!Trusted(process)||GetForegroundWindow()!=h)break;
                ct.ThrowIfCancellationRequested();
                var selection=items[0].Patterns.SelectionItem.Pattern;
                var selectedNow=selection.IsSelected.Value;
                if(!allowed()||!GuestDesktop()||GuestResources.GameRunning()||!Trusted(process)||GetForegroundWindow()!=h)break;
                ct.ThrowIfCancellationRequested();
                if(!selectedNow)selection.Select();
                if(GetForegroundWindow()==h&&selection.IsSelected.Value)return new(true,action==GuestPlanner.Recording?"Открыта вкладка записи. Здесь можно проверить микрофон. Настройки не изменены.":"Открыта вкладка воспроизведения. Здесь можно проверить устройство вывода. Настройки не изменены.");
                break;
            }
        }catch(OperationCanceledException){throw;}
        catch(Exception e) when(Automation.UiaSupport.Unsupported(e)){return new(false,Automation.UiaSupport.Detail);}
        catch{/* Unknown Windows control tree is not a reason to click elsewhere. */}
        return new(false,"Не удалось подтвердить нужную вкладку. Проверьте окно звука вручную или обратитесь к администратору.");
    }
}
