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
    readonly ConnectionRetry connectionRetry=new();
    bool RemoteReady=>desktopAvailable&&!exiting&&connected;
    bool RemoteJob(Job job)=>RemoteReady&&active?.Id==job.Id&&serviceJob==null&&!guest.ActionRunning;

    DateTimeOffset checkColorsAfter;
    Task<RgbWatch>? rgbProbe;DateTimeOffset nextRgbProbe;Task<UsageSample?>? usageProbe;
    async Task<ProcessReport> InspectStudio(string lease,string dialog,CancellationToken ct){
        bool application=dialog=="application";
        bool Allowed()=>RemoteReady&&!localBusy&&!GuestResources.GameRunning()&&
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
    async Task Tick(){if(exiting||TryPauseForUpdate())return;if(cfg==null&&!busy&&!localBusy)TryLoadRegistration();if(exiting)return;if(busy){wake=true;return;}if(cfg==null||localBusy){RefreshOverview();return;}if(!connectionRetry.Due(Environment.TickCount64)){RefreshOverview();return;}busy=true;bool heartbeatPending=false;try{
        if(hintLoop==null||hintLoop.IsCompleted){if(hintLoop?.IsFaulted==true)_=hintLoop.Exception;hintLoop=ListenHints();}
        if(work is {IsCompleted:true}){var finished=work;work=null;try{pending=ResultRetry.Normalize(await finished);}catch(Exception e){pending=new("failed","Фоновая операция не завершилась: "+e.GetType().Name);WriteLog(e.GetType().Name);}}
        if(active!=null&&work==null&&DateTimeOffset.UtcNow-active.Created>TimeSpan.FromMinutes(120)){active=null;pending=null;testing=false;detail.Text="Срок задания истёк";}
        if(active!=null&&pending!=null&&resultRetry.Due(Environment.TickCount64)){try{pending=ResultRetry.Normalize(pending);using var r=await Send(HttpMethod.Post,$"jobs/{active.Id}/result",pending);if(r.StatusCode==System.Net.HttpStatusCode.NotFound){detail.Text="Сервер больше не принимает результат задания";WriteLog("Job result no longer accepted");}else{r.EnsureSuccessStatusCode();journal.Add("job-"+pending.State,active.Id);detail.Text=pending.Summary;}active=null;pending=null;testing=false;resultRetry.Reset();}catch(Exception e){resultRetry.Failed(Environment.TickCount64);journal.Add("result-delivery-failed",active?.Id);WriteLog("Result delivery retry: "+e.GetType().Name);}}
        if(exiting)return;if(scanWork is {IsCompleted:true})await Scan();if(exiting)return;if(scanWork==null&&(snapshot==null||DateTimeOffset.UtcNow-lastScan>TimeSpan.FromMinutes(10)))scanWork=Inventory.Read();
        if(rgbProbe is {IsCompleted:true}){
            try{rgbWatch=(await rgbProbe) with{Recovery=rgbRecovery.Report,GhubSettings=hubStatus};rgbWatchLabel.Text="Наблюдение RGB: "+string.Join(" · ",rgbWatch.Processes.Select(p=>p.Key+": "+(p.State=="observed"?"процесс обнаружен":p.State=="not-observed"?"не обнаружен":"неизвестно")));}catch(Exception e){WriteLog("RGB observation: "+e.GetType().Name);}finally{rgbProbe=null;}
        }
        if(rgbProbe==null&&(rgbWatch==null||DateTimeOffset.UtcNow-rgbWatch.At>=TimeSpan.FromSeconds(30))&&DateTimeOffset.UtcNow>=nextRgbProbe){nextRgbProbe=DateTimeOffset.UtcNow.AddSeconds(15);rgbProbe=Task.Run(RgbLocal.ObserveWithSdk);}
        if(aiProbe is {IsCompleted:true}){if(aiProbe.IsCompletedSuccessfully)aiRuntime=aiProbe.Result;else _=aiProbe.Exception;aiProbe=null;}
        if(aiProbe==null&&DateTimeOffset.UtcNow>=nextAiProbe){nextAiProbe=DateTimeOffset.UtcNow.AddSeconds(30);aiProbe=guest.ObserveRuntime(lifetime.Token);}
        UsageSample? usage=null;if(usageProbe is {IsCompleted:true}){try{usage=await usageProbe;if(Unlocked&&IsVisible){usageChart.Record(usage);usageLabel.Text=usage==null?"Нет свежих замеров игр и лаунчеров":usage.Resources is {Length:>0} r?"Наблюдаемые приложения: "+r.Length+" · "+DateTime.Now.ToString("HH:mm:ss"):"Нет наблюдаемых игр или лаунчеров";}else{usageChart.Record(null);usageLabel.Text="Нет свежих замеров игр и лаунчеров";}}catch(Exception e){usageChart.Record(null);usageLabel.Text="Замеры недоступны";WriteLog("Usage: "+e.GetType().Name);}finally{usageProbe=null;}}if(usageProbe==null)usageProbe=Task.Run(usageCollector.Collect);AudioEndpointReport? audioReport=null;if(audioStatusProbe is {IsCompleted:true}){try{var sample=await audioStatusProbe;if(audioStatusEnabled)audioReport=sample;}catch(Exception e){WriteLog("Audio status: "+e.GetType().Name);}finally{audioStatusProbe=null;}}if(audioStatusEnabled&&audioStatusProbe==null)audioStatusProbe=ReadEndpointStatus();var heartbeatSession=adminSession;var heartbeatRgb=rgbWatch;bool full=snapshot!=null&&(!delta||!ReferenceEquals(snapshot,sent)||heartbeatRgb?.At!=rgbSent||(aiRuntime?.At??default)!=aiSent||DateTimeOffset.UtcNow-sentAt>TimeSpan.FromMinutes(5));heartbeatPending=true;using var resp=await Send(HttpMethod.Post,"heartbeat",new Heartbeat(full?snapshot! with{AgentVersion=ReleaseVersion.Current,MaintenanceAllowed=false,Elevated=false,GameRecoveryReady=true,TargetGameUpdateReady=true,Rgb=heartbeatRgb,Ai=aiRuntime,PeripheralHealthReady=true}:null,heartbeatSession,PinProtection:true,StationTools:true,Usage:usage,AudioStatus:audioReport,RemoteCommands:true,RecordingDeclined:recordingDeclined));resp.EnsureSuccessStatusCode();var data=await resp.Content.ReadFromJsonAsync<PollResponse>(cancellationToken:lifetime.Token)??throw new InvalidDataException("Empty heartbeat response");if(exiting)return;heartbeatPending=false;SetDeviceUse(data?.DeviceUseEnabled==true);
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
        if((data?.Job is {} requested&&requested.Kind!="inventory"||serviceJob!=null)&&guest.ActionRunning)guest.PauseGuestActions();transferPending=data?.TransferPending==true;if(tray!=null)tray.ToolTipText=(transferPending?"F5 DeviceOps · запрос передачи файла":"F5 DeviceOps")+(audioStatusEnabled?" · статус Mute и громкости передаётся":"");pinConfigured=data?.AdminPin?.Configured==true;if(heartbeatSession!=null&&adminSession==heartbeatSession&&data?.AdminPin?.SessionValid!=true)LockAdmin();if(adminSession==null&&!checkingPin)pinHint.Text=pinConfigured?(transferPending?"Есть запрос передачи файла. Введите PIN администратора.":"Введите PIN администратора."):"Единый PIN клуба не настроен.";delta=data?.SnapshotStored==true;if(full){sent=snapshot;rgbSent=heartbeatRgb?.At??default;aiSent=aiRuntime?.At??default;sentAt=DateTimeOffset.UtcNow;}connectionRetry.Reset();lastHeartbeatSuccess=DateTimeOffset.UtcNow;status.Text="● В сети · "+DateTime.Now.ToString("HH:mm:ss");status.Foreground=Green;pinConnection.Text="● Сервер на связи";pinConnection.Foreground=Green;if(!connected){journal.Add("connected");connected=true;}timer.Interval=data?.Inspection!=null?TimeSpan.FromSeconds(2):TimeSpan.FromSeconds(10);
        try{await guest.Apply(data?.Guest);}catch(Exception e){WriteLog("Guest policy: "+e.GetType().Name);}
        if(exiting)return;
        LaunchRequestedAutomation(data);
        if(replay is {IsCompleted:false})return;
        LaunchRequestedApplication(data);
        try{await DesktopWork();}catch(Exception e){WriteLog("Desktop work: "+e.GetType().Name);}
        if(exiting)return;
        if(data?.Job==null&&active==null&&serviceJob==null&&!guest.ActionRunning&&!localBusy&&!testing&&work==null&&(Unlocked||rgbRecovery.Persistent)&&rgbRecovery.Armed){
            var epoch=lockEpoch;var before=rgbRecovery.Report;await rgbRecovery.Tick(()=>(rgbRecovery.Persistent||Unlocked&&epoch==lockEpoch)&&!exiting&&active==null&&serviceJob==null&&!guest.ActionRunning&&DesktopShell.Idle()&&Automation.Program.DesktopReady(),lifetime.Token);
            var after=rgbRecovery.Report;if(after!=before){rgbRecoveryLabel.Text=after==null?"Автовосстановление выключено":"Watchdog: "+after.Controller+" · "+after.State+" · попытки "+after.Attempts+"/2";rgbWatch=null;}
        }
        if(exiting)return;
        await ApplyGHubDefaults(data);
        if(exiting)return;
        if(data is {DesiredRgb:{} colors,Job:null,Inspection:null}&&RemoteReady&&
            serviceJob==null&&active==null&&work==null&&!localBusy&&!testing&&!guest.ActionRunning&&DateTimeOffset.UtcNow>=checkColorsAfter){
            checkColorsAfter=DateTimeOffset.UtcNow.AddMinutes(2);
            bool Permit()=>RemoteReady&&active==null&&serviceJob==null&&!guest.ActionRunning;
            localBusy=true;
            try{
                foreach(var (kind,color) in new[]{("rgb-pc",colors.Pc),("rgb-mouse",colors.Mouse)}){
                    if(color==null||!Permit())continue;
                    try{await Task.Run(()=>Maintenance.Restore(kind,color,Permit));}
                    catch(Exception error){WriteLog("RGB "+kind+" · "+error.Message);checkColorsAfter=DateTimeOffset.UtcNow.AddMinutes(5);}
                }
            }finally{localBusy=false;}
        }
        if(data?.Inspection is {} lease){var canClose=RemoteReady&&!guest.ActionRunning&&!localBusy&&active==null&&serviceJob==null&&data.Job==null;var ct=lifetime.Token;var report=lease.StudioDialog is {} dialog
                ?await InspectStudio(lease.Id,dialog,ct)
                :await Task.Run(()=>LiveInspection.Read(lease,canClose,ct));using var r=await Send(HttpMethod.Post,"process-view",report);}
        if(exiting)return;
        if(active==null&&data?.Job is {} j&&(!guest.ActionRunning||j.Kind=="inventory")){active=j;resultRetry.Reset();testing=false;journal.Add("job-started",j.Id);LeavePeripheralTest();
            if(j.Kind=="inventory"){
                await Scan();pending=new(snapshot!.InventoryError==null?"completed":"failed",snapshot.InventoryError??$"Устройств: {snapshot.Devices.Length}");wake=true;
            }else if(!RemoteJob(j)){
                pending=new("declined","Рабочий стол Windows недоступен или станция занята.");wake=true;
            }else if(j.Kind=="device-test-local"){work=RunPeripheralHealth(j);}
            else if(j.Kind=="device-test"){work=RemoteWebTests(j);}
            else if(j.Kind=="agent-fullscreen"){Full();pending=new("completed","Окно переведено в полноэкранный режим; фокус зависит от Windows");wake=true;}
            else if(j.Kind==OpenRgbCommand.Kind){work=RemoteOpenRgb(j);}
            else if(GameRecovery.Guide(j.Kind) is {} guide){work=GuideRecovery(j,guide);}
            else if(LauncherReview.Url(j.Kind) is {} url){Open(url);pending=new("completed","Открыт официальный источник; установка не выполнялась");wake=true;}
            else {work=Task.Run(()=>Maintenance.Run(j,()=>RemoteJob(j)));}
        }
        }catch(Exception) when(exiting){/* Shutdown is not a connection failure. */}catch(Exception e){SetDeviceUse(false);audioStatusEnabled=false;if(heartbeatPending&&!exiting)journal.Add(ConnectionRetry.HeartbeatFailure(e,true));connectionRetry.Failed(Environment.TickCount64,Random.Shared.Next(0,1001));var wasConnected=connected;connected=false;if(adminSession!=null||checkingPin||recoveryDialog!=null)LockAdmin();guest.RevokeGuestAccess();remoteJobPending=false;desktopJobPending=false;delta=false;status.Text="● Нет связи";status.Foreground=Accent;pinConnection.Text=e is UnauthorizedAccessException?"● Нет доступа к локальной службе F5":e is HttpRequestException {StatusCode:System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden}?"● Сервер отклонил регистрацию агента":e is TimeoutException or OperationCanceledException?"● Служба не ответила · повтор подключения":"● Нет связи через службу F5 · повтор подключения";pinConnection.Foreground=Muted;if(wasConnected)journal.Add("disconnected");WriteLog(e.GetType().Name);timer.Interval=TimeSpan.FromSeconds(10);}finally{try{if(connected&&!exiting)await journal.Flush(batch=>Send(HttpMethod.Post,"events",batch));}finally{busy=false;if(!exiting){RefreshActivity();if(wake){wake=false;Dispatcher.UIThread.Post(async()=>await Tick());}}}}}
}
