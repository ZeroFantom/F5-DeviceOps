using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using Avalonia.Controls;
using Avalonia.Threading;
using F5.Shared;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    string? workerRequested,workerDeclined,lastWorker,lastRecorder,recordingDeclined;
    WorkerStartReport? workerStart;
    bool automationOpen;
    Process? protectedAutomation;
    string? automationProgressId;
    bool CanReturnToTray(int epoch)=>!InteractionOpen&&!Unlocked&&!checkingPin&&!exiting&&IsVisible&&
        epoch==lockEpoch&&!guest.HasGuestSession&&string.IsNullOrEmpty(pinBox.Text);
    TextBlock? automationProgress;

    bool CanUseAutomation()=>CanOpenClient();

    [DllImport("user32.dll")]static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")]static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")]static extern bool ShowWindowAsync(IntPtr hwnd,int command);

    bool TryActivateProtectedAutomation(){
        // Only a handoff to an interactive protected task owns the visible UI.
        // Never intercept tray activation for a background installer or worker.
        if(protectedAutomation is not {} child)return false;
        try{
            child.Refresh();
            var hwnd=child.MainWindowHandle;
            if(hwnd==IntPtr.Zero||GetWindowThreadProcessId(hwnd,out var pid)==0||pid!=child.Id)return false;
            if(IsIconic(hwnd))ShowWindowAsync(hwnd,9);
            return SetForegroundWindow(hwnd);
        }catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException){return false;}
    }

    async Task OpenAutomation(string mode){
        RequirePin();
        if(mode is not ("--worker" or "--studio" or "--guest-scenario-recorder" or "--setup"))
            throw new InvalidOperationException("Неизвестный режим обслуживания.");
        if(automationOpen||InteractionOpen||serviceJob!=null||!CanUseAutomation()||!Automation.Program.DesktopReady())
            throw new InvalidOperationException("Завершите текущее задание и откройте свободный сеанс Windows.");
        await InteractiveAutomation(mode,null);
    }

    async Task InteractiveAutomation(string mode,string? recording){
        var restore=IsVisible&&WindowState!=WindowState.Minimized;
        var until=recording==null?adminExpires:DateTimeOffset.UtcNow.AddMinutes(RecordingProtocol.Minutes);
        string? failure=null;
        automationOpen=true;
        // A file picker or installer can take focus. Leave no general administration
        // access in the underlying window while this single operation is open.
        LockAdmin();
        var entered=lockEpoch;
        try{
            if(mode!="--setup"&&Automation.Program.CanEmbed()){
                var remaining=until-DateTimeOffset.UtcNow;
                if(remaining<=TimeSpan.Zero)throw new OperationCanceledException();
                using var scope=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,adminActions.Token);
                scope.CancelAfter(remaining);
                Reveal();
                if(!IsVisible||!desktopAvailable)return;
                bool Allowed()=>!scope.IsCancellationRequested&&IsVisible&&WindowState!=WindowState.Minimized&&
                    RemoteReady&&!guest.HasGuestSession&&Automation.Program.DesktopReady();
                if(mode=="--guest-scenario-recorder"){
                    using var panel=new GuestScenarioRecorder(Allowed);
                    await ShowInteractionAsync("Гостевой сценарий",panel,cancel:scope.Token,wide:true,dismissOnDeactivate:false);
                }else await Automation.Program.Present(this,mode,recording,scope.Token);
                return;
            }

            // Keep UAC and the privileged UI together. No commands, button IDs,
            // credentials or installer paths cross from the guest process.
            var exe=Environment.ProcessPath??throw new InvalidOperationException("Не найден установленный Agent.");
            if(mode=="--setup"){
                var kit=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5 DeviceOps",ReleaseVersion.Current,"agent",StationFiles.AgentExecutable);
                if(File.Exists(kit))exe=kit;
            }
            if(IsVisible)Hide();
            // Hide intentionally revokes the underlying general PIN. Any further
            // LockAdmin, session change or shutdown must invalidate the child UI.
            entered=lockEpoch;
            if(recording==null){
                using var scope=CancellationTokenSource.CreateLinkedTokenSource(adminActions.Token,lifetime.Token);
                var remaining=until-DateTimeOffset.UtcNow;
                if(remaining<=TimeSpan.Zero)throw new OperationCanceledException();
                scope.CancelAfter(remaining);
                await ProtectedAutomation.RunChild(exe,mode,until,scope.Token,lifetime.Token,child=>protectedAutomation=child);
            }else{
                using var child=await Task.Run(()=>Automation.Program.StartHelper(recording,true,true));
                protectedAutomation=child;
                await child.WaitForExitAsync(lifetime.Token);
                if(child.ExitCode!=0)throw new IOException("Операция в защищённом режиме не подтверждена.");
            }
        }catch(Exception error) when(error is not OutOfMemoryException){
            if(recording!=null)recordingDeclined=recording;
            if(exiting)return;
            var text=error switch{
                System.ComponentModel.Win32Exception {NativeErrorCode:1223}=>"Запрос Windows отменён.",
                OperationCanceledException=>"Время сеанса истекло.",
                InvalidOperationException=>error.Message,
                _=>"Не удалось завершить защищённую операцию. Проверьте права и журнал Agent."
            };
            WriteLog("Automation · "+error.GetType().Name);
            failure=text;detail.Text=text;
        }finally{
            protectedAutomation=null;
            automationOpen=false;
            if(!exiting){
                if(!restore&&CanReturnToTray(entered))MinimizeToTray();
                else if(!Unlocked&&!checkingPin&&entered==lockEpoch)LockAdmin();
                if(restore&&desktopAvailable&&!IsVisible)Reveal();
                if(failure!=null&&IsVisible&&desktopAvailable&&WindowState!=WindowState.Minimized)
                    _=Ui.Notice(this,failure);
                if(recording!=null)_=Tick();
            }
        }
    }

    internal static string PublicAutomationProgress(string progress)=>
        progress.StartsWith("FlaUI Worker · код 21.",StringComparison.Ordinal)?
            "Проверяем доступность административного сеанса F5 для этой установки.":
        progress.StartsWith("FlaUI Worker запущен без прав администратора (код 21).",StringComparison.Ordinal)?
            "Установка ещё не началась. Ожидаем запуска FlaUI Worker с правами администратора (код 21).":
        progress.StartsWith("FlaUI Worker готов.",StringComparison.Ordinal)?"FlaUI Worker готов. Продолжаем выполнение задания.":
        progress.Contains("лицензи",StringComparison.OrdinalIgnoreCase)?"Требуется решение по лицензии в окне установщика.":
        progress.Contains("UAC",StringComparison.OrdinalIgnoreCase)||progress.Contains("разрешение Windows",StringComparison.OrdinalIgnoreCase)?"Ожидаем разрешения Windows.":
        "Выполняется обновление. Состояние доступно в разделе обслуживания.";

    /// <summary>Отображает ход FlaUI внутри уже активного агента. Управление приложением издателя выполняется отдельно.</summary>
    void ShowAutomationProgress(Job? job)
    {
        bool eligible = job is { State: "delivered" } && MaintenanceJobs.NeedsAutomation(job.Kind);
        if (automationProgress != null && (!eligible || job?.Id != automationProgressId))
        {
            if (automationProgress.Parent is StackPanel previous)
                FinishInteraction(previous);
            automationProgress = null;
            automationProgressId = null;
        }
        if (!eligible || job == null || automationOpen) return;

        if (automationProgress == null)
        {
            if (!ActivityPresentation.CanShowProgress(IsVisible, IsActive, WindowState == WindowState.Minimized) ||
                InteractionOpen || !CanUseAutomation() || !Automation.Program.DesktopReady()) return;
            automationProgressId = job.Id;
            automationProgress = Ui.Text("");
            var dismiss = Ui.Button("Скрыть ход выполнения");
            var panel = new StackPanel
            {
                Spacing = 12,
                Children = { automationProgress, new ProgressBar { Height = 5, IsIndeterminate = true }, dismiss }
            };
            dismiss.Click += (_, _) => FinishInteraction(panel);
            _ = ShowInteractionAsync("Автоматизация FlaUI", panel, dismiss, lifetime.Token, dismissOnDeactivate: false);
        }
        // Window captions, paths and raw worker details stay behind the local PIN.
        var product=job.Kind switch{
            CommandId.UpdateNvidiaDriver=>"Драйвер NVIDIA",CommandId.UpdateNvidiaApp=>"NVIDIA App",
            CommandId.UpdateGhub=>"Logitech G HUB",CommandId.UpdateSteam=>"Steam",
            _=>LauncherWorkflow.FromKind(job.Kind)?.Name??"Приложение"
        };
        var summary=job.CancelRequested?"Ожидаем подтверждения остановки от службы.":
            job.Kind==CommandId.UpdateGhub&&string.IsNullOrWhiteSpace(job.Progress)?"Проверяем установленную версию G HUB.":
            string.IsNullOrWhiteSpace(job.Progress)?"Подготовка установщика. Проверьте запрос Windows.":
            Unlocked?job.Progress:PublicAutomationProgress(job.Progress);
        automationProgress.Text=product+" · "+summary;
    }

    string? hubLaunchId;
    HubClientOffer? hubRequested;
    AppReceipt? hubReceipt;
    // ShowAutomationProgress runs before LaunchRequestedAutomation. The top sheet
    // of this exact job may stay visible, but never dismiss another interaction.
    bool CanPrepareHub(string id)=>!exiting&&serviceJob is {Kind:CommandId.UpdateGhub,State:"delivered",CancelRequested:false} job&&
        job.Id==id&&CanUseAutomation()&&VendorWindow.CanOpen(InteractionOpen,id,automationProgressId,
            automationProgress?.Parent is StackPanel panel&&interactionLayer.Current(panel));
    async Task PrepareHub(string id){
        bool Allowed()=>!lifetime.IsCancellationRequested&&Dispatcher.UIThread.Invoke(()=>CanPrepareHub(id));
        try{await Task.Run(()=>LightingSetup.StartHubForUpdate(Allowed,lifetime.Token));}
        catch(Exception e) when(e is not OutOfMemoryException){Debug.WriteLine("G HUB startup: "+e.GetType().Name);}
    }
    bool HubDesktopReady(HubClientOffer offer)=>RemoteReady&&!lifetime.IsCancellationRequested&&
        !guest.HasGuestSession&&!automationOpen&&!testing&&!remoteJobPending&&!transferPending&&
        work==null&&replay is not {IsCompleted:false}&&workerRequested==null&&appRequested==null&&
        lastHeartbeatSuccess is {} last&&DateTimeOffset.UtcNow-last<AgentDefaults.Timing.ActiveHeartbeat&&
        hubRequested==offer&&offer.Matches(serviceJob)&&CanPrepareHub(offer.Id);

    void LaunchHubClient(PollResponse data,HubClientOffer offer){
        if(offer.Id==hubLaunchId||!offer.Matches(data.ServiceJob))return;
        hubLaunchId=offer.Id;
        if(data.Recording!=null||data.CancelJobId==offer.Id||appTask is {IsCompleted:false}||!HubDesktopReady(offer)){
            hubReceipt=new(offer.Id,"hub-busy");
            return;
        }
        if(!GHubSettings.UpdateDesktop()){
            hubReceipt=new(offer.Id,"hub-session");
            return;
        }
        var stop=lifetime.Token;
        void Check(){
            if(!ReadPermission(()=>HubDesktopReady(offer),stop)||!GHubSettings.UpdateDesktop())
                throw new OperationCanceledException();
        }
        // Do not expose a general Worker or accept a filename from the pipe.
        appTask=Task.Run(async()=>{
            string code="hub-busy";
            try{
                Check();
                await ClientPreparation.Before(offer.Id,"ghub",()=>{Check();return true;},stop);
                Check();
                code=await GHubSettings.StartUpdateAsync(offer.Sha256,stop,Check,_=>{},desktop:true,phase:step=>
                    Dispatcher.UIThread.Post(()=>{
                        if(exiting||hubRequested!=offer||hubReceipt is {} prior&&HubClientOffer.Result(prior.Code))return;
                        hubReceipt=new(offer.Id,step);
                        _=Tick();
                    }));
            }catch(OperationCanceledException){}
            catch(ClientPreparation.Failure e){code=e.Code;}
            catch(Exception e) when(e is not OutOfMemoryException){WriteLog("G HUB · "+e.GetType().Name);}
            Dispatcher.UIThread.Post(()=>{
                if(!exiting&&hubRequested==offer){
                    hubReceipt=new(offer.Id,HubClientOffer.Result(code)?code:"hub-busy");
                    _=Tick();
                }
            });
        });
    }
    void LaunchRequestedAutomation(PollResponse? data){
        if(data==null)return;
        if(appRequested is {} nativeId&&NvidiaClientLaunch.Matches(data.ServiceJob,nativeId)&&
            data.CancelJobId!=nativeId&&nativeId!=lastNvidiaOpen){
            // The service consumes its offer once, including a failed launch.
            lastNvidiaOpen=nativeId;
            if(data.Recording==null&&CanPrepareNvidia(nativeId))_=PrepareNvidia(nativeId);
        }
        if(hubRequested is {} offer)LaunchHubClient(data,offer);
        if(data.ServiceJob is {State:"delivered",Kind:CommandId.UpdateGhub,Origin:"local-service",CancelRequested:false} hub&&
            hub.Id!=hubLaunchId&&!AgentJobControl.Matches(hub,data)&&CanPrepareHub(hub.Id)){
            hubLaunchId=hub.Id;
            _=PrepareHub(hub.Id);
        }
        // The local service hint and the authenticated server job must agree.
        if(workerRequested is {} id&&id!=lastWorker&&data.ServiceJob is {State:"delivered"} job&&
            job.Id==id&&!AgentJobControl.Matches(job,data)&&Guid.TryParseExact(id,"N",out _)&&MaintenanceJobs.NeedsAutomation(job.Kind)){
            lastWorker=id;
            StartAutomatic(id,false);
        }
        if(data.Recording is {} capture&&capture.Id!=lastRecorder&&RecordingProtocol.ValidOrder(capture)&&
           capture.Command is "start" or "play"&&data.ServiceJob==null&&data.Job==null){
            lastRecorder=capture.Id;
            if(capture.Command=="play"){
                if(automationOpen||InteractionOpen||!CanReplay())recordingDeclined=capture.Id;
                else replay=Replay(capture);
            }else StartAutomatic(capture.Id,true);
        }
    }
    void StartAutomatic(string id,bool record){
        if(automationOpen||record&&InteractionOpen||!CanUseAutomation()||!Automation.Program.DesktopReady()){
            if(record)recordingDeclined=id;else workerDeclined=id;
            return;
        }
        if(record){_=InteractiveAutomation("--record-window",id);return;}
        // ShellExecute can wait for UAC. Keep heartbeat, cancellation and status responsive.
        _=Task.Run(()=>{
            try{Automation.Program.Launch(id,true);}
            catch(Exception e){
                Dispatcher.UIThread.Post(()=>{
                    if(workerRequested!=id||serviceJob?.Id!=id)return;
                    if(!Automation.Program.WaitForAdminWorker(e))workerDeclined=id;
                    else if(e is Automation.Program.WorkerStartupFailure {ExitCode:21})workerStart=new(id,21);
                    detail.Text=e switch{
                        System.ComponentModel.Win32Exception {NativeErrorCode:1223}=>"Запрос Windows на запуск FlaUI отменён.",
                        Automation.Program.WorkerStartupFailure failure=>failure.Message,
                        IOException=>"FlaUI не подтвердил запуск. Проверьте локальный сеанс и другие задания.",
                        InvalidOperationException=>"Запускайте автоматизацию из установленного Agent.",
                        _=>"Windows не удалось запустить FlaUI."
                    };
                    WriteLog(e is Automation.Program.WorkerStartupFailure failed?
                        $"FlaUI · код {failed.ExitCode} · {failed.Message}":"FlaUI · "+e.GetType().Name);
                    if(!exiting)_=Tick();
                });
            }
        });
    }
}
