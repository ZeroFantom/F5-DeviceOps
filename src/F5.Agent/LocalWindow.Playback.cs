using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using F5.Shared;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using System.Diagnostics;
using System.Net.Http.Json;
using Button = Avalonia.Controls.Button;


namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    Task? replay;
    bool CanReplay()=>CanUseAutomation()&&GuestUiAutomation.GuestDesktop()&&RemoteReady&&
        appTask is not {IsCompleted:false}&&!testing&&!transferPending&&work==null&&serviceJob==null&&!remoteJobPending;

    // Always use the ordinary interactive Agent. The installer Worker never gets a playback plan.
    async Task Replay(RecordingOrder job){
        var completed=0;
        var state="cancelled";
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        stop.CancelAfter(TimeSpan.FromMinutes(3));
        var ct=stop.Token;
        var prompt=new StackPanel{Spacing=12};
        Task<bool>? panelClosed=null;
        bool returnToTray=false;
        async Task<RecordingPlan> Exchange(string phase){
            using var response=await Send(HttpMethod.Post,"recording/play",new RecordingPlayback(job.Id,phase,completed));
            response.EnsureSuccessStatusCode();
            var value=await response.Content.ReadFromJsonAsync<RecordingPlan>(cancellationToken:lifetime.Token);
            if(value==null||!RecordingProtocol.Replayable(job.Target,value))throw new InvalidDataException();
            return value;
        }
        try{
            var plan=await Exchange("waiting");
            void EnsureReady(){
                if(!CanReplay()||ct.IsCancellationRequested||panelClosed?.IsCompleted==true)throw new OperationCanceledException();
            }
            async Task CheckLease(string phase){
                EnsureReady();
                var current=await Exchange(phase);
                if(current.Application!=plan.Application||!current.Steps.SequenceEqual(plan.Steps))throw new InvalidDataException();
                EnsureReady();
            }
            EnsureReady();
            var approved=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool free=job.Target=="free";
            var msg=Label(free?"Переключайте окна по подсказкам. Ярлыки будут выделены без запуска программ.":
                "После подтверждения перейдите в нужное окно. Смена окна при выполнении прервёт сценарий.",14,Muted);
            var start=GuestPortalUi.Button("Разрешить один запуск",primary:true);
            var cancel=GuestPortalUi.Button("Отмена");
            start.Click+=(_,_)=>approved.TrySetResult();
            cancel.Click+=(_,_)=>stop.Cancel();

            string StepName(RecordingStep step)=>(free?step.Application+" · окно "+step.WindowIndex+" · ":"")+(step.Kind switch{"tab"=>"Вкладка","shortcut"=>"Выделить ярлык",_=>"Кнопка"})+" · "+step.Name;
            prompt.Children.Add(msg);
            prompt.Children.Add(new ScrollViewer{MaxHeight=220,Content=Label(string.Join("\n",plan.Steps.Select((s,i)=>(i+1)+". "+StepName(s))),14,Ink)});
            prompt.Children.Add(start);prompt.Children.Add(cancel);
            if(InteractionOpen||automationOpen)throw new OperationCanceledException();
            returnToTray=!IsVisible||WindowState==WindowState.Minimized;
            if(Unlocked||checkingPin)LockAdmin();
            Reveal();
            panelClosed=ShowInteractionAsync(free?"Действия в нескольких окнах":"Действия в "+plan.Application,
                prompt,cancel,ct,dismissOnDeactivate:false);
            EnsureReady();
            while(!approved.Task.IsCompleted){
                await Task.WhenAny(approved.Task,panelClosed,Task.Delay(1600,ct));
                await CheckLease("waiting");
            }
            start.IsVisible=false;
            var windows=new Dictionary<(string,int),(IntPtr Handle,int Pid,long Started)>();
            (IntPtr Handle,int Pid,long Started)? Foreground(RecordingStep step){
                var hwnd=GetForegroundWindow();
                if(hwnd==IntPtr.Zero||GetWindowThreadProcessId(hwnd,out var pid)==0||pid==Environment.ProcessId)return null;
                try{
                    using var p=Process.GetProcessById((int)pid);
                    var name=step.Application??plan.Application;
                    if(!p.ProcessName.Equals(name,StringComparison.OrdinalIgnoreCase))return null;
                    using var self=Process.GetCurrentProcess();
                    if(p.SessionId!=self.SessionId||free&&!Automation.FreeWindowPolicy.Allowed(p)||
                       job.Target is not ("application" or "free")&&
                       !string.Equals(p.MainModule?.FileName,Path.Combine(Environment.SystemDirectory,"rundll32.exe"),StringComparison.OrdinalIgnoreCase))
                        return null;
                    var actual=(hwnd,p.Id,p.StartTime.ToUniversalTime().Ticks);
                    var key=(name.ToUpperInvariant(),step.WindowIndex??1);
                    // Bind a recorded ordinal to exactly one local window for this run.
                    // Returning to a previous step must never attach to a different copy.
                    if(windows.TryGetValue(key,out var expected))return actual==expected?actual:null;
                    if(windows.ContainsValue(actual))return null;
                    return actual;
                }catch(Exception e)when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return null;}
            }
            foreach(var step in plan.Steps){
                var name=step.Application??plan.Application;
                var key=(name.ToUpperInvariant(),step.WindowIndex??1);
                var until=Environment.TickCount64+(free?30000:10000);
                msg.Text=(completed+1)+" / "+plan.Steps.Length+" · "+StepName(step)+"\n"+
                    (step.Kind=="shortcut"?"Щёлкните мышью по свободному месту рабочего стола. Не сворачивайте F5.":"Перейдите в нужное окно.");
                while(true){
                    await CheckLease("playing");
                    if(Environment.TickCount64>=until)throw new InvalidOperationException();
                    var actual=Foreground(step);
                    if(actual==null){
                        if(!free&&completed>0)throw new OperationCanceledException();
                        await Task.Delay(350,ct);
                        continue;
                    }
                    var (hwnd,pid,_)=actual.Value;
                    bool Active()=>!ct.IsCancellationRequested&&!panelClosed.IsCompleted&&Foreground(step)==actual;
                    // Disambiguate on every step, then verify the foreground immediately
                    // before invoking. An uncertain invocation is never retried.
                    var acted=await Task.Run(()=>{
                        using var automation=new UIA3Automation();
                        var root=automation.FromHandle(hwnd);
                        if(root.Properties.ProcessId.ValueOrDefault!=pid||
                           free&&(!Automation.FreeWindowPolicy.SafeRoot(root,pid)||Automation.FreeWindowPolicy.Sensitive(step.Name))||
                           job.Target is not ("application" or "free")&&!GuestScenarioCatalog.Title(job.Target,root.Name))
                            throw new InvalidOperationException();
                        var type=step.Kind switch{"tab"=>ControlType.TabItem,"shortcut"=>ControlType.ListItem,_=>ControlType.Button};
                        bool Match(AutomationElement e)=>e.Properties.ProcessId.ValueOrDefault==pid&&e.IsEnabled&&!e.IsOffscreen&&
                            !e.Properties.IsPassword.ValueOrDefault&&e.ControlType==type&&e.Name==step.Name;
                        var hits=root.FindAllDescendants(cf=>cf.ByControlType(type).And(cf.ByName(step.Name))).Where(Match).Take(2).ToArray();
                        if(hits.Length==0)return false;
                        if(hits.Length!=1||step.Kind=="shortcut"&&!Automation.Program.DesktopLink(hwnd,step.Name))throw new InvalidOperationException();
                        var element=hits[0];
                        if(!Active()||!Match(element)||!GuestUiAutomation.GuestDesktop()||GuestResources.GameRunning()||
                           free&&!Automation.FreeWindowPolicy.SafeRoot(root,pid)||!Active())throw new OperationCanceledException();
                        if(step.Kind=="button")element.Patterns.Invoke.Pattern.Invoke();
                        else element.Patterns.SelectionItem.Pattern.Select();
                        return true;
                    },ct).WaitAsync(TimeSpan.FromSeconds(4),ct);
                    if(acted){windows[key]=actual.Value;break;}
                    await Task.Delay(350,ct);
                }
                completed++;
                if(completed<plan.Steps.Length)await Task.Delay(500,ct);
            }
            state="stopped";
        }catch(OperationCanceledException){state="cancelled";}
        catch(Exception e) when(e is not OutOfMemoryException){state="failed";WriteLog("Playback: "+e.GetType().Name);}
        finally{
            stop.Cancel();
            FinishInteraction(prompt,false);
            if(returnToTray&&!InteractionOpen&&!Unlocked&&!exiting&&IsVisible)MinimizeToTray();
            try{await Exchange(state);}catch(Exception e) when(e is not OutOfMemoryException){WriteLog("Playback confirmation: "+e.GetType().Name);}
        }
    }
}
