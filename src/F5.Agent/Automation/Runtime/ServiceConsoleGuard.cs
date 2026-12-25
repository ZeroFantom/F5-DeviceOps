using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace F5.AgentInternal.Automation;

// Never hide ordinary application windows. Classic consoles hosted by a separate
// conhost or Windows Terminal are intentionally not matched by this guard.
internal static class ServiceConsoleGuard {
    delegate bool WindowCallback(IntPtr hwnd,IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowCallback callback,IntPtr data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,StringBuilder name,int capacity);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd,int command);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    internal static async Task Watch(Process root,CancellationToken token){
        if(!OperatingSystem.IsWindows())return;
        try{
            var started=ProcessTree.Start(root.Id);
            if(started is not {} stamp||stamp!=root.StartTime.ToUniversalTime())return;
            var tracked=new Dictionary<int,DateTime>{{root.Id,stamp}};
            while(!token.IsCancellationRequested){
                var living=ProcessTree.Update(tracked);
                if(living.Count==0)return;
                EnumWindows((hwnd,_)=>{
                    if(!IsWindowVisible(hwnd))return true;
                    GetWindowThreadProcessId(hwnd,out var owner);
                    var pid=(int)owner;
                    if(!living.Contains(pid)||!tracked.TryGetValue(pid,out var expected)||ProcessTree.Start(pid)!=expected)return true;
                    var name=new StringBuilder(128);
                    if(GetClassName(hwnd,name,name.Capacity)>0&&name.ToString()=="ConsoleWindowClass"){
                        GetWindowThreadProcessId(hwnd,out var current);
                        if(current==owner&&ProcessTree.Start(pid)==expected)ShowWindowAsync(hwnd,0);
                    }
                    return true;
                },IntPtr.Zero);
                await Task.Delay(150,token).ConfigureAwait(false);
            }
        }catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception e){Trace.TraceWarning("Service console guard: "+e.GetType().Name);}
    }
}
