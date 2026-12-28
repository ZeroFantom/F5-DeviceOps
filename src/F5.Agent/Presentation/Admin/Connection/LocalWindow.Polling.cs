using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Animation;
using Avalonia.Media;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using F5.Shared;
using Button = Avalonia.Controls.Button;
using TextBox = Avalonia.Controls.TextBox;
using ComboBox = Avalonia.Controls.ComboBox;
using ListBox = Avalonia.Controls.ListBox;
using CheckBox = Avalonia.Controls.CheckBox;
using Control = Avalonia.Controls.Control;
using ProgressBar = Avalonia.Controls.ProgressBar;
using Brush = Avalonia.Media.Brush;
using Brushes = Avalonia.Media.Brushes;
using Color = Avalonia.Media.Color;
using SystemDecorations = Avalonia.Controls.SystemDecorations;
using Orientation = Avalonia.Layout.Orientation;
using WindowState = Avalonia.Controls.WindowState;
using NativeMenu = Avalonia.Controls.NativeMenu;
using NativeMenuItem = Avalonia.Controls.NativeMenuItem;
using HorizontalAlignment = Avalonia.Layout.HorizontalAlignment;
using VerticalAlignment = Avalonia.Layout.VerticalAlignment;

namespace F5.AgentInternal;
/// <summary>Цикл heartbeat, доставка результатов, обработка заданий и обновление состояния.</summary>
internal sealed partial class LocalWindow {
    static bool AgentElevated(){
        using var identity=System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }
    bool aiEnabled;
    readonly ConnectionRetry connectionRetry=new();
    bool RemoteReady=>desktopAvailable&&!exiting&&connected;
    bool RemoteJob(Job job)=>RemoteReady&&active?.Id==job.Id&&jobControl?.Requested!=true&&serviceJob==null&&!guest.ActionRunning;

