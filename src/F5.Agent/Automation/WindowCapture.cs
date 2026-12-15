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
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle,out uint pid);

    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,System.Text.StringBuilder name,int max);
    internal static bool DesktopLink(IntPtr hwnd,string? name){
        if(name is not {Length:>0 and <=80}||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)return false;
        var cls=new System.Text.StringBuilder(80);
        if(GetClassName(hwnd,cls,cls.Capacity)==0||cls.ToString() is not ("WorkerW" or "Progman"))return false;
        foreach(var folder in new[]{Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolder.CommonDesktopDirectory}){
            var root=Environment.GetFolderPath(folder);
            if(string.IsNullOrEmpty(root)||root.StartsWith(@"\\"))continue;
            if(File.Exists(Path.Combine(root,name.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)?name:name+".lnk")))return true;
        }
        return false;
    }

    // Event subscriptions are attached to a chosen window, never to the desktop.
    // UIA is confined to the separate, visible recording process.
    sealed class WindowCapture(string target,Process process,IntPtr chosen,string? hash){
        readonly int pid=process.Id;
        readonly DateTime started=process.StartTime.ToUniversalTime();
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
        public void Pause(bool value)=>paused=value;
        public void Stop()=>stopped=true;

        static bool Foreground(IntPtr hwnd,int pid)=>GetForegroundWindow()==hwnd&&
            GetWindowThreadProcessId(hwnd,out var owner)!=0&&owner==pid;

        // Only event sender metadata is used. Values, editable text, keystrokes, positions
        // and arbitrary window titles are outside the protocol.
        internal RecordingStep? Describe(AutomationElement element,int owner,string title,bool tab){
            bool shortcut=tab&&element.ControlType==ControlType.ListItem&&target=="application"&&
                process.ProcessName.Equals("explorer",StringComparison.OrdinalIgnoreCase)&&DesktopLink(chosen,element.Name);
            if(element.Properties.ProcessId.ValueOrDefault!=owner||
               !shortcut&&element.ControlType!=(tab?ControlType.TabItem:ControlType.Button)||
               element.Properties.IsPassword.ValueOrDefault)return null;
            string type=shortcut?"shortcut":tab?"tab":"button";
            var name=element.Name;
            if(hash==null)name=name?.Trim();
            if(GuestScenarioCatalog.Find(target)!=null)name=GuestScenarioCatalog.Canonical(target,type,name);
            if(string.IsNullOrWhiteSpace(name))return null;
            var step=new RecordingStep((int)time.ElapsedMilliseconds,type,name,
                hash==null?"":title,hash==null?"":UiaSupport.OptionalId(element));
            return RecordingProtocol.ValidStep(target,hash,step)?step:null;
        }
        void Received(AutomationElement element,IntPtr hwnd,int owner,string title,bool tab){
            try{
                if(paused||stopped||!Foreground(hwnd,owner)||!DesktopReady())return;
                var step=Describe(element,owner,title,tab);
                if(step==null||!Foreground(hwnd,owner))return;
                lock(gate){
                    if(paused||stopped||steps.Count>=RecordingProtocol.Limit)return;
                    if(steps.Count!=0){
                        var last=steps[^1];
                        if(step.AtMs<last.AtMs||step.AtMs-last.AtMs<120&&last with{AtMs=step.AtMs}==step)return;
                    }
                    steps.Add(step);
                }
            }catch(Exception e) when(e is not OutOfMemoryException){state="missed";}
        }
        public void Listen(){
            try{
                using var automation=new UIA3Automation();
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
