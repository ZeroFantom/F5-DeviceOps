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
    // Do not AttachConsole/FreeConsole in the interactive agent: console association
    // is process-wide and can interfere with concurrent automation and redirected I/O.
    // A separate helper would be required to verify console membership safely.
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool AttachConsole(uint pid);
    [DllImport("kernel32.dll")] static extern bool FreeConsole();
    [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
    [DllImport("kernel32.dll")] static extern uint GetConsoleProcessList([Out] uint[] ids,uint count);
    // Runs only in an isolated WinExe worker. Never detach the interactive agent.
    internal static int Probe(string rootText,string stampText,string targetText){
        if(!int.TryParse(rootText,out var root)||!long.TryParse(stampText,out var ticks)||
           !int.TryParse(targetText,out var target)||root<=0||target<=0)return 2;
        try{
            var stamp=new DateTime(ticks,DateTimeKind.Utc);
            if(ProcessTree.Start(root)!=stamp)return 3;
            var tracked=new Dictionary<int,DateTime>{{root,stamp}};
            if(!ProcessTree.Update(tracked).Contains(target))return 3;
            if(!AttachConsole((uint)target))return 3;
            try{
                var ids=new uint[256];
                var count=GetConsoleProcessList(ids,(uint)ids.Length);
                if(count==0||count>ids.Length)return 3;
                var living=ProcessTree.Update(tracked);
                if(ProcessTree.Start(root)!=stamp||!living.Contains(target))return 3;
                for(int i=0;i<count;i++){
                    var pid=(int)ids[i];
                    if(pid==Environment.ProcessId)continue;
                    if(!living.Contains(pid)||!tracked.TryGetValue(pid,out var expected)||ProcessTree.Start(pid)!=expected)return 3;
                }
                var hwnd=GetConsoleWindow();
                if(hwnd==IntPtr.Zero||!IsWindowVisible(hwnd))return 0;
                var name=new StringBuilder(128);
                if(GetClassName(hwnd,name,name.Capacity)>0&&name.ToString()=="ConsoleWindowClass")ShowWindowAsync(hwnd,0);
                return 0;
            }finally{FreeConsole();}
        }catch{return 3;}
    }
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
