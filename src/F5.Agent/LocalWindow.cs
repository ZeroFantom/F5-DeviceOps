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
/// <summary>Главное окно Agent: построение интерфейса и общий жизненный цикл.</summary>
/// <remarks>Функциональные области вынесены в partial-файлы. Состояние и порядок инициализации полей сохранены.</remarks>
internal sealed partial class LocalWindow : Window {
    static readonly IBrush Canvas=NeonUi.Canvas,Surface=NeonUi.Surface,Violet=NeonUi.Violet,Accent=NeonUi.Violet,Ink=NeonUi.Ink,Muted=NeonUi.Muted,Green=NeonUi.Green,Line=NeonUi.Line;
    readonly IClassicDesktopStyleApplicationLifetime desktop;
    readonly string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps","agent");
    
    readonly CancellationTokenSource lifetime=new();Task? hintLoop;
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(10)};
    readonly UsageCollector usageCollector=new();
    readonly TextBlock status=Label("Ожидание подключения",12,Muted), stage=Label("Готов к работе",13,Ink), detail=Label("Нет активных заданий",14,Muted), inventory=Label("Устройства ещё не проверены",14,Ink);
    readonly TextBlock overviewConnection=Label("Ожидание",18,Muted),overviewEndpoint=Label("Сервер ещё не определён",12,Muted),
        overviewLastSeen=Label("Последний обмен: —",12,Muted),overviewDevices=Label("—",22,Ink),
        overviewDeviceNote=Label("Ожидание инвентаризации",12,Muted),overviewActivity=Label("Готов к работе",18,Ink);
    DateTimeOffset? lastHeartbeatSuccess;
    readonly ProgressBar progress=new(){Minimum=0,Maximum=100,Height=5,IsVisible=false};
    readonly StackPanel nav=new(){Spacing=3}, page=new(){Spacing=10};
    readonly LocalUsageChart usageChart=new(){Height=105};
    readonly StackPanel overviewPeripheralRows=new(){Spacing=5};
    Snapshot? overviewInventory;
    readonly TextBlock usageLabel=Label("Нет свежих замеров игр и лаунчеров",12,Muted),overviewPin=Label("Заблокирован",18,Muted);
    readonly ScrollViewer pageScroll;
    string? currentPage;
    readonly Dictionary<string,Control> pages=new();
    readonly Dictionary<string,Button> navigationButtons=new();
    readonly ComboBox[] checks=DeviceTests.Names.Select(_=>new ComboBox{ItemsSource=new[]{"Не проверено","Исправно","Неисправно"},SelectedIndex=0,MinWidth=185}).ToArray();
    readonly TextBlock rgbWatchLabel=Label("Наблюдение RGB: ожидание данных",13,Muted);
    RgbWatch? rgbWatch;DateTimeOffset rgbSent;
    readonly RgbRecovery rgbRecovery=new();readonly TextBlock rgbRecoveryLabel=Label("Автовосстановление выключено",13,Muted);
    AiRuntime? aiRuntime;DateTimeOffset aiSent,nextAiProbe;Task<AiRuntime>? aiProbe;
    readonly CheckBox allowRgb=new(){Content="Разрешить удалённую подсветку в этом сеансе"}, allowClose=new(){Content="Разрешить удалённое закрытие окон в этом сеансе"};
    readonly TextBlock software=Label("Получите снимок программ и игр",14,Muted),logStatus=Label("Журнал ещё не открыт",13,Muted);
    readonly PagedInspector<InspectorItem> softwareList=new(x=>x.Name,x=>x.Description,x=>x.Group,x=>x.Description+" "+x.State);
    readonly PagedInspector<InspectorItem> gameList=new(x=>x.Name,x=>x.Description,x=>x.Group);
    readonly PagedInspector<InspectorItem> deviceList=new(x=>x.Name,x=>x.Description,x=>x.Group,x=>x.Description+" "+x.State);
    readonly PagedInspector<InspectorItem> logs=new(x=>x.Name,x=>x.Description,x=>x.Group);
    readonly PagedInspector<LiveProcess> processesList=new(x=>x.Name,x=>$"{x.Name} · PID {x.Pid} · {x.MemoryBytes/1048576d:F0} МиБ"+(x.CanClose?" · можно закрыть":""),x=>x.CanClose?"Доступные окна":"Остальные процессы",x=>$"{x.Name} {x.Pid}",x=>x.MemoryBytes,"Память");
    readonly CheckBox confirmClose=new(){Content="Подтверждаю закрытие выбранного окна"};
    CancellationTokenSource adminActions=new();readonly ResultRetry resultRetry=new();
    readonly GuestExperience guest; readonly EventJournal journal;
    WindowsSessionBoundary? sessionBoundary;bool desktopAvailable=true; Settings? cfg; Snapshot? snapshot, sent; DateTimeOffset sentAt,lastScan; bool sentRgb,delta,busy,localBusy,connected,exiting,wake,testing,remoteJobPending,desktopJobPending; Job? active,serviceJob; JobResult? pending; Task<JobResult>? work; Task<Snapshot>? scanWork; TrayIcon? tray; Border shell=null!; string? localStage; int? localPercent; WindowState beforeFull;
    readonly Button submit,decline;
    TransferPanel? transfers;
    readonly Grid adminBody; readonly Border pinOverlay; readonly TextBox pinBox=new(){PasswordChar='●',MaxLength=10,Watermark="6–10 цифр"}; readonly TextBlock pinHint=Label("Единый PIN клуба задаётся в F5 Server.",13,Muted); readonly TextBlock pinConnection=Label("● Ожидание подключения",12,Muted);
    string? adminSession; DateTimeOffset adminExpires,testResumeUntil; bool pinConfigured,checkingPin,transferPending; int lockEpoch;
    public LocalWindow(IClassicDesktopStyleApplicationLifetime desktop){
        this.desktop=desktop;Title="F5 DeviceOps / "+Environment.MachineName;Width=1240;Height=780;MinWidth=640;MinHeight=400;WindowStartupLocation=WindowStartupLocation.CenterScreen;SystemDecorations=SystemDecorations.None;Background=Brushes.Transparent;TransparencyLevelHint=[WindowTransparencyLevel.Transparent];
        Directory.CreateDirectory(folder);journal=new EventJournal(Path.Combine(folder,"journal"),code=>WriteLog("Local event journal: "+code));guest=new GuestExperience(SendGuest,folder,()=>!exiting&&connected&&!Unlocked&&!checkingPin&&!remoteJobPending&&!desktopJobPending&&active==null&&serviceJob==null&&!localBusy,ReceiveModelPart);
        guest.OpenAdministrator=Reveal;
        var root=new Grid{RowDefinitions=new RowDefinitions("52,*,Auto")};shell=new Border{Background=Canvas,CornerRadius=new CornerRadius(18),BorderBrush=Line,BorderThickness=new Thickness(1),ClipToBounds=true,Child=root};Content=shell;
        var head=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),Margin=new Thickness(10,0,10,0),Background=Brushes.Transparent};
        var dragRegion=new Border{Background=Brushes.Transparent,Padding=new Thickness(12,0),Child=Label("F5 Agent   ·   "+Environment.MachineName,15,Ink)};
        if(dragRegion.Child is TextBlock title){title.VerticalAlignment=VerticalAlignment.Center;title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;}
        dragRegion.PointerPressed+=(_,e)=>{if(!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed||WindowState==WindowState.FullScreen)return;if(e.ClickCount==2){WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;e.Handled=true;return;}BeginMoveDrag(e);e.Handled=true;};
        head.Children.Add(dragRegion);
        Button Caption(string glyph,string tip,Action action){var b=new Button{Content=glyph,Width=32,Height=28,MinWidth=0,MinHeight=0,Padding=new Thickness(0),CornerRadius=new CornerRadius(8),FontSize=14,Background=Surface,Foreground=Ink,BorderThickness=new Thickness(0),HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center};ToolTip.SetTip(b,tip);b.Click+=(_,_)=>action();return b;}
        var chrome=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5,VerticalAlignment=VerticalAlignment.Center};
        chrome.Children.Add(Caption("🔒","Выйти из режима администратора и вернуться к гостю",()=>{LockAdmin();if(guest.HasGuestSession&&guest.GuestEntryAvailable)guest.OpenLan();}));chrome.Children.Add(Caption("−","Свернуть",MinimizeToTray));
        var maximize=Caption("□","Развернуть или восстановить",()=>{WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;});chrome.Children.Add(maximize);
        var close=Caption("×","Закрыть в трей",MinimizeToTray);close.Foreground=Brush.Parse("#FF9EAC");chrome.Children.Add(close);
        PropertyChanged+=(_,e)=>{if(e.Property==WindowStateProperty)maximize.Content=WindowState==WindowState.Maximized?"❐":"□";};
        Grid.SetColumn(chrome,1);head.Children.Add(chrome);root.Children.Add(head);
        var body=new Grid{ColumnDefinitions=new ColumnDefinitions("192,*")};adminBody=body;Grid.SetRow(body,1);root.Children.Add(body);var left=new StackPanel{Margin=new Thickness(10),Spacing=10};left.Children.Add(Label("УПРАВЛЕНИЕ ПК",10,Muted));left.Children.Add(Label(Environment.MachineName,17,Ink));left.Children.Add(nav);body.Children.Add(new Border{Background=Surface,CornerRadius=new CornerRadius(16),Margin=new Thickness(10,4,0,4),Child=new ScrollViewer{Content=left,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled}});pageScroll=new ScrollViewer{Content=page,Margin=new Thickness(20,12,20,10),HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled};Grid.SetColumn(pageScroll,1);body.Children.Add(pageScroll);
        var footer=new StackPanel{Spacing=5,Margin=new Thickness(18,8,18,10),MinHeight=38};var labels=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*"),ColumnSpacing=12};stage.TextAlignment=TextAlignment.Right;stage.MaxLines=2;stage.TextTrimming=TextTrimming.CharacterEllipsis;status.MaxLines=2;status.TextTrimming=TextTrimming.CharacterEllipsis;labels.Children.Add(status);Grid.SetColumn(stage,1);labels.Children.Add(stage);footer.Children.Add(labels);footer.Children.Add(progress);Grid.SetRow(footer,2);root.Children.Add(footer);
        var pinPanel=new StackPanel{Spacing=10,MaxWidth=390};
        var brandMark=new Border{Width=46,Height=46,CornerRadius=new CornerRadius(14),Background=Accent,HorizontalAlignment=HorizontalAlignment.Left,Child=new TextBlock{Text="F5",FontSize=21,FontWeight=FontWeight.Bold,Foreground=Canvas,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
        pinPanel.Children.Add(brandMark);
        pinPanel.Children.Add(Label("F5 DEVICEOPS  /  LOCAL STATION",11,Violet));
        var pinTitle=Label("Вход в F5",25,Ink);pinTitle.FontWeight=FontWeight.SemiBold;pinPanel.Children.Add(pinTitle);
        pinPanel.Children.Add(Label(Environment.MachineName+"  ·  "+ReleaseVersion.Current,13,Muted));
        pinPanel.Children.Add(new Border{Background=Brush.Parse("#101522"),Padding=new Thickness(10,8),CornerRadius=new CornerRadius(10),Child=pinConnection});
        pinPanel.Children.Add(Label("Администратор · PIN-код",12,Muted));
        pinBox.MinHeight=40;pinBox.CornerRadius=new CornerRadius(10);pinPanel.Children.Add(pinBox);
        var unlockButton=Btn("Войти как администратор",Unlock,true,guard:false);unlockButton.HorizontalAlignment=HorizontalAlignment.Stretch;unlockButton.HorizontalContentAlignment=HorizontalAlignment.Center;unlockButton.Margin=new Thickness(0);pinPanel.Children.Add(unlockButton);
        pinPanel.Children.Add(pinHint);
        pinPanel.Children.Add(new Border{Height=1,Background=Line,Margin=new Thickness(0,4)});
        pinPanel.Children.Add(Label("Гость · ник и пароль. Действующий профиль сохраняется при входе администратора.",12,Muted));
        var guestButton=Btn("Вернуться к гостю / вход и регистрация",async()=>{if(!guest.GuestEntryAvailable){pinHint.Text="Гостевой режим отключён или нет связи.";return;}LockAdmin();guest.OpenLan();await Task.CompletedTask;},guard:false);guestButton.HorizontalAlignment=HorizontalAlignment.Stretch;guestButton.HorizontalContentAlignment=HorizontalAlignment.Center;guestButton.Margin=new Thickness(0);pinPanel.Children.Add(guestButton);
        pinPanel.Children.Add(Label("Станция подключается через службу F5. Если установка ещё не завершена, дождитесь автоматического подключения.",12,Muted));
        var hubButton=Btn("Гостевой режим · Game Hub",async()=>{LockAdmin();if(!guest.LanAvailable){if(guest.GuestEntryAvailable)guest.OpenLan();else pinHint.Text="Гостевой режим отключён или нет связи.";return;}await guest.OpenGameHub(this);},guard:false);hubButton.HorizontalAlignment=HorizontalAlignment.Stretch;hubButton.HorizontalContentAlignment=HorizontalAlignment.Center;hubButton.Margin=new Thickness(0);pinPanel.Children.Add(hubButton);
        pinBox.KeyDown+=async(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;await Unlock();}};
        var pinCard=new Border{MaxWidth=440,Margin=new Thickness(16),Padding=new Thickness(22),BorderThickness=new Thickness(1),BorderBrush=Line,CornerRadius=new CornerRadius(20),Background=Surface,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Child=pinPanel};
        pinOverlay=new Border{Background=new LinearGradientBrush{StartPoint=new RelativePoint(0,0,RelativeUnit.Relative),EndPoint=new RelativePoint(1,1,RelativeUnit.Relative),GradientStops=new GradientStops{new GradientStop(Color.Parse("#201A37"),0),new GradientStop(Color.Parse("#0B0E16"),.6),new GradientStop(Color.Parse("#10212A"),1)}},Child=new ScrollViewer{Content=pinCard,VerticalAlignment=VerticalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center}};
        Grid.SetRow(pinOverlay,1);Grid.SetRowSpan(pinOverlay,2);root.Children.Add(pinOverlay);
        var overview=New("Обзор");
        overview.Children.Add(NeonUi.Panel(new StackPanel{Spacing=4,Children={Label("ЛОКАЛЬНАЯ СТАНЦИЯ  /  v"+ReleaseVersion.Current,11,Muted),Label(Environment.MachineName,25,Ink),Label("Состояние и быстрый переход к функциям",12,Muted)}},NeonUi.Gradient("#443071","#182B50"),14));
        var healthGrid=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*"),ColumnSpacing=10,RowSpacing=10};
        var connectionCard=OverviewCard("Сеть",overviewConnection,overviewEndpoint,overviewLastSeen);healthGrid.Children.Add(connectionCard);
        var devicesCard=OverviewCard("Устройства",overviewDevices,overviewDeviceNote);Grid.SetColumn(devicesCard,1);healthGrid.Children.Add(devicesCard);
        var pinStatusCard=OverviewCard("PIN",overviewPin);var activityCard=OverviewCard("Обслуживание",overviewActivity,detail);
        Grid.SetRow(pinStatusCard,1);Grid.SetRow(activityCard,1);Grid.SetColumn(activityCard,1);healthGrid.Children.Add(pinStatusCard);healthGrid.Children.Add(activityCard);healthGrid.RowDefinitions=new RowDefinitions("Auto,Auto");
        int layoutColumns=0;
        void AdaptLayout(double width){
            var compact=width<900;var columns=compact?1:width>=1180?4:2;
            if(layoutColumns==columns)return;layoutColumns=columns;
            body.ColumnDefinitions=new ColumnDefinitions(compact?"154,*":"192,*");
            pageScroll.Margin=compact?new Thickness(12,10):new Thickness(18,10,18,8);
            healthGrid.ColumnDefinitions=new ColumnDefinitions(string.Join(",",Enumerable.Repeat("*",columns)));
            healthGrid.RowDefinitions=new RowDefinitions(string.Join(",",Enumerable.Repeat("Auto",(4+columns-1)/columns)));
            var cards=new[]{connectionCard,devicesCard,pinStatusCard,activityCard};
            for(int i=0;i<cards.Length;i++){Grid.SetColumn(cards[i],i%columns);Grid.SetRow(cards[i],i/columns);}
        }
        SizeChanged+=(_,_)=>AdaptLayout(Bounds.Width);
        Opened+=(_,_)=>{Ui.FitWindow(this);AdaptLayout(Width);};
        overview.Children.Add(healthGrid);
        var openDevices=Btn("Открыть периферию",()=>{Navigate("Периферия");return Task.CompletedTask;});
        overview.Children.Add(NeonUi.Section("Подключённые устройства",new StackPanel{Spacing=7,Children={overviewPeripheralRows,openDevices}},"Периферия"));
        overview.Children.Add(NeonUi.Section("Активность игр и лаунчеров · 5 мин",new StackPanel{Spacing=6,Children={usageLabel,usageChart,Label("ЦП — фиолетовый · GPU — бирюзовый. Только наблюдаемые приложения, не загрузка всего ПК.",11,Muted)}},"Процессы"));
        var quick=new WrapPanel{Orientation=Orientation.Horizontal};
        quick.Children.Add(Btn("Тест периферии",async()=>{Navigate("Периферия");await OpenPeripheralHealth();},true));
        quick.Children.Add(Btn("ПО и игры",()=>{Navigate("ПО и игры");return Task.CompletedTask;}));
        quick.Children.Add(Btn("Подсветка",()=>{Navigate("Подсветка");return Task.CompletedTask;}));
        quick.Children.Add(Btn("Браузеры",()=>{Navigate("Браузеры");return Task.CompletedTask;}));
        quick.Children.Add(Btn("Обслуживание",()=>{Navigate("Обслуживание");return Task.CompletedTask;}));
        overview.Children.Add(NeonUi.Section("Быстрые действия",quick,"Обслуживание"));
        var devices=New("Периферия");devices.Children.Add(inventory);devices.Children.Add(deviceList.View);devices.Children.Add(Btn("Локальная диагностика периферии",OpenPeripheralHealth,true));devices.Children.Add(new Expander{Header="Дополнительные внешние тесты",Content=Btn("Открыть все четыре теста",OpenTests)});
        for(int i=0;i<checks.Length;i++){int index=i;var line=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*"),ColumnSpacing=10};var test=Btn(DeviceTests.Names[i],()=>{Open(DeviceTests.Urls[index]);return Task.CompletedTask;});test.HorizontalAlignment=HorizontalAlignment.Stretch;test.Margin=new Thickness(0);line.Children.Add(test);checks[i].MinWidth=0;checks[i].HorizontalAlignment=HorizontalAlignment.Stretch;Grid.SetColumn(checks[i],1);line.Children.Add(checks[i]);checks[i].SelectionChanged+=(_,_)=>RefreshActivity();devices.Children.Add(line);}
        submit=Btn("Завершить проверку",FinishTests,true);decline=Btn("Отклонить серверное задание",async()=>{if(active?.Kind=="device-test"){testing=false;pending=new("declined","Отклонено локальным оператором");await Tick();}});devices.Children.Add(submit);devices.Children.Add(decline);
        BuildLighting();
        BuildSoftware();
        BuildProcesses();
        BuildMaintenance();
        BuildJournal();
        BuildTransfer();
        BuildSettings();
        Navigate("Обзор");LockAdmin();TryLoadRegistration();
        sessionBoundary=new WindowsSessionBoundary(available=>Dispatcher.UIThread.Post(()=>{if(exiting)return;desktopAvailable=available;LockAdmin();guest.SetDesktopSessionAvailable(available);if(!available)MinimizeToTray();}));
        if(!sessionBoundary.Start())WriteLog("Windows session notifications unavailable; club session state remains unverified.");
        timer.Tick+=async(_,_)=>{if(!Unlocked&&adminSession!=null)LockAdmin();if(!Unlocked&&testing&&testResumeUntil!=default&&DateTimeOffset.UtcNow>=testResumeUntil){testing=false;testResumeUntil=default;foreach(var check in checks)check.SelectedIndex=0;if(active?.Kind=="device-test")pending=new("declined","Не возобновлена проверка в административном сеансе за 5 минут");}await Tick();};timer.Start();Opened+=async(_,_)=>await Tick();Closing+=(_,e)=>{if(e.CloseReason is Avalonia.Controls.WindowCloseReason.OSShutdown or Avalonia.Controls.WindowCloseReason.ApplicationShutdown){StopForShutdown();return;}e.Cancel=true;MinimizeToTray();};KeyDown+=(_,e)=>{if(e.Key==Key.Escape&&WindowState==WindowState.FullScreen){WindowState=beforeFull;e.Handled=true;}};
        Deactivated+=(_,_)=>Dispatcher.UIThread.Post(()=>{if(!IsActive&&recoveryDialog?.IsActive!=true&&peripheralHealthDialog?.IsActive!=true&&(adminSession!=null||checkingPin))LockAdmin();});PropertyChanged+=(_,e)=>{if(e.Property==WindowStateProperty){shell.CornerRadius=WindowState==WindowState.Normal?new CornerRadius(18):new CornerRadius(0);if(WindowState==WindowState.Minimized&&!exiting){LockAdmin();if(tray!=null)Dispatcher.UIThread.Post(()=>{if(!exiting&&WindowState==WindowState.Minimized)MinimizeToTray();});}}if(e.Property==IsVisibleProperty&&!IsVisible)LockAdmin();};RefreshActivity();
    }
    static Border OverviewCard(string title,params Control[] content){
        var stack=new StackPanel{Spacing=5};stack.Children.Add(NeonUi.IconLabel(title,Label(title,12,Muted)));foreach(var child in content)stack.Children.Add(child);
        return NeonUi.Panel(stack,NeonUi.Gradient("#222A46","#181E34"),12);
    }
    void RefreshOverview(){
        overviewConnection.Text=connected?"В сети":cfg==null?"Ожидание настройки":"Переподключение";
        overviewConnection.Foreground=connected?Green:cfg==null?Muted:Violet;
        overviewEndpoint.Text=cfg!=null&&Uri.TryCreate(cfg.Server,UriKind.Absolute,out var origin)?origin.Authority:"Сервер ещё не определён";
        overviewLastSeen.Text=lastHeartbeatSuccess is {} t?"Последний обмен: "+t.ToLocalTime().ToString("HH:mm:ss"):"Последний обмен: —";
        overviewDevices.Text=snapshot?.InventoryError!=null?"—":snapshot?.Devices.Length.ToString()??"—";
        overviewDeviceNote.Text=snapshot==null?"Ожидание инвентаризации":snapshot.InventoryError!=null?"Проверка не завершена":"Последняя проверка: "+lastScan.ToLocalTime().ToString("HH:mm:ss");
        if(!ReferenceEquals(overviewInventory,snapshot)||overviewPeripheralRows.Children.Count==0){overviewInventory=snapshot;overviewPeripheralRows.Children.Clear();
            foreach(var (label,classes) in new[]{("Клавиатура",new[]{"Keyboard"}),("Мышь",new[]{"Mouse"}),("Аудио",new[]{"AudioEndpoint","MEDIA"}),("Дисплей",new[]{"Monitor"})}){
                var devices=snapshot?.Devices.Where(d=>classes.Contains(d.Class,StringComparer.OrdinalIgnoreCase)).ToArray()??[];
                var title=Label(label,13,Ink);var observed=snapshot==null||snapshot.InventoryError!=null?"Нет данных":devices.Length==0?"Не обнаружено":string.Join(" · ",devices.Take(2).Select(d=>d.Name))+(devices.Length>2?" +"+(devices.Length-2):"");
                var info=Label(observed,12,Muted);info.MaxLines=1;info.TextTrimming=TextTrimming.CharacterEllipsis;ToolTip.SetTip(info,observed);
                var line=new Grid{ColumnDefinitions=new ColumnDefinitions("105,*"),ColumnSpacing=10};line.Children.Add(title);Grid.SetColumn(info,1);line.Children.Add(info);overviewPeripheralRows.Children.Add(line);
            }
        }
        overviewActivity.Text=stage.Text??"Готов к работе";overviewPin.Text=Unlocked?"Подтверждён":"Заблокирован";overviewPin.Foreground=Unlocked?Green:Muted;
    }
    static TextBlock Label(string text,double size,IBrush brush)=>new(){Text=text,FontSize=size,Foreground=brush,TextWrapping=TextWrapping.Wrap};
    Button Btn(string label,Func<Task> run,bool primary=false,bool guard=true){var b=Ui.ActionButton(label,primary,wrap:true);bool executing=false;
        b.Click+=async(_,_)=>{if(executing)return;executing=true;try{if(guard)RequirePin();await run();}catch(Exception e){stage.Text=e.Message;WriteLog(e.GetType().Name);}finally{executing=false;}};return b;}
    Window? recoveryDialog;CancellationTokenSource? recoveryAutomation;
    StackPanel New(string name){var panel=new StackPanel{Spacing=10};var heading=Label(name,23,Ink);heading.FontWeight=FontWeight.SemiBold;panel.Children.Add(heading);pages.Add(name,panel);var item=Btn(name,()=>{Navigate(name);return Task.CompletedTask;});item.Content=NeonUi.IconLabel(name,Label(name,13,Ink));item.Padding=new Thickness(10,7);item.Margin=new Thickness(0);item.HorizontalAlignment=HorizontalAlignment.Stretch;item.HorizontalContentAlignment=HorizontalAlignment.Left;item.BorderThickness=new Thickness(0);navigationButtons.Add(name,item);nav.Children.Add(item);return panel;}
    void Navigate(string name){if(currentPage==name)return;currentPage=name;foreach(var (key,item) in navigationButtons){var selected=key==name;item.Background=selected?NeonUi.Selected():Brushes.Transparent;item.Foreground=selected?Violet:Muted;item.FontWeight=selected?FontWeight.SemiBold:FontWeight.Normal;}page.Children.Clear();page.Children.Add(pages[name]);pageScroll.Offset=default;if(IsVisible&&Unlocked)NeonUi.Animate(pages[name]);refreshBrowserModes?.Invoke();}
    internal bool HasTray=>tray!=null;
    internal void InitTray(){try{using var stream=typeof(LocalWindow).Assembly.GetManifestResourceStream("F5.Agent.f5.ico");if(stream==null)return;tray=new TrayIcon{Icon=new WindowIcon(stream),ToolTipText="F5 DeviceOps",IsVisible=true};var menu=new NativeMenu();var open=new NativeMenuItem("Открыть F5 Agent");open.Click+=(_,_)=>Reveal();menu.Items.Add(open);var hide=new NativeMenuItem("Свернуть в трей");hide.Click+=(_,_)=>MinimizeToTray();menu.Items.Add(hide);tray.Menu=menu;tray.Clicked+=(_,_)=>Reveal();TrayIcon.SetIcons(Avalonia.Application.Current!,new TrayIcons{tray});}catch{tray=null;}}
    internal void Reveal(){if(!Dispatcher.UIThread.CheckAccess()){Dispatcher.UIThread.Post(Reveal);return;}if(exiting||!desktopAvailable)return;if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;if(!IsVisible)Show();Activate();}
    void MinimizeToTray(){if(exiting)return;LockAdmin();if(tray!=null){Hide();}else if(WindowState!=WindowState.Minimized){WindowState=WindowState.Minimized;}}
    void StopForShutdown(){if(exiting)return;exiting=true;desktopAvailable=false;lockEpoch++;adminSession=null;adminExpires=default;adminActions.Cancel();recoveryAutomation?.Cancel();sessionBoundary?.Dispose();sessionBoundary=null;timer.Stop();guest.SetDesktopSessionAvailable(false);lifetime.Cancel();if(tray!=null)tray.IsVisible=false;try{Lighting.ReleaseMouse();}catch{} _ = guest.Stop();}
    void Full(){if(WindowState!=WindowState.FullScreen)beforeFull=WindowState==WindowState.Minimized?WindowState.Normal:WindowState;Show();WindowState=WindowState.FullScreen;Activate();}
    static void Open(string target)=>Process.Start(new ProcessStartInfo(target){UseShellExecute=true});
    static void StartMode(string mode,bool elevated){var exe=Environment.ProcessPath!;if(mode=="--setup"){var kit=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5 DeviceOps",ReleaseVersion.Current,"agent","F5.Agent.exe");if(File.Exists(kit))exe=kit;}var start=new ProcessStartInfo(exe,mode){UseShellExecute=true};if(elevated)start.Verb="runas";Process.Start(start);}
    void WriteLog(string s){try{var path=Path.Combine(folder,"agent.log");if(File.Exists(path)&&new FileInfo(path).Length>1_000_000)File.Move(path,path+".old",true);File.AppendAllText(path,$"{DateTimeOffset.Now:u} {s}\n");}catch{}}
    static readonly Dictionary<string,string> SoftwareNames=new(){["nvidia"]="NVIDIA Driver",["nvidia-app"]="NVIDIA App",["ghub"]="Logitech G HUB",["msi"]="MSI Center",["zapret"]="Zapret",["warp"]="Cloudflare WARP",["fixnet"]="Fixnet",["steam"]="Steam",["epic"]="Epic Games",["riot"]="Riot Client",["battlenet"]="Battle.net",["tlauncher"]="TLauncher",["ea-app"]="EA app",["ubisoft"]="Ubisoft Connect",["gog"]="GOG GALAXY"};
    DesktopTaskResult? desktopPending; readonly HashSet<string> desktopDone=new(StringComparer.Ordinal);

}
