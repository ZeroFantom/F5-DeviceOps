using System.Diagnostics;
using System.Runtime.InteropServices;
using F5.Shared;
sealed class UsageCollector {
    readonly string run=Guid.NewGuid().ToString("N");long sequence;long last=long.MinValue;
    Dictionary<(int Pid,long Started), (long Tick,double CpuMs)> previous=new();
    readonly GpuUsageCollector gpu=new();
    readonly Cs2GsiCollector cs2=new();
    readonly DotaGsiCollector dota=new();
    readonly FrameCollector frames=new();
    sealed class ResourceTotal { public double Cpu;public long Ram;public int CpuCount,RamCount,Count; public List<(int Pid,long Started)> Keys=new(); }
    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size; public uint Tick; }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
    public UsageSample? Collect(){
        var now=Environment.TickCount64;if(last!=long.MinValue&&now-last<9000)return null;last=now;
        if(!OperatingSystem.IsWindows())return null;
        // Every actual collection attempt owns one sequence number, including failures.
        var currentSequence=++sequence;
        try{
            using var self=Process.GetCurrentProcess();var session=self.SessionId;
            // Losing the console is a loss of observation, not evidence that applications closed.
            // Reserve a sequence number so the server breaks the interval on the next sample.
            if(WTSGetActiveConsoleSessionId()!=(uint)session){previous.Clear();gpu.Reset();cs2.Reset();dota.Reset();frames.Reset();return null;}
            var input=new LastInput{Size=(uint)Marshal.SizeOf<LastInput>()};
            var observed=GetLastInputInfo(ref input);
            var idle=!observed||unchecked((uint)Environment.TickCount-input.Tick)>120000;
            GetWindowThreadProcessId(GetForegroundWindow(),out var foregroundPid);
            var apps=new HashSet<string>(StringComparer.OrdinalIgnoreCase);string? foreground=null;bool gameObserved=false;
            var next=new Dictionary<(int Pid,long Started),(long Tick,double CpuMs)>();
            var resources=new Dictionary<string,ResourceTotal>(StringComparer.OrdinalIgnoreCase);
            foreach(var p in Process.GetProcesses()){using(p){try{if(p.SessionId!=session)continue;var n=p.ProcessName;gameObserved|=UpdateSessionGuard.IsGame(n);if(!UsageCatalog.Include(n))continue;
                if((uint)p.Id==foregroundPid){foreground=n;apps.Add(n);}
                else if(p.MainWindowHandle!=IntPtr.Zero||UsageCatalog.Game(n)!=null||UsageCatalog.Launcher(n)!=null)apps.Add(n);
                if(UsageCatalog.Game(n)!=null||UsageCatalog.Launcher(n)!=null){
                    if(!resources.TryGetValue(n,out var total))resources[n]=total=new ResourceTotal();
                    total.Count++;
                    try{var ram=p.WorkingSet64;if(ram>=0){total.Ram+=ram;total.RamCount++;}}catch{/* unavailable */}
                    try{
                        var key=(p.Id,p.StartTime.ToUniversalTime().Ticks);var cpu=p.TotalProcessorTime.TotalMilliseconds;
                        next[key]=(now,cpu);total.Keys.Add(key);
                        if(previous.TryGetValue(key,out var old)&&now-old.Tick is >=5000 and <=25000&&cpu>=old.CpuMs){
                            total.Cpu+=100*(cpu-old.CpuMs)/(now-old.Tick)/Environment.ProcessorCount;
                            total.CpuCount++;
                        }
                    }catch{/* unavailable */}
                }
            }catch{}}}
            var selected=apps.Order(StringComparer.OrdinalIgnoreCase).Take(64).ToList();
            if(foreground!=null&&!selected.Contains(foreground,StringComparer.OrdinalIgnoreCase)){if(selected.Count==64)selected.RemoveAt(63);selected.Add(foreground);}
            previous=next;
            var graphics=gpu.Poll(next.Keys.ToArray());
            var measurements=selected.Where(resources.ContainsKey).Select(n=>{
                var r=resources[n];
                var values=r.Keys.Select(k=>graphics.GetValueOrDefault(k)).ToArray();
                var complete=values.Length==r.Count;
                double? busy=complete&&values.All(x=>x?.Gpu!=null)?values.Max(x=>x!.Gpu):null;
                long? dedicated=complete&&values.All(x=>x?.Dedicated!=null)?values.Sum(x=>x!.Dedicated!.Value):null;
                long? shared=complete&&values.All(x=>x?.Shared!=null)?values.Sum(x=>x!.Shared!.Value):null;
                return new UsageResource(n,r.CpuCount==r.Count?Math.Clamp(r.Cpu,0,100):null,
                    r.RamCount==r.Count?r.Ram:null,busy,dedicated,shared);
            }).ToArray();
            var map=selected.Contains("cs2",StringComparer.OrdinalIgnoreCase)?cs2.Poll():null;
            if(!selected.Contains("cs2",StringComparer.OrdinalIgnoreCase))cs2.Reset();
            var match=selected.Contains("dota2",StringComparer.OrdinalIgnoreCase)?dota.Poll():null;
            if(!selected.Contains("dota2",StringComparer.OrdinalIgnoreCase))dota.Reset();
            var frameKey=!idle&&foreground!=null&&UsageCatalog.Game(foreground)!=null&&resources.TryGetValue(foreground,out var front)?front.Keys.FirstOrDefault(k=>k.Pid==(int)foregroundPid):default;
            var frame=frames.Poll(frameKey.Pid>0?foreground:null,frameKey);
            return new(run,currentSequence,selected.ToArray(),idle?null:foreground,idle,measurements,map,match,frame,
                MaintenanceIdle:observed&&idle&&!gameObserved,
                GameRecoveryAvailable:observed&&!gameObserved&&F5.AgentInternal.Automation.Program.DesktopReady());
        }catch{
            // Never bridge an unknown observation interval using cached counters.
            previous.Clear();
            try{gpu.Reset();}catch{/* collection is already unavailable */}
            try{cs2.Reset();}catch{/* collection is already unavailable */}
            try{dota.Reset();}catch{/* collection is already unavailable */}
            try{frames.Reset();}catch{/* collection is already unavailable */}
            return null;
        }
    }
}
