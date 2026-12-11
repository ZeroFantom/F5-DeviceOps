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
    static readonly IBrush Canvas=Brush.Parse("#101019"), Surface=Brush.Parse("#1B1A28"), Violet=Brush.Parse("#BCAEFF"), Accent=Brush.Parse("#BCAEFF"), Ink=Brush.Parse("#F0EFF7"), Muted=Brush.Parse("#B1AEC4"), Green=Brush.Parse("#79DBB8"), Line=Brush.Parse("#353246");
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
    readonly StackPanel nav=new(){Spacing=5}, page=new(){Spacing=16};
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
        this.desktop=desktop;Title="F5 DeviceOps / "+Environment.MachineName;Width=1060;Height=740;MinWidth=790;MinHeight=540;WindowStartupLocation=WindowStartupLocation.CenterScreen;SystemDecorations=SystemDecorations.None;Background=Brushes.Transparent;TransparencyLevelHint=[WindowTransparencyLevel.Transparent];
        Directory.CreateDirectory(folder);journal=new EventJournal(Path.Combine(folder,"journal"),code=>WriteLog("Local event journal: "+code));guest=new GuestExperience(Send,folder,()=>!exiting&&connected&&!Unlocked&&!checkingPin&&!remoteJobPending&&!desktopJobPending&&active==null&&serviceJob==null&&!localBusy,ReceiveModelPart);
        guest.OpenAdministrator=Reveal;
        var root=new Grid{RowDefinitions=new RowDefinitions("52,*,54")};shell=new Border{Background=Canvas,CornerRadius=new CornerRadius(18),BorderBrush=Line,BorderThickness=new Thickness(1),ClipToBounds=true,Child=root};Content=shell;
        var head=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),Margin=new Thickness(10,0,10,0),Background=Brushes.Transparent};
        var dragRegion=new Border{Background=Brushes.Transparent,Padding=new Thickness(12,0),Child=Label("F5  /  DEVICEOPS     •     LOCAL STATION",14,Violet)};
        if(dragRegion.Child is TextBlock title)title.VerticalAlignment=VerticalAlignment.Center;
        dragRegion.PointerPressed+=(_,e)=>{if(!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed||WindowState==WindowState.FullScreen)return;if(e.ClickCount==2){WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;e.Handled=true;return;}BeginMoveDrag(e);e.Handled=true;};
        head.Children.Add(dragRegion);
        Button Caption(string glyph,string tip,Action action){var b=new Button{Content=glyph,Width=32,Height=28,MinWidth=0,MinHeight=0,Padding=new Thickness(0),CornerRadius=new CornerRadius(8),FontSize=14,Background=Surface,Foreground=Ink,BorderThickness=new Thickness(0),HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center};ToolTip.SetTip(b,tip);b.Click+=(_,_)=>action();return b;}
        var chrome=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5,VerticalAlignment=VerticalAlignment.Center};
        chrome.Children.Add(Caption("🔒","Выйти из режима администратора и вернуться к гостю",()=>{LockAdmin();if(guest.HasGuestSession&&guest.GuestEntryAvailable)guest.OpenLan();}));chrome.Children.Add(Caption("−","Свернуть",MinimizeToTray));
        var maximize=Caption("□","Развернуть или восстановить",()=>{WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;});chrome.Children.Add(maximize);
        var close=Caption("×","Закрыть в трей",MinimizeToTray);close.Foreground=Brush.Parse("#FF9EAC");chrome.Children.Add(close);
        PropertyChanged+=(_,e)=>{if(e.Property==WindowStateProperty)maximize.Content=WindowState==WindowState.Maximized?"❐":"□";};
        Grid.SetColumn(chrome,1);head.Children.Add(chrome);root.Children.Add(head);
        var body=new Grid{ColumnDefinitions=new ColumnDefinitions("228,*")};adminBody=body;Grid.SetRow(body,1);root.Children.Add(body);var left=new StackPanel{Margin=new Thickness(16),Spacing=14};left.Children.Add(Label("СТАНЦИЯ",11,Muted));left.Children.Add(Label(Environment.MachineName,20,Ink));left.Children.Add(nav);body.Children.Add(new Border{Background=Surface,CornerRadius=new CornerRadius(16),Margin=new Thickness(10,4,0,4),Child=new ScrollViewer{Content=left,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled}});var scroll=new ScrollViewer{Content=page,Margin=new Thickness(26,12,26,10)};Grid.SetColumn(scroll,1);body.Children.Add(scroll);
        var footer=new StackPanel{Spacing=5,Margin=new Thickness(20,5,20,8)};var labels=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*")};labels.Children.Add(status);Grid.SetColumn(stage,1);labels.Children.Add(stage);footer.Children.Add(labels);footer.Children.Add(progress);Grid.SetRow(footer,2);root.Children.Add(footer);
        var pinPanel=new StackPanel{Spacing=13,MaxWidth=390};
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
        var pinCard=new Border{Width=420,MaxWidth=420,Margin=new Thickness(20),Padding=new Thickness(26),BorderThickness=new Thickness(1),BorderBrush=Line,CornerRadius=new CornerRadius(20),Background=Surface,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Child=pinPanel};
        pinOverlay=new Border{Background=new LinearGradientBrush{StartPoint=new RelativePoint(0,0,RelativeUnit.Relative),EndPoint=new RelativePoint(1,1,RelativeUnit.Relative),GradientStops=new GradientStops{new GradientStop(Color.Parse("#201A37"),0),new GradientStop(Color.Parse("#0B0E16"),.6),new GradientStop(Color.Parse("#10212A"),1)}},Child=new ScrollViewer{Content=pinCard,VerticalAlignment=VerticalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center}};
        Grid.SetRow(pinOverlay,1);Grid.SetRowSpan(pinOverlay,2);root.Children.Add(pinOverlay);
        var overview=New("Обзор");
        overview.Children.Add(new Border{CornerRadius=new CornerRadius(24),Padding=new Thickness(25),
            Background=new LinearGradientBrush{StartPoint=new RelativePoint(0,0,RelativeUnit.Relative),EndPoint=new RelativePoint(1,1,RelativeUnit.Relative),
                GradientStops=new GradientStops{new GradientStop(Color.Parse("#392D52"),0),new GradientStop(Color.Parse("#252035"),.64),new GradientStop(Color.Parse("#302B39"),1)}},
            Child=new StackPanel{Spacing=8,Children={Label("F5 DEVICEOPS  /  LOCAL STATION",11,Violet),Label(Environment.MachineName,34,Ink),Label("Рабочая станция  ·  v"+ReleaseVersion.Current,13,Muted)}}});
        var healthGrid=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*")};
        healthGrid.Children.Add(OverviewCard("Подключение",overviewConnection,overviewEndpoint,overviewLastSeen));
        var devicesCard=OverviewCard("Устройства",overviewDevices,overviewDeviceNote);devicesCard.Margin=new Thickness(6,0,0,0);Grid.SetColumn(devicesCard,1);healthGrid.Children.Add(devicesCard);
        overview.Children.Add(healthGrid);
        overview.Children.Add(OverviewCard("Текущая операция",overviewActivity,detail));
        var quick=new WrapPanel{Orientation=Orientation.Horizontal};
        quick.Children.Add(Btn("Проверить периферию →",async()=>{Navigate("Периферия");await OpenTests();},true));
        quick.Children.Add(Btn("ПО и игры",()=>{Navigate("ПО и игры");return Task.CompletedTask;}));
        quick.Children.Add(Btn("На весь экран",()=>{Full();return Task.CompletedTask;}));
        overview.Children.Add(Label("Быстрые действия",15,Muted));overview.Children.Add(quick);
        var devices=New("Периферия");devices.Children.Add(inventory);devices.Children.Add(deviceList.View);devices.Children.Add(Btn("Обновить список устройств",()=>Local("Инвентаризация",Scan),true));devices.Children.Add(Btn("Локальная диагностика периферии",OpenPeripheralHealth,true));devices.Children.Add(Btn("Открыть все четыре теста",OpenTests,true));
        for(int i=0;i<checks.Length;i++){int index=i;var line=new StackPanel{Orientation=Orientation.Horizontal,Spacing=10};line.Children.Add(Btn(DeviceTests.Names[i],()=>{Open(DeviceTests.Urls[index]);return Task.CompletedTask;}));line.Children.Add(checks[i]);checks[i].SelectionChanged+=(_,_)=>RefreshActivity();devices.Children.Add(line);}
        submit=Btn("Завершить проверку",FinishTests,true);decline=Btn("Отклонить серверное задание",async()=>{if(active?.Kind=="device-test"){testing=false;pending=new("declined","Отклонено локальным оператором");await Tick();}});devices.Children.Add(submit);devices.Children.Add(decline);
        var rgb=New("Подсветка");var color=new TextBox{Text="#F54927",MaxLength=7};var colors=new WrapPanel{Orientation=Orientation.Horizontal};foreach(var hex in new[]{"#F54927","#B3A0FF","#65DDAE","#20C8FF","#FFFFFF","#FF368C","#000000"}){var sw=Btn(hex,()=>{color.Text=hex;return Task.CompletedTask;});sw.Background=Brush.Parse(hex);sw.Foreground=hex is "#000000"?Ink:Canvas;colors.Children.Add(sw);}rgb.Children.Add(colors);rgb.Children.Add(color);foreach(var (kind,name) in new[]{("rgb-pc","Применить к ПК · Mystic Light SDK"),("rgb-mouse","Применить к мыши · G HUB SDK")})rgb.Children.Add(Btn(name,()=>Local("Применяем подсветку",async()=>{if(active!=null||serviceJob!=null)throw new InvalidOperationException("Дождитесь завершения задания");var selected=color.Text;var result=await Task.Run(()=>Maintenance.Run(new Job(Guid.NewGuid().ToString("N"),kind,DateTimeOffset.UtcNow,Color:selected)));detail.Text=result.Summary;WriteLog(result.Summary);journal.Add(result.State=="completed"?"local-rgb-applied":"local-rgb-failed");}),true));rgb.Children.Add(rgbWatchLabel);rgb.Children.Add(Label("SignalRGB · весь управляемый им парк устройств этого ПК. Использует установленную программу; не изменяет цвет отдельных зон.",13,Muted));var brightness=new TextBox{Text="50",MaxLength=3,Watermark="0–100"};rgb.Children.Add(brightness);
        rgb.Children.Add(Btn("SignalRGB · яркость",()=>Local("SignalRGB API",async()=>{if(active!=null||serviceJob!=null)throw new InvalidOperationException("ПК занят");if(!int.TryParse(brightness.Text,out var value)||value is <0 or >100)throw new InvalidOperationException("Яркость 0–100");detail.Text=await RgbLocal.Signal("brightness",value);journal.Add("local-rgb-applied");})));
        foreach(var (mode,label) in new[]{("on","SignalRGB · включить"),("off","SignalRGB · выключить")})rgb.Children.Add(Btn(label,()=>Local("SignalRGB API",async()=>{if(active!=null||serviceJob!=null)throw new InvalidOperationException("ПК занят");detail.Text=await RgbLocal.Signal(mode,0);journal.Add("local-rgb-applied");})));
        rgb.Children.Add(Label("OpenRGB · выберите устройство; только активный Direct Mode. Включите локальный SDK Server на порту 6742.",13,Muted));
        var sdkDevices=new ComboBox{MinWidth=220};OpenRgbSdk.Device[] sdkList=[];DateTimeOffset sdkAt=default;int sdkEpoch=-1;
        rgb.Children.Add(Btn("OpenRGB · обнаружить устройства",()=>Local("OpenRGB SDK",async()=>{
            if(active!=null||serviceJob!=null)throw new InvalidOperationException("ПК занят");
            sdkList=[];sdkDevices.ItemsSource=null;sdkEpoch=lockEpoch;
            var found=await OpenRgbSdk.List();if(!Unlocked||sdkEpoch!=lockEpoch)return;sdkList=found;sdkAt=DateTimeOffset.UtcNow;
            sdkDevices.ItemsSource=found.Select((d,i)=>$"{i+1}. {d.Public.Name} · {d.Public.Leds} LED · {d.Public.Mode}").ToArray();sdkDevices.SelectedIndex=-1;
            detail.Text=found.Length==0?"SDK доступен; устройств нет":"Выберите устройство из "+found.Length;
        })));
        rgb.Children.Add(sdkDevices);
        rgb.Children.Add(Btn("OpenRGB · применить цвет к выбранному",()=>Local("OpenRGB SDK",async()=>{
            if(active!=null||serviceJob!=null||sdkEpoch!=lockEpoch||DateTimeOffset.UtcNow-sdkAt>TimeSpan.FromMinutes(2)||sdkDevices.SelectedIndex<0||sdkDevices.SelectedIndex>=sdkList.Length)throw new InvalidOperationException("ПК занят или требуется заново выбрать устройство");
            var target=sdkList[sdkDevices.SelectedIndex];var epoch=lockEpoch;
            detail.Text=await OpenRgbSdk.Apply(target,color.Text??"",()=>Unlocked&&epoch==lockEpoch&&!exiting&&active==null&&serviceJob==null);
            journal.Add("local-rgb-applied");
        }),true));
        rgb.Children.Add(Label("Watchdog · повторный запуск только выбранного ранее работающего контроллера. Можно разрешить до блокировки PIN либо сохранить для текущего пользователя Windows. Без завершения процессов и установки ПО.",13,Muted));
        var recoveryChoice=new ComboBox{ItemsSource=new[]{"Logitech G HUB","OpenRGB"},SelectedIndex=0,MinWidth=200};rgb.Children.Add(recoveryChoice);var rememberRecovery=new CheckBox{Content="Сохранить разрешение между сеансами Windows и перезапусками агента"};rgb.Children.Add(rememberRecovery);
        rgb.Children.Add(Btn("Разрешить автовосстановление",()=>Local("RGB Watchdog",async()=>{
            if(active!=null||serviceJob!=null)throw new InvalidOperationException("ПК занят");
            var epoch=lockEpoch;var remember=rememberRecovery.IsChecked==true;var key=recoveryChoice.SelectedIndex==0?"ghub":"openrgb";
            var approved=await Task.Run(()=>RgbRecovery.Approve(key));
            if(!Unlocked||epoch!=lockEpoch)throw new InvalidOperationException("PIN-сеанс завершён");
            rgbRecovery.Arm(approved,remember);rgbRecoveryLabel.Text="Watchdog: "+key+(remember?" · сохранено":" · разрешён до блокировки PIN");rgbWatch=null;
        })));
        rgb.Children.Add(Btn("Отключить автовосстановление",()=>{rgbRecovery.Disable();rgbWatch=null;rgbRecoveryLabel.Text="Автовосстановление выключено";return Task.CompletedTask;}));
        rgb.Children.Add(rgbRecoveryLabel);
        rgb.Children.Add(allowRgb);
        var apps=New("ПО и игры");apps.Children.Add(Btn("Получить список ПО и игр",()=>Local("Получаем инвентаризацию",ReadSoftware),true));apps.Children.Add(software);apps.Children.Add(Label("Программы и лаунчеры",18,Ink));apps.Children.Add(softwareList.View);apps.Children.Add(Label("Установленные игры",18,Ink));apps.Children.Add(gameList.View);apps.Children.Add(Label("Источники обновлений · откроются в браузере этого ПК; автоматическая установка не выполняется.",13,Muted));var sourceButtons=new WrapPanel{Orientation=Orientation.Horizontal};foreach(var (kind,name) in new[]{("software-review-msi","MSI Center"),("software-review-warp","WARP"),("software-review-fixnet","Fixnet"),("launcher-review-steam","Steam"),("launcher-review-epic","Epic Games"),("launcher-review-riot","Riot Client"),("launcher-review-battlenet","Battle.net"),("launcher-review-tlauncher","TLauncher")})sourceButtons.Children.Add(Btn(name,()=>{if(LauncherReview.Url(kind) is {} url){Open(url);journal.Add("local-source-opened");}return Task.CompletedTask;}));apps.Children.Add(sourceButtons);
        apps.Children.Add(Label("Штатная проверка и восстановление",18,Ink));
        apps.Children.Add(Label("Только на свободной станции. Справка открывается локально; ремонт не запускается автоматически.",13,Muted));
        var repairButtons=new WrapPanel{Orientation=Orientation.Horizontal};
        foreach(var guide in GameRepairCatalog.Read())repairButtons.Children.Add(Btn("Проверка: "+guide.Name,()=>{RequirePin();Open(guide.SourceUrl);journal.Add("local-repair-guide-opened");return Task.CompletedTask;},true));
        apps.Children.Add(repairButtons);
        apps.Children.Add(Label("Пилот обновления Phasmophobia (Steam)",18,Ink));
        apps.Children.Add(Label("Только заранее назначенный сервером ПК и активная одиночная волна. Откройте отдельное окно игры с кнопкой Update, оставьте Agent активным. При неопределённости используйте Steam вручную.",13,Muted));
        var pilotConfirm=new CheckBox{Content="ПК свободен, загрузки не идут, подтверждаю однократный вызов обновления."};apps.Children.Add(pilotConfirm);
        apps.Children.Add(Btn("Пилот: запросить обновление Phasmophobia",async()=>{if(pilotConfirm.IsChecked!=true)throw new InvalidOperationException("Подтвердите свободную станцию и отсутствие загрузок.");pilotConfirm.IsChecked=false;await RunSteamUpdatePilot();},true));
        var processes=New("Процессы");processes.Children.Add(Btn("Обновить процессы",()=>Local("Читаем процессы",ReadProcesses),true));processes.Children.Add(processesList.View);processesList.SelectionChanged+=()=>confirmClose.IsChecked=false;processes.Children.Add(confirmClose);processes.Children.Add(Btn("Закрыть окно",()=>Local("Закрываем окно",async()=>{var r=processesList.Selected;if(confirmClose.IsChecked!=true||r==null||!r.CanClose)throw new InvalidOperationException("Выберите доступное окно и подтвердите закрытие.");var epoch=lockEpoch;var ct=adminActions.Token;confirmClose.IsChecked=false;var result=await Task.Run(()=>LiveInspection.Read(new ProcessLease("local",new ProcessClose(Guid.NewGuid().ToString("N"),r.Pid,r.StartedUtcTicks)),true,ct));if(!Unlocked||epoch!=lockEpoch)return;detail.Text=result.Result;RenderProcesses(result.Processes);journal.Add("process-close-request");})));processes.Children.Add(allowClose);
        var maintenancePage=New("Обслуживание");maintenancePage.Children.Add(Label("Действия только на этом ПК. Административные операции требуют подтверждения Windows; ход задания показывает служба.",14,Muted));
        var confirm=new CheckBox{Content="ПК свободен. Подтверждаю выбранное действие."};maintenancePage.Children.Add(confirm);
        foreach(var (kind,name) in new[]{("update-software-scan","Обновить инвентаризацию ПО"),("update-nvidia-check","Проверить драйвер NVIDIA"),("update-nvidia-driver","Обновить драйвер NVIDIA"),("update-nvidia-app","Обновить NVIDIA App"),("update-ghub","Обновить G HUB"),("update-steam","Обновить Steam"),("fix-apex-network","Включить Zapret · Discord / YouTube / Apex"),("browser-normal","Обычный режим браузеров"),("browser-private","Принудительное инкогнито"),("browser-no-private","Запрет инкогнито"),("restart-pc","Перезагрузить ПК")})maintenancePage.Children.Add(Btn(name,async()=>{if(confirm.IsChecked!=true)throw new InvalidOperationException("Подтвердите выбранное действие.");confirm.IsChecked=false;await Local("Отправляем запрос службе",async()=>{using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,"--local-operation "+kind){UseShellExecute=true,Verb="runas"})??throw new IOException("Не запущено подтверждение Windows");await child.WaitForExitAsync();detail.Text=child.ExitCode==0?"Задание принято сервером. Смотрите прогресс.":"Задание не принято. Проверьте службу, сервер и готовность автоматизации.";});await Tick();}));
        var journalPage=New("Журнал");journalPage.Children.Add(Btn("Обновить журнал",()=>Local("Читаем журнал",async()=>{var epoch=lockEpoch;var path=Path.Combine(folder,"agent.log");var lines=await Task.Run(()=>File.Exists(path)?File.ReadLines(path).TakeLast(1000).Reverse().ToArray():Array.Empty<string>());if(!Unlocked||epoch!=lockEpoch)return;logs.SetItems(lines.Select(x=>new InspectorItem(x,"Локальный журнал","",x)));logStatus.Text="Последние записи: "+lines.Length+" (до 1000)";})));journalPage.Children.Add(logStatus);journalPage.Children.Add(logs.View);
        var transferPage=New("Передача файлов");transfers=new TransferPanel(this,Send,()=>Unlocked?adminSession:null,()=>cfg?.Id);transfers.AddTo(transferPage,(label,action,primary)=>Btn(label,action,primary));
        var config=New("Настройки");config.Children.Add(Label("Сетевое подключение управляется службой F5 автоматически. Логин пользователя F5 не требуется.",14,Muted));config.Children.Add(Btn("Подключение и обслуживание",()=>{StartMode("--setup",true);return Task.CompletedTask;}));config.Children.Add(Btn("Автоматизация FlaUI",()=>{StartMode("--worker",true);return Task.CompletedTask;}));config.Children.Add(Btn("Редактор сценариев",()=>{StartMode("--studio",true);return Task.CompletedTask;}));config.Children.Add(Btn("Запись гостевого сценария FlaUI",()=>{StartMode("--guest-scenario-recorder",true);return Task.CompletedTask;}));config.Children.Add(Btn("Проверить связь",Tick));config.Children.Add(Btn("Свернуть в трей",()=>{MinimizeToTray();return Task.CompletedTask;}));
        Navigate("Обзор");LockAdmin();TryLoadRegistration();
        sessionBoundary=new WindowsSessionBoundary(available=>Dispatcher.UIThread.Post(()=>{if(exiting)return;desktopAvailable=available;LockAdmin();guest.SetDesktopSessionAvailable(available);if(!available)MinimizeToTray();}));
        if(!sessionBoundary.Start())WriteLog("Windows session notifications unavailable; club session state remains unverified.");
        timer.Tick+=async(_,_)=>{if(!Unlocked&&adminSession!=null)LockAdmin();if(!Unlocked&&testing&&testResumeUntil!=default&&DateTimeOffset.UtcNow>=testResumeUntil){testing=false;testResumeUntil=default;foreach(var check in checks)check.SelectedIndex=0;if(active?.Kind=="device-test")pending=new("declined","Не возобновлена проверка в административном сеансе за 5 минут");}await Tick();};timer.Start();Opened+=async(_,_)=>await Tick();Closing+=(_,e)=>{if(e.CloseReason is Avalonia.Controls.WindowCloseReason.OSShutdown or Avalonia.Controls.WindowCloseReason.ApplicationShutdown){StopForShutdown();return;}e.Cancel=true;MinimizeToTray();};KeyDown+=(_,e)=>{if(e.Key==Key.Escape&&WindowState==WindowState.FullScreen){WindowState=beforeFull;e.Handled=true;}};
        Deactivated+=(_,_)=>Dispatcher.UIThread.Post(()=>{if(!IsActive&&recoveryDialog?.IsActive!=true&&peripheralHealthDialog?.IsActive!=true&&(adminSession!=null||checkingPin))LockAdmin();});PropertyChanged+=(_,e)=>{if(e.Property==WindowStateProperty){shell.CornerRadius=WindowState==WindowState.Normal?new CornerRadius(18):new CornerRadius(0);if(WindowState==WindowState.Minimized&&!exiting){LockAdmin();if(tray!=null)Dispatcher.UIThread.Post(()=>{if(!exiting&&WindowState==WindowState.Minimized)MinimizeToTray();});}}if(e.Property==IsVisibleProperty&&!IsVisible)LockAdmin();};RefreshActivity();
    }
    static Border OverviewCard(string title,params Control[] content){
        var stack=new StackPanel{Spacing=7};stack.Children.Add(Label(title,12,Muted));foreach(var child in content)stack.Children.Add(child);
        return new Border{Background=Surface,BorderBrush=Line,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(18),Padding=new Thickness(17),Margin=new Thickness(0,0,6,0),Child=stack};
    }
    void RefreshOverview(){
        overviewConnection.Text=connected?"В сети":cfg==null?"Ожидание настройки":"Переподключение";
        overviewConnection.Foreground=connected?Green:cfg==null?Muted:Violet;
        overviewEndpoint.Text=cfg!=null&&Uri.TryCreate(cfg.Server,UriKind.Absolute,out var origin)?origin.Authority:"Сервер ещё не определён";
        overviewLastSeen.Text=lastHeartbeatSuccess is {} t?"Последний обмен: "+t.ToLocalTime().ToString("HH:mm:ss"):"Последний обмен: —";
        overviewDevices.Text=snapshot?.InventoryError!=null?"—":snapshot?.Devices.Length.ToString()??"—";
        overviewDeviceNote.Text=snapshot==null?"Ожидание инвентаризации":snapshot.InventoryError!=null?"Проверка не завершена":"Последняя проверка: "+lastScan.ToLocalTime().ToString("HH:mm:ss");
        overviewActivity.Text=stage.Text??"Готов к работе";
    }
    static TextBlock Label(string text,double size,IBrush brush)=>new(){Text=text,FontSize=size,Foreground=brush,TextWrapping=TextWrapping.Wrap};
    Button Btn(string label,Func<Task> run,bool primary=false,bool guard=true){var b=new Button{Content=label,CornerRadius=new CornerRadius(14),Padding=new Thickness(16,11),Margin=new Thickness(0,0,5,4),Background=primary?Accent:Surface,Foreground=primary?Canvas:Ink,BorderThickness=new Thickness(primary?0:1),BorderBrush=Line};b.Click+=async(_,_)=>{try{if(guard)RequirePin();await run();}catch(Exception e){stage.Text=e.Message;WriteLog(e.GetType().Name);}};return b;}
    Window? recoveryDialog;CancellationTokenSource? recoveryAutomation;
    StackPanel New(string name){var panel=new StackPanel{Spacing=12};var heading=Label(name,27,Ink);heading.FontWeight=FontWeight.SemiBold;panel.Children.Add(heading);pages.Add(name,panel);var item=Btn(name,()=>{Navigate(name);return Task.CompletedTask;});item.Padding=new Thickness(13,9);item.Margin=new Thickness(0);item.HorizontalAlignment=HorizontalAlignment.Stretch;item.HorizontalContentAlignment=HorizontalAlignment.Left;item.BorderThickness=new Thickness(0);navigationButtons.Add(name,item);nav.Children.Add(item);return panel;}
    void Navigate(string name){foreach(var (key,item) in navigationButtons){var selected=key==name;item.Background=selected?Brush.Parse("#39304F"):Brushes.Transparent;item.Foreground=selected?Violet:Muted;item.FontWeight=selected?FontWeight.SemiBold:FontWeight.Normal;}page.Children.Clear();page.Children.Add(pages[name]);if(IsVisible){page.Opacity=.65;page.Transitions=new Transitions{new DoubleTransition{Property=OpacityProperty,Duration=TimeSpan.FromMilliseconds(160)}};page.Opacity=1;}}
    internal bool HasTray=>tray!=null;
    internal void InitTray(){try{using var stream=typeof(LocalWindow).Assembly.GetManifestResourceStream("F5.Agent.f5.ico");if(stream==null)return;tray=new TrayIcon{Icon=new WindowIcon(stream),ToolTipText="F5 DeviceOps",IsVisible=true};var menu=new NativeMenu();var open=new NativeMenuItem("Открыть F5 Agent");open.Click+=(_,_)=>Reveal();menu.Items.Add(open);var hide=new NativeMenuItem("Свернуть в трей");hide.Click+=(_,_)=>MinimizeToTray();menu.Items.Add(hide);tray.Menu=menu;tray.Clicked+=(_,_)=>Reveal();TrayIcon.SetIcons(Avalonia.Application.Current!,new TrayIcons{tray});}catch{tray=null;}}
    internal void Reveal(){if(exiting)return;if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Show();Activate();}
    void MinimizeToTray(){if(exiting)return;LockAdmin();if(tray!=null){Hide();}else if(WindowState!=WindowState.Minimized){WindowState=WindowState.Minimized;}}
    void StopForShutdown(){if(exiting)return;exiting=true;desktopAvailable=false;lockEpoch++;adminSession=null;adminExpires=default;adminActions.Cancel();recoveryAutomation?.Cancel();sessionBoundary?.Dispose();sessionBoundary=null;timer.Stop();guest.SetDesktopSessionAvailable(false);lifetime.Cancel();if(tray!=null)tray.IsVisible=false;try{Lighting.ReleaseMouse();}catch{} _ = guest.Stop();}
    void Full(){if(WindowState!=WindowState.FullScreen)beforeFull=WindowState==WindowState.Minimized?WindowState.Normal:WindowState;Show();WindowState=WindowState.FullScreen;Activate();}
    static void Open(string target)=>Process.Start(new ProcessStartInfo(target){UseShellExecute=true});
    static void StartMode(string mode,bool elevated){var exe=Environment.ProcessPath!;if(mode=="--setup"){var kit=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5 DeviceOps",ReleaseVersion.Current,"agent","F5.Agent.exe");if(File.Exists(kit))exe=kit;}var start=new ProcessStartInfo(exe,mode){UseShellExecute=true};if(elevated)start.Verb="runas";Process.Start(start);}
    void WriteLog(string s){try{var path=Path.Combine(folder,"agent.log");if(File.Exists(path)&&new FileInfo(path).Length>1_000_000)File.Move(path,path+".old",true);File.AppendAllText(path,$"{DateTimeOffset.Now:u} {s}\n");}catch{}}
    static readonly Dictionary<string,string> SoftwareNames=new(){["nvidia"]="NVIDIA Driver",["nvidia-app"]="NVIDIA App",["ghub"]="Logitech G HUB",["msi"]="MSI Center",["zapret"]="Zapret",["warp"]="Cloudflare WARP",["fixnet"]="Fixnet",["steam"]="Steam",["epic"]="Epic Games",["riot"]="Riot Client",["battlenet"]="Battle.net",["tlauncher"]="TLauncher",["ea-app"]="EA app",["ubisoft"]="Ubisoft Connect",["gog"]="GOG GALAXY"};
    DesktopTaskResult? desktopPending; readonly HashSet<string> desktopDone=new(StringComparer.Ordinal);

}
