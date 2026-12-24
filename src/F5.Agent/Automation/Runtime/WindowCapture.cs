using F5.Shared;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.EventHandlers;
using FlaUI.UIA3;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle,out uint pid);

    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,System.Text.StringBuilder name,int max);
    internal static bool DesktopLink(IntPtr hwnd,string? name){
        if(name is not {Length:>0 and <=80}||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)return false;
        var cls=new System.Text.StringBuilder(80);
        if(GetClassName(hwnd,cls,cls.Capacity)==0||cls.ToString() is not ("WorkerW" or "Progman"))return false;
        foreach(var folder in new[]{Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolder.CommonDesktopDirectory}){
            var root=Environment.GetFolderPath(folder);
            if(string.IsNullOrEmpty(root)||root.StartsWith(@"\\"))continue;
            foreach(var extension in new[]{".lnk",".url"}){
                var file=Path.Combine(root,name.EndsWith(extension,StringComparison.OrdinalIgnoreCase)?name:name+extension);
                if(File.Exists(file))return true;
            }
        }
        return false;
    }

    // Attach to one foreground HWND only, never the UIA desktop root.
    // UIA is confined to the separate, visible recording process.
    sealed class WindowCapture(string target,Process? process,IntPtr chosen,string? hash){
        readonly int pid=process?.Id??0;
        readonly DateTime started=process?.StartTime.ToUniversalTime()??default;
        readonly Dictionary<string,Dictionary<(int Owner,IntPtr Hwnd),int>> windows=new(StringComparer.OrdinalIgnoreCase);
        int generation;
        volatile string? currentApplication;
        public string? CurrentApplication=>paused||stopped?null:currentApplication;
        readonly object gate=new();
        readonly List<RecordingStep> steps=[];
        readonly Stopwatch time=Stopwatch.StartNew();
        volatile bool paused,stopped;
        volatile string state="waiting";
        volatile string? problem;
        long lastPulse=Environment.TickCount64;
        public string State=>state;
        public string? Problem=>problem;
        public bool Stalled=>Environment.TickCount64-Interlocked.Read(ref lastPulse)>12_000;
        public RecordingStep[] Snapshot(){lock(gate)return steps.ToArray();}
        public void Pause(bool value){
            lock(gate){
                if(paused==value)return;
                paused=value;
                Interlocked.Increment(ref generation);
                currentApplication=null;
            }
        }
        public void Stop()=>stopped=true;

        static bool Foreground(IntPtr hwnd,int pid)=>GetForegroundWindow()==hwnd&&
            GetWindowThreadProcessId(hwnd,out var owner)!=0&&owner==pid;

        // Only event sender metadata is used. Values, editable text, keystrokes, positions
        // and arbitrary window titles are outside the protocol.
        internal RecordingStep? Describe(AutomationElement element,int owner,string title,bool tab,string? application=null,IntPtr hwnd=default){
            if(element.Properties.ProcessId.ValueOrDefault!=owner||element.Properties.IsPassword.ValueOrDefault)return null;
            var control=element.ControlType;
            bool listItem=tab&&control==ControlType.ListItem&&(target is "application" or "free")&&
                string.Equals(application??process?.ProcessName,"explorer",StringComparison.OrdinalIgnoreCase);
            if(!listItem&&control!=(tab?ControlType.TabItem:ControlType.Button))return null;
            string type=listItem?"shortcut":tab?"tab":"button";
            var name=element.Name;
            if(listItem&&!DesktopLink(target=="free"?hwnd:chosen,name))return null;
            if(target=="free"&&(FreeWindowPolicy.Sensitive(name)||name?.IndexOfAny(['\\','/','@'])>=0))return null;
            if(hash==null)name=name?.Trim();
            if(GuestScenarioCatalog.Find(target)!=null)name=GuestScenarioCatalog.Canonical(target,type,name);
            if(string.IsNullOrWhiteSpace(name))return null;
            var step=new RecordingStep((int)time.ElapsedMilliseconds,type,name,
                hash==null?"":title,hash==null?"":UiaSupport.OptionalId(element),application);
            return RecordingProtocol.ValidStep(target,hash,step)?step:null;
        }
        // Caller holds gate. Window ordinals are local to each application;
        // neither the process id nor the native window handle leaves this helper.
        void Append(RecordingStep step,int owner=0,IntPtr hwnd=default){
            if(paused||stopped||steps.Count>=RecordingProtocol.Limit||steps.Count>0&&step.AtMs<steps[^1].AtMs)return;
            if(target=="free"){
                if(step.Application is not {} app||owner<=0||hwnd==IntPtr.Zero)return;
                if(!windows.TryGetValue(app,out var ids))windows[app]=ids=[];
                if(!ids.TryGetValue((owner,hwnd),out var index))ids[(owner,hwnd)]=index=ids.Count+1;
                step=step with{WindowIndex=index};
            }
            if(steps.Count!=0){
                var last=steps[^1];
                if(step.AtMs-last.AtMs<120&&last with{AtMs=step.AtMs}==step)return;
            }
            steps.Add(step);
        }
        void Received(AutomationElement element,IntPtr hwnd,int owner,string title,bool tab){
            try{
                if(paused||stopped||!Foreground(hwnd,owner)||!DesktopReady())return;
                var step=Describe(element,owner,title,tab);
                if(step==null||!Foreground(hwnd,owner))return;
                lock(gate)Append(step);
            }catch(Exception e) when(e is not OutOfMemoryException){state="missed";}
        }
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        void FollowWindow(UIA3Automation automation,IntPtr hwnd,int owner){
            var session=Volatile.Read(ref generation);
            bool Active()=>session==Volatile.Read(ref generation)&&!paused&&!stopped&&Foreground(hwnd,owner)&&IsWindowVisible(hwnd);
            using var candidate=Process.GetProcessById(owner);
            if(!Active()||!FreeWindowPolicy.Allowed(candidate)||!Active())return;
            var application=candidate.ProcessName;
            var root=automation.FromHandle(hwnd);
            bool Safe()=>Active()&&!candidate.HasExited&&DesktopReady()&&FreeWindowPolicy.SafeRoot(root,owner)&&Active();
            if(!Safe()){Thread.Sleep(240);return;}
            void Event(AutomationElement sender,bool tab){
                try{
                    if(!Safe())return;
                    var step=Describe(sender,owner,"",tab,application,hwnd);
                    if(step==null||!Active()||candidate.HasExited||!DesktopReady())return;
                    lock(gate)if(Active())Append(step,owner,hwnd);
                }catch(Exception e) when(e is not OutOfMemoryException){if(Active())state="missed";}
            }
            using var invoked=root.RegisterAutomationEvent(automation.EventLibrary.Invoke.InvokedEvent,TreeScope.Descendants,
                (sender,_)=>Event(sender,false));
            if(!Active())return;
            using var selected=root.RegisterAutomationEvent(automation.EventLibrary.SelectionItem.ElementSelectedEvent,TreeScope.Descendants,
                (sender,_)=>Event(sender,true));
            if(!Active())return;
            currentApplication=application;
            state="listening";
            var review=Environment.TickCount64;
            try{
                while(Active()&&!candidate.HasExited){
                    Interlocked.Exchange(ref lastPulse,Environment.TickCount64);
                    if(Environment.TickCount64-review>=1000){
                        if(!Safe())return;
                        review=Environment.TickCount64;
                    }
                    Thread.Sleep(80);
                }
            }finally{
                // Invalidate queued callbacks before disposing the UIA subscriptions.
                Interlocked.Increment(ref generation);
                currentApplication=null;
                state="focus";
            }
        }

        void ListenFree(UIA3Automation automation){
            if(process!=null||chosen!=IntPtr.Zero||hash!=null){problem="unavailable";return;}
            while(!stopped){
                Interlocked.Exchange(ref lastPulse,Environment.TickCount64);
                if(!DesktopReady()){problem="unavailable";return;}
                var hwnd=GetForegroundWindow();
                state="focus";
                try{
                    if(!paused&&hwnd!=IntPtr.Zero&&hwnd!=GetDesktopWindow()&&
                       GetWindowThreadProcessId(hwnd,out var owner)!=0&&owner!=Environment.ProcessId)
                        FollowWindow(automation,hwnd,(int)owner);
                }catch(Exception e) when(e is not OutOfMemoryException){
                    // Window closed, moved to another process or does not provide UIA.
                    // Never widen the scope to the desktop when this happens.
                    state="missed";
                }finally{
                    Interlocked.Increment(ref generation);
                    currentApplication=null;
                }
                Thread.Sleep(80);
            }
        }

        public void Listen(){
            try{
                using var automation=new UIA3Automation();
                if(target=="free"){ListenFree(automation);return;}
                if(process==null){problem="unavailable";return;}
                var tracked=new Dictionary<int,DateTime>{{pid,started}};
                AutomationEventHandlerBase? invoked=null,selected=null;
                IntPtr bound=IntPtr.Zero;
                string lastTitle="";
                int boundPid=0;
                void Detach(){
                    invoked?.Dispose();invoked=null;
                    selected?.Dispose();selected=null;
                    bound=IntPtr.Zero;
                }
                try{
                    while(!stopped){
                        Interlocked.Exchange(ref lastPulse,Environment.TickCount64);
                        if(!DesktopReady()){problem="unavailable";return;}
                        var living=hash!=null?ProcessTree.Update(tracked):null;
                        if(living!=null?living.Count==0:process.HasExited){state="closed";return;}
                        var handle=GetForegroundWindow();
                        GetWindowThreadProcessId(handle,out var actual);
                        var owner=(int)actual;
                        if(paused||handle==IntPtr.Zero||
                           (living!=null?!living.Contains(owner):handle!=chosen||owner!=pid)){
                            state="focus";Detach();Thread.Sleep(160);continue;
                        }
                        var root=automation.FromHandle(handle);
                        var title=target=="application"?"":root.Name;
                        if(root.Properties.ProcessId.ValueOrDefault!=owner||
                           (hash!=null?!AllowedTitle(target,title):target!="application"&&!GuestScenarioCatalog.Title(target,title))){
                            state="focus";Detach();Thread.Sleep(200);continue;
                        }
                        if(bound!=handle||boundPid!=owner||lastTitle!=title){
                            Detach();
                            invoked=root.RegisterAutomationEvent(automation.EventLibrary.Invoke.InvokedEvent,TreeScope.Descendants,
                                (sender,_)=>Received(sender,handle,owner,title,false));
                            if(hash==null)
                                selected=root.RegisterAutomationEvent(automation.EventLibrary.SelectionItem.ElementSelectedEvent,TreeScope.Descendants,
                                    (sender,_)=>Received(sender,handle,owner,title,true));
                            bound=handle;boundPid=owner;lastTitle=title;state="listening";
                        }
                        Thread.Sleep(180);
                    }
                }finally{Detach();}
            }catch(Exception e) when(e is not OutOfMemoryException){
                if(!stopped)problem=UiaSupport.Unsupported(e)?"unsupported":"unavailable";
            }
        }
    }
}
