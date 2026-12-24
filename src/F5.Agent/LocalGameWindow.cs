using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace F5.AgentInternal;

// VODKA 0.9.1 launcher/src-tauri/src/platform/windows/launch.rs identifies the
// presenter by class and a title-owned window by its HLE property. Never read
// window text or send a message to the game.
internal static class LocalGameWindow {
    delegate bool Visitor(nint hwnd,nint data);
    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] static extern bool EnumWindows(Visitor visit,nint data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd,out Rect rect);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(nint hwnd,StringBuilder name,int max);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern nint GetProp(nint hwnd,string name);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd,uint attribute,out uint value,uint size);

    static bool Matches(string name,bool hooked)=>name=="larp"||hooked;
    static nint Find(uint pid){
        const uint RootOwner=3,Cloaked=14;
        nint found=0;
        var name=new StringBuilder(256);
        EnumWindows((hwnd,_)=>{
            if(GetWindowThreadProcessId(hwnd,out var owner)==0||owner!=pid||!IsWindowVisible(hwnd)||
               IsIconic(hwnd)||GetAncestor(hwnd,RootOwner)!=hwnd||
               !GetClientRect(hwnd,out var rect)||rect.Right<=rect.Left||rect.Bottom<=rect.Top||
               DwmGetWindowAttribute(hwnd,Cloaked,out var hidden,sizeof(uint))!=0||hidden!=0||
               GetClassName(hwnd,name,name.Capacity)==0||!Matches(name.ToString(),GetProp(hwnd,"larp.wndproc")!=0))
                return true;
            found=hwnd;
            return false;
        },0);
        return found;
    }

    // --play leaves the launcher open. Track only a new engine below this exact
    // launcher, in its Windows session and from the verified installation.
    internal static async Task<Process?> Runner(Process launcher,string engine,CancellationToken cancel){
        var since=Stopwatch.StartNew();
        var started=launcher.StartTime.ToUniversalTime();
        var tree=new Dictionary<int,DateTime>{{launcher.Id,started}};
        while(since.Elapsed<TimeSpan.FromSeconds(90)&&!launcher.HasExited){
            cancel.ThrowIfCancellationRequested();
            var children=Process.GetProcessesByName("vodka");
            Process? found=null;
            try{
                if(children.Length!=0){
                    var living=Automation.ProcessTree.Update(tree);
                    foreach(var proc in children){
                        if(!living.Contains(proc.Id)||proc.HasExited||proc.SessionId!=launcher.SessionId||
                            proc.StartTime.ToUniversalTime()!=tree[proc.Id]||
                            !string.Equals(proc.MainModule?.FileName,engine,StringComparison.OrdinalIgnoreCase))continue;
                        found=proc;
                        return proc;
                    }
                }
            }catch(Exception e) when(e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception){}
            finally{foreach(var proc in children)if(proc!=found)proc.Dispose();}
            await Task.Delay(250,cancel).ConfigureAwait(false);
        }
        return null;
    }
    static bool Stable(nint previous,nint current)=>current!=0&&current==previous;
    internal static async Task<string?> Wait(Process child,CancellationToken ct){
        // Observe the original process only. Disposing its Process wrapper on timeout
        // leaves it running. A busy game desktop is expected after launch.
        try{
            var timer=Stopwatch.StartNew();
            var limit=TimeSpan.FromSeconds(90);
            nint previous=0;
            while(timer.Elapsed<limit&&!ct.IsCancellationRequested){
                if(child.HasExited)return "game-exited";
                var current=Find((uint)child.Id);
                if(Stable(previous,current)&&GuestUiAutomation.GuestDesktop()&&timer.Elapsed<limit&&
                   !ct.IsCancellationRequested&&!child.HasExited)return null;
                previous=current;
                await Task.Delay(500,ct).ConfigureAwait(false);
            }
            if(child.HasExited)return "game-exited";
        }catch(Exception e) when(e is not OutOfMemoryException){ /* No reliable observation. */ }
        return "game-window-unconfirmed";
    }

    internal static void SelfTest(){
        if(!Matches("larp",false)||!Matches("title",true)||Matches("#32770",false)||
           Matches("larp-dialog",false)||Matches("LARP",false)||Stable(0,0)||
           Stable(0,1)||Stable(1,2)||!Stable(1,1))
            throw new InvalidOperationException("Game window identity and stability");
    }
}
