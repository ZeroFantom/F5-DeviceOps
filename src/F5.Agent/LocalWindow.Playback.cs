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
using Window = Avalonia.Controls.Window;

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
        var prompt=new Window{Title="F5 · Подтверждение сценария",Width=465,Topmost=true,
            SizeToContent=SizeToContent.Height,Background=Canvas,CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterScreen};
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
                if(!CanReplay()||ct.IsCancellationRequested)throw new OperationCanceledException();
            }
            async Task CheckLease(string phase){
                EnsureReady();
                var current=await Exchange(phase);
                if(current.Application!=plan.Application||!current.Steps.SequenceEqual(plan.Steps))throw new InvalidDataException();
                EnsureReady();
            }
            EnsureReady();
            var approved=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var msg=Label("После подтверждения перейдите в нужное окно за 5 секунд. Смена окна при выполнении прервёт сценарий.",14,Muted);
            var start=new Button{Content="Разрешить один запуск"};
            var cancel=new Button{Content="Отмена"};
            start.Click+=(_,_)=>approved.TrySetResult();
            cancel.Click+=(_,_)=>stop.Cancel();
            prompt.Closed+=(_,_)=>stop.Cancel();
            string StepName(RecordingStep step)=>(step.Kind switch{"tab"=>"Вкладка","shortcut"=>"Выделить ярлык",_=>"Кнопка"})+" · "+step.Name;
            prompt.Content=new StackPanel{Spacing=12,Margin=new Thickness(18),Children={
                Label("Выполнить действия в "+plan.Application+"?",19,Ink),msg,
                new ScrollViewer{MaxHeight=220,Content=Label(string.Join("\n",plan.Steps.Select((s,i)=>(i+1)+". "+StepName(s))),14,Ink)},
                new StackPanel{Orientation=Avalonia.Layout.Orientation.Horizontal,Spacing=10,Children={start,cancel}}}};
            prompt.Show();
            while(!approved.Task.IsCompleted){
                await Task.WhenAny(approved.Task,Task.Delay(1600,ct));
                await CheckLease("waiting");
            }
            start.IsEnabled=false;
            for(int i=5;i>0;i--){
                msg.Text="Покажите окно "+plan.Application+" · "+i;
                await Task.Delay(1000,ct);
                EnsureReady();
            }
            var hwnd=GetForegroundWindow();
            if(hwnd==IntPtr.Zero||GetWindowThreadProcessId(hwnd,out var pid)==0||pid==Environment.ProcessId)
                throw new InvalidOperationException();
            using var process=Process.GetProcessById((int)pid);
            using var self=Process.GetCurrentProcess();
            if(process.SessionId!=self.SessionId||!process.ProcessName.Equals(plan.Application,StringComparison.OrdinalIgnoreCase)||
               process.ProcessName.ToLowerInvariant() is "logonui" or "credentialuibroker" or "consent" or "winlogon"||
               job.Target!="application"&&!string.Equals(process.MainModule?.FileName,Path.Combine(Environment.SystemDirectory,"rundll32.exe"),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException();
            bool Active()=>!ct.IsCancellationRequested&&!process.HasExited&&GetForegroundWindow()==hwnd&&
                GetWindowThreadProcessId(hwnd,out var owner)!=0&&owner==pid;
            foreach(var step in plan.Steps){
                msg.Text=(completed+1)+" / "+plan.Steps.Length+" · "+StepName(step);
                var until=Environment.TickCount64+6000;
                while(true){
                    await CheckLease("playing");
                    if(!Active())throw new OperationCanceledException();
                    // A blocked UIA provider cannot delay cancellation indefinitely. Never retry
                    // an invocation after a timeout. Recheck the window immediately before acting.
                    var acted=await Task.Run(()=>{
                        using var automation=new UIA3Automation();
                        var root=automation.FromHandle(hwnd);
                        if(root.Properties.ProcessId.ValueOrDefault!=pid||
                           job.Target!="application"&&!GuestScenarioCatalog.Title(job.Target,root.Name))
                            throw new InvalidOperationException();
                        var type=step.Kind switch{"tab"=>ControlType.TabItem,"shortcut"=>ControlType.ListItem,_=>ControlType.Button};
                        bool Match(AutomationElement e)=>e.Properties.ProcessId.ValueOrDefault==pid&&e.IsEnabled&&!e.IsOffscreen&&
                            !e.Properties.IsPassword.ValueOrDefault&&e.ControlType==type&&e.Name==step.Name;
                        var hits=root.FindAllDescendants(cf=>cf.ByControlType(type).And(cf.ByName(step.Name))).Where(Match).Take(2).ToArray();
                        if(hits.Length==0)return false;
                        if(hits.Length!=1||step.Kind=="shortcut"&&!Automation.Program.DesktopLink(hwnd,step.Name))throw new InvalidOperationException();
                        var element=hits[0];
                        if(!Active()||!Match(element)||!GuestUiAutomation.GuestDesktop()||GuestResources.GameRunning()||!Active())
                            throw new OperationCanceledException();
                        if(step.Kind=="button")element.Patterns.Invoke.Pattern.Invoke();
                        else element.Patterns.SelectionItem.Pattern.Select();
                        return true;
                    },ct).WaitAsync(TimeSpan.FromSeconds(4),ct);
                    if(acted)break;
                    if(Environment.TickCount64>=until)throw new InvalidOperationException();
                    await Task.Delay(300,ct);
                }
                completed++;
                if(completed<plan.Steps.Length)await Task.Delay(500,ct);
            }
            state="stopped";
        }catch(OperationCanceledException){state="cancelled";}
        catch(Exception e) when(e is not OutOfMemoryException){state="failed";WriteLog("Playback: "+e.GetType().Name);}
        finally{
            stop.Cancel();
            if(prompt.IsVisible)prompt.Close();
            try{await Exchange(state);}catch(Exception e) when(e is not OutOfMemoryException){WriteLog("Playback confirmation: "+e.GetType().Name);}
        }
    }
}
