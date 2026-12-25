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
    internal static void SelfTest(){
        if(Probe("invalid","0","1")!=2||Probe("0","0","1")!=2||Probe("1","0","0")!=2)
            throw new InvalidOperationException("Console probe argument validation failed.");
        if(Probe(Environment.ProcessId.ToString(),"0",Environment.ProcessId.ToString())!=3)
            throw new InvalidOperationException("Console probe accepted stale process identity.");
    }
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
                // Recheck membership immediately before hiding; shared consoles fail closed.
                var finalIds=new uint[256];
                var finalCount=GetConsoleProcessList(finalIds,(uint)finalIds.Length);
                if(finalCount==0||finalCount>finalIds.Length||finalCount!=count||
                   !ids.Take((int)count).ToHashSet().SetEquals(finalIds.Take((int)finalCount)))return 3;
                if(!finalIds.Take((int)finalCount).Contains((uint)target))return 3;
                foreach(var id in finalIds.Take((int)finalCount)){
                    if(id==(uint)Environment.ProcessId)continue;
                    if(!tracked.TryGetValue((int)id,out var identity)||ProcessTree.Start((int)id)!=identity)return 3;
                }
                var hwnd=GetConsoleWindow();
                if(hwnd==IntPtr.Zero||!IsWindowVisible(hwnd))return 0;
                var name=new StringBuilder(128);
                if(GetClassName(hwnd,name,name.Capacity)>0&&name.ToString()=="ConsoleWindowClass")ShowWindowAsync(hwnd,0);
                return 0;
            }finally{FreeConsole();}
        }catch{return 3;}
    }
    /// <summary>Проверяет принадлежность консоли отдельным процессом без переключения консоли агента.</summary>
    static async Task ProbeChild(int rootId,DateTime stamp,int pid,CancellationToken token){
        var executable=Environment.ProcessPath;
        if(string.IsNullOrEmpty(executable))return;
        var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        foreach(var arg in new[]{"--service-console-probe",rootId.ToString(),stamp.Ticks.ToString(),pid.ToString()})info.ArgumentList.Add(arg);
        using var probe=Process.Start(info);
        if(probe!=null){
            using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(TimeSpan.FromSeconds(2));
            try{await probe.WaitForExitAsync(budget.Token).ConfigureAwait(false);}
            catch(OperationCanceledException){try{if(!probe.HasExited)probe.Kill();}catch{}token.ThrowIfCancellationRequested();}
        }
    }

    static int watchingDaemon;
    /// <summary>Отдельно проверяет дочерние Node служебного демона, пережившего короткую команду lms.</summary>
    internal static async Task WatchModelDaemon(string cli){
        if(!OperatingSystem.IsWindows()||Interlocked.Exchange(ref watchingDaemon,1)!=0)return;
        try{
            var home=Path.GetDirectoryName(Path.GetDirectoryName(cli));
            if(home==null)return;
            var expected=Path.Combine(home,"internal","utils","node.exe");
            var directory=Path.Combine(home,"llmster")+Path.DirectorySeparatorChar;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var checkedNodes=new HashSet<(int,DateTime)>();
            for(int attempt=0;attempt<12;attempt++){
                var daemons=Process.GetProcessesByName("llmster");
                try{
                    foreach(var daemon in daemons){
                        if(ProcessTree.Start(daemon.Id) is not {} stamp)continue;
                        var image=daemon.MainModule?.FileName;
                        if(image==null||!image.StartsWith(directory,StringComparison.OrdinalIgnoreCase))continue;
                        F5.Shared.LauncherWorkflow.RequireOrdinaryFile(image);
                        var tracked=new Dictionary<int,DateTime>{{daemon.Id,stamp}};
                        foreach(var pid in ProcessTree.Update(tracked)){
                            if(pid==daemon.Id||checkedNodes.Contains((pid,tracked[pid])))continue;
                            using var child=Process.GetProcessById(pid);
                            var actual=child.MainModule?.FileName;
                            if(actual==null||!(string.Equals(actual,expected,StringComparison.OrdinalIgnoreCase)||
                                string.Equals(actual,Path.Combine(home,".internal","utils","node.exe"),StringComparison.OrdinalIgnoreCase)))continue;
                            F5.Shared.LauncherWorkflow.RequireOrdinaryFile(actual);
                            if(ProcessTree.Start(pid)!=tracked[pid])continue;
                            await ProbeChild(daemon.Id,stamp,pid,timeout.Token).ConfigureAwait(false);
                            checkedNodes.Add((pid,tracked[pid]));
                        }
                    }
                }finally{foreach(var daemon in daemons)daemon.Dispose();}
                await Task.Delay(attempt<4?300:1800,timeout.Token).ConfigureAwait(false);
            }
        }catch(Exception e)when(e is not OutOfMemoryException){Trace.TraceWarning("LM Studio console: "+e.GetType().Name);}
        finally{Volatile.Write(ref watchingDaemon,0);}
    }

    internal static async Task Watch(Process root,CancellationToken token){
        if(!OperatingSystem.IsWindows())return;
        try{
            var started=ProcessTree.Start(root.Id);
            if(started is not {} stamp||stamp!=root.StartTime.ToUniversalTime())return;
            var tracked=new Dictionary<int,DateTime>{{root.Id,stamp}};
            var nextProbe=DateTime.UtcNow;
            var lastProbe=new Dictionary<int,DateTime>();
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
                if(DateTime.UtcNow>=nextProbe&&living.Contains(root.Id)){
                    nextProbe=DateTime.UtcNow.AddSeconds(3);
                    int probes=0;
                    foreach(var pid in living.Where(p=>p!=root.Id).OrderBy(p=>lastProbe.GetValueOrDefault(p))){
                        if(probes>=4)break;
                        token.ThrowIfCancellationRequested();
                        if(ProcessTree.Start(pid)!=tracked[pid])continue;
                        try{
                            using var child=Process.GetProcessById(pid);
                            if(!string.Equals(child.ProcessName,"node",StringComparison.OrdinalIgnoreCase))continue;
                        }catch(ArgumentException){continue;}catch(InvalidOperationException){continue;}
                        probes++;
                        lastProbe[pid]=DateTime.UtcNow;
                        await ProbeChild(root.Id,stamp,pid,token).ConfigureAwait(false);
                    }
                }
                await Task.Delay(150,token).ConfigureAwait(false);
            }
        }catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception e){Trace.TraceWarning("Service console guard: "+e.GetType().Name);}
    }
}
