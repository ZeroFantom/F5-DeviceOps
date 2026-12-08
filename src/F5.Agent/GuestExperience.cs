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
internal sealed class GuestExperience {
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
    internal bool LanAvailable=>enabled&&!stopping&&DateTimeOffset.UtcNow-policyAt<TimeSpan.FromSeconds(30)&&canAct();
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
    bool enabled,expanded,manualPaused,working,preparing,attempted,unloading,stopping;
    DateTimeOffset checkedKnowledge;
    public GuestExperience(Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send,string folder,Func<bool> canAct,Func<string,int,string,CancellationToken,Task> receiveModelPart){
        this.receiveModelPart=receiveModelPart;
        this.canAct=canAct;
        this.send=send;cache=Path.Combine(folder,"guest-knowledge.json");desktopTimer.Tick+=(_,_)=>DesktopTick();
        toastWatcher.Tick+=(_,_)=>{if(notice==null||noticeCentral){toastWatcher.Stop();return;}if(!DesktopForeground())notice.Close();};
        try{if(File.Exists(cache))knowledge=JsonSerializer.Deserialize<GuestKnowledge>(File.ReadAllText(cache),new JsonSerializerOptions(JsonSerializerDefaults.Web))??new([]);}catch{}
    }
    static IBrush Bg=>Brush.Parse("#171622");
    static IBrush Violet=>Brush.Parse("#B3A0FF");
    static IBrush Accent=>Brush.Parse("#FF654F");
    static TextBlock Text(string text,double size=14)=>new(){Text=text,FontSize=size,Foreground=Brush.Parse("#F4F1FF"),TextWrapping=TextWrapping.Wrap};
    static Button Btn(string label,Action click){var b=Ui.Button(label);b.Click+=(_,_)=>click();return b;}
    static Window WindowBase(double w,double h,bool topmost=false)=>new(){Width=w,Height=h,CanResize=false,ShowInTaskbar=false,ShowActivated=false,Topmost=topmost,SystemDecorations=SystemDecorations.None,Background=Brushes.Transparent,TransparencyLevelHint=[WindowTransparencyLevel.Transparent]};
    static Border Card(Control child,double radius=20)=>new(){Background=Bg,BorderBrush=Brush.Parse("#514566"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(radius),Padding=new Thickness(16),Child=child};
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
        policyAt=DateTimeOffset.UtcNow;stationTariff=state.Tariff;if(tariffNote!=null)tariffNote.Text=TariffText();networkTools=state.Enabled&&state.NetworkTools;uiAutomation=state.Enabled&&state.UiAutomation;displayChanges=uiAutomation&&state.DisplayChanges;peripheralChanges=uiAutomation&&state.PeripheralChanges;windowExploration=uiAutomation&&state.WindowExploration;
        if(!windowExploration&&explorationRunning){explorationConsent?.TrySetResult(false);active?.Cancel();}
        if(!peripheralChanges&&peripheralRunning)active?.Cancel();
        if(!displayChanges&&displayRunning){displayConsent?.TrySetResult(false);active?.Cancel();}
        if(!uiAutomation&&(uiTargetPid!=0||audioActionRunning))active?.Cancel();
        if(pendingAction is {} a&&(GuestMcp.Network(a.Name)&&!networkTools||GuestPlanner.IsPlanned(a.Name)&&!uiAutomation||a.Name==GuestPlanner.DisplayPreview&&!displayChanges||GuestPlanner.IsPeripheral(a.Name)&&!peripheralChanges||(a.Name==GuestWindowExplorer.ActionName||GuestScenarioClient.IsPlayback(a.Name))&&!windowExploration))ClearAction();
        if(!state.Enabled){lastUiResult=null;lastUiResultAt=default;guestTimer.Stop();}
        if(enabled!=state.Enabled){enabled=state.Enabled;SyncActivityNotice();if(enabled){attempted=false;nextProfileCheck=DateTimeOffset.MinValue;desktopTimer.Start();DesktopTick();}else{desktopTimer.Stop();preparation?.Cancel();extraCancel?.Cancel();widget?.Hide();expanded=false;manualPaused=true;await Suspend();}}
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
        if(!enabled||stopping)return;
        SyncActivityNotice();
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
            if(next!=profile){profile=next;if(question!=null){question.MaxLength=profile.QuestionChars;if(question.Text?.Length>profile.QuestionChars)question.Text=question.Text[..profile.QuestionChars];}preparation?.Cancel();Set("Режим "+profile.Name+" · модель будет загружена по запросу");if(working||model.MayBeLoaded)_ = Suspend();}
        }else if(profileProbe is {IsCompleted:true}){profileProbe=null;lastGameSeen=now;profile=GuestProfile.Game;if(working||model.MayBeLoaded)_ = Suspend();}
        if(profileProbe==null&&now>=nextProfileCheck){nextProfileCheck=now.AddSeconds(3);profileProbe=Task.Run(GuestResources.GameRunning);}
        if(now>=nextMemoryCheck){nextMemoryCheck=now.AddSeconds(2);if((working||model.MayBeLoaded)&&profile.MustStop(GuestResources.FreeRamMiB())){manualPaused=true;Set("Мало RAM · модель выгружается");_ = Suspend();}}
        if(widget==null)widget=WindowBase(64,64);
        if(!widget.IsVisible){Render(false);widget.Show();PlaceChat();}
        if(!profile.Gaming&&!attempted&&!preparing){attempted=true;_ = Prepare();}
        if(autoDownload&&model.Prepared&&!model.MayBeLoaded&&!profile.Gaming&&resourcePolicy?.Key is ("balanced" or "enhanced")&&!expanded&&!working&&!preparing&&!unloading&&canAct()&&now-policyAt<TimeSpan.FromSeconds(30)&&now-lastGameSeen>=TimeSpan.FromMinutes(5)&&IdleForDownload()&&now>=nextExtraCheck){nextExtraCheck=now.AddHours(6);_ = PrepareExtra();}
    }
    [StructLayout(LayoutKind.Sequential)] struct LastInput {public uint Size,Tick;}
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] static extern bool GetLastInputInfo(ref LastInput data);
    static bool IdleForDownload(){var data=new LastInput{Size=(uint)Marshal.SizeOf<LastInput>()};return GetLastInputInfo(ref data)&&unchecked((uint)Environment.TickCount-data.Tick)>=300000;}
    async Task PrepareExtra(){
        if(extraPreparing)return;extraPreparing=true;preparing=true;extraCancel=new();UpdateButtons();
        try{if(!await model.PrepareExtra(profile,ClaimDownload,FinishDownload,receiveModelPart,extraCancel.Token))nextExtraCheck=DateTimeOffset.UtcNow.AddMinutes(30);}catch(OperationCanceledException){nextExtraCheck=DateTimeOffset.UtcNow.AddMinutes(30);}finally{extraCancel.Dispose();extraCancel=null;extraPreparing=false;preparing=false;UpdateButtons();}
    }
    async Task<AiDownloadGrant?> ClaimDownload(string key){try{using var r=await send(HttpMethod.Post,"ai-download/claim",new AiDownloadClaim(key));return r.IsSuccessStatusCode?await r.Content.ReadFromJsonAsync<AiDownloadGrant>():null;}catch{return null;}}
    async Task FinishDownload(string id){try{using var r=await send(HttpMethod.Post,"ai-download/finish",new AiDownloadFinish(id));}catch{/* Reservation expires if acknowledgement is lost. */}}
    async Task Prepare(){preparing=true;preparation=new();UpdateButtons();try{Set("Подготовка локальной поддержки…");await model.Prepare(Set,preparation.Token);await RefreshKnowledge();}catch(OperationCanceledException){attempted=false;Set("Подготовка приостановлена");}catch(Exception){Set("Подготовка не завершена · повторите в чате или обратитесь к администратору");}finally{preparing=false;preparation.Dispose();preparation=null;UpdateButtons();}}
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
        var actions=new WrapPanel{Orientation=Orientation.Horizontal};pause=Btn(manualPaused?"Включить чат":"Пауза",()=>_ = Toggle());ask=Btn("Отправить",()=>_ = Ask());ask.Background=Violet;ask.Foreground=Bg;actions.Children.Add(pause);actions.Children.Add(ask);confirmAction=Btn("Подтвердить",()=>{if(explorationConsent!=null)explorationConsent.TrySetResult(true);else if(displayConsent!=null)displayConsent.TrySetResult(true);else _ = RunAction();});cancelAction=Btn("Отмена",()=>{if(explorationConsent!=null)explorationConsent.TrySetResult(false);else if(displayConsent!=null)displayConsent.TrySetResult(false);else ClearAction();});actions.Children.Add(confirmAction);actions.Children.Add(cancelAction);Grid.SetRow(actions,4);body.Children.Add(actions);
        var links=new WrapPanel{Orientation=Orientation.Horizontal};links.Children.Add(Btn("Позвать администратора",()=>{if(question!=null){question.Text="Позови администратора";_ = Ask();}}));links.Children.Add(Btn("Таймер",()=>{if(question!=null){question.Text="Поставь таймер на ";question.CaretIndex=question.Text.Length;question.Focus();}}));links.Children.Add(Btn("Предложить идею",()=>{if(question!=null){question.Text="Идея: ";question.CaretIndex=question.Text.Length;question.Focus();}}));links.Children.Add(Btn("Играть вместе",()=>{if(question!=null){question.Text="Приглашения";_ = Ask();}if(history!=null)history.Text+="\n\n"+GameHelp;}));links.Children.Add(Btn("Discord / YouTube",()=>{if(question!=null){question.Text="Включи Zapret";_ = Ask();}}));links.Children.Add(Btn("Сценарии помощи",()=>{if(question!=null){question.Text="Сценарии помощи";_ = Ask();}}));links.Children.Add(Btn("Мой тариф",()=>{if(question!=null){question.Text="Тарифы";_ = Ask();}}));links.Children.Add(Btn("Бонусы",()=>{if(question!=null){question.Text="Бонусы: ";question.CaretIndex=question.Text.Length;question.Focus();}if(history!=null)history.Text+="\n\n"+GuestBonusCalculator.Help;}));links.Children.Add(Btn("Правила F5",()=>Open(GuestSources.Rules)));links.Children.Add(Btn("LANGAME",()=>Open(GuestSources.Langame)));progress=new ProgressBar{IsIndeterminate=true,IsVisible=working||preparing||unloading,Height=3};tariffNote=new TextBlock{Text=TariffText(),FontSize=12,TextWrapping=TextWrapping.Wrap};var foot=new StackPanel{Children={tariffNote,links,progress}};Grid.SetRow(foot,5);body.Children.Add(foot);widget.Content=Card(body);PlaceChat();UpdateButtons();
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
    void UpdateButtons(){SyncActivityNotice();if(confirmAction!=null){confirmAction.IsVisible=pendingAction!=null||displayConsent!=null||explorationConsent!=null;confirmAction.Content=displayConsent!=null?"Сохранить":explorationConsent!=null?"Разрешить нажатие":"Подтвердить";}if(cancelAction!=null){cancelAction.IsVisible=pendingAction!=null||displayConsent!=null||explorationConsent!=null;cancelAction.Content=displayConsent!=null?"Вернуть":"Отмена";}if(pause!=null){pause.Content=manualPaused?"Включить чат":"Пауза";pause.IsEnabled=!unloading;}if(ask!=null)ask.IsEnabled=enabled&&expanded&&(GuestTimer.Parse(question?.Text)!=null||!manualPaused&&!working&&!preparing&&!unloading&&pendingAction==null);if(progress!=null)progress.IsVisible=working||preparing||unloading;}
    async Task RefreshKnowledge(){if(DateTimeOffset.UtcNow-checkedKnowledge<TimeSpan.FromMinutes(15))return;checkedKnowledge=DateTimeOffset.UtcNow;try{using var response=await send(HttpMethod.Get,"guest-knowledge",null);response.EnsureSuccessStatusCode();var next=await response.Content.ReadFromJsonAsync<GuestKnowledge>();if(next!=null){knowledge=next;File.WriteAllText(cache,JsonSerializer.Serialize(next,new JsonSerializerOptions(JsonSerializerDefaults.Web)));}}catch{}}
    async Task Toggle(){if(manualPaused){manualPaused=false;UpdateButtons();if(!expanded||!enabled)return;await Resume();}else{manualPaused=true;UpdateButtons();await Suspend();}}
    async Task Resume(){if(working||preparing||unloading||!enabled||!expanded)return;working=true;active=new();UpdateButtons();try{await model.Resume(profile,Set,active.Token);}catch(OperationCanceledException){}catch{Set("Модель недоступна · обратитесь к администратору");manualPaused=true;}finally{working=false;active.Dispose();active=null;UpdateButtons();}}
    async Task Suspend(){ClearAction();if(unloading)return;active?.Cancel();unloading=true;UpdateButtons();try{if(working){var until=DateTime.UtcNow.AddSeconds(15);while(working&&DateTime.UtcNow<until)await Task.Delay(100);}await model.Pause(Set);}catch{Set("Выгрузка не подтверждена · сообщите администратору");}finally{unloading=false;UpdateButtons();}}
    static string? TicketCategory(string q)=>q.Trim().TrimEnd('.','!').ToLowerInvariant() switch{
        "позови администратора" or "вызови администратора"=>"general","позови администратора: звук"=>"audio","позови администратора: периферия"=>"peripheral","позови администратора: игра"=>"game","позови администратора: сеть"=>"network",_=>null};
    const string GameHelp="Создайте локальный сервер CS2, лобби Dota 2 (Local Host, если доступно) или мир Minecraft Java для LAN. В чате: Игра: CS2; 27015, Игра: Dota 2; 27015 (проверьте порт) или Игра: Minecraft; порт из сообщения игры. Затем Позови: имя ПК, имя ПК. Приглашения — список входящих. Принять: ID или Отклонить: ID. Закрыть комнату — отмена. Нужна одна сеть клуба.";
    async Task<GuestActionResult> GameAction(GuestAction action){
        if(!CanExecute(action))return new(false,GuestMcp.Denied);
        try{
            if(action.Name=="lan_open"){
                var p=(action.Value??"").Split(';');if(p.Length!=2||!int.TryParse(p[1],out var port)||!GuestLanGames.Valid(p[0],port))return new(false,GameHelp);
                var ips=System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==System.Net.NetworkInformation.OperationalStatus.Up).SelectMany(n=>n.GetIPProperties().UnicastAddresses).Select(a=>a.Address.ToString()).Where(GuestLanGames.PrivateIPv4).Distinct().Take(16).ToArray();
                using var response=await send(HttpMethod.Post,"game-rooms/open",new GuestLanOpen(p[0],port,ips,true));return new(response.IsSuccessStatusCode,response.IsSuccessStatusCode?"Комната открыта на 15 минут. Теперь позовите друзей по именам ПК.":"Не удалось открыть комнату. Проверьте локальный адрес и порт.");
            }
            if(action.Name=="lan_invite"){using var response=await send(HttpMethod.Post,"game-rooms/invite",new GuestLanNames((action.Value??"").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries),true));return new(response.IsSuccessStatusCode,response.IsSuccessStatusCode?"Приглашения отправлены на 2 минуты. Друзья должны открыть чат и нажать «Играть вместе» / «Приглашения».":"Не удалось отправить приглашения. Проверьте имена ПК и открытую комнату.");}
            if(action.Name=="lan_close"){using var response=await send(HttpMethod.Post,"game-rooms/close",new GuestLanDecision(false,true));return new(response.IsSuccessStatusCode,response.IsSuccessStatusCode?"Комната закрыта.":"Закрытие не подтверждено.");}
            if(action.Name=="lan_list"){using var response=await send(HttpMethod.Get,"game-rooms/invitations",null);if(!response.IsSuccessStatusCode)return new(false,"Приглашения недоступны.");var list=await response.Content.ReadFromJsonAsync<GuestLanInvitation[]>()??[];return new(true,list.Length==0?"Нет активных приглашений.":string.Join("\n",list.Select(i=>GuestLanGames.Label(i.Game)+" от "+i.HostName+": Принять: "+i.Id+" или Отклонить: "+i.Id)));}
            if(!Guid.TryParseExact(action.Value,"N",out _))return new(false,"Неверный ID приглашения.");var accept=action.Name=="lan_accept";using var r=await send(HttpMethod.Post,"game-rooms/invitations/"+action.Value,new GuestLanDecision(accept,true));if(!r.IsSuccessStatusCode)return new(false,"Приглашение истекло или недоступно.");if(!accept)return new(true,"Приглашение отклонено.");var join=await r.Content.ReadFromJsonAsync<GuestLanJoin>();var instruction=join==null?null:GuestLanGames.Instruction(join.Game,join.Address,join.Port);if(instruction==null)return new(false,"Адрес не подтверждён.");
            if(widget?.Clipboard is {} clipboard)try{await clipboard.SetTextAsync(GuestLanGames.ConnectText(join!.Game,join.Address,join.Port)??"");}catch{}
            return new(true,instruction+" Адрес можно скопировать из ответа; подключение завершите в игре.");
        }catch{return new(false,"Игровая комната недоступна.");}
    }
    async Task<GuestActionResult> SendIdea(GuestAction action){if(!CanExecute(action))return new(false,GuestMcp.Denied);try{using var response=await send(HttpMethod.Post,"guest-ideas",new GuestIdeaRequest(action.Value??"",true));var receipt=response.IsSuccessStatusCode?await response.Content.ReadFromJsonAsync<GuestIdeaReceipt>():null;return receipt!=null?new(true,"Спасибо! Идея передана администраторам. Номер: "+receipt.Id[..8]):new(false,"Предложение не подтверждено сервером. Попробуйте позже.");}catch{return new(false,"Связь недоступна; отправка не подтверждена.");}}
    async Task<GuestActionResult> Ticket(GuestAction action){
        if(!CanExecute(action))return new(false,GuestMcp.Denied);
        try{
            using var response=action.Name=="ticket_status"?await send(HttpMethod.Get,"guest-ticket",null):await send(HttpMethod.Post,"guest-ticket",new GuestTicketRequest(action.Value??"",true));
            if(response.StatusCode==System.Net.HttpStatusCode.NoContent)return new(true,"Обращений пока нет.");
            if(!response.IsSuccessStatusCode)return new(false,"Сервер не подтвердил обращение. Обратитесь к администратору лично.");
            var ticket=await response.Content.ReadFromJsonAsync<GuestTicketState>();if(ticket==null)return new(false,"Статус обращения не подтверждён.");
            var state=ticket.Status switch{"new"=>"Ожидает администратора","accepted"=>"Принято администратором","closed"=>"Закрыто",_=>"Неизвестен"};
            return new(true,"Обращение "+ticket.Id[..Math.Min(8,ticket.Id.Length)]+": "+GuestTicketCategories.Label(ticket.Category)+". "+state+".");
        }catch{return new(false,"Связь с сервером недоступна. Обращение могло быть принято; проверьте статус или обратитесь лично.");}
    }
    async Task Ask(){if(!enabled||!expanded||question==null||history==null)return;var q=question.Text?.Trim();if(string.IsNullOrEmpty(q))return;
        if(GuestTimer.Parse(q) is {} timerCommand){question.Text="";history.Text+="\n\nВы: "+q;try{history.Text+="\n\nF5 · "+guestTimer.Handle(timerCommand);}catch{history.Text+="\n\nF5 · Не удалось открыть виджет таймера.";}if(history.Text.Length>8000)history.Text=history.Text[^8000..];return;}
        if(manualPaused||working||preparing||unloading||pendingAction!=null)return;
        question.Text="";history.Text=(history.Text+"\n\nВы: "+q);if(history.Text.Length>8000)history.Text=history.Text[^8000..];if(q.StartsWith("Идея:",StringComparison.OrdinalIgnoreCase)||q.StartsWith("Предложение:",StringComparison.OrdinalIgnoreCase)){var idea=q[(q.IndexOf(':')+1)..].Trim();if(idea.Length is <5 or >1000){history.Text+="\n\nВведите идею (5–1000 символов). Не включайте личные данные.";return;}Offer(new("guest_idea",idea,"Передать текст идеи и номер ПК администраторам. Не включайте личные данные; сохранение до 90 дней"));return;}
        if(q.TrimEnd('?','!','.').Equals("Графы помощи",StringComparison.OrdinalIgnoreCase)){await ListSignedGraphs();return;}
        if(q.TrimEnd('?','!','.').Equals("Сценарии помощи",StringComparison.OrdinalIgnoreCase)){await ListSignedScenarios();return;}
        if(q.StartsWith("Граф:",StringComparison.OrdinalIgnoreCase)){var id=GuestScenarioClient.ParseGraphId(q);if(id==null){history.Text+="\n\nУкажите ID из списка «Графы помощи».";return;}await PrepareSignedGraph(id);return;}
        if(q.StartsWith("Сценарий:",StringComparison.OrdinalIgnoreCase)){var id=GuestScenarioClient.ParseId(q);if(id==null){history.Text+="\n\nУкажите ID из списка «Сценарии помощи».";return;}await PrepareSignedScenario(id);return;}
        if(GuestBonusCalculator.IsQuestion(q)&&!GuestPrompt.IsInternal(q)){var request=GuestBonusCalculator.Parse(q);if(request==null){history.Text+="\n\n"+GuestBonusCalculator.Help;return;}working=true;UpdateButtons();try{using var response=await send(HttpMethod.Post,"guest-bonus-estimate",request);var result=response.IsSuccessStatusCode?await response.Content.ReadFromJsonAsync<GuestBonusResult>():null;if(history!=null)history.Text+="\n\nF5 · "+(result?.Message??"Не удалось подтвердить расчёт. Обратитесь к администратору.");}catch{if(history!=null)history.Text+="\n\nРасчёт недоступен.";}finally{working=false;UpdateButtons();}return;}
        if(q.StartsWith("Игра:",StringComparison.OrdinalIgnoreCase)){var parts=q[5..].Split(';',StringSplitOptions.TrimEntries);var game=parts.Length==2?parts[0].ToLowerInvariant() switch{"cs2" or "кс2"=>"cs2","dota2" or "dota 2" or "дота 2" or "дота"=>"dota2","minecraft" or "майнкрафт"=>"minecraft",_=>""}:"";if(parts.Length!=2||!int.TryParse(parts[1],out var port)||!GuestLanGames.Valid(game,port)){history.Text+="\n\n"+GameHelp;return;}Offer(new("lan_open",game+";"+port,"Открыть приглашения в локальную игровую комнату этого ПК"));return;}
        if(q.StartsWith("Позови:",StringComparison.OrdinalIgnoreCase)){Offer(new("lan_invite",q[7..].Trim(),"Пригласить указанные ПК в свою игровую комнату"));return;}
        if(q.Equals("Приглашения",StringComparison.OrdinalIgnoreCase)){Offer(new("lan_list",null,"Показать входящие приглашения"));return;}
        if(q.Equals("Закрыть комнату",StringComparison.OrdinalIgnoreCase)){Offer(new("lan_close",null,"Закрыть игровую комнату"));return;}
        if(q.StartsWith("Принять:",StringComparison.OrdinalIgnoreCase)||q.StartsWith("Отклонить:",StringComparison.OrdinalIgnoreCase)){Offer(new(q.StartsWith("Принять:",StringComparison.OrdinalIgnoreCase)?"lan_accept":"lan_decline",q[(q.IndexOf(':')+1)..].Trim(),"Подтвердить решение по игровому приглашению"));return;}
        if(q.Contains("присоедин",StringComparison.OrdinalIgnoreCase)||q.Contains("играть вместе",StringComparison.OrdinalIgnoreCase)){history.Text+="\n\n"+GameHelp;return;}
        if(TicketCategory(q) is {} category){Offer(new("ticket_create",category,"Передать администратору номер ПК и категорию «"+GuestTicketCategories.Label(category)+"» (без переписки)"));return;}
        if(q.Trim().TrimEnd('?','.','!').Equals("Статус обращения",StringComparison.OrdinalIgnoreCase)){Offer(new("ticket_status",null,"Проверить статус обращения этого ПК"));return;}
        var intent=GuestMcp.Interpret(q);if(intent.Message!=null){history.Text+="\n\nF5 · AI: "+intent.Message;return;}if((intent.Action?.Name==GuestFaceitRepair.ActionName?intent.Action:GuestWindowExplorer.Offer(q)??intent.Action) is {} action){if(!CanExecute(action)){history.Text+="\n\nF5 · AI: "+GuestMcp.Denied;return;}Offer(action);return;}working=true;activityStage="Анализируем запрос";active=new();UpdateButtons();try{
        if(CanPlan()&&GuestPlanner.Topic(q) is {} topic&&(topic!=GuestPlanner.DisplayPreview||displayChanges)&&(!GuestPlanner.IsPeripheral(topic)||peripheralChanges)){
            GuestAction? planned=null;try{planned=await model.Plan(q,topic,profile,Set,active.Token);}catch(OperationCanceledException) when(active.IsCancellationRequested){throw;}catch{/* No model proposal: never invent an action. */}
            active.Token.ThrowIfCancellationRequested();
            if(planned!=null&&CanExecute(planned)){Offer(planned);return;}
        }
        await RefreshKnowledge();active.Token.ThrowIfCancellationRequested();var response=await model.Ask(q,knowledge,profile,Set,active.Token);if(expanded&&history!=null)history.Text+="\n\nF5 · AI: "+response;}catch(OperationCanceledException){}catch{if(expanded&&history!=null)history.Text+="\n\nК сожалению, не удалось получить ответ. Пожалуйста, попробуйте позже или обратитесь к администратору.";}finally{working=false;active.Dispose();active=null;UpdateButtons();}}
    async Task ListSignedGraphs(){
        if(!windowExploration||!CanPlan()){if(history!=null)history.Text+="\n\nГрафы отключены на этом ПК.";return;}
        var trusted=GuestScenarioClient.ReadTrust();if(trusted==null){if(history!=null)history.Text+="\n\nДоверенный ключ графов не настроен.";return;}
        working=true;active=new();UpdateButtons();
        try{
            var entries=await GuestScenarioClient.FetchGraphs(send,trusted,active.Token);
            if(!windowExploration||!CanPlan()||trusted!=GuestScenarioClient.ReadTrust())return;
            if(history!=null){
                history.Text+="\n\nF5 · Проверенные графы v2 для этого ПК: "+entries.Length;
                foreach(var e in entries.Take(20))history.Text+="\n• "+e.Graph.Name+" ("+e.Graph.Id+") · "+e.Graph.Nodes.Length+" узлов";
                if(entries.Length>20)history.Text+="\nПоказаны первые 20.";
                history.Text+="\nДля запуска введите «Граф: ID». Открытие окна и каждое действие требуют подтверждения.";
                if(history.Text.Length>8000)history.Text=history.Text[^8000..];
            }
        }catch(OperationCanceledException){}catch{if(history!=null&&expanded)history.Text+="\n\nНе удалось подтвердить графовый каталог.";}
        finally{working=false;active.Dispose();active=null;UpdateButtons();}
    }
    async Task PrepareSignedGraph(string id){
        if(!windowExploration||!CanPlan())return;
        var trusted=GuestScenarioClient.ReadTrust();if(trusted==null){if(history!=null)history.Text+="\n\nДоверенный ключ графов отсутствует.";return;}
        working=true;active=new();UpdateButtons();
        try{
            var entries=await GuestScenarioClient.FetchGraphs(send,trusted,active.Token);
            var entry=GuestScenarioClient.MatchGraph(entries,id);
            if(!windowExploration||!CanPlan()||trusted!=GuestScenarioClient.ReadTrust())return;
            if(entry==null){if(history!=null)history.Text+="\n\nГраф не назначен или отозван.";return;}
            var g=entry.Graph;
            Offer(new(GuestScenarioClient.GraphPlaybackAction,g.Id+":"+entry.Signature,"Открыть разрешённое окно для графа «"+g.Name+"» ("+g.Nodes.Length+" узлов). Каждое нажатие требует отдельного подтверждения"));
        }catch(OperationCanceledException){}catch{if(history!=null&&expanded)history.Text+="\n\nНе удалось подтвердить граф.";}
        finally{working=false;active.Dispose();active=null;UpdateButtons();}
    }
    async Task<GuestActionResult> RunSignedGraph(GuestAction action,CancellationToken ct){
        if(!windowExploration||!CanPlan()||widget==null||action.Value==null)return new(false,GuestMcp.Denied);
        var pieces=action.Value.Split(':',2);if(pieces.Length!=2||GuestScenarioClient.ParseGraphId("Граф: "+pieces[0])!=pieces[0])return new(false,GuestMcp.Denied);
        var trusted=GuestScenarioClient.ReadTrust();if(trusted==null)return new(false,"Доверенный ключ отсутствует.");
        async Task<SignedGuestScenarioGraphs.Envelope?> Fresh(){
            ct.ThrowIfCancellationRequested();if(trusted!=GuestScenarioClient.ReadTrust())return null;
            var rows=await GuestScenarioClient.FetchGraphs(send,trusted,ct);
            return trusted==GuestScenarioClient.ReadTrust()?GuestScenarioClient.MatchGraph(rows,pieces[0],pieces[1]):null;
        }
        int completed=0;var window=widget;var oldTop=window.Topmost;
        try{
            var approved=await Fresh();if(approved==null||!windowExploration||!CanPlan())return new(false,"Граф недоступен или отозван.");
            await model.Pause(Set);ct.ThrowIfCancellationRequested();
            approved=await Fresh();if(approved==null||!windowExploration||!CanPlan())return new(false,"Граф недоступен или отозван.");
            var graph=approved.Graph;var expiry=approved.ExpiresAt;
            if(!GuestScenarioGraph.Validate(graph).Valid)return new(false,"Граф не прошёл проверку.");
            explorationRunning=true;window.Topmost=true;
            using var target=GuestWindowExplorer.Start(graph.Dialog);uiTargetPid=target.Id;var pid=uiTargetPid;
            var overall=Stopwatch.StartNew();var observations=new List<GuestScenarioGraph.Observation>();
            bool OnUi()=>!ct.IsCancellationRequested&&UiHandoffAllowed(pid)&&trusted==GuestScenarioClient.ReadTrust()&&expiry>DateTimeOffset.UtcNow&&overall.Elapsed<TimeSpan.FromMinutes(3);
            bool Allowed()=>CheckUiOnDispatcher(pid,ct)&&trusted==GuestScenarioClient.ReadTrust()&&expiry>DateTimeOffset.UtcNow&&overall.Elapsed<TimeSpan.FromMinutes(3);
            GuestActionResult Stop(string reason)=>new(false,reason+" Подтверждено действий: "+completed+". Повторных нажатий не было.");
            if(history!=null)history.Text+="\n\nЕсли системное окно не активно, щёлкните по нему. Граф проверяет только разрешённую навигацию.";
            for(int i=0;i<GuestScenarioGraph.MaxNodes;i++){
                ct.ThrowIfCancellationRequested();
                if(!OnUi()||await Fresh()==null||!OnUi())return Stop("Граф остановлен: окно, политика или назначение недоступны.");
                var route=GuestScenarioGraph.Simulate(graph,observations.ToArray());
                if(route.WaitingFor==null)return new(route.State=="success","Граф завершён: "+(route.State=="success"?"успех":"ошибка")+". Подтверждено действий: "+completed+". Проверьте системное окно.");
                var node=graph.Nodes.Single(n=>n.Id==route.WaitingFor);
                var budget=TimeSpan.FromMilliseconds(node.TimeoutMs??8000);
                var watch=Stopwatch.StartNew();
                bool InspectAllowed()=>watch.Elapsed<budget&&Allowed();
                activityStage="Проверяем узел "+(i+1);SyncActivityNotice();
                var snap=await Task.Run(()=>GuestUiaIsolation.Inspect(target,graph.Dialog,InspectAllowed,ct,budget-watch.Elapsed),ct);
                watch.Stop();
                if(!OnUi())return Stop("Граф остановлен: потеряно безопасное окно.");
                string? outcome=null;
                var presence=GuestWindowExplorer.GraphPresence(node.Element!,snap);
                if(node.Kind=="condition"){
                    if(watch.Elapsed>=budget||presence==null)return Stop("Условие не удалось подтвердить однозначно.");
                    outcome=presence;
                }else if(watch.Elapsed>=budget){
                    // No invocation has occurred. A pre-action timeout may select the declared edge.
                    outcome="timeout";
                }else if(presence=="false"){
                    outcome="failure";
                }else if(presence!="true"){
                    return Stop("Дерево окна неполное или элемент неоднозначен.");
                }else{
                    var candidate=GuestWindowExplorer.SignedChoice(node.Element!,snap!);
                    if(candidate==null)return Stop("Элемент не найден однозначно.");
                    if(history!=null)history.Text+="\n\nУзел "+node.Id+": "+(candidate.Selected?"Проверить вкладку":"Разрешить действие")+" «"+candidate.Name+"». После подтверждения вернитесь к системному окну.";
                    activityStage="Ожидаем подтверждения";explorationConsent=new(TaskCreationOptions.RunContinuationsAsynchronously);
                    bool consent=false;try{UpdateButtons();consent=await explorationConsent.Task.WaitAsync(TimeSpan.FromSeconds(30),ct);}catch(TimeoutException){}finally{explorationConsent=null;UpdateButtons();}
                    // Refusal and consent timeout are cancellation, never graph edges.
                    if(!consent||!OnUi())return Stop("Граф отменён гостем или истекло подтверждение.");
                    if(await Fresh()==null||!OnUi())return Stop("Назначение или подпись больше не подтверждены.");
                    var authorization=Stopwatch.StartNew();watch.Start();
                    bool Authorized()=>watch.Elapsed<budget&&authorization.Elapsed<TimeSpan.FromSeconds(12)&&Allowed();
                    activityStage="Выполняем узел "+(i+1);SyncActivityNotice();
                    var result=await Task.Run(()=>GuestUiaIsolation.Invoke(target,snap!,candidate,Authorized,ct,budget-watch.Elapsed),ct);
                    watch.Stop();
                    if(history!=null)history.Text+="\n\n"+result.Message;
                    // Invoke can fail after a real click or a blocked UIA provider. Never fall through to another action in that case.
                    if(!result.Ok||watch.Elapsed>=budget||!OnUi())return Stop("Результат действия не подтверждён в пределах бюджета.");
                    completed++;outcome="success";
                }
                observations.Add(new(node.Id,outcome!));
                if(history!=null)history.Text+="\n\nПереход: "+node.Id+" → "+outcome+".";
            }
            return Stop("Превышено допустимое число узлов.");
        }catch(GuestUiaIsolation.UncertainException e){return new(false,e.Message+" Подтверждено действий: "+completed+".");}
        catch(OperationCanceledException){return new(false,"Граф отменён. Подтверждено действий: "+completed+".");}
        catch{return new(false,"Граф остановлен: окно, связь или подпись не подтверждены. Подтверждено действий: "+completed+". Повтора не было.");}
        finally{explorationConsent=null;uiTargetPid=0;explorationRunning=false;window.Topmost=oldTop;UpdateButtons();}
    }
    async Task ListSignedScenarios(){
        if(!windowExploration||!CanPlan()){if(history!=null)history.Text+="\n\nСценарии отключены или недоступны на этом ПК.";return;}
        var trusted=GuestScenarioClient.ReadTrust();if(trusted==null){if(history!=null)history.Text+="\n\nДоверенный ключ сценариев не настроен. Обратитесь к администратору.";return;}
        working=true;active=new();UpdateButtons();try{var entries=await GuestScenarioClient.Fetch(send,trusted,active.Token);if(!windowExploration||!CanPlan()||!string.Equals(trusted,GuestScenarioClient.ReadTrust(),StringComparison.Ordinal))return;if(history!=null){history.Text+="\n\nF5 · Проверенные сценарии для этого ПК: "+entries.Length;foreach(var entry in entries.Take(20)){var s=entry.Scenario;history.Text+="\n• "+s.Name+" ("+s.Id+") · "+string.Join(" → ",s.Steps.Select(x=>x.Name));}if(entries.Length>20)history.Text+="\nПоказаны первые 20 сценариев.";history.Text+="\nГрафы v2: введите «Графы помощи». Для запуска v1 введите «Сценарий: ID» из списка. Открытие окна и каждое нажатие требуют подтверждения.";if(history.Text.Length>8000)history.Text=history.Text[^8000..];}}catch(OperationCanceledException){}catch{if(history!=null&&expanded)history.Text+="\n\nНе удалось подтвердить каталог или подписи. Сценарии недоступны.";}finally{working=false;active.Dispose();active=null;UpdateButtons();}}
    async Task PrepareSignedScenario(string id){
        if(!windowExploration||!CanPlan())return;
        var key=GuestScenarioClient.ReadTrust();if(key==null){if(history!=null)history.Text+="\n\nДоверенный ключ отсутствует.";return;}
        working=true;active=new();UpdateButtons();
        try{
            var entries=await GuestScenarioClient.Fetch(send,key,active.Token);
            var entry=GuestScenarioClient.Match(entries,id);
            if(!windowExploration||!CanPlan()||key!=GuestScenarioClient.ReadTrust())return;
            if(entry==null){if(history!=null)history.Text+="\n\nСценарий не назначен или отозван.";return;}
            var s=entry.Scenario;
            Offer(new(GuestScenarioClient.PlaybackAction,s.Id+":"+entry.Signature,"Открыть разрешённое окно для сценария «"+s.Name+"». Шаги: "+string.Join(" → ",s.Steps.Select(x=>x.Name))));
        }catch(OperationCanceledException){}catch{if(history!=null&&expanded)history.Text+="\n\nНе удалось подтвердить сценарий.";}
        finally{working=false;active.Dispose();active=null;UpdateButtons();}
    }
    async Task<GuestActionResult> RunSignedScenario(GuestAction action,CancellationToken ct){
        if(!windowExploration||!CanPlan()||widget==null||action.Value==null)return new(false,GuestMcp.Denied);
        var pieces=action.Value.Split(':',2);if(pieces.Length!=2||GuestScenarioClient.ParseId("Сценарий: "+pieces[0])!=pieces[0])return new(false,GuestMcp.Denied);
        var key=GuestScenarioClient.ReadTrust();if(key==null)return new(false,"Доверенный ключ недоступен.");
        async Task<SignedGuestScenarios.Envelope?> Fresh(){
            ct.ThrowIfCancellationRequested();if(key!=GuestScenarioClient.ReadTrust())return null;
            var rows=await GuestScenarioClient.Fetch(send,key,ct);return key==GuestScenarioClient.ReadTrust()?GuestScenarioClient.Match(rows,pieces[0],pieces[1]):null;
        }
        int completed=0;var window=widget;var oldTop=window.Topmost;
        try{
            var approved=await Fresh();if(approved==null||!windowExploration||!CanPlan())return new(false,"Сценарий недоступен или отозван.");
            await model.Pause(Set);ct.ThrowIfCancellationRequested();
            approved=await Fresh();if(approved==null||!windowExploration||!CanPlan())return new(false,"Сценарий недоступен или отозван.");
            var scenario=approved.Scenario;explorationRunning=true;window.Topmost=true;
            using var target=GuestWindowExplorer.Start(scenario.Dialog);uiTargetPid=target.Id;var pid=uiTargetPid;
            var overall=Stopwatch.StartNew();
            bool Allowed()=>CheckUiOnDispatcher(pid,ct)&&key==GuestScenarioClient.ReadTrust()&&scenario.ExpiresAt>DateTimeOffset.UtcNow&&overall.Elapsed<TimeSpan.FromMinutes(3);
            if(history!=null)history.Text+="\n\nЕсли системное окно не активировалось, щёлкните по нему. Сценарий не изменяет настройки автоматически.";
            foreach(var step in scenario.Steps){
                ct.ThrowIfCancellationRequested();
                if(!UiHandoffAllowed(pid)||overall.Elapsed>=TimeSpan.FromMinutes(3))return new(false,"Сценарий остановлен. Шагов подтверждено: "+completed+".");
                activityStage="Проверяем шаг "+(completed+1);SyncActivityNotice();
                var snap=await Task.Run(()=>GuestUiaIsolation.Inspect(target,scenario.Dialog,Allowed,ct),ct);
                var candidate=snap==null?null:GuestWindowExplorer.SignedChoice(step,snap);
                if(candidate==null)return new(false,"Элемент «"+step.Name+"» не найден однозначно. Шагов подтверждено: "+completed+".");
                if(history!=null)history.Text+="\n\nШаг "+(completed+1)+"/"+scenario.Steps.Length+": "+(candidate.Selected?"Проверить уже выбранную вкладку":"Разрешить действие")+" «"+candidate.Name+"». После подтверждения вернитесь к системному окну.";
                activityStage="Ожидаем подтверждения";explorationConsent=new(TaskCreationOptions.RunContinuationsAsynchronously);
                bool consent=false;try{UpdateButtons();consent=await explorationConsent.Task.WaitAsync(TimeSpan.FromSeconds(30),ct);}catch(TimeoutException){}finally{explorationConsent=null;UpdateButtons();}
                if(!consent||!UiHandoffAllowed(pid))return new(false,"Сценарий отменён. Шагов подтверждено: "+completed+".");
                var current=await Fresh();if(current==null||!UiHandoffAllowed(pid))return new(false,"Назначение или подпись больше не подтверждены. Шагов: "+completed+".");
                var authorization=Stopwatch.StartNew();
                bool Authorized()=>authorization.Elapsed<TimeSpan.FromSeconds(12)&&Allowed();
                activityStage="Выполняем шаг "+(completed+1);SyncActivityNotice();
                var result=await Task.Run(()=>GuestUiaIsolation.Invoke(target,snap!,candidate,Authorized,ct),ct);
                if(history!=null)history.Text+="\n\n"+result.Message;
                if(!result.Ok)return new(false,"Сценарий остановлен после "+completed+" подтверждённых шагов. "+result.Message);
                completed++;
            }
            return new(true,"Все "+completed+" шага сценария подтверждены. Проверьте итог в системном окне.");
        }catch(GuestUiaIsolation.UncertainException e){return new(false,e.Message+" Подтверждено шагов: "+completed+".");}
        catch(OperationCanceledException){return new(false,"Сценарий отменён. Подтверждено шагов: "+completed+".");}
        catch{return new(false,"Сценарий остановлен: окно, связь или подпись не подтверждены. Шагов: "+completed+". Повтора не было.");}
        finally{explorationConsent=null;uiTargetPid=0;explorationRunning=false;window.Topmost=oldTop;UpdateButtons();}
    }
    bool CanPlan()=>uiAutomation&&!profile.Gaming&&enabled&&expanded&&!manualPaused&&!stopping&&widget?.IsActive==true&&DateTimeOffset.UtcNow-policyAt<TimeSpan.FromSeconds(30)&&canAct()&&GuestUiAutomation.GuestDesktop();
    bool CanExecute(GuestAction a)=>enabled&&expanded&&!manualPaused&&!stopping&&widget?.IsActive==true&&DateTimeOffset.UtcNow-policyAt<TimeSpan.FromSeconds(30)&&canAct()&&(!GuestMcp.Network(a.Name)||(networkTools&&!profile.Gaming))&&(!GuestPlanner.IsPlanned(a.Name)||CanPlan())&&(a.Name!=GuestPlanner.DisplayPreview||displayChanges)&&(!GuestPlanner.IsPeripheral(a.Name)||peripheralChanges)&&(a.Name!=GuestWindowExplorer.ActionName&&!GuestScenarioClient.IsPlayback(a.Name)||windowExploration&&CanPlan());
    void Offer(GuestAction action){pendingAction=action;pendingUntil=DateTimeOffset.UtcNow.AddSeconds(45);if(history!=null)history.Text+="\n\nF5 · AI: "+action.Label+"? "+(action.Name==GuestFaceitRepair.ActionName?"Сохраните прогресс и закройте игры и документы: Windows начнёт обычную перезагрузку. ":GuestMcp.Network(action.Name)?"Сетевое соединение может временно прерваться. ":"")+"Пожалуйста, подтвердите действие.";UpdateButtons();}
    bool UiHandoffAllowed(int pid)=>uiTargetPid==pid&&uiAutomation&&(!explorationRunning||windowExploration)&&enabled&&expanded&&!manualPaused&&!stopping&&!profile.Gaming&&DateTimeOffset.UtcNow-policyAt<TimeSpan.FromSeconds(30)&&canAct()&&(widget?.IsActive==true||GuestUiAutomation.ForegroundPid()==pid);
    bool CheckUiOnDispatcher(int pid,CancellationToken ct){
        var check=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(()=>check.TrySetResult(UiHandoffAllowed(pid)));
        try{return check.Task.WaitAsync(TimeSpan.FromSeconds(1),ct).GetAwaiter().GetResult();}catch{return false;}
    }
    async Task<GuestActionResult> RunUi(GuestAction action,CancellationToken ct){
        await model.Pause(Set);ct.ThrowIfCancellationRequested();if(!CanPlan())return new(false,GuestMcp.Denied);
        using var target=GuestUiAutomation.Start();uiTargetPid=target.Id;var pid=uiTargetPid;
        try{return await Task.Run(()=>GuestUiaIsolation.Select(target,action.Name,()=>CheckUiOnDispatcher(pid,ct),ct),ct);}
        finally{uiTargetPid=0;}
    }
    bool CheckAudioOnDispatcher(CancellationToken ct){
        var check=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(()=>check.TrySetResult(audioActionRunning&&CanPlan()));
        try{return check.Task.WaitAsync(TimeSpan.FromSeconds(1),ct).GetAwaiter().GetResult();}catch{return false;}
    }
    async Task<GuestActionResult> RunAudio(GuestAction action,CancellationToken ct){
        audioActionRunning=true;
        try{
            await model.Pause(Set);ct.ThrowIfCancellationRequested();if(!CanPlan())return new(false,GuestMcp.Denied);
            return await Task.Run(()=>action.Name==GuestPlanner.DisplayCheck?GuestDisplay.Run(action,()=>CheckAudioOnDispatcher(ct),ct):action.Name==GuestPlanner.AudioDevices?GuestAudio.Inventory(action,()=>CheckAudioOnDispatcher(ct),ct):GuestAudio.Run(action,()=>CheckAudioOnDispatcher(ct),ct),ct);
        }finally{audioActionRunning=false;}
    }
    async Task<GuestActionResult> RunExplorer(GuestAction action,CancellationToken ct){
        if(action.Value==null||GuestWindowExplorer.Parse(action.Value) is not {} request||!windowExploration||!CanPlan()||widget==null)return new(false,GuestMcp.Denied);
        explorationRunning=true;var window=widget;var oldTop=window.Topmost;window.Topmost=true;
        try{
            using var target=GuestWindowExplorer.Start(request.Kind);uiTargetPid=target.Id;var pid=uiTargetPid;
            bool Allowed()=>CheckUiOnDispatcher(pid,ct);
            if(history!=null)history.Text+="\n\nИсследуем окно. Если оно не активировалось, щёлкните по нему. Не переключайтесь на другие приложения.";
            var completed=new List<string>();var used=new HashSet<string>(StringComparer.Ordinal);var overall=Stopwatch.StartNew();
            for(int step=0;step<GuestWindowExplorer.MaxSteps&&overall.Elapsed<TimeSpan.FromMinutes(3);step++){
                ct.ThrowIfCancellationRequested();
                activityStage="Исследуем окно · "+(step+1)+"/"+GuestWindowExplorer.MaxSteps;SyncActivityNotice();
                var snap=await Task.Run(()=>GuestUiaIsolation.Inspect(target,request.Kind,Allowed,ct),ct);
                if(snap==null)return new(false,completed.Count==0?"Окно не удалось безопасно исследовать.":"Выполнено шагов: "+completed.Count+". Следующее окно не поддерживается или недоступно; цепочка остановлена.");
                var summary=GuestWindowExplorer.Describe(snap);if(history!=null)history.Text+="\n\n"+summary;
                if(string.IsNullOrWhiteSpace(request.Goal))return new(snap.Complete,summary);
                var available=GuestWindowExplorer.Available(snap,used);
                if(!snap.Complete||available.Items.Length==0)return new(false,"Подтверждённых шагов: "+completed.Count+". Больше нет однозначных доступных действий.");
                var proposed=await model.PlanWindow(request.Goal,available,completed,profile,Set,ct);
                if(proposed==null||!UiHandoffAllowed(pid))return new(false,completed.Count==0?"Не найдено однозначное разрешённое действие. Нажатия не было.":"Подтверждённых шагов: "+completed.Count+". Модель не предложила следующий шаг; итог задачи не подтверждён.");
                await model.Pause(Set);ct.ThrowIfCancellationRequested();if(!UiHandoffAllowed(pid))return new(false,GuestMcp.Denied);
                if(history!=null)history.Text+="\n\nШаг "+(step+1)+": «"+proposed.Name+"». После подтверждения вернитесь фокусом в исследованное окно в течение 8 секунд.";
                activityStage="Ожидаем подтверждения";
                explorationConsent=new(TaskCreationOptions.RunContinuationsAsynchronously);
                bool approved=false;
                try{UpdateButtons();approved=await explorationConsent.Task.WaitAsync(TimeSpan.FromSeconds(30),ct);}catch(TimeoutException){}finally{explorationConsent=null;UpdateButtons();}
                if(!approved||!UiHandoffAllowed(pid))return new(false,"Цепочка остановлена. Подтверждённых шагов: "+completed.Count+".");
                activityStage="Выполняем шаг "+(step+1);SyncActivityNotice();
                var result=await Task.Run(()=>GuestUiaIsolation.Invoke(target,snap,proposed,Allowed,ct),ct);
                if(history!=null)history.Text+="\n\n"+result.Message;
                if(!result.Ok)return new(false,"Действие не подтверждено; цепочка остановлена. "+result.Message);
                used.Add(GuestWindowExplorer.Key(proposed));completed.Add(proposed.Name);
                // A verified child dialog is a terminal result until a separate adapter permits its controls.
                if(proposed.Kind=="button")return new(true,result.Message);
            }
            return new(false,"Достигнут лимит цепочки. Подтверждённых шагов: "+completed.Count+". Итог задачи требует проверки.");
        }catch(OperationCanceledException){throw;}catch{return new(false,"Не удалось подтвердить исследование или действие. Автоматического повтора не было.");}
        finally{explorationConsent=null;uiTargetPid=0;explorationRunning=false;window.Topmost=oldTop;UpdateButtons();}
    }
    async Task<GuestActionResult> RunPeripheral(GuestAction action,CancellationToken ct){
        peripheralRunning=true;
        try{
            await model.Pause(Set);ct.ThrowIfCancellationRequested();if(!CanPlan()||!peripheralChanges)return new(false,GuestMcp.Denied);
            bool Check(){
                var result=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Dispatcher.UIThread.Post(()=>result.TrySetResult(peripheralRunning&&peripheralChanges&&CanPlan()));
                try{return result.Task.WaitAsync(TimeSpan.FromSeconds(1),ct).GetAwaiter().GetResult();}catch{return false;}
            }
            return await Task.Run(()=>GuestPeripheral.Run(action,Check,ct),ct);
        }finally{peripheralRunning=false;}
    }
    async Task<bool> ConfirmDisplay(CancellationToken ct){
        if(!displayChanges||!CanPlan()||widget==null)return false;
        PlaceChat();displayConsent=new(TaskCreationOptions.RunContinuationsAsynchronously);
        if(history!=null)history.Text+="\n\nНовый режим применён временно. Если всё видно, нажмите «Сохранить». Иначе прежний режим будет восстановлен.";
        try{UpdateButtons();return await displayConsent.Task.WaitAsync(ct);}
        finally{displayConsent=null;UpdateButtons();}
    }
    async Task<GuestActionResult> RunDisplay(GuestAction action,CancellationToken ct){
        displayRunning=true;
        try{
            await model.Pause(Set);ct.ThrowIfCancellationRequested();
            return await GuestDisplayPreview.Run(action.Value,()=>displayChanges&&CanPlan(),ConfirmDisplay,ct);
        }finally{displayRunning=false;}
    }
    void ClearAction(){pendingAction=null;pendingUntil=default;displayConsent?.TrySetResult(false);explorationConsent?.TrySetResult(false);UpdateButtons();}
    async Task RunAction(){
        var action=pendingAction;if(action==null||working||unloading)return;var expires=pendingUntil;ClearAction();if(DateTimeOffset.UtcNow>=expires)return;
        if(!CanExecute(action)){if(history!=null)history.Text+="\n\nF5 · AI: "+GuestMcp.Denied;return;}
        working=true;ActionRunning=true;activityStage="Выполняем действие";active=new();UpdateButtons();
        try{var result=action.Name==GuestFaceitRepair.ActionName?await GuestFaceitRepair.Run(action,()=>CanExecute(action),active.Token):action.Name.StartsWith("lan_",StringComparison.Ordinal)?await GameAction(action):action.Name=="guest_idea"?await SendIdea(action):action.Name is "ticket_create" or "ticket_status"?await Ticket(action):action.Name==GuestScenarioClient.GraphPlaybackAction?await RunSignedGraph(action,active.Token):action.Name==GuestScenarioClient.PlaybackAction?await RunSignedScenario(action,active.Token):action.Name==GuestWindowExplorer.ActionName?await RunExplorer(action,active.Token):GuestPlanner.IsPeripheral(action.Name)?await RunPeripheral(action,active.Token):action.Name==GuestPlanner.DisplayPreview?await RunDisplay(action,active.Token):GuestPlanner.IsUi(action.Name)?await RunUi(action,active.Token):GuestPlanner.IsPlanned(action.Name)?await RunAudio(action,active.Token):await mcp.Invoke(action,networkTools,()=>CanExecute(action),active.Token);if(GuestPlanner.IsPlanned(action.Name)||action.Name==GuestWindowExplorer.ActionName||GuestScenarioClient.IsPlayback(action.Name)){lastUiResult=result.Message;lastUiResultAt=DateTimeOffset.UtcNow;}if(history!=null)history.Text+="\n\nF5 · AI: "+result.Message;}
        catch(OperationCanceledException){}catch{if(history!=null)history.Text+="\n\nF5 · AI: "+GuestPrompt.UnknownReply;}
        finally{working=false;ActionRunning=false;active.Dispose();active=null;UpdateButtons();}
    }
    // A non-activating activity card, distinct from admin notifications. Never keep it alive at idle.
    internal static bool ActivityVisible(bool stopping,bool guestEnabled,bool guestWorking,bool guestPreparing,bool guestUnloading,bool maintenance)=>!stopping&&(maintenance||guestEnabled&&(guestWorking||guestPreparing||guestUnloading));
    internal void MaintenanceActivity(bool running){if(maintenanceActive==running)return;maintenanceActive=running;SyncActivityNotice();}
    void SyncActivityNotice(){
        bool visible=ActivityVisible(stopping,enabled,working,preparing,unloading,maintenanceActive)&&!(noticeCentral&&notice?.WindowState==WindowState.Maximized);
        if(!visible){if(activityNotice is {} old){activityNotice=null;activityText=null;old.Close();}return;}
        string message=maintenanceActive?"Выполняется обслуживание ПК":explorationConsent!=null||displayConsent!=null?"Ожидаем подтверждения":unloading?"Освобождаем ресурсы":preparing?"Подготавливаем помощника":activityStage;
        if(activityNotice==null){
            var w=WindowBase(322,108,true);w.ShowActivated=false;w.Focusable=false;
            var header=Text("F5 · Агент работает",16);header.Foreground=Violet;
            activityText=Text(message,13);
            w.Content=Card(new StackPanel{Spacing=7,Children={header,activityText,new ProgressBar{Height=3,IsIndeterminate=true}}},14);
            activityNotice=w;w.Closed+=(_,_)=>{if(ReferenceEquals(activityNotice,w)){activityNotice=null;activityText=null;}};
            w.Show();GuestFloating.NoActivate(w);Place(w,top:true);
            if(notice?.IsVisible==true&&!noticeCentral){var p=w.Position;var scale=w.Screens.Primary?.Scaling??1;w.Position=GuestFloating.Fit(w,new PixelPoint(p.X,p.Y+(int)Math.Ceiling(196*scale)));}
        }
        if(activityText!=null)activityText.Text=message;
        // Position once on creation; never reset a user-moved notification on a heartbeat.
    }
    void ShowNotice(GuestNotice n){
        var central=n.Kind=="center";var w=WindowBase(central?540:360,central?300:180,true);notice=w;noticeCentral=central;w.ShowActivated=central;
        var sender=Text("Администратор",19);sender.Foreground=Violet;var grip=new Border{Child=sender,Background=Brushes.Transparent,Padding=new Thickness(0,4)};
        if(!central)GuestFloating.Drag(w,grip,p=>toastAnchor=p,dismiss:()=>w.Close());
        var hint=Text(central?"Сообщение · 5 секунд":"Перетащите или смахните за край",12);var message=Text(n.Text,17);
        var close=Btn("Закрыть",()=>w.Close());close.IsEnabled=!central;var panel=new StackPanel{Spacing=12,Children={grip,hint,new ScrollViewer{MaxHeight=180,Content=message},close}};var card=Card(panel);
        var overlay=new Grid{Background=Brush.Parse("#A010101A")};card.Width=central?520:double.NaN;card.HorizontalAlignment=central?HorizontalAlignment.Center:HorizontalAlignment.Stretch;card.VerticalAlignment=central?VerticalAlignment.Center:VerticalAlignment.Stretch;overlay.Children.Add(card);w.Content=central?overlay:card;
        bool released=!central;var deadline=new DispatcherTimer{Interval=TimeSpan.FromSeconds(central?30:5)};deadline.Tick+=(_,_)=>{deadline.Stop();released=true;w.Close();};
        w.Closing+=(_,e)=>{if(!released&&!stopping)e.Cancel=true;};
        w.Closed+=(_,_)=>{deadline.Stop();toastWatcher.Stop();if(ReferenceEquals(notice,w)){notice=null;noticeCentral=false;guestTimer.Obscure(false);}SyncActivityNotice();};w.KeyDown+=(_,e)=>{if(!released){e.Handled=true;return;}if(e.Key==Key.Escape)w.Close();};w.Deactivated+=(_,_)=>{if(central&&released)w.Close();};
        if(central)guestTimer.Obscure(true);
        w.Show();if(central){w.WindowState=WindowState.Maximized;w.Activate();_ = Release();}else{
            GuestFloating.NoActivate(w);if(toastAnchor is {} p)w.Position=GuestFloating.Fit(w,p);else Place(w,top:true);toastWatcher.Start();
        }
        deadline.Start();SyncActivityNotice();
        async Task Release(){await Task.Delay(5000);if(!ReferenceEquals(notice,w))return;released=true;close.IsEnabled=true;hint.Text="Щёлкните вне окна, чтобы закрыть";w.Content=null;overlay.Children.Clear();w.Content=card;w.WindowState=WindowState.Normal;w.Width=540;w.Height=300;Place(w,center:true);guestTimer.Obscure(false);SyncActivityNotice();}
    }
    public async Task Stop(){stopping=true;animationEpoch++;chatAnimating=false;SyncActivityNotice();desktopTimer.Stop();toastWatcher.Stop();guestTimer.Stop();preparation?.Cancel();extraCancel?.Cancel();widget?.Close();notice?.Close();await Suspend();}
}