    DateTimeOffset checkColorsAfter;
    Task<RgbWatch>? rgbProbe;DateTimeOffset nextRgbProbe;Task<UsageSample?>? usageProbe;
    string? lastRgbRefresh;
    bool refreshRgb;
    PeripheralLight? sentMouse, sentKeyboard;
    ViceLinkMenuReport? sentMenu;
    void StartRgbProbe(){
        if(rgbProbe!=null){refreshRgb=true;return;}
        refreshRgb=false;
        nextRgbProbe=DateTimeOffset.UtcNow.AddSeconds(15);
        rgbProbe=Task.Run(RgbLocal.ObserveWithSdk);
        _=rgbProbe.ContinueWith(_=>Dispatcher.UIThread.Post(async()=>{
            if(!exiting)await Tick();
        }),TaskScheduler.Default);
    }
    async Task<ProcessReport> InspectStudio(string lease,string dialog,CancellationToken ct){
        bool application=dialog=="application";
        bool Allowed()=>RemoteReady&&!localBusy&&
            !remoteJobPending&&!guest.HasGuestSession&&!guest.ActionRunning&&active==null&&serviceJob==null&&!exiting&&!ct.IsCancellationRequested;
        ProcessReport Status(string code)=>new(lease,[],Result:code);
        if(!Allowed()||!application&&GuestScenarioCatalog.Find(dialog)==null)return Status("studio-busy");
        try{
            var pid=GuestUiAutomation.ForegroundPid();
            if(pid<=0)return Status("studio-focus");
            using var target=System.Diagnostics.Process.GetProcessById(pid);
            if(target.Id==Environment.ProcessId||target.SessionId!=Process.GetCurrentProcess().SessionId||target.ProcessName.StartsWith("F5.",StringComparison.OrdinalIgnoreCase)||
               !application&&!target.ProcessName.Equals("rundll32",StringComparison.OrdinalIgnoreCase))return Status("studio-focus");
            var snapshot=GuestWindowExplorer.RecorderDesktop()
                ?await GuestUiaIsolation.InspectRecorder(target,dialog,Allowed,ct)
                :await GuestUiaIsolation.Inspect(target,dialog,Allowed,ct,TimeSpan.FromSeconds(4));
            if(!Allowed())return Status("studio-busy");
            if(snapshot==null)return Status("studio-focus");
            if(!snapshot.Complete)return Status("studio-incomplete");
            var controls=snapshot.Items.GroupBy(x=>(x.Kind,x.Name)).Where(g=>g.Count()==1)
                .Select(g=>new StudioControl(g.Key.Kind,g.Key.Name)).ToArray();
            var window=new StudioWindow(dialog,target.Id,controls,application?target.ProcessName:null);
            if(window.Valid()&&Allowed()){
                return new(lease,[],Window:window);
            }
            return Status(Allowed()?"studio-empty":"studio-busy");
        }catch(GuestUiaIsolation.UncertainException e){
            var reason=e.Unsupported?Automation.UiaSupport.Code:"studio-interrupted";
            WriteLog("Studio inspection: "+reason);
            return Status(reason);
        }catch(ArgumentException){return Status("studio-focus");}
        catch(Exception e) when(e is not OutOfMemoryException){
            WriteLog("Studio inspection: "+e.GetType().Name);
            return Status("studio-interrupted");
        }
    }
    async Task Tick(){ExpireNetworkBadges();if(exiting||TryPauseForUpdate())return;if(cfg==null&&!busy&&!localBusy)TryLoadRegistration();if(exiting)return;if(busy){wake=true;return;}if(cfg==null||localBusy){if(localBusy&&guestWarmup is {} warmup)await RefreshGuestWarmupPolicy(warmup);RefreshOverview();return;}if(!connectionRetry.Due(Environment.TickCount64)){RefreshOverview();return;}busy=true;bool heartbeatPending=false;try{
        if(hintLoop==null||hintLoop.IsCompleted){if(hintLoop?.IsFaulted==true)_=hintLoop.Exception;hintLoop=ListenHints();}
        if(work is {IsCompleted:true}){var finished=work;work=null;try{pending=ResultRetry.Normalize(await finished);}catch(Exception e){pending=new("failed","Фоновая операция не завершилась: "+e.GetType().Name);WriteLog(e.GetType().Name);}}
        if(active!=null&&work==null&&DateTimeOffset.UtcNow-active.Created>TimeSpan.FromMinutes(120)){FinishActive();detail.Text="Срок задания истёк";}
        if(active!=null&&work==null&&pending!=null&&resultRetry.Due(Environment.TickCount64)){try{pending=ResultRetry.Normalize(pending);using var r=await Send(HttpMethod.Post,$"jobs/{active.Id}/result",pending);if(r.StatusCode==System.Net.HttpStatusCode.NotFound){detail.Text="Сервер больше не принимает результат задания";WriteLog("Job result no longer accepted");}else{r.EnsureSuccessStatusCode();journal.Add(AgentJobControl.OutcomeEvent(active.Kind,pending.State),active.Id);detail.Text=pending.Summary;}FinishActive();resultRetry.Reset();}catch(Exception e){resultRetry.Failed(Environment.TickCount64);journal.Add("result-delivery-failed",active?.Id);WriteLog("Result delivery retry: "+e.GetType().Name);}}
        if(exiting)return;if(scanWork is {IsCompleted:true})await Scan();if(exiting)return;if(scanWork==null&&active?.Kind!="inventory"&&(snapshot==null||DateTimeOffset.UtcNow-lastScan>TimeSpan.FromMinutes(10)))scanWork=Inventory.Read();
        if(rgbProbe is {IsCompleted:true}){
            try{rgbWatch=(await rgbProbe) with{Recovery=rgbRecovery.Report,GhubSettings=hubStatus};rgbWatchLabel.Text="Наблюдение RGB: "+string.Join(" · ",rgbWatch.Processes.Select(p=>p.Key+": "+(p.State=="observed"?"процесс обнаружен":p.State=="not-observed"?"не обнаружен":"неизвестно")));}catch(Exception e){WriteLog("RGB observation: "+e.GetType().Name);}finally{rgbProbe=null;}
        }
        if(rgbProbe==null&&(refreshRgb||DateTimeOffset.UtcNow>=nextRgbProbe&&
            (rgbWatch==null||DateTimeOffset.UtcNow-rgbWatch.At>=TimeSpan.FromSeconds(30))))StartRgbProbe();
        if(aiProbe is {IsCompleted:true}){if(aiProbe.IsCompletedSuccessfully)aiRuntime=aiProbe.Result;else _=aiProbe.Exception;aiProbe=null;}
        // The existing heartbeat carries in-memory active progress; Observe returns busy without invoking LMS.
        var modelProgress=guest.ModelProgress;
        if(aiProbe==null&&(DateTimeOffset.UtcNow>=nextAiProbe||aiRuntime?.SetupStage!=guest.SetupStage||aiRuntime?.Progress?.Phase!=modelProgress?.Phase)){
            nextAiProbe=DateTimeOffset.UtcNow.AddSeconds(modelProgress!=null?5:30);aiProbe=guest.ObserveRuntime(lifetime.Token);
        }
        UsageSample? usage=null;if(usageProbe is {IsCompleted:true}){try{usage=await usageProbe;if(Unlocked&&IsVisible){usageChart.Record(usage);usageLabel.Text=usage==null?"Нет свежих замеров игр и лаунчеров":usage.Resources is {Length:>0} r?"Наблюдаемые приложения: "+r.Length+" · "+DateTime.Now.ToString("HH:mm:ss"):"Нет наблюдаемых игр или лаунчеров";}else{usageChart.Record(null);usageLabel.Text="Нет свежих замеров игр и лаунчеров";}}catch(Exception e){usageChart.Record(null);usageLabel.Text="Замеры недоступны";WriteLog("Usage: "+e.GetType().Name);}finally{usageProbe=null;}}if(usageProbe==null)usageProbe=Task.Run(usageCollector.Collect);AudioEndpointReport? audioReport=null;if(audioStatusProbe is {IsCompleted:true}){try{var sample=await audioStatusProbe;if(audioStatusEnabled)audioReport=sample;}catch(Exception e){WriteLog("Audio status: "+e.GetType().Name);}finally{audioStatusProbe=null;}}if(audioStatusEnabled&&audioStatusProbe==null)audioStatusProbe=ReadEndpointStatus();
        var heartbeatSession=adminSession;
        // Streams can change between the slower SDK scans. Send only transitions.
        var heartbeatRgb=rgbWatch==null?null:RgbLocal.WithNativeColors(rgbWatch,Lighting.AcceptedMouse,UcalLighting.ActiveColor);
        bool lightingChanged=heartbeatRgb?.Mouse!=sentMouse||heartbeatRgb?.Keyboard!=sentKeyboard;
        // A slow WMI inventory should not hold back the first RGB and AI reports.
        var heartbeatMenu = ViceLinkMenu.Last;
        var current=snapshot??(heartbeatRgb!=null||heartbeatMenu!=null?new Snapshot(Environment.MachineName,Environment.OSVersion.VersionString,[],"Идёт проверка устройств."):null);
        var heartbeatStation=cfg;
        bool full=current!=null&&(!delta||!ReferenceEquals(snapshot,sent)||lightingChanged||heartbeatMenu!=sentMenu||
            heartbeatRgb?.At!=rgbSent||(aiRuntime?.At??default)!=aiSent||DateTimeOffset.UtcNow-sentAt>TimeSpan.FromMinutes(5));
        heartbeatPending=true;
        using var resp=await Send(HttpMethod.Post,"heartbeat",new Heartbeat(full?current! with{AgentVersion=ReleaseVersion.Current,MaintenanceAllowed=false,Elevated=AgentElevated(),GameRecoveryReady=true,TargetGameUpdateReady=true,Rgb=heartbeatRgb,Ai=aiRuntime,PeripheralHealthReady=true,ViceLinkMenu=heartbeatMenu}:null,heartbeatSession,PinProtection:true,StationTools:true,Usage:usage,AudioStatus:audioReport,RemoteCommands:true,RecordingDeclined:recordingDeclined,GameBuild:ReportGameBuild(heartbeatStation),ServiceScmState:ObserveServiceScm()));resp.EnsureSuccessStatusCode();var data=await resp.Content.ReadFromJsonAsync<PollResponse>(cancellationToken:lifetime.Token)??throw new InvalidDataException("Empty heartbeat response");if(exiting)return;heartbeatPending=false;
        ObserveClubGame(heartbeatStation,data);
        if(data.RgbRefresh is {} refresh&&refresh!=lastRgbRefresh){
            lastRgbRefresh=refresh;
            StartRgbProbe();
        }
        guest.UpdateRegion(data);
        if(work is {IsCompleted:false})jobControl?.Observe(data);
        UpdateNetworkBadges(data.NetworkBadges);
        SetDeviceUse(data?.DeviceUseEnabled==true,data?.DeviceTransitionEnabled==true);
        if(downloadLoop==null||downloadLoop.IsCompleted){
            var stop=lifetime.Token;
            downloadLoop=Task.Run(()=>new DownloadMonitor().Run(async item=>{
                using var response=await Send(HttpMethod.Post,"download-alert",item);
                return response.IsSuccessStatusCode||(int)response.StatusCode==400;
            },async ()=>{
                using var response=await Send(HttpMethod.Get,"download-rules");
                return response.IsSuccessStatusCode
                    ?await response.Content.ReadFromJsonAsync<DownloadName[]>(cancellationToken:stop):null;
            },stop),stop);
        }
        audioStatusEnabled=data?.AudioStatusEnabled==true;serviceJob=data?.ServiceJob;remoteJobPending=data?.Job!=null;
        // A signed-in guest is not a maintenance lock. Read-only inventory can proceed;
        // conflicting guest automation yields cooperatively before a mutating job starts.
        if((data?.Job is {} requested&&!AgentJobControl.Matches(requested,data)&&requested.Kind!="inventory"||serviceJob is {CancelRequested:false})&&guest.ActionRunning)guest.PauseGuestActions();transferPending=data?.TransferPending==true;
        pinConfigured=data?.AdminPin?.Configured==true;if(heartbeatSession!=null&&adminSession==heartbeatSession&&data?.AdminPin?.SessionValid!=true)LockAdmin();if(adminSession==null&&!checkingPin)pinHint.Text=pinConfigured?(transferPending?"Есть запрос передачи файла. Введите PIN администратора." :"Используйте PIN клуба, а не пароль веб-панели."):"Единый PIN клуба не настроен.";
        delta=data?.SnapshotStored==true;
        if(full){
            sent=snapshot;
            rgbSent=heartbeatRgb?.At??default;
            sentMouse=heartbeatRgb?.Mouse;
            sentKeyboard=heartbeatRgb?.Keyboard;
            sentMenu=heartbeatMenu;
            aiSent=aiRuntime?.At??default;
            sentAt=DateTimeOffset.UtcNow;
        }
        connectionRetry.Reset();lastHeartbeatSuccess=DateTimeOffset.UtcNow;status.Text="● В сети · "+DateTime.Now.ToString("HH:mm:ss");status.Foreground=Green;pinConnection.Text="● Сервер на связи";pinConnection.Foreground=Green;if(!connected){journal.Add("connected");connected=true;}timer.Interval=data?.Inspection!=null?TimeSpan.FromMilliseconds(750):data?.Job!=null||serviceJob!=null||work!=null?TimeSpan.FromSeconds(1):TimeSpan.FromSeconds(5);
        if(data?.Guest!=null&&data.Guest.Enabled!=aiEnabled){aiEnabled=data.Guest.Enabled;nextAiProbe=default;wake=true;}
        try{await guest.Apply(data?.Guest);}catch(Exception e){WriteLog("Guest policy: "+e.GetType().Name);}
        if(exiting)return;
        ShowAutomationProgress(serviceJob);
        LaunchRequestedAutomation(data);
        try{await DesktopWork();}catch(Exception e){WriteLog("Desktop work: "+e.GetType().Name);}
        if(exiting||replay is {IsCompleted:false})return;
        LaunchRequestedApplication(data);
        if(exiting)return;
        if(data?.Job==null&&active==null&&serviceJob==null&&!guest.ActionRunning&&!localBusy&&!testing&&work==null&&(Unlocked||rgbRecovery.Persistent)&&rgbRecovery.Armed){
            var epoch=lockEpoch;var before=rgbRecovery.Report;await rgbRecovery.Tick(()=>(rgbRecovery.Persistent||Unlocked&&epoch==lockEpoch)&&!exiting&&active==null&&serviceJob==null&&!guest.ActionRunning&&DesktopShell.CommandReady()&&Automation.Program.DesktopReady(),lifetime.Token);
            var after=rgbRecovery.Report;if(after!=before){rgbRecoveryLabel.Text=after==null?"Автовосстановление выключено":"Watchdog: "+after.Controller+" · "+after.State+" · попытки "+after.Attempts+"/2";rgbWatch=null;}
        }
        if(exiting)return;
        // Downloads and vendor UI must not hold up the heartbeat, job cancellation or guest updates.
        currentTargets=data?.DesiredRgb;
        if(data is {Job:null,Inspection:null,Recording:null,ServiceJob:null}&&work==null&&!localBusy&&lightingWork is not {IsCompleted:false})
            lightingWork=RestoreCycle(data);
        if(data?.Inspection is {} lease){var canClose=RemoteReady&&!guest.ActionRunning&&!localBusy&&active==null&&serviceJob==null&&data.Job==null;var ct=lifetime.Token;var report=lease.StudioDialog is {} dialog
                ?await InspectStudio(lease.Id,dialog,ct)
                :lease.Startup?await Task.Run(()=>StartupInspection.Read(lease,()=>canClose&&RemoteReady&&!guest.ActionRunning&&!ct.IsCancellationRequested))
                :await Task.Run(()=>LiveInspection.Read(lease,canClose,ct));using var r=await Send(HttpMethod.Post,"process-view",report);}
        if(exiting)return;
        if(active==null&&lightingWork is not {IsCompleted:false}&&data?.Job is {} j&&(!guest.ActionRunning||j.Kind=="inventory"||AgentJobControl.Matches(j,data))){
            active=j;resultRetry.Reset();
            jobControl=new AgentJobControl(j,lifetime.Token);jobControl.Observe(data);
            journal.Add("job-started",j.Id);
            if(!jobControl.Requested){testing=false;LeavePeripheralTest();}
            work=RunRemoteJob(j,jobControl);
            // Flush completed jobs immediately. Tick coalesces concurrent wake-ups.
            _=work.ContinueWith(_=>Dispatcher.UIThread.Post(async()=>await Tick()),lifetime.Token,
                TaskContinuationOptions.None,TaskScheduler.Default);
        }
        }catch(Exception) when(exiting){/* Shutdown is not a connection failure. */}catch(Exception e){UpdateNetworkBadges(null);ShowAutomationProgress(null);guest.UpdateRegion(null);SetDeviceUse(false);audioStatusEnabled=false;transferPending=false;if(heartbeatPending&&!exiting)journal.Add(ConnectionRetry.HeartbeatFailure(e,true));connectionRetry.Failed(Environment.TickCount64,Random.Shared.Next(0,1001));var wasConnected=connected;connected=false;if(adminSession!=null||checkingPin||InteractionOpen||automationOpen)LockAdmin();guest.RevokeGuestAccess();remoteJobPending=false;desktopJobPending=false;delta=false;status.Text="● Нет связи";status.Foreground=Accent;pinConnection.Text=e is UnauthorizedAccessException?"● Нет доступа к локальной службе F5":e is HttpRequestException {StatusCode:System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden}?"● Сервер отклонил регистрацию агента":e is TimeoutException or OperationCanceledException?"● Служба не ответила · повтор подключения":"● Нет связи через службу F5 · повтор подключения";pinConnection.Foreground=Muted;if(wasConnected)journal.Add("disconnected");WriteLog(e.GetType().Name);timer.Interval=TimeSpan.FromSeconds(10);}finally{try{if(connected&&!exiting)await journal.Flush(batch=>Send(HttpMethod.Post,"events",batch));}finally{busy=false;if(!exiting){RefreshActivity();if(wake){wake=false;Dispatcher.UIThread.Post(async()=>await Tick());}}}}}
}
