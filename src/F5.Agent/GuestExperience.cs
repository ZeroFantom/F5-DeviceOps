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
    string TariffText()=>stationTariff is {} t&&DateTimeOffset.UtcNow-policyAt<TimeSpan.FromSeconds(30)?"Тариф ПК: "+GuestTariffZones.Label(t.Zone)+" · "+t.Club:"Тариф ПК: нет актуальных данных";
    // Renewal belongs to the guest session, not to the currently visible interface or job queue.
    bool GuestLeaseAvailable=>enabled&&!stopping&&desktopSessionAvailable&&DateTimeOffset.UtcNow-policyAt<TimeSpan.FromSeconds(30);
    internal bool GuestEntryAvailable=>GuestLeaseAvailable&&!adminMode&&canAct();
    internal Action? OpenAdministrator {get;set;}
    internal bool LanAvailable=>GuestEntryAvailable&&GuestSignedIn;
    internal Task<AiRuntime> ObserveRuntime(CancellationToken ct)=>model.Observe(enabled,working||preparing||unloading,ct);
    readonly DispatcherTimer desktopTimer=new(){Interval=TimeSpan.FromMilliseconds(400)};
    readonly DispatcherTimer toastWatcher=new(){Interval=TimeSpan.FromMilliseconds(200)};
    readonly GuestTimer guestTimer=new(); bool noticeCentral;
    readonly HashSet<string> shown=new();
    readonly string cache;
    GuestKnowledge knowledge=new([]);
    Window? widget,notice,activityNotice;
    PixelPoint? chatAnchor,toastAnchor; bool chatAnimating; int animationEpoch;
    TextBlock? activityText; string activityStage="Выполняем запрос"; bool maintenanceActive;
    Button? pause,ask;
    TextBlock? status;
    TextBox? history,question;
    ProgressBar? progress;
    CancellationTokenSource? active,preparation;
    GuestProfile profile=GuestProfile.Game;
    AiResourceProfile? resourcePolicy;
    bool autoDownload,extraPreparing;DateTimeOffset nextExtraCheck;CancellationTokenSource? extraCancel;
    DateTimeOffset nextProfileCheck,nextMemoryCheck,nextUnloadRetry;
    Task<bool>? profileProbe;
    DateTimeOffset lastGameSeen=DateTimeOffset.UtcNow;
    bool enabled,expanded,manualPaused,working,preparing,attempted,unloading,stopping,adminMode;
    DateTimeOffset checkedKnowledge;
    public GuestExperience(Func<HttpMethod,string,object?,string?,Task<HttpResponseMessage>> send,string folder,Func<bool> canAct,Func<string,int,string,CancellationToken,Task> receiveModelPart){
        this.receiveModelPart=receiveModelPart;
        this.canAct=canAct;
        this.send=(method,path,body)=>send(method,path,body,LocalTransport.RequiresGuestSession(path)?guestAccount?.Token:null);cache=Path.Combine(folder,"guest-knowledge.json");desktopTimer.Tick+=(_,_)=>DesktopTick();
        toastWatcher.Tick+=(_,_)=>{if(notice==null||noticeCentral){toastWatcher.Stop();return;}if(!DesktopForeground())notice.Close();};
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
    public async Task Apply(GuestState? state){
        if(stopping||state==null)return;
        var nextPolicy=AiResourceProfiles.Valid(state.AiProfile)?state.AiProfile:null;
        if(resourcePolicy!=nextPolicy||autoDownload!=state.AiAutoDownload){extraCancel?.Cancel();nextExtraCheck=DateTimeOffset.MinValue;}
        resourcePolicy=nextPolicy;autoDownload=state.Enabled&&state.AiAutoDownload;
        policyAt=DateTimeOffset.UtcNow;ApplyPool(state);stationTariff=state.Tariff;if(tariffNote!=null)tariffNote.Text=TariffText();networkTools=state.Enabled&&state.NetworkTools;uiAutomation=state.Enabled&&state.UiAutomation;displayChanges=uiAutomation&&state.DisplayChanges;peripheralChanges=uiAutomation&&state.PeripheralChanges;windowExploration=uiAutomation&&state.WindowExploration;
        if(!windowExploration&&explorationRunning){explorationConsent?.TrySetResult(false);active?.Cancel();}
        if(!peripheralChanges&&peripheralRunning)active?.Cancel();
        if(!displayChanges&&displayRunning){displayConsent?.TrySetResult(false);active?.Cancel();}
        if(!uiAutomation&&(uiTargetPid!=0||audioActionRunning))active?.Cancel();
        if(pendingAction is {} a&&(GuestMcp.Network(a.Name)&&!networkTools||GuestPlanner.IsPlanned(a.Name)&&!uiAutomation||a.Name==GuestPlanner.DisplayPreview&&!displayChanges||GuestPlanner.IsPeripheral(a.Name)&&!peripheralChanges||(a.Name==GuestWindowExplorer.ActionName||GuestScenarioClient.IsPlayback(a.Name))&&!windowExploration))ClearAction();
        if(!state.Enabled){gameHub?.Close();lastUiResult=null;lastUiResultAt=default;guestTimer.Stop();CloseLanSurfaces();accountWindow?.Close();if(guestAccount!=null)_=LeaveGuestAccount();}
        if(enabled!=state.Enabled){enabled=state.Enabled;SyncActivityNotice();if(enabled){attempted=false;nextProfileCheck=DateTimeOffset.MinValue;desktopTimer.Start();DesktopTick();}else{desktopTimer.Stop();preparation?.Cancel();extraCancel?.Cancel();widget?.Hide();expanded=false;manualPaused=true;await Suspend();}}
        await PollBrowserRequest();
        foreach(var n in (state.Notices??[]).OrderByDescending(n=>n.Kind=="center")){if(n.Expires<=DateTimeOffset.UtcNow)continue;if(!shown.Contains(n.Id)){
            if(n.Kind is not ("center" or "toast"))continue;
            if(n.Kind=="center"&&notice!=null&&!noticeCentral)notice.Close();
            if(!NoticeAllowed(n.Kind,DesktopForeground()))continue;
            if(notice!=null&&n.Kind=="toast"&&!noticeCentral)notice.Close();
            if(notice!=null)continue;
            ShowNotice(n);shown.Add(n.Id);if(shown.Count>500)shown.Clear();}
            try{using var r=await send(HttpMethod.Post,"guest-notice/ack",new GuestNoticeAck(n.Id));}catch{}
        }
    }
    internal static bool NoticeAllowed(string kind,bool desktop)=>kind=="center"||kind=="toast"&&desktop;
    void DesktopTick(){
        if(!enabled||stopping||!desktopSessionAvailable)return;
        if(DateTimeOffset.UtcNow-policyAt>=TimeSpan.FromSeconds(30)){
            preparation?.Cancel();extraCancel?.Cancel();active?.Cancel();
            if(guestAccount!=null||accountWindow!=null||widget?.IsVisible==true)RevokeGuestAccess();
            else if(model.MayBeLoaded&&!unloading&&DateTimeOffset.UtcNow>=nextUnloadRetry){nextUnloadRetry=DateTimeOffset.UtcNow.AddSeconds(5);_ = Suspend();}
            return;
        }
        SyncActivityNotice();
        CheckGuestAccount();
        if(gameHub is {IsVisible:true}){if(!LanAvailable)gameHub.Close();return;}
        if(adminMode)return;
        CheckLanInvitations();
        if(!GuestSignedIn&&expanded){animationEpoch++;chatAnimating=false;Render(false);PlaceChat();}
        if(uiTargetPid!=0){if(!UiHandoffAllowed(uiTargetPid))active?.Cancel();return;}
        if(pendingAction!=null&&DateTimeOffset.UtcNow>=pendingUntil)ClearAction();
        var onDesktop=DesktopForeground()||widget?.IsActive==true;
        if(!onDesktop){extraCancel?.Cancel();ClearAction();preparation?.Cancel();if(widget?.IsVisible==true){animationEpoch++;chatAnimating=false;widget.Hide();expanded=false;_ = Suspend();}else if(model.MayBeLoaded&&!unloading&&DateTimeOffset.UtcNow>=nextUnloadRetry){nextUnloadRetry=DateTimeOffset.UtcNow.AddSeconds(5);_ = Suspend();}return;}
        var now=DateTimeOffset.UtcNow;
        if(extraPreparing&&(!autoDownload||!canAct()||expanded||!IdleForDownload()||now-policyAt>TimeSpan.FromSeconds(30)))extraCancel?.Cancel();
        if(profileProbe is {IsCompletedSuccessfully:true}){
            bool game=profileProbe.Result;profileProbe=null;if(game){lastGameSeen=now;extraCancel?.Cancel();}
            // Keep the cheaper profile for 10 seconds after the last known game exits.
            var next=GuestProfile.Select(game||now-lastGameSeen<TimeSpan.FromSeconds(10),resourcePolicy);
            if(!next.Gaming&&(working||preparing||unloading))next=profile;
            if(next!=profile){profile=next;if(question!=null){question.MaxLength=profile.QuestionChars;if(question.Text?.Length>profile.QuestionChars)question.Text=question.Text[..profile.QuestionChars];}preparation?.Cancel();Set("Режим "+profile.Name+" · модель будет загружена по запросу");if(!poolEnabled&&working||model.MayBeLoaded)_ = Suspend();}
        }else if(profileProbe is {IsCompleted:true}){profileProbe=null;lastGameSeen=now;profile=GuestProfile.Game;if(!poolEnabled&&working||model.MayBeLoaded)_ = Suspend();}
        if(profileProbe==null&&now>=nextProfileCheck){nextProfileCheck=now.AddSeconds(3);profileProbe=Task.Run(GuestResources.GameRunning);}
        if(now>=nextMemoryCheck){nextMemoryCheck=now.AddSeconds(2);if((!poolEnabled&&working||model.MayBeLoaded)&&profile.MustStop(GuestResources.FreeRamMiB())){manualPaused=true;Set("Мало RAM · модель выгружается");_ = Suspend();}}
        if(widget==null)widget=WindowBase(64,64);
        if(!widget.IsVisible){Render(false);widget.Show();PlaceChat();}
        if(!poolEnabled&&LanAvailable&&!profile.Gaming&&!attempted&&!preparing){attempted=true;_ = Prepare();}
        if(!poolEnabled&&GuestSignedIn&&autoDownload&&model.Prepared&&!model.MayBeLoaded&&!profile.Gaming&&resourcePolicy?.Key is ("balanced" or "enhanced")&&!expanded&&!working&&!preparing&&!unloading&&canAct()&&now-policyAt<TimeSpan.FromSeconds(30)&&now-lastGameSeen>=TimeSpan.FromMinutes(5)&&IdleForDownload()&&now>=nextExtraCheck){nextExtraCheck=now.AddHours(6);_ = PrepareExtra();}
    }
    [StructLayout(LayoutKind.Sequential)] struct LastInput {public uint Size,Tick;}
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] static extern bool GetLastInputInfo(ref LastInput data);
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
        if(open&&!GuestSignedIn){OpenGuestAccount();return;}
        var w=widget;if(w==null||chatAnimating||!w.IsVisible||open==expanded)return;
        if(ChatLayout() is not {} target){Render(open);return;}
        int epoch=++animationEpoch;chatAnimating=true;
        var scale=GuestFloating.ScreenAt(w,target.Button)?.Scaling??1;
        var from=w.Position;double width=w.Width,height=w.Height;
        var to=open?target.Open:target.Button;double targetWidth=open?target.Width/scale:64,targetHeight=open?target.Height/scale:64;
        if(open){Render(true);w.Activate();}
        else{ClearAction();_ = Suspend();}
        // Resize the native window from its button anchor; fade content while it grows.
        w.Width=width;w.Height=height;w.Position=from;
        var content=w.Content as Control;if(content!=null){content.ClipToBounds=true;content.IsHitTestVisible=false;}
        var watch=Stopwatch.StartNew();
        try{
            while(epoch==animationEpoch&&w.IsVisible&&!stopping){
                double t=Math.Min(1,watch.Elapsed.TotalMilliseconds/230),e=1-Math.Pow(1-t,3);
                w.Width=width+(targetWidth-width)*e;w.Height=height+(targetHeight-height)*e;
                w.Position=new PixelPoint((int)Math.Round(from.X+(to.X-from.X)*e),(int)Math.Round(from.Y+(to.Y-from.Y)*e));
                if(content!=null)content.Opacity=open?Math.Clamp((t-.15)/.85,0,1):1-t;
                if(t>=1)break;await Task.Delay(16);
            }
            if(epoch==animationEpoch&&w.IsVisible&&!stopping){if(!open)Render(false);PlaceChat();}
        }finally{if(content!=null){content.Opacity=1;content.IsHitTestVisible=true;}if(epoch==animationEpoch)chatAnimating=false;}
    }
    void Render(bool open){
        if(widget==null)return;if(!open)ClearAction();expanded=open;widget.Width=open?380:64;widget.Height=open?510:64;
        if(!open){
            var bubble=new Border{Width=64,Height=64,CornerRadius=new CornerRadius(32),Background=Violet,Focusable=true,Child=new TextBlock{Text="F5",Foreground=Bg,FontSize=22,FontWeight=FontWeight.Bold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
            ToolTip.SetTip(bubble,"Нажмите, чтобы открыть чат; перетащите, чтобы переместить");
            GuestFloating.Drag(widget,bubble,p=>chatAnchor=p,click:()=>_ = AnimateChat(true),permitted:()=>!chatAnimating);
            bubble.KeyDown+=(_,e)=>{if(e.Key is Key.Enter or Key.Space){e.Handled=true;_ = AnimateChat(true);}};
            widget.Content=bubble;PlaceChat();return;
        }
        var body=new Grid{RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto,Auto,Auto")};
        var head=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto")};
        var dragHeader=new Border{Background=Brushes.Transparent,Child=Text("F5  /  Assistant",19),Padding=new Thickness(0,4)};
        head.Children.Add(dragHeader);
        GuestFloating.Drag(widget,dragHeader,p=>{
            if(ChatLayout() is not {} old)return;
            var scale=GuestFloating.ScreenAt(widget,p)?.Scaling??1;int button=(int)Math.Ceiling(64*scale);
            chatAnchor=new PixelPoint(p.X+(old.Right?0:(int)Math.Ceiling(widget.Width*scale)-button),p.Y+(old.Down?0:(int)Math.Ceiling(widget.Height*scale)-button));
        },permitted:()=>!chatAnimating&&!working);
        var collapse=Btn("−",()=>_ = AnimateChat(false));Grid.SetColumn(collapse,1);head.Children.Add(collapse);body.Children.Add(head);
        status=Text(manualPaused?"Помощник на паузе":"Готов к Вашим вопросам",12);status.Foreground=Violet;Grid.SetRow(status,1);body.Children.Add(status);
        history=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,Text=GuestPrompt.Greeting+" Не присылайте личные данные."+(lastUiResult!=null&&DateTimeOffset.UtcNow-lastUiResultAt<TimeSpan.FromMinutes(1)?"\n\nПоследнее действие: "+lastUiResult:""),Margin=new Thickness(0,8),VerticalAlignment=VerticalAlignment.Stretch};Grid.SetRow(history,2);body.Children.Add(history);
        question=new TextBox{Watermark="Напишите вопрос…",MaxLength=profile.QuestionChars,AcceptsReturn=false};question.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;_ = Ask();}};question.TextChanged+=(_,_)=>UpdateButtons();Grid.SetRow(question,3);body.Children.Add(question);
        var actions=new WrapPanel{Orientation=Orientation.Horizontal};pause=Btn(manualPaused?"Включить чат":"Пауза",()=>_ = Toggle());ask=Btn(poolEnabled?"Отправить в пул клуба":"Отправить",()=>_ = Ask());ask.Background=Violet;ask.Foreground=Bg;actions.Children.Add(pause);actions.Children.Add(ask);confirmAction=Btn("Подтвердить",()=>{if(explorationConsent!=null)explorationConsent.TrySetResult(true);else if(displayConsent!=null)displayConsent.TrySetResult(true);else _ = RunAction();});cancelAction=Btn("Отмена",()=>{if(explorationConsent!=null)explorationConsent.TrySetResult(false);else if(displayConsent!=null)displayConsent.TrySetResult(false);else ClearAction();});actions.Children.Add(confirmAction);actions.Children.Add(cancelAction);Grid.SetRow(actions,4);body.Children.Add(actions);
        var links=new WrapPanel{Orientation=Orientation.Horizontal};links.Children.Add(Btn("Мой профиль",OpenGuestAccount));links.Children.Add(Btn("Game Hub",()=>{if(widget!=null)_ = OpenGameHub(widget);}));links.Children.Add(Btn("Режим администратора",()=>OpenAdministrator?.Invoke()));links.Children.Add(Btn("Позвать администратора",()=>{if(question!=null){question.Text="Позови администратора";_ = Ask();}}));links.Children.Add(Btn("Таймер",()=>{if(question!=null){question.Text="Поставь таймер на ";question.CaretIndex=question.Text.Length;question.Focus();}}));links.Children.Add(Btn("Предложить идею",()=>{if(question!=null){question.Text="Идея: ";question.CaretIndex=question.Text.Length;question.Focus();}}));links.Children.Add(Btn("Играть вместе",()=>{if(question!=null){question.Text="Приглашения";_ = Ask();}if(history!=null)history.Text+="\n\n"+GameHelp;}));links.Children.Add(Btn("Discord / YouTube",()=>{if(question!=null){question.Text="Включи Zapret";_ = Ask();}}));links.Children.Add(Btn("Сценарии помощи",()=>{if(question!=null){question.Text="Сценарии помощи";_ = Ask();}}));links.Children.Add(Btn("Мой тариф",()=>{if(question!=null){question.Text="Тарифы";_ = Ask();}}));links.Children.Add(Btn("Бонусы",()=>{if(question!=null){question.Text="Бонусы: ";question.CaretIndex=question.Text.Length;question.Focus();}if(history!=null)history.Text+="\n\n"+GuestBonusCalculator.Help;}));links.Children.Add(Btn("Правила F5",()=>Open(GuestSources.Rules)));links.Children.Add(Btn("LANGAME",()=>Open(GuestSources.Langame)));progress=new ProgressBar{IsIndeterminate=true,IsVisible=working||preparing||unloading,Height=3};tariffNote=new TextBlock{Text=TariffText(),FontSize=12,TextWrapping=TextWrapping.Wrap};var foot=new StackPanel{Children={tariffNote,links,progress}};Grid.SetRow(foot,5);body.Children.Add(foot);widget.Content=Card(body);PlaceChat();UpdateButtons();
    }
    static void Open(string url){try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}catch{}}
    void Set(string value){
        if(value.Contains("Подбираем действие"))activityStage="Анализируем запрос";
        else if(value.Contains("Выгружаем"))activityStage="Освобождаем ресурсы";
        else if(value.Contains("Подготов"))activityStage="Подготавливаем помощника";
        SyncActivityNotice();
        if(status==null)return;
        status.Text=value switch {
            var s when s.Contains("не подтверждена")||s.Contains("недоступна")||s.Contains("не завершена")=>"Помощник временно недоступен. Пожалуйста, обратитесь к администратору.",
            var s when s.Contains("Мало RAM")=>"Помощник приостановлен для комфортной игры.",
            var s when s.Contains("Пауза")||s.Contains("приостановлена")=>"Помощник на паузе",
            var s when s.Contains("Выгружаем")=>"Приостанавливаем помощника…",
            var s when s.Contains("Готов")||s.Contains("на диске")||s.Contains("Режим")=>"Готов к Вашим вопросам",
            _=>"Подготавливаем помощника…"
        };
    }
    void UpdateButtons(){SyncActivityNotice();if(confirmAction!=null){confirmAction.IsVisible=pendingAction!=null||displayConsent!=null||explorationConsent!=null;confirmAction.Content=displayConsent!=null?"Сохранить":explorationConsent!=null?"Разрешить нажатие":"Подтвердить";}if(cancelAction!=null){cancelAction.IsVisible=pendingAction!=null||displayConsent!=null||explorationConsent!=null;cancelAction.Content=displayConsent!=null?"Вернуть":"Отмена";}if(pause!=null){pause.Content=manualPaused?"Включить чат":"Пауза";pause.IsEnabled=!unloading;}if(ask!=null)ask.IsEnabled=LanAvailable&&expanded&&(GuestTimer.Parse(question?.Text)!=null||!manualPaused&&!working&&!preparing&&!unloading&&pendingAction==null);if(progress!=null)progress.IsVisible=working||preparing||unloading;}
    public async Task Stop(){stopping=true;hostLoop?.Cancel();accountWindow?.Close();_=LeaveGuestAccount();CloseLanSurfaces();animationEpoch++;chatAnimating=false;SyncActivityNotice();desktopTimer.Stop();toastWatcher.Stop();guestTimer.Stop();preparation?.Cancel();extraCancel?.Cancel();gameHub?.Close();widget?.Close();notice?.Close();await Suspend();}
}
