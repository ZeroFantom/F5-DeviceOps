using System.Diagnostics;
using System.Runtime.InteropServices;
using F5.Shared;
sealed class UsageCollector {
    readonly string run=Guid.NewGuid().ToString("N");long sequence;long last=long.MinValue;
    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size; public uint Tick; }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
    public UsageSample? Collect(){
        var now=Environment.TickCount64;if(last!=long.MinValue&&now-last<9000)return null;last=now;
        if(!OperatingSystem.IsWindows())return null;
        try{
            using var self=Process.GetCurrentProcess();var session=self.SessionId;
            if(WTSGetActiveConsoleSessionId()!=(uint)session)return new(run,++sequence,[],null,true);
            var input=new LastInput{Size=(uint)Marshal.SizeOf<LastInput>()};
            var idle=!GetLastInputInfo(ref input)||unchecked((uint)Environment.TickCount-input.Tick)>120000;
            GetWindowThreadProcessId(GetForegroundWindow(),out var foregroundPid);
            var apps=new HashSet<string>(StringComparer.OrdinalIgnoreCase);string? foreground=null;
            foreach(var p in Process.GetProcesses()){using(p){try{if(p.SessionId!=session)continue;var n=p.ProcessName;if(!UsageCatalog.Include(n))continue;
                if((uint)p.Id==foregroundPid){foreground=n;apps.Add(n);}
                else if(p.MainWindowHandle!=IntPtr.Zero||UsageCatalog.Game(n)!=null)apps.Add(n);
            }catch{}}}
            var selected=apps.Order(StringComparer.OrdinalIgnoreCase).Take(64).ToList();
            if(foreground!=null&&!selected.Contains(foreground,StringComparer.OrdinalIgnoreCase)){if(selected.Count==64)selected.RemoveAt(63);selected.Add(foreground);}
            return new(run,++sequence,selected.ToArray(),idle?null:foreground,idle);
        }catch{return null;}
    }
}
