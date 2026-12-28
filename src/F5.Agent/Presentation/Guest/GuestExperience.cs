using ToolIds = F5.Shared.DeviceOpsDefaults.Agent.GuestTools;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal;

// Windows foreground inspection is used only to hide the widget; no hooks or system-wide input blocking.
/// <summary>Координатор гостевого интерфейса и жизненного цикла помощника.</summary>
internal sealed partial class GuestExperience {
    readonly Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send;
    readonly GuestModel model=new();
    readonly Func<string,int,string,CancellationToken,Task> receiveModelPart;
    readonly GuestMcp mcp=new(); readonly Func<bool> canAct;
    GuestAction? pendingAction; Button? confirmAction,cancelAction;
    bool networkTools,uiAutomation,displayChanges,peripheralChanges,windowExploration; bool peripheralRunning,explorationRunning;
    TaskCompletionSource<bool>? explorationConsent;
    TaskCompletionSource<bool>? displayConsent; bool displayRunning; DateTimeOffset policyAt,pendingUntil,lastUiResultAt;GuestStationTariff? stationTariff;TextBlock? tariffNote;
    int uiTargetPid; bool audioActionRunning; string? lastUiResult;
    internal bool ActionRunning {get;private set;}
    string TariffText()=>stationTariff is {} t&&DateTimeOffset.UtcNow-policyAt<AgentDefaults.Timing.GuestPolicyLifetime?"Тариф ПК: "+GuestTariffZones.Label(t.Zone)+" · "+t.Club:"Тариф ПК: нет актуальных данных";
    // Renewal belongs to the guest session, not to the currently visible interface or job queue.
    bool PolicyFresh => !stopping && DateTimeOffset.UtcNow - policyAt < AgentDefaults.Timing.GuestPolicyLifetime;
    bool accountsEnabled;
    bool AiLeaseAvailable => enabled && desktopSessionAvailable && PolicyFresh;
    bool GuestLeaseAvailable => accountsEnabled && desktopSessionAvailable && PolicyFresh;
    internal bool GuestEntryAvailable=>GuestLeaseAvailable&&!adminMode&&canAct();
    internal Action? OpenAdministrator {get;set;}
    internal bool LanAvailable=>GuestEntryAvailable&&GuestSignedIn;
    internal Task<AiRuntime> ObserveRuntime(CancellationToken ct)=>model.Observe(enabled&&!poolEnabled,working||preparing||unloading,ct,ReportModelProgress,manualPaused);
    readonly DispatcherTimer desktopTimer=new(){Interval=AgentDefaults.Timing.GuestDesktopRefresh};
    readonly GuestTimerViewModel guestTimer = new(TimeProvider.System); bool noticeCentral;
    readonly string cache;
    GuestKnowledge knowledge=new([]);
    Window? widget,notice,activityNotice;
    PixelPoint? chatAnchor; bool chatAnimating; int animationEpoch;
    TextBlock? activityText; string activityStage="Выполняем запрос"; bool maintenanceActive;
    Button? pause,ask;
    TextBlock? status;
    ChatLog? history;TextBox? question;
    ProgressBar? progress;
    CancellationTokenSource? active,preparation;
    GuestProfile profile=GuestProfile.Game;
    AiResourceProfile? resourcePolicy;
    bool autoDownload,extraPreparing;DateTimeOffset nextExtraCheck;CancellationTokenSource? extraCancel;
    DateTimeOffset nextProfileCheck,nextMemoryCheck,nextUnloadRetry;
    Task<bool>? profileProbe;
    DateTimeOffset lastGameSeen;
    bool enabled,expanded,manualPaused,working,preparing,attempted,unloading,stopping,adminMode;
    DateTimeOffset checkedKnowledge;
    public GuestExperience(Func<HttpMethod,string,object?,string?,Task<HttpResponseMessage>> send,string folder,Func<bool> canAct,Func<string,int,string,CancellationToken,Task> receiveModelPart){
        this.receiveModelPart=receiveModelPart;
        this.canAct=canAct;
        this.send=(method,path,body)=>send(method,path,body,LocalTransport.RequiresGuestSession(path)?guestAccount?.Token:null);cache=Path.Combine(folder,AgentDefaults.Files.Knowledge);desktopTimer.Tick+=(_,_)=>DesktopTick();
        try{if(File.Exists(cache))knowledge=JsonSerializer.Deserialize<GuestKnowledge>(File.ReadAllText(cache),new JsonSerializerOptions(JsonSerializerDefaults.Web))??new([]);}catch{}
    }
    static IBrush Bg=>NeonUi.Surface;
    static IBrush Violet=>NeonUi.Violet;
    static IBrush Accent=>Brush.Parse("#FF654F");
    static TextBlock Text(string text,double size=14)=>new(){Text=text,FontSize=size,Foreground=Brush.Parse("#F4F1FF"),TextWrapping=TextWrapping.Wrap};
    static Button Btn(string label,Action click){var b=Ui.Button(label);b.Click+=(_,_)=>click();return b;}
    static Window WindowBase(double w,double h,bool topmost=false)=>new(){Width=w,Height=h,CanResize=false,ShowInTaskbar=false,ShowActivated=false,Topmost=topmost,SystemDecorations=SystemDecorations.None,Background=Brushes.Transparent,TransparencyLevelHint=[WindowTransparencyLevel.Transparent]};
    static Border Card(Control child,double radius=14)=>new(){Background=Bg,BorderBrush=NeonUi.Line,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(radius),Padding=new Thickness(13),Child=child};
    static void Place(Window w,bool top=false,bool center=false){
        var screen=w.Screens.Primary;if(screen==null)return;var area=screen.WorkingArea;var scale=screen.Scaling;
        var width=(int)Math.Ceiling(w.Width*scale);var height=(int)Math.Ceiling(w.Height*scale);
        w.Position=new PixelPoint(center?area.X+(area.Width-width)/2:area.Right-width-16,center?area.Y+(area.Height-height)/2:top?area.Y+16:area.Bottom-height-16);
    }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,StringBuilder name,int max);
    static bool DesktopForeground(){if(!OperatingSystem.IsWindows())return false;var h=GetForegroundWindow();if(h==IntPtr.Zero)return false;var b=new StringBuilder(128);GetClassName(h,b,b.Capacity);return b.ToString() is "Progman" or "WorkerW";}
    public async Task Apply(GuestState? state,bool policyOnly=false,DateTimeOffset? observedAt=null){
        if(stopping||state==null)return;
        if(policyOnly&&(!desktopSessionAvailable||observedAt is not {} at||!GuestWarmupPolicy.CanRenew(policyAt,at,DateTimeOffset.UtcNow)))return;
        if(!policyOnly)ReceiveNotices(state.Notices??[]);
        desktopWidget=state.DesktopWidget;
        if(!desktopWidget)HideDesktopChat();
        var nextPolicy=AiResourceProfiles.Valid(state.AiProfile)?state.AiProfile:null;
        if(resourcePolicy!=nextPolicy||autoDownload!=state.AiAutoDownload){extraCancel?.Cancel();nextExtraCheck=DateTimeOffset.MinValue;}
        resourcePolicy=nextPolicy;autoDownload=state.Enabled&&state.AiAutoDownload;
        var keyboardEnabled=peripheralChanges;
        policyAt=policyOnly?observedAt!.Value:DateTimeOffset.UtcNow;ApplyPool(state);stationTariff=state.Tariff;if(tariffNote!=null)tariffNote.Text=TariffText();networkTools=(state.Enabled||state.AccountsEnabled==true)&&state.NetworkTools;uiAutomation=state.Enabled&&state.UiAutomation;displayChanges=uiAutomation&&state.DisplayChanges;peripheralChanges=uiAutomation&&state.PeripheralChanges;windowExploration=uiAutomation&&state.WindowExploration;
        gameHub?.RefreshPermissions(uiAutomation,displayChanges,peripheralChanges);
        if(!windowExploration&&explorationRunning){explorationConsent?.TrySetResult(false);active?.Cancel();}
        if(keyboardEnabled&&!peripheralChanges)_=mcp.ReleaseKeyboard();
        if(!peripheralChanges&&peripheralRunning)active?.Cancel();
        if(!displayChanges&&displayRunning){displayConsent?.TrySetResult(false);active?.Cancel();}
        if(!uiAutomation&&(uiTargetPid!=0||audioActionRunning))active?.Cancel();
        if(pendingAction is {} a&&(GuestMcp.Network(a.Name)&&!networkTools||GuestPlanner.IsPlanned(a.Name)&&!uiAutomation||a.Name==GuestPlanner.DisplayPreview&&!displayChanges||(GuestPlanner.IsPeripheral(a.Name)||a.Name==ToolIds.KeyboardRgb)&&!peripheralChanges||(AssistantNavigation.IsWorker(a.Name)||a.Name==GuestWindowExplorer.ActionName||GuestScenarioClient.IsPlayback(a.Name))&&!windowExploration))ClearAction();
        accountsEnabled=state.AccountsEnabled??state.Enabled;
        if(!state.Enabled){CloseAdminChat();active?.Cancel();ClearAction();lastUiResult=null;lastUiResultAt=default;}
        if(!accountsEnabled){if(!AdminChatOpen)CloseGuestPages();guestTimer.Stop();CloseLanSurfaces();if(guestAccount!=null)_=LeaveGuestAccount();}
        if(enabled!=state.Enabled){enabled=state.Enabled;SyncActivityNotice();if(enabled){manualPaused=false;attempted=false;preparationFailures=0;retryPreparation=default;nextProfileCheck=DateTimeOffset.MinValue;desktopTimer.Start();DesktopTick();}else{preparation?.Cancel();extraCancel?.Cancel();widget?.Hide();expanded=false;manualPaused=true;await Suspend();}}
        if(enabled||accountsEnabled)desktopTimer.Start();else desktopTimer.Stop();
        if(history!=null)UpdateButtons();
        GuestPolicyApplied?.Invoke();
        if(!policyOnly)await PollBrowserRequest();
    }
    void DesktopTick(){
        if((!enabled&&!accountsEnabled)||stopping||!desktopSessionAvailable)return;
        if(DateTimeOffset.UtcNow-policyAt>=AgentDefaults.Timing.GuestPolicyLifetime){
            preparation?.Cancel();extraCancel?.Cancel();active?.Cancel();
            CloseAdminChat();
            if(guestAccount!=null||GuestHost.IsVisible||widget?.IsVisible==true)RevokeGuestAccess();
            else if(model.MayBeLoaded&&!unloading&&DateTimeOffset.UtcNow>=nextUnloadRetry){nextUnloadRetry=DateTimeOffset.UtcNow.AddSeconds(5);_ = Suspend();}
            return;
        }
        SyncActivityNotice();
        CheckGuestAccount();
        if(working||preparing)updateChatState?.Invoke(confirmAction?.IsVisible==true);
        if(gameHub!=null){HideDesktopChat();if(!LanAvailable)CloseGameHub();return;}
        if(AdminChatOpen&&!AdminChatActive){CloseAdminChat();return;}
        if(adminMode&&!AdminChatOpen)return;
        if(!adminMode&&accountsEnabled)CheckLanInvitations();
        if(!enabled){HideDesktopChat();return;}
        if(!GuestSignedIn&&expanded&&!embeddedAssistant){animationEpoch++;chatAnimating=false;Render(false);PlaceChat();}
        // Keep this chat (including a floating chat) alive during the explicit foreground handoff.
        // The worker still verifies the actual process before reading or clicking.
        if(waitingForApp||webSession!=null){
            if(!NavigationAvailable||webSession is {BrowserPid:>0} browsing&&!BrowserAllowed(browsing))active?.Cancel();
            return;
        }
        if(uiTargetPid!=0){if(!UiHandoffAllowed(uiTargetPid))active?.Cancel();return;}
        if(pendingAction!=null&&DateTimeOffset.UtcNow>=pendingUntil)ClearAction();
        var desktop=DesktopForeground();
        bool showWidget=desktopWidget&&!embeddedAssistant&&GuestEntryAvailable&&(desktop||widget?.IsActive==true);
        if(!showWidget)HideDesktopChat();
        var now=DateTimeOffset.UtcNow;
        if(extraPreparing&&(!autoDownload||!canAct()||expanded||now-policyAt>AgentDefaults.Timing.GuestPolicyLifetime))extraCancel?.Cancel();
        if(profileProbe is {IsCompleted:true} probe){
            bool game=!probe.IsCompletedSuccessfully||probe.Result;
            profileProbe=null;
            if(game){lastGameSeen=now;extraCancel?.Cancel();}
            // Switch model budgets between requests. A game starting must not revoke a
            // pending confirmation or cancel an action already approved by the guest.
            var next=GuestProfile.Select(game||now-lastGameSeen<TimeSpan.FromSeconds(10),resourcePolicy);
            if(next!=profile&&!working&&(!preparing||next.Gaming)&&!unloading&&pendingAction==null){
                profile=next;
                if(question!=null){question.MaxLength=profile.QuestionChars;if(question.Text?.Length>profile.QuestionChars)question.Text=question.Text[..profile.QuestionChars];}
                Set("Режим "+profile.Name+" · модель будет загружена по запросу");
                if(model.MayBeLoaded)_ = Suspend();
            }
        }
        if(profileProbe==null&&now>=nextProfileCheck){nextProfileCheck=now.AddSeconds(3);profileProbe=Task.Run(GuestResources.GameRunning);}
        if(now>=nextMemoryCheck){nextMemoryCheck=now.AddSeconds(2);if((!poolEnabled&&working||model.MayBeLoaded)&&profile.MustStop(GuestResources.FreeRamMiB())){manualPaused=true;Set("Мало RAM · модель выгружается");_ = Suspend();}}
        // Preparing a local runtime requires neither an open chat nor an empty
        // foreground window. Keep RAM-intensive inference tied to the visible assistant.
        if(preparation!=null&&!CanStageLocalModel())preparation.Cancel();
        if(!attempted&&!preparing&&!working&&pendingAction==null&&now>=retryPreparation&&CanStageLocalModel())_ = Prepare();
        var onDesktop=desktop||showWidget||embeddedAssistant&&IsAssistantVisible;
        if(!onDesktop){
            ClearAction();
            if(model.MayBeLoaded&&!unloading&&now>=nextUnloadRetry){nextUnloadRetry=now.AddSeconds(5);_ = Suspend();}
            return;
        }
        if(showWidget){
            if(widget==null){
                widget=WindowBase(64,64);
                widget.Title="F5 · ИИ-помощник";
                widget.Closing+=(_,e)=>{
                    if(stopping||e.CloseReason is Avalonia.Controls.WindowCloseReason.OSShutdown or Avalonia.Controls.WindowCloseReason.ApplicationShutdown)return;
                    e.Cancel=true;HideDesktopChat();
                };
            }
            if(!widget.IsVisible){Render(false);widget.Show();PlaceChat();}
            if(desktop&&widget.WindowState==WindowState.Minimized){widget.WindowState=WindowState.Normal;PlaceChat();}
        }
        if(!poolEnabled&&GuestSignedIn&&autoDownload&&model.Prepared&&!model.MayBeLoaded&&!profile.Gaming&&resourcePolicy?.Key is ("balanced" or "enhanced")&&!expanded&&!working&&!preparing&&!unloading&&canAct()&&now-policyAt<AgentDefaults.Timing.GuestPolicyLifetime&&now>=nextExtraCheck){nextExtraCheck=now.AddHours(6);_ = PrepareExtra();}
    }
    GuestFloating.Layout? ChatLayout(){
        if(widget==null)return null;
        if(chatAnchor==null){Place(widget);chatAnchor=widget.Position;}
        var screen=GuestFloating.ScreenAt(widget,chatAnchor.Value);if(screen==null)return null;
        int Pixels(double dip)=>(int)Math.Ceiling(dip*screen.Scaling);
        var layout=GuestFloating.Chat(screen.WorkingArea,chatAnchor.Value,Pixels(64),Pixels(380),Pixels(510));chatAnchor=layout.Button;return layout;
    }
    void PlaceChat(){
        if(widget==null||ChatLayout() is not {} layout)return;
        var scale=GuestFloating.ScreenAt(widget,layout.Button)?.Scaling??1;
        widget.Width=expanded?layout.Width/scale:64;widget.Height=expanded?layout.Height/scale:64;widget.Position=expanded?layout.Open:layout.Button;
    }
    async Task AnimateChat(bool open){
        if(!desktopWidget||embeddedAssistant||!GuestEntryAvailable)return;
        if(open&&!GuestSignedIn){OpenAssistant();return;}
        var w=widget;if(w==null||chatAnimating||!w.IsVisible||open==expanded)return;
        if(ChatLayout() is not {} target){Render(open);return;}
        int epoch=++animationEpoch;chatAnimating=true;
        var scale=GuestFloating.ScreenAt(w,target.Button)?.Scaling??1;
        var from=w.Position;double width=w.Width,height=w.Height;
        var to=open?target.Open:target.Button;double targetWidth=open?target.Width/scale:64,targetHeight=open?target.Height/scale:64;
        // Do not resize to the final size and back before the first animation frame.
        if(open)SetChatContent(true);
        else{ClearAction();_ = Suspend();}
        var content=w.Content as Control;
        if(content!=null){content.ClipToBounds=true;content.IsHitTestVisible=false;content.Opacity=open?0:1;}
        if(open)w.Activate();
        try{
            // The first chat layout may take longer than the animation on a cold launch.
            var watch=open?await Dispatcher.UIThread.InvokeAsync(Stopwatch.StartNew,DispatcherPriority.Background):Stopwatch.StartNew();
            while(epoch==animationEpoch&&w.IsVisible&&!stopping){
                double t=Math.Min(1,watch.Elapsed.TotalMilliseconds/230),e=1-Math.Pow(1-t,3);
                w.Width=GuestFloating.FrameDip(width,targetWidth,e,scale);
                w.Height=GuestFloating.FrameDip(height,targetHeight,e,scale);
                w.Position=new PixelPoint((int)Math.Round(from.X+(to.X-from.X)*e),(int)Math.Round(from.Y+(to.Y-from.Y)*e));
                if(content!=null)content.Opacity=open?Math.Clamp((t-.15)/.85,0,1):1-t;
                if(t>=1)break;await Task.Delay(16);
            }
            if(epoch==animationEpoch&&w.IsVisible&&!stopping){if(!open)SetChatContent(false);PlaceChat();}
        }finally{if(content!=null){content.Opacity=1;content.IsHitTestVisible=true;}if(epoch==animationEpoch)chatAnimating=false;}
    }
    void SetChatContent(bool open){
        if(widget==null)return;
        if(!open){if(expanded&&!embeddedAssistant)StowChat();ClearAction();}
        expanded=open;
        widget.Content=open?WithChatOverlay(Card(CreateChat(null))):ChatBubble();
    }
    void Render(bool open){
        if(widget==null)return;
        SetChatContent(open);
        widget.Width=open?380:64;widget.Height=open?510:64;
        PlaceChat();
    }
    static void Open(string url){try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}catch{}}
    Action<bool>? updateChatState;
    const string PauseHint="Выключите помощника, чтобы освободить память для игры. Его можно включить снова.";
    string InitialChatStatus()=>!enabled?"Помощник отключён в клубе":unloading?"Выключаем помощника…":
        manualPaused?"Помощник выключен. Его можно включить снова.":preparing?"Готовим помощника…":
        poolEnabled&&!AdminChatOpen?"На вопросы отвечает компьютер клуба":stageProblem??
        (model.Prepared&&!model.MayBeLoaded?"Файлы готовы. Первый ответ может занять больше времени.":"Можно задать вопрос");
    void Set(string value){
        ObserveStage(value);
        updateChatState?.Invoke(confirmAction?.IsVisible==true);
        if(value.Contains("Подбираем действие"))activityStage="Анализируем запрос";
        else if(value.Contains("Выгружаем"))activityStage="Освобождаем ресурсы";
        else if(value.Contains("Подготов"))activityStage="Подготавливаем помощника";
        SyncActivityNotice();
        if(status==null)return;
        status.Foreground=Violet;
        status.Text=value switch {
            "Модель готова к первому запросу"=>"Файлы готовы. Первый ответ может занять больше времени.",
            var s when s.Contains("Выгрузка не подтверждена")=>"Не удалось проверить, освободилась ли память. Позовите администратора.",
            var s when s.Contains("Пауза")&&manualPaused=>"Помощник выключен. Его можно включить снова.",
            var s when s.StartsWith("Не удалось")||s.StartsWith("Нет разрешения")||s.StartsWith("Недостаточно")||s.StartsWith("Пакет установки")=>"Не удалось подготовить помощника. Позовите администратора.",
            var s when s.Contains("не подтверждена")||s.Contains("недоступна")||s.Contains("не завершена")=>"Помощник временно недоступен. Пожалуйста, обратитесь к администратору.",
            var s when s.Contains("Мало RAM")=>"Помощник приостановлен для комфортной игры.",
            var s when s.Contains("Пауза")||s.Contains("приостановлена")=>"Помощник на паузе",
            var s when s.Contains("Выгружаем")=>"Приостанавливаем помощника…",
            var s when s.Contains("Готов")||s.Contains("на диске")||s.Contains("Режим")=>"Готов к Вашим вопросам",
            _=>"Подготавливаем помощника…"
        };
        if(status.Text.StartsWith("Не удалось")||status.Text.Contains("недоступен"))status.Foreground=Brush.Parse("#FFBC91");
    }
    void UpdateButtons(){
        SyncActivityNotice();
        bool decision=pendingAction!=null||displayConsent!=null||explorationConsent!=null;
        if(confirmAction!=null){
            confirmAction.IsVisible=decision;
            confirmAction.Content=displayConsent!=null?"Сохранить":explorationConsent!=null?"Разрешить нажатие":"Подтвердить";
        }
        if(cancelAction!=null){
            cancelAction.IsVisible=decision;
            cancelAction.Content=displayConsent!=null?"Вернуть":"Отмена";
        }
        if(pause!=null){
            pause.Content=unloading?"Выключаем…":manualPaused?"Включить помощника":"Выключить помощника";
            pause.IsEnabled=ChatAvailable&&expanded&&!unloading&&!(manualPaused&&(working||preparing));
        }
        if(ask!=null)ask.IsEnabled=ChatAvailable&&expanded&&(!AdminChatOpen&&GuestTimer.Parse(question?.Text)!=null||
            !manualPaused&&!working&&!preparing&&!unloading&&pendingAction==null);
        if(!working&&!preparing&&stageCaption!=null){stageCaption=null;stageClock.Reset();}
        updateChatState?.Invoke(decision);
    }
    public async Task Stop(){stopping=true;noticeAcks.Stop();hostLoop?.Cancel();_=LeaveGuestAccount();CloseLanSurfaces();animationEpoch++;chatAnimating=false;SyncActivityNotice();desktopTimer.Stop();noticeInbox.Clear();guestTimer.Stop();preparation?.Cancel();extraCancel?.Cancel();widget?.Close();displayNotice?.Close();await Suspend();}
}
