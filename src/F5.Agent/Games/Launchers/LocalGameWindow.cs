using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using F5.Shared;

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

    static bool Stable(nint previous,nint current)=>current!=0&&current==previous;
    internal sealed record Identity(int Pid,DateTime Started,int Session,string Path);
    internal sealed record WindowSample(Identity Process,nint Window);
    internal static bool Exact(Identity evidence,DateTime started,int session,string expected)=>
        evidence.Started==started&&evidence.Session==session&&string.Equals(evidence.Path,expected,StringComparison.OrdinalIgnoreCase);
    internal static bool VerifiedSave(bool confirmed,bool unproven,bool evidenceLost)=>confirmed&&!unproven&&!evidenceLost;
    internal static bool WithinWindowBudget(bool advanced,long elapsed,long? engineObserved)=>elapsed>=0&&elapsed<(advanced?180000:90000)&&
        (!advanced||(engineObserved is {} at?at<90000:elapsed<90000))&&(engineObserved==null||engineObserved>=0&&engineObserved<=elapsed&&elapsed-engineObserved<90000);
    internal static WindowSample? ConfirmWindow(WindowSample? previous,IReadOnlyList<WindowSample> current)=>
        current.Count==1&&previous is {} old&&old.Process==current[0].Process&&Stable(old.Window,current[0].Window)?current[0]:null;
    // A verified, ordinary GUI launcher may remain open after its game exits;
    // every other tracked live intermediary can still create an engine descendant.
    internal static bool SafeAbsence(bool captureValid,bool potentialActive,bool heldActive,IReadOnlySet<int> living,int? excludedGui)=>
        captureValid&&!potentialActive&&!heldActive&&living.All(pid=>pid==excludedGui);
    /// <summary>Только причина удержания сеанса. В отчёт не передаются идентификаторы процессов, пути или заголовки окон.</summary>
    internal enum ExitState { ConfirmedWindow, GameProcess, OtherRootedProcesses, Unconfirmed, VerifyingExit }

    /// <summary>Потеря истории запрещает отправку до конца этого запуска. Полнота новой проверки выхода оценивается отдельно.</summary>
    internal sealed class CaptureHistory {
        internal bool Lost {get;private set;}
        internal void Invalidate()=>Lost=true;
        internal bool TryCapture(Func<bool> capture){
            try{if(capture())return true;}
            catch(Exception e) when(e is not OutOfMemoryException){/* Never treat a failed snapshot as absence. */}
            Invalidate();
            return false;
        }
    }

    internal sealed class ExitFence {
        int quiet;bool completed;
        internal bool Observe(bool possibleActive){if(completed)return false;quiet=possibleActive?0:Math.Min(2,quiet+1);completed=quiet==2;return completed;}
    }

    // Own only Process wrappers, never kill, attach to or control a process. Positive identity comes
    // exclusively from the actual Process.Start root and descendants observed under live verified ancestors.
    // The global fixed-path check below is a negative-only veto for slot restoration; it cannot confirm a launch.
    internal sealed class Observation(Process root,LocalGameFiles.Installation app,bool advanced) : IDisposable {
        const int Maximum=64;
        sealed record Held(Process Process,Identity Identity);
        readonly Dictionary<int,DateTime> tree=new(),engineTree=new();
        readonly Dictionary<int,Held> held=new();
        HashSet<int> lastLiving=[];
        readonly CaptureHistory history=new();
        WindowSample? confirmedWindow;
        int session=-1;bool initialized,rootProven,unproven,sealedObservation,disposed;
        readonly Stopwatch elapsed=Stopwatch.StartNew();
        long? engineObserved;
        static bool Alive(Process process){try{return !process.HasExited;}catch{return true;}} // inability to inspect can only delay cleanup
        static Identity Read(Process process){
            _=process.SafeHandle; // retain the actual process handle before reading identity
            if(process.HasExited)throw new InvalidOperationException("Exited process");
            var id=new Identity(process.Id,process.StartTime.ToUniversalTime(),process.SessionId,
                process.MainModule?.FileName??throw new IOException("Unknown process path"));
            if(process.HasExited)throw new InvalidOperationException("Exited process");
            return id;
        }
        static bool VerifiedAlive(Held held){try{return Read(held.Process)==held.Identity;}catch(Exception e) when(e is not OutOfMemoryException){return false;}}
        void Hold(Process process,Identity identity,bool engine){
            held.Add(identity.Pid,new(process,identity));
            if(engine){engineTree[identity.Pid]=identity.Started;engineObserved??=elapsed.ElapsedMilliseconds;}
            // File handles are held only during startup verification; a later handoff can veto cleanup but cannot grant a save upload.
            if(sealedObservation)unproven=true;
        }
        bool Initialize(){
            if(initialized)return rootProven;
            initialized=true;
            try{
                using var current=Process.GetCurrentProcess();session=current.SessionId;
                var identity=Read(root);
                if(!Exact(identity,identity.Started,session,advanced?app.Launcher:app.Engine))return false;
                tree.Add(identity.Pid,identity.Started);rootProven=true;
                if(!advanced)Hold(root,identity,true);
                return true;
            }catch(Exception e) when(e is not OutOfMemoryException){return false;}
        }
        bool Capture()=>history.TryCapture(CaptureCurrent);
        bool CaptureCurrent(){
            if(!Initialize())return false;
            bool complete=true;
            var living=Automation.ProcessTree.UpdateBounded(tree,Maximum);lastLiving=living;
            var pending=new List<Held>();
            try{
                foreach(int pid in living){
                    if(pid==root.Id||held.ContainsKey(pid))continue;
                    Process? process=null;
                    try{
                        process=Process.GetProcessById(pid);var id=Read(process);
                        if(!tree.TryGetValue(pid,out var start)||id.Started!=start||id.Session!=session){complete=false;continue;}
                        if(Exact(id,start,session,app.Engine)){Hold(process,id,true);process=null;}
                        else if(app.Game is {} game&&Exact(id,start,session,game)){pending.Add(new(process,id));process=null;}
                    }catch(Exception e) when(e is not OutOfMemoryException){if(process!=null&&Alive(process))complete=false;}
                    finally{process?.Dispose();}
                }
                // For a launcher start, game identity must also be rooted in an observed verified engine.
                // If the engine ended before we could prove that edge, never guess from an executable name.
                var engineLiving=Automation.ProcessTree.UpdateBounded(engineTree,Maximum);
                // A descendant can appear between snapshots. The engine tree may veto
                // cleanup independently, but membership alone never confirms a game.
                lastLiving.UnionWith(engineLiving);
                foreach(var next in pending.ToArray()){
                    if(engineLiving.Contains(next.Identity.Pid)&&engineTree.TryGetValue(next.Identity.Pid,out var start)&&start==next.Identity.Started&&VerifiedAlive(next)){
                        Hold(next.Process,next.Identity,false);pending.Remove(next);
                    }else unproven=true;
                }
            }finally{foreach(var next in pending)next.Process.Dispose();}
            return complete;
        }
        internal async Task<bool> Wait(CancellationToken ct){
            WindowSample? previous=null;
            try{
                while(!ct.IsCancellationRequested&&WithinWindowBudget(advanced,elapsed.ElapsedMilliseconds,engineObserved)){
                    if(!Capture()||unproven)return false;
                    if(!WithinWindowBudget(advanced,elapsed.ElapsedMilliseconds,engineObserved))return false;
                    var windows=held.Values.Where(VerifiedAlive).Select(p=>new WindowSample(p.Identity,Find((uint)p.Identity.Pid))).Where(p=>p.Window!=0).ToArray();
                    if(windows.Length>1){unproven=true;return false;}
                    if(ConfirmWindow(previous,windows) is {} stable&&GuestUiAutomation.GuestDesktop()&&!ct.IsCancellationRequested&&
                        held.TryGetValue(stable.Process.Pid,out var candidate)&&VerifiedAlive(candidate)){
                        confirmedWindow=stable;
                        return true;
                    }
                    previous=windows.SingleOrDefault();
                    if(!Alive(root)&&held.Values.All(p=>!Alive(p.Process)))return false;
                    await Task.Delay(250,ct).ConfigureAwait(false);
                }
            }catch(Exception e) when(e is not OutOfMemoryException){history.Invalidate();}
            finally{sealedObservation=true;}
            return false;
        }
        // Only blocks restoration. Exact same-session paths already used by this launch are the only
        // known possible owners. Inaccessible identity is uncertainty, never a successful game.
        (bool Active,bool Unproven) PotentialActive(bool includeLauncher){
            if(session<0)return (true,true);
            var expected=new[]{app.Engine,app.Game,includeLauncher?app.Launcher:null}.Where(path=>path!=null).Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            bool active=false,unknown=false;
            foreach(var name in expected.Select(Path.GetFileNameWithoutExtension).Distinct(StringComparer.OrdinalIgnoreCase)){
                Process[] processes;
                try{processes=Process.GetProcessesByName(name!);}catch{return (true,true);}
                foreach(var process in processes){
                    using(process)try{
                        if(process.HasExited||process.SessionId!=session)continue;
                        var identity=Read(process);
                        if(!expected.Contains(identity.Path,StringComparer.OrdinalIgnoreCase))continue;
                        active=true;
                        if(!(held.TryGetValue(identity.Pid,out var known)&&known.Identity==identity)&&
                            !(rootProven&&identity.Pid==root.Id&&tree.TryGetValue(root.Id,out var start)&&start==identity.Started))unknown=true;
                    }catch(Exception e) when(e is not OutOfMemoryException){if(Alive(process)){active=true;unknown=true;}}
                }
            }
            return (active,unknown);
        }
        internal bool InactiveNow(bool confirmed)=>CheckExit(confirmed,false)==ExitState.VerifyingExit;

        ExitState CheckExit(bool confirmed,bool describe){
            if(!Capture())return ExitState.Unconfirmed;
            var possible=PotentialActive(!CanUpload(confirmed));
            if(possible.Unproven)unproven=true;
            // A gap permanently revokes the launcher exemption and upload permission.
            // Every previously proven descendant still vetoes restoration until it exits.
            int? excludedGui=CanUpload(confirmed)&&advanced&&rootProven?root.Id:null;
            bool heldActive=held.Values.Any(p=>Alive(p.Process));
            if(SafeAbsence(true,possible.Active,heldActive||excludedGui==null&&Alive(root),lastLiving,excludedGui))
                return ExitState.VerifyingExit;
            if(!describe||possible.Unproven)return ExitState.Unconfirmed;
            if(confirmedWindow is {} window&&held.TryGetValue(window.Process.Pid,out var presenter)&&
                presenter.Identity==window.Process&&VerifiedAlive(presenter)&&Find((uint)window.Process.Pid)==window.Window)
                return ExitState.ConfirmedWindow;
            if(held.Values.Any(VerifiedAlive))return ExitState.GameProcess;
            if(heldActive||possible.Active)return ExitState.Unconfirmed;
            return lastLiving.Any(pid=>pid!=excludedGui)?ExitState.OtherRootedProcesses:ExitState.Unconfirmed;
        }
        internal void Unconfirm()=>unproven=true;
        internal bool CanUpload(bool confirmed)=>VerifiedSave(confirmed,unproven,history.Lost);
        internal async Task<bool> WaitUntilInactive(bool confirmed,Action<ExitState>? report=null){
            var fence=new ExitFence();
            ExitState? previous=null;
            // A game may legitimately keep running for hours. No deadline authorizes destructive cleanup.
            while(true){
                var state=CheckExit(confirmed,report!=null);
                if(state!=previous){report?.Invoke(state);previous=state;}
                if(fence.Observe(state!=ExitState.VerifyingExit))return CanUpload(confirmed);
                await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
        }
        public void Dispose(){
            if(disposed)return;disposed=true;
            foreach(var p in held.Values)if(!ReferenceEquals(p.Process,root))p.Process.Dispose();
            root.Dispose();
        }
    }

    /// <summary>Синтетическая потеря снимка при завершении игры. Чистые проверки разрешают только восстановление.</summary>
    static void CaptureRecoverySelfTest(){
        var history=new CaptureHistory();
        var fence=new ExitFence();
        bool Observe(Func<bool> snapshot,params int[] living){
            var valid=history.TryCapture(snapshot);
            int? excluded=VerifiedSave(true,false,history.Lost)?10:null;
            return fence.Observe(!SafeAbsence(valid,false,false,new HashSet<int>(living),excluded));
        }
        if(Observe(()=>true,10)||Observe(()=>throw new IOException("Incomplete process snapshot"))||
           !history.Lost||Observe(()=>true,10)||Observe(()=>true,10)||
           Observe(()=>true,42)||Observe(()=>true,42)||Observe(()=>true)||
           Observe(()=>false)||Observe(()=>true)||!Observe(()=>true)||VerifiedSave(true,false,history.Lost))
            throw new InvalidOperationException("Incomplete snapshots must restart exit verification without reauthorizing upload");
        var next=new CaptureHistory();
        if(!next.TryCapture(()=>true)||!VerifiedSave(true,false,next.Lost))
            throw new InvalidOperationException("A fresh launch inherited stale process evidence");
        Console.WriteLine("PASS: transient process snapshot failure, independent exit fence, no unproven save upload");
    }

    internal static void SelfTest(){
        if(!Matches("larp",false)||!Matches("title",true)||Matches("#32770",false)||
           Matches("larp-dialog",false)||Matches("LARP",false)||Stable(0,0)||
           Stable(0,1)||Stable(1,2)||!Stable(1,1))
            throw new InvalidOperationException("Game window identity and stability");
        var at=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
        var engine=new Identity(10,at,2,@"D:\Games\Vodka\vodka.exe");
        var child=new Identity(20,at.AddSeconds(1),2,@"D:\Games\Game\game_scarlett_master.exe");
        if(!Exact(child,child.Started,2,child.Path)||Exact(child,at,2,child.Path)||Exact(child,child.Started,3,child.Path)||Exact(child,child.Started,2,engine.Path))throw new Exception("Game lineage exact identity");
        var first=new WindowSample(engine,(nint)1);var handoff=new WindowSample(child,(nint)2);
        if(ConfirmWindow(first,[handoff])!=null||ConfirmWindow(handoff,[handoff])!=handoff||ConfirmWindow(handoff,[handoff,first])!=null||ConfirmWindow(null,[handoff])!=null||ConfirmWindow(handoff,[])!=null||
            ConfirmWindow(handoff,[handoff with{Process=child with{Started=at}}])!=null)throw new Exception("Handoff, reused PID, ambiguous or early-exit window observation");
        var fence=new ExitFence();if(fence.Observe(false)||fence.Observe(true)||fence.Observe(false)||!fence.Observe(false)||fence.Observe(false))throw new Exception("Early slot cleanup or unconfirmed absence");
        // Confirmed engine exited; a rooted intermediary is still alive and may spawn another candidate.
        if(SafeAbsence(true,false,false,new HashSet<int>{10,20},10)||
            SafeAbsence(false,false,false,new HashSet<int>(),null)||
            SafeAbsence(true,true,false,new HashSet<int>{10},10)||
            SafeAbsence(true,false,true,new HashSet<int>{10},10)||
            !SafeAbsence(true,false,false,new HashSet<int>{10},10)||
            !SafeAbsence(true,false,false,new HashSet<int>(),null))throw new Exception("Live intermediary/bad capture permitted slot restoration");
        if(!VerifiedSave(true,false,false)||VerifiedSave(false,false,false)||VerifiedSave(true,true,false)||VerifiedSave(true,false,true))throw new Exception("Unconfirmed game save upload");
        if(WithinWindowBudget(false,90000,0)||WithinWindowBudget(true,90000,null)||!WithinWindowBudget(true,100000,20000)||WithinWindowBudget(true,110000,20000)||WithinWindowBudget(true,1000,2000)||WithinWindowBudget(true,95000,91000))throw new Exception("Game window timeout or future engine proof");
        CaptureRecoverySelfTest();
        Automation.ProcessTree.BoundedSelfTest();
        Console.WriteLine("PASS: game window lineage identity, neutral handoff, ambiguity and two-sample cleanup fence");
    }
}
