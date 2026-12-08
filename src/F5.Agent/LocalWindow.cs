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
internal sealed class LocalWindow : Window {
    static readonly IBrush Canvas=Brush.Parse("#10101A"), Surface=Brush.Parse("#1B1A2A"), Violet=Brush.Parse("#B3A0FF"), Accent=Brush.Parse("#FF654F"), Ink=Brush.Parse("#F4F1FF"), Muted=Brush.Parse("#A9A4BA"), Green=Brush.Parse("#65DDAE"), Line=Brush.Parse("#38334B");
    readonly IClassicDesktopStyleApplicationLifetime desktop;
    readonly string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps","agent");
    
    readonly CancellationTokenSource lifetime=new();Task? hintLoop;
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(10)};
    readonly UsageCollector usageCollector=new();
    readonly TextBlock status=Label("Ожидание регистрации",12,Muted), stage=Label("Готов к работе",13,Ink), detail=Label("Нет активных заданий",14,Muted), inventory=Label("Устройства ещё не проверены",14,Ink);
    readonly ProgressBar progress=new(){Minimum=0,Maximum=100,Height=5,IsVisible=false};
    readonly StackPanel nav=new(){Spacing=3}, page=new(){Spacing=12};
    readonly Dictionary<string,Control> pages=new();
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
    readonly GuestExperience guest; readonly EventJournal journal; Settings? cfg; Snapshot? snapshot, sent; DateTimeOffset sentAt,lastScan; bool sentRgb,delta,busy,localBusy,connected,exiting,wake,testing; Job? active,serviceJob; JobResult? pending; Task<JobResult>? work; Task<Snapshot>? scanWork; TrayIcon? tray; Border shell=null!; string? localStage; int? localPercent; WindowState beforeFull;
    readonly Button submit,decline;
    TransferPanel? transfers;
    readonly Grid adminBody; readonly Border pinOverlay; readonly TextBox pinBox=new(){PasswordChar='●',MaxLength=10,Watermark="6–10 цифр"}; readonly TextBlock pinHint=Label("PIN устанавливается в веб-панели F5.",14,Muted);
    Button? enrollmentButton;
    string? adminSession; DateTimeOffset adminExpires,testResumeUntil; bool pinConfigured,checkingPin,transferPending; int lockEpoch;
    bool Unlocked=>adminSession!=null&&DateTimeOffset.UtcNow<adminExpires;
    void RequirePin(){if(!Unlocked){LockAdmin();throw new InvalidOperationException("Требуется PIN администратора.");}}
    public LocalWindow(IClassicDesktopStyleApplicationLifetime desktop){
        this.desktop=desktop;Title="F5 DeviceOps / "+Environment.MachineName;Width=1060;Height=740;MinWidth=790;MinHeight=540;WindowStartupLocation=WindowStartupLocation.CenterScreen;SystemDecorations=SystemDecorations.None;Background=Brushes.Transparent;TransparencyLevelHint=[WindowTransparencyLevel.Transparent];
        Directory.CreateDirectory(folder);journal=new EventJournal(Path.Combine(folder,"journal"),code=>WriteLog("Local event journal: "+code));guest=new GuestExperience(Send,folder,()=>!exiting&&active==null&&serviceJob==null&&!localBusy,ReceiveModelPart);
        var root=new Grid{RowDefinitions=new RowDefinitions("60,*,58")};shell=new Border{Background=Canvas,CornerRadius=new CornerRadius(18),BorderBrush=Line,BorderThickness=new Thickness(1),ClipToBounds=true,Child=root};Content=shell;
        var head=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),Margin=new Thickness(22,0,12,0)};var brand=Label("F5  /  DEVICEOPS     •     LOCAL STATION",17,Violet);brand.VerticalAlignment=VerticalAlignment.Center;head.Children.Add(brand);brand.PointerPressed+=(_,e)=>{if(e.GetCurrentPoint(this).Properties.IsLeftButtonPressed&&WindowState!=WindowState.FullScreen)BeginMoveDrag(e);};
        var chrome=new StackPanel{Orientation=Orientation.Horizontal,Spacing=4,VerticalAlignment=VerticalAlignment.Center};chrome.Children.Add(Btn("🔒",()=>{LockAdmin();return Task.CompletedTask;},guard:false));chrome.Children.Add(Btn("—",()=>{MinimizeToTray();return Task.CompletedTask;},guard:false));chrome.Children.Add(Btn("□",()=>{WindowState=WindowState==WindowState.Normal?WindowState.Maximized:WindowState.Normal;return Task.CompletedTask;},guard:false));chrome.Children.Add(Btn("×",()=>{MinimizeToTray();return Task.CompletedTask;},guard:false));Grid.SetColumn(chrome,1);head.Children.Add(chrome);root.Children.Add(head);
        var body=new Grid{ColumnDefinitions=new ColumnDefinitions("210,*")};adminBody=body;Grid.SetRow(body,1);root.Children.Add(body);var left=new StackPanel{Margin=new Thickness(16),Spacing=14};left.Children.Add(Label("СТАНЦИЯ",11,Muted));left.Children.Add(Label(Environment.MachineName,20,Ink));left.Children.Add(nav);body.Children.Add(new Border{Background=Surface,Child=left});var scroll=new ScrollViewer{Content=page,Margin=new Thickness(26,12,26,10)};Grid.SetColumn(scroll,1);body.Children.Add(scroll);
        var footer=new StackPanel{Spacing=5,Margin=new Thickness(20,5,20,8)};var labels=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*")};labels.Children.Add(status);Grid.SetColumn(stage,1);labels.Children.Add(stage);footer.Children.Add(labels);footer.Children.Add(progress);Grid.SetRow(footer,2);root.Children.Add(footer);
        var pinPanel=new StackPanel{Spacing=14,Width=340,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};pinPanel.Children.Add(Label("F5 / ДОСТУП АДМИНИСТРАТОРА",21,Violet));pinPanel.Children.Add(Label("Для управления ПК введите PIN. Для игр и общения доступен гостевой режим.",14,Ink));pinPanel.Children.Add(Btn("Войти как гость · LAN Play",async()=>{if(!guest.LanAvailable){pinHint.Text="Гостевой режим отключён или нет связи.";return;}LockAdmin();await new GuestLanWindow(Send,()=>guest.LanAvailable).ShowDialog(this);},true,guard:false));pinPanel.Children.Add(pinBox);pinPanel.Children.Add(Btn("Разблокировать",Unlock,true,guard:false));pinPanel.Children.Add(pinHint);enrollmentButton=Btn("Импорт регистрации станции",async()=>{if(cfg!=null)return;await Import();enrollmentButton!.IsVisible=cfg==null;},guard:false);pinPanel.Children.Add(enrollmentButton);pinBox.KeyDown+=async(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;await Unlock();}};pinOverlay=new Border{Background=Canvas,Child=pinPanel};Grid.SetRow(pinOverlay,1);Grid.SetRowSpan(pinOverlay,2);root.Children.Add(pinOverlay);
        var overview=New("Обзор");overview.Children.Add(new Border{CornerRadius=new CornerRadius(20),Padding=new Thickness(24),Background=new LinearGradientBrush{StartPoint=new RelativePoint(0,0,RelativeUnit.Relative),EndPoint=new RelativePoint(1,1,RelativeUnit.Relative),GradientStops=new GradientStops{new GradientStop(Color.Parse("#36244B"),0),new GradientStop(Color.Parse("#251C35"),.62),new GradientStop(Color.Parse("#43262E"),1)}},Child=new StackPanel{Spacing=10,Children={Label("F5  /  YOUR WORKSTATION",12,Violet),Label(Environment.MachineName,37,Ink),Label("Локальная станция • "+ReleaseVersion.Current,15,Muted)}}});overview.Children.Add(detail);overview.Children.Add(Btn("Проверить периферию →",async()=>{Navigate("Периферия");await OpenTests();},true));overview.Children.Add(Btn("На весь экран",()=>{Full();return Task.CompletedTask;}));
        var devices=New("Периферия");devices.Children.Add(inventory);devices.Children.Add(deviceList.View);devices.Children.Add(Btn("Обновить список устройств",()=>Local("Инвентаризация",Scan),true));devices.Children.Add(Btn("Открыть все четыре теста",OpenTests,true));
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
        var processes=New("Процессы");processes.Children.Add(Btn("Обновить процессы",()=>Local("Читаем процессы",ReadProcesses),true));processes.Children.Add(processesList.View);processesList.SelectionChanged+=()=>confirmClose.IsChecked=false;processes.Children.Add(confirmClose);processes.Children.Add(Btn("Закрыть окно",()=>Local("Закрываем окно",async()=>{var r=processesList.Selected;if(confirmClose.IsChecked!=true||r==null||!r.CanClose)throw new InvalidOperationException("Выберите доступное окно и подтвердите закрытие.");var epoch=lockEpoch;var ct=adminActions.Token;confirmClose.IsChecked=false;var result=await Task.Run(()=>LiveInspection.Read(new ProcessLease("local",new ProcessClose(Guid.NewGuid().ToString("N"),r.Pid,r.StartedUtcTicks)),true,ct));if(!Unlocked||epoch!=lockEpoch)return;detail.Text=result.Result;RenderProcesses(result.Processes);journal.Add("process-close-request");})));processes.Children.Add(allowClose);
        var maintenancePage=New("Обслуживание");maintenancePage.Children.Add(Label("Действия только на этом ПК. Административные операции требуют подтверждения Windows; ход задания показывает служба.",14,Muted));
        var confirm=new CheckBox{Content="ПК свободен. Подтверждаю выбранное действие."};maintenancePage.Children.Add(confirm);
        foreach(var (kind,name) in new[]{("update-software-scan","Обновить инвентаризацию ПО"),("update-nvidia-check","Проверить драйвер NVIDIA"),("update-nvidia-driver","Обновить драйвер NVIDIA"),("update-nvidia-app","Обновить NVIDIA App"),("update-ghub","Обновить G HUB"),("update-steam","Обновить Steam"),("fix-apex-network","Включить Zapret · Discord / YouTube / Apex"),("browser-normal","Обычный режим браузеров"),("browser-private","Принудительное инкогнито"),("browser-no-private","Запрет инкогнито"),("restart-pc","Перезагрузить ПК")})maintenancePage.Children.Add(Btn(name,async()=>{if(confirm.IsChecked!=true)throw new InvalidOperationException("Подтвердите выбранное действие.");confirm.IsChecked=false;await Local("Отправляем запрос службе",async()=>{using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,"--local-operation "+kind){UseShellExecute=true,Verb="runas"})??throw new IOException("Не запущено подтверждение Windows");await child.WaitForExitAsync();detail.Text=child.ExitCode==0?"Задание принято сервером. Смотрите прогресс.":"Задание не принято. Проверьте службу, сервер и готовность автоматизации.";});await Tick();}));
        var journalPage=New("Журнал");journalPage.Children.Add(Btn("Обновить журнал",()=>Local("Читаем журнал",async()=>{var epoch=lockEpoch;var path=Path.Combine(folder,"agent.log");var lines=await Task.Run(()=>File.Exists(path)?File.ReadLines(path).TakeLast(1000).Reverse().ToArray():Array.Empty<string>());if(!Unlocked||epoch!=lockEpoch)return;logs.SetItems(lines.Select(x=>new InspectorItem(x,"Локальный журнал","",x)));logStatus.Text="Последние записи: "+lines.Length+" (до 1000)";})));journalPage.Children.Add(logStatus);journalPage.Children.Add(logs.View);
        var transferPage=New("Передача файлов");transfers=new TransferPanel(this,Send,()=>Unlocked?adminSession:null,()=>cfg?.Id);transfers.AddTo(transferPage,(label,action,primary)=>Btn(label,action,primary));
        var config=New("Настройки");config.Children.Add(Label("Привязка станции выполняется техническим специалистом. Логин пользователя F5 не требуется.",14,Muted));config.Children.Add(Btn("Импорт регистрации",Import));config.Children.Add(Btn("Подключение и обслуживание",()=>{StartMode("--setup",true);return Task.CompletedTask;}));config.Children.Add(Btn("Автоматизация FlaUI",()=>{StartMode("--worker",true);return Task.CompletedTask;}));config.Children.Add(Btn("Редактор сценариев",()=>{StartMode("--studio",true);return Task.CompletedTask;}));config.Children.Add(Btn("Запись гостевого сценария FlaUI",()=>{StartMode("--guest-scenario-recorder",true);return Task.CompletedTask;}));config.Children.Add(Btn("Проверить связь",Tick));config.Children.Add(Btn("Свернуть в трей",()=>{MinimizeToTray();return Task.CompletedTask;}));
        Navigate("Обзор");LockAdmin();try{if(EntryPoint.Managed)ManagedEnrollment.Import(folder);LoadSettings();}catch(Exception e){status.Text="Регистрация требует проверки";WriteLog(e.GetType().Name);}enrollmentButton.IsVisible=cfg==null;
        timer.Tick+=async(_,_)=>{if(!Unlocked&&adminSession!=null)LockAdmin();if(!Unlocked&&testing&&testResumeUntil!=default&&DateTimeOffset.UtcNow>=testResumeUntil){testing=false;testResumeUntil=default;foreach(var check in checks)check.SelectedIndex=0;if(active?.Kind=="device-test")pending=new("declined","Не возобновлена проверка в административном сеансе за 5 минут");}await Tick();};timer.Start();Opened+=async(_,_)=>await Tick();Closing+=(_,e)=>{if(e.CloseReason is Avalonia.Controls.WindowCloseReason.OSShutdown or Avalonia.Controls.WindowCloseReason.ApplicationShutdown){StopForShutdown();return;}e.Cancel=true;MinimizeToTray();};KeyDown+=(_,e)=>{if(e.Key==Key.Escape&&WindowState==WindowState.FullScreen){WindowState=beforeFull;e.Handled=true;}};
        Deactivated+=(_,_)=>Dispatcher.UIThread.Post(()=>{if(!IsActive&&recoveryDialog?.IsActive!=true&&(adminSession!=null||checkingPin))LockAdmin();});PropertyChanged+=(_,e)=>{if(e.Property==WindowStateProperty){shell.CornerRadius=WindowState==WindowState.Normal?new CornerRadius(18):new CornerRadius(0);if(WindowState==WindowState.Minimized&&!exiting){LockAdmin();if(tray!=null)Dispatcher.UIThread.Post(()=>{if(!exiting&&WindowState==WindowState.Minimized)MinimizeToTray();});}}if(e.Property==IsVisibleProperty&&!IsVisible)LockAdmin();};RefreshActivity();
    }
    static TextBlock Label(string text,double size,IBrush brush)=>new(){Text=text,FontSize=size,Foreground=brush,TextWrapping=TextWrapping.Wrap};
    Button Btn(string label,Func<Task> run,bool primary=false,bool guard=true){var b=new Button{Content=label,CornerRadius=new CornerRadius(10),Padding=new Thickness(13,10),Margin=new Thickness(0,0,5,4),Background=primary?Accent:Surface,Foreground=primary?Canvas:Ink};b.Click+=async(_,_)=>{try{if(guard)RequirePin();await run();}catch(Exception e){stage.Text=e.Message;WriteLog(e.GetType().Name);}};return b;}
    Window? recoveryDialog;CancellationTokenSource? recoveryAutomation;
    void LockAdmin(){
        recoveryAutomation?.Cancel();var closingRecovery=recoveryDialog;recoveryDialog=null;closingRecovery?.Close(new JobResult("declined","PIN-сеанс завершён; результат восстановления не подтверждён."));
        rgbRecovery.Lock();rgbRecoveryLabel.Text=rgbRecovery.Persistent?"Watchdog: сохранённое разрешение":"Автовосстановление выключено";rgbWatch=null;lockEpoch++;adminSession=null;adminExpires=default;pinBox.Text="";allowRgb.IsChecked=false;allowClose.IsChecked=false;
        adminBody.IsVisible=false;adminBody.IsEnabled=false;pinOverlay.IsVisible=true;
        adminActions.Cancel();adminActions.Dispose();adminActions=new();software.Text="Получите снимок программ и игр";softwareList.Clear();gameList.Clear();logs.Clear();logStatus.Text="Журнал ещё не открыт";processesList.Clear();confirmClose.IsChecked=false;transfers?.Locked();
        if(testing){if(testResumeUntil==default)testResumeUntil=DateTimeOffset.UtcNow.AddMinutes(5);}
        else{testResumeUntil=default;foreach(var check in checks)check.SelectedIndex=0;}
        pinHint.Text=pinConfigured?(transferPending?"Есть запрос передачи файла. Введите PIN администратора.":"Введите PIN администратора."):"PIN ещё не настроен либо нет связи. Обратитесь к администратору.";
    }
    async Task Unlock(){
        if(checkingPin)return;checkingPin=true;var epoch=lockEpoch;var code=pinBox.Text??"";pinBox.Text="";
        try{
            if(cfg==null){pinHint.Text="Станция не зарегистрирована. Требуется техническая настройка.";return;}
            if(code.Length is <6 or >10||!code.All(ch=>ch is >= '0' and <= '9')){pinHint.Text="Введите 6–10 цифр.";return;}
            using var response=await Send(HttpMethod.Post,"admin-pin/verify",new AdminPinAttempt(code));
            if(epoch!=lockEpoch||!IsVisible)return;
            if((int)response.StatusCode==429){pinHint.Text="Слишком много попыток. Повторите через 5 минут.";return;}
            if(!response.IsSuccessStatusCode){pinHint.Text="PIN не принят или не назначен.";return;}
            var grant=await response.Content.ReadFromJsonAsync<AdminPinGrant>();
            if(epoch!=lockEpoch||!IsVisible||grant==null||grant.Session.Length!=64||grant.ExpiresAt<=DateTimeOffset.UtcNow)return;
            adminSession=grant.Session;adminExpires=grant.ExpiresAt;pinConfigured=true;
            testResumeUntil=default;Navigate(testing?"Периферия":transferPending?"Передача файлов":"Обзор");adminBody.IsEnabled=true;adminBody.IsVisible=true;pinOverlay.IsVisible=false;
            if(transferPending&&!testing&&transfers!=null){try{await transfers.Refresh();}catch{}}
        }catch{pinHint.Text="Нет связи с сервером. Административный доступ закрыт.";}
        finally{checkingPin=false;}
    }
    StackPanel New(string name){var panel=new StackPanel{Spacing=12};panel.Children.Add(Label(name,24,Violet));pages.Add(name,panel);var item=Btn(name,()=>{Navigate(name);return Task.CompletedTask;});item.Padding=new Thickness(10,6);item.Margin=new Thickness(0);item.HorizontalAlignment=HorizontalAlignment.Stretch;nav.Children.Add(item);return panel;}
    void Navigate(string name){page.Children.Clear();page.Children.Add(pages[name]);if(IsVisible){page.Opacity=.65;page.Transitions=new Transitions{new DoubleTransition{Property=OpacityProperty,Duration=TimeSpan.FromMilliseconds(160)}};page.Opacity=1;}}
    internal bool HasTray=>tray!=null;
    internal void InitTray(){try{using var stream=typeof(LocalWindow).Assembly.GetManifestResourceStream("F5.Agent.f5.ico");if(stream==null)return;tray=new TrayIcon{Icon=new WindowIcon(stream),ToolTipText="F5 DeviceOps",IsVisible=true};var menu=new NativeMenu();var open=new NativeMenuItem("Открыть F5 Agent");open.Click+=(_,_)=>Reveal();menu.Items.Add(open);var hide=new NativeMenuItem("Свернуть в трей");hide.Click+=(_,_)=>MinimizeToTray();menu.Items.Add(hide);tray.Menu=menu;tray.Clicked+=(_,_)=>Reveal();TrayIcon.SetIcons(Avalonia.Application.Current!,new TrayIcons{tray});}catch{tray=null;}}
    internal void Reveal(){if(exiting)return;if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Show();Activate();}
    void MinimizeToTray(){if(exiting)return;LockAdmin();if(tray!=null){Hide();}else if(WindowState!=WindowState.Minimized){WindowState=WindowState.Minimized;}}
    void StopForShutdown(){if(exiting)return;exiting=true;timer.Stop();lifetime.Cancel();if(tray!=null)tray.IsVisible=false;try{Lighting.ReleaseMouse();}catch{} _ = guest.Stop();}
    void Full(){if(WindowState!=WindowState.FullScreen)beforeFull=WindowState==WindowState.Minimized?WindowState.Normal:WindowState;Show();WindowState=WindowState.FullScreen;Activate();}
    static void Open(string target)=>Process.Start(new ProcessStartInfo(target){UseShellExecute=true});
    static void StartMode(string mode,bool elevated){var exe=Environment.ProcessPath!;if(mode=="--setup"){var kit=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5 DeviceOps",ReleaseVersion.Current,"agent","F5.Agent.exe");if(File.Exists(kit))exe=kit;}var start=new ProcessStartInfo(exe,mode){UseShellExecute=true};if(elevated)start.Verb="runas";Process.Start(start);}
    void WriteLog(string s){try{var path=Path.Combine(folder,"agent.log");if(File.Exists(path)&&new FileInfo(path).Length>1_000_000)File.Move(path,path+".old",true);File.AppendAllText(path,$"{DateTimeOffset.Now:u} {s}\n");}catch{}}
    void LoadSettings(){var path=Path.Combine(folder,"settings.json");if(!File.Exists(path))return;cfg=JsonSerializer.Deserialize<Settings>(File.ReadAllText(path));if(cfg!=null&&!Valid(cfg))cfg=null;if(cfg!=null){journal.Bind(cfg.Id);rgbRecovery.Bind(folder,cfg.Id);if(rgbRecovery.Persistent)rgbRecoveryLabel.Text="Watchdog: сохранённое разрешение";}}
    static bool Valid(Settings c)=>Uri.TryCreate(c.Server,UriKind.Absolute,out var u)&&(u.Scheme is "https" or "http")&&(u.Scheme=="https"||u.IsLoopback)&&u.AbsolutePath=="/"&&u.UserInfo.Length==0&&u.Query.Length==0&&u.Fragment.Length==0&&Guid.TryParseExact(c.Id,"N",out _)&&c.Token is {Length:64}&&c.Token.All(Uri.IsHexDigit);
    async Task Import(){if(busy||localBusy||active!=null)return;var files=await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions{Title="Регистрация данного ПК",AllowMultiple=false,FileTypeFilter=[new("JSON"){Patterns=["*.json"]}]});if(files.Count!=1)return;await using var stream=await files[0].OpenReadAsync();if(stream.Length>8192)throw new InvalidDataException("Файл слишком большой");using var doc=await JsonDocument.ParseAsync(stream);var e=doc.RootElement;if(e.GetProperty("schema").GetInt32()!=1||e.GetProperty("role").GetString()!="agent"||!string.Equals(e.GetProperty("machine").GetString(),Environment.MachineName,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Регистрация не для данного ПК");var next=new Settings(e.GetProperty("server").GetString()??"",e.GetProperty("id").GetString()??"",e.GetProperty("token").GetString()??"");if(!Valid(next))throw new InvalidDataException("Некорректная регистрация");if(cfg!=null&&cfg!=next)throw new InvalidOperationException("Станция уже привязана. Для смены привязки используйте технические настройки.");InstallerProtocol.Write(Path.Combine(folder,"settings.json"),next);cfg=next;journal.Bind(next.Id);rgbRecovery.Bind(folder,next.Id);await Tick();}
    async Task Local(string title,Func<Task> action){if(localBusy||busy||guest.ActionRunning||active!=null||serviceJob!=null){detail.Text="ПК занят другой операцией. Повторите после её завершения.";return;}localBusy=true;localStage=title;RefreshActivity();try{await action();}finally{localBusy=false;localStage=null;localPercent=null;RefreshActivity();}}
    async Task Scan(){var task=scanWork??=Inventory.Read();try{snapshot=await task;}catch(Exception e){snapshot=new Snapshot(Environment.MachineName,Environment.OSVersion.VersionString,[],"Ошибка инвентаризации: "+e.GetType().Name,InventoryAt:DateTimeOffset.UtcNow);}finally{scanWork=null;lastScan=DateTimeOffset.UtcNow;}inventory.Text=snapshot.InventoryError??$"Устройств: {snapshot.Devices.Length} · проверено {lastScan.ToLocalTime():HH:mm:ss}";deviceList.SetItems(snapshot.Devices.Select(x=>new InspectorItem(x.Name,x.Class,x.Status,$"{x.Name} · {x.Class} · {x.Status}")));journal.Add(snapshot.InventoryError==null?"inventory-completed":"inventory-failed");}
    async Task OpenTests(){if(localBusy)return;testResumeUntil=default;testing=true;foreach(var c in checks)c.SelectedIndex=0;localBusy=true;localStage="Открываем тесты";try{var errors=0;for(int i=0;i<DeviceTests.Urls.Length;i++){try{Open(DeviceTests.Urls[i]);}catch{errors++;}localPercent=(i+1)*25;RefreshActivity();await Task.Yield();}detail.Text=errors==0?"Отметьте результаты четырёх тестов":"Не все страницы открылись. Повторите вручную.";journal.Add(errors==0?"device-tests-opened":"device-tests-error",active?.Id);}finally{localBusy=false;localStage=null;localPercent=null;RefreshActivity();}}
    async Task FinishTests(){if(!testing||checks.Any(x=>x.SelectedIndex==0))throw new InvalidOperationException("Отметьте все четыре результата.");var result=string.Join("; ",DeviceTests.Names.Select((n,i)=>n+": "+checks[i].SelectedItem));detail.Text=result;WriteLog(result);journal.Add(checks.Any(x=>x.SelectedIndex==2)?"device-tests-defect":"device-tests-passed",active?.Id);testing=false;testResumeUntil=default;if(active?.Kind=="device-test"){pending=new("completed",result);await Tick();}RefreshActivity();}
    void RefreshActivity(){var job=serviceJob;guest.MaintenanceActivity(!exiting&&(localBusy||testing||work!=null||active!=null||job!=null||pending!=null));var value=localPercent??(testing?checks.Count(x=>x.SelectedIndex>0)*25:(int?)null);if(value==null&&job!=null){var match=System.Text.RegularExpressions.Regex.Match(job.Progress??"",@"(\d{1,3})\s*%");if(match.Success&&int.TryParse(match.Groups[1].Value,out var n))value=Math.Clamp(n,0,99);}stage.Text=localStage??(testing?"Проверка устройств":pending!=null?"Отправка результата":work!=null?"Обслуживание":job?.Progress??(job!=null?job.Kind:"Готов к работе"));progress.IsVisible=IsVisible&&(localBusy||testing||work!=null||job!=null||pending!=null);progress.IsIndeterminate=value==null&&progress.IsVisible;progress.Value=value??0;decline.IsEnabled=active?.Kind=="device-test";submit.IsEnabled=testing;}
    // Bulk model data is not JSON IPC: only this fixed endpoint uses the registered station HTTPS origin.
    async Task ReceiveModelPart(string lease,int part,string destination,CancellationToken ct){
        var c=cfg??throw new InvalidOperationException("Станция не зарегистрирована");
        if(!Valid(c)||!Guid.TryParseExact(lease,"N",out _)||part<0||part>AiModelFiles.LicenseIndex)throw new InvalidDataException("Invalid model transfer");
        var origin=new Uri(c.Server);if(origin.Scheme!="https")throw new InvalidOperationException("Для передачи моделей требуется HTTPS.");
        bool license=part==AiModelFiles.LicenseIndex;
        if(File.Exists(destination))ModelCacheReceiver.CheckFile(destination);
        await using var file=new FileStream(destination,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,128*1024,true);
        if(license)file.SetLength(0);
        else if(await ModelCacheReceiver.Verify(file,AiModelFiles.Parts[part].Sha256,ct))return;
        if(file.Length>=AiModelFiles.MaxPart)file.SetLength(0);
        long offset=file.Length;
        using var request=new HttpRequestMessage(HttpMethod.Get,new Uri(origin,"api/v1/agent/"+c.Id+"/ai-model/"+lease+"/"+part));
        request.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",c.Token);
        if(offset>0)request.Headers.Range=new System.Net.Http.Headers.RangeHeaderValue(offset,null);
        using var response=await ModelCacheReceiver.Http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        if(response.StatusCode==System.Net.HttpStatusCode.RequestedRangeNotSatisfiable){file.SetLength(0);throw new IOException("Resume range rejected; retry");}
        response.EnsureSuccessStatusCode();
        if(!response.Headers.TryGetValues("X-F5-SHA256",out var hashes))throw new InvalidDataException("Missing model hash");
        var values=hashes.ToArray();if(values.Length!=1||!CentralAssets.HashValid(values[0]))throw new InvalidDataException("Invalid model hash");
        if(!license&&!values[0].Equals(AiModelFiles.Parts[part].Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Unexpected model hash");
        var (start,total)=ModelCacheReceiver.Plan(response,offset,license?AiModelFiles.MaxLicense:AiModelFiles.MaxPart);
        if(start==0)file.SetLength(0);file.Position=start;
        await using var source=await response.Content.ReadAsStreamAsync(ct);
        await ModelCacheReceiver.CopyRemaining(source,file,total,start,ct);await file.FlushAsync(ct);
        if(license){file.Position=0;var data=new byte[(int)file.Length];await file.ReadExactlyAsync(data,ct);if(!AiModelFiles.LicenseValid(data)||!Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).Equals(values[0],StringComparison.OrdinalIgnoreCase)){file.SetLength(0);throw new InvalidDataException("License integrity");}}
        else if(!await ModelCacheReceiver.Verify(file,AiModelFiles.Parts[part].Sha256,ct)){file.SetLength(0);throw new InvalidDataException("GGUF integrity");}
    }
    async Task<JobResult> RemoteOpenRgb(Job job,int epoch){
        bool Permitted()=>Unlocked&&epoch==lockEpoch&&!exiting&&allowRgb.IsChecked==true&&active?.Id==job.Id&&serviceJob==null&&DateTimeOffset.UtcNow-job.Created<=TimeSpan.FromSeconds(90)&&job.Created<=DateTimeOffset.UtcNow.AddSeconds(5);
        if(!Permitted()||!OpenRgbCommand.Ready(rgbWatch,job.Color,DateTimeOffset.UtcNow))return new("declined","OpenRGB: истёк запрос, разрешение или данные устройства");
        try{return new("completed",await OpenRgbSdk.ApplyRemote(job.Color,Permitted));}catch(Exception){return new("failed","OpenRGB: результат не подтверждён; обновите список и проверьте цвет визуально. Автоповтора нет.");}
    }
    async Task<HttpResponseMessage> Send(HttpMethod method,string path,object? body=null){var c=cfg??throw new InvalidOperationException("Станция не зарегистрирована");using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(17));var ct=timeout.Token;await using var pipe=new System.IO.Pipes.NamedPipeClientStream(".",LocalTransport.PipeName,System.IO.Pipes.PipeDirection.InOut,System.IO.Pipes.PipeOptions.Asynchronous);await pipe.ConnectAsync(2000,ct);await LocalTransport.Write(pipe,new LocalAgentRequest(c.Id,c.Token,method.Method,path,body==null?null:JsonSerializer.Serialize(body,new JsonSerializerOptions(JsonSerializerDefaults.Web))),ct);var reply=await LocalTransport.Read<LocalAgentReply>(pipe,ct);return new HttpResponseMessage((System.Net.HttpStatusCode)reply.Status){Content=new StringContent(reply.Body??"",System.Text.Encoding.UTF8,"application/json")};}
    async Task ListenHints(){long previous=0;while(!lifetime.IsCancellationRequested){try{var c=cfg;if(c==null)return;using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);timeout.CancelAfter(TimeSpan.FromSeconds(17));var ct=timeout.Token;await using var pipe=new System.IO.Pipes.NamedPipeClientStream(".",LocalTransport.PipeName,System.IO.Pipes.PipeDirection.InOut,System.IO.Pipes.PipeOptions.Asynchronous);await pipe.ConnectAsync(2000,ct);await LocalTransport.Write(pipe,new LocalAgentRequest(c.Id,c.Token,"WAIT","wake",previous.ToString(System.Globalization.CultureInfo.InvariantCulture)),ct);var reply=await LocalTransport.Read<LocalAgentReply>(pipe,ct);if(reply.Status==200&&long.TryParse(reply.Body,out var version)&&version!=previous){previous=version;Dispatcher.UIThread.Post(async()=>await Tick());}else if(reply.Status!=200)await Task.Delay(5000,lifetime.Token);}catch(OperationCanceledException) when(lifetime.IsCancellationRequested){break;}catch{try{await Task.Delay(5000,lifetime.Token);}catch(OperationCanceledException){break;}}}}
    static readonly Dictionary<string,string> SoftwareNames=new(){["nvidia"]="NVIDIA Driver",["nvidia-app"]="NVIDIA App",["ghub"]="Logitech G HUB",["msi"]="MSI Center",["zapret"]="Zapret",["warp"]="Cloudflare WARP",["fixnet"]="Fixnet",["steam"]="Steam",["epic"]="Epic Games",["riot"]="Riot Client",["battlenet"]="Battle.net",["tlauncher"]="TLauncher"};
    async Task ReadSoftware(){
        RequirePin();var epoch=lockEpoch;
        using var response=await Send(HttpMethod.Post,"admin-pin/software",new AdminPinSession(adminSession!));response.EnsureSuccessStatusCode();
        var data=await response.Content.ReadFromJsonAsync<LocalSoftware>();if(!Unlocked||epoch!=lockEpoch)return;
        if(data?.Sample is not {} sample){software.Text="Служба ещё не отправила инвентаризацию";softwareList.SetItems([]);gameList.SetItems([]);return;}
        var stale=DateTimeOffset.UtcNow-sample.At>TimeSpan.FromHours(1)||sample.At>DateTimeOffset.UtcNow.AddMinutes(5);
        software.Text=$"Инвентаризация: {sample.At.ToLocalTime():dd.MM.yyyy HH:mm}"+(stale?" · данные устарели":"");
        softwareList.SetItems(sample.Components.Concat(sample.Launchers??[]).Select(item=>{
            var assessment=data.Assessments?.FirstOrDefault(x=>x.Key==item.Key);var name=SoftwareNames.GetValueOrDefault(item.Key,item.Key);
            var label=stale?"Данные устарели":assessment?.Label??(item.State=="installed"?"Актуальность не подтверждена":item.State=="not-detected"?"Не обнаружено":"Наличие не определено");
            var category=stale?"Устаревшие данные":assessment?.State switch{"update"=>"Требуется обновление","current"=>"Актуальные","newer"=>"Новее каталога","missing"=>"Не обнаружены","stale"=>"Устаревшие данные",_=>item.State=="not-detected"?"Не обнаружены":"Нужна проверка"};
            return new InspectorItem(name,category,label,$"{name} · {item.Version??"версия неизвестна"} · {label}"+(assessment?.Available is {} available?"\nЭталон / каталог: "+available:"")+(item.Activity!=null?" · "+item.Activity:""));
        }));
        gameList.SetItems(sample.Games.Select(x=>new InspectorItem(x.Name,string.IsNullOrWhiteSpace(x.Launcher)?"Без лаунчера":x.Launcher,"",$"{x.Name} · {x.Drive??"?"} · {x.Launcher}")));
    }
    async Task ReadProcesses(){RequirePin();var epoch=lockEpoch;var result=await Task.Run(()=>LiveInspection.Read(new ProcessLease("local",null),true));if(Unlocked&&epoch==lockEpoch)RenderProcesses(result.Processes);}
    void RenderProcesses(LiveProcess[] items)=>processesList.SetItems(items);
    DesktopTaskResult? desktopPending; readonly HashSet<string> desktopDone=new(StringComparer.Ordinal);
    async Task DesktopWork(){
        if(desktopPending!=null){using var sent=await Send(HttpMethod.Post,"desktop/result",desktopPending);if(sent.IsSuccessStatusCode||(int)sent.StatusCode is 404 or 409)desktopPending=null;return;}
        if(active!=null||serviceJob!=null||localBusy||guest.ActionRunning||!DesktopShell.Idle())return;
        using var response=await Send(HttpMethod.Get,"desktop/work");if((int)response.StatusCode==204||!response.IsSuccessStatusCode)return;
        var job=await response.Content.ReadFromJsonAsync<DesktopTask>();if(job==null||!Guid.TryParseExact(job.Id,"N",out _)||job.ExpiresAt<=DateTimeOffset.UtcNow)return;
        if(!DesktopShell.Idle())return;
        if(!desktopDone.Add(job.Id)){desktopPending=new(job.Id,false,"Повторное выполнение заблокировано");return;}if(desktopDone.Count>1000)desktopDone.Clear();
        try{desktopPending=job.Kind switch{"capture"=>new(job.Id,true,"Схема получена",DesktopShell.Capture()),"apply" when DesktopLayout.Valid(job.Grid)=>new(job.Id,true,DesktopShell.Apply(job.Grid!,folder,job.Id)),"repair"=>new(job.Id,true,await Task.Run(()=>DesktopShortcutRepair.Run(folder,job.Id))),_=>new(job.Id,false,"Неизвестная операция")};}catch(Exception e){journal.Add("desktop-operation-failed",job.Id);WriteLog("Desktop operation: "+e.GetType().Name);desktopPending=new(job.Id,false,"Операция рабочего стола не подтверждена: "+e.GetType().Name+". Проверьте состояние вручную.");}
        journal.Add(desktopPending.Success?"desktop-operation-completed":"desktop-operation-failed",job.Id);
    }
    bool TryPauseForUpdate(){
        if(!EntryPoint.Managed||exiting||busy||localBusy||testing||Unlocked||active!=null||serviceJob!=null||pending!=null||work!=null||desktopPending!=null||guest.ActionRunning||transfers?.Working==true||scanWork is {IsCompleted:false})return false;
        try{
            var installed=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent");
            if(!Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar).Equals(installed,StringComparison.OrdinalIgnoreCase))return false;
            var marker=Path.Combine(installed,UpdatePause.FileName);if(!File.Exists(marker)||new FileInfo(marker).Length>1024||(File.GetAttributes(marker)&FileAttributes.ReparsePoint)!=0)return false;
            var request=System.Text.Json.JsonSerializer.Deserialize<UpdatePause>(File.ReadAllText(marker));if(request==null||!request.Valid(DateTimeOffset.UtcNow)||!DesktopShell.Idle())return false;
            StopForShutdown();desktop.Shutdown();return true;
        }catch{return false;}
    }
    async Task<JobResult> GuideRecovery(Job job,GameRecoveryGuide guide){
        if(!Unlocked||DateTimeOffset.UtcNow-job.Created>TimeSpan.FromMinutes(10))return new("declined","Сеанс или запрос истёк.");
        var epoch=lockEpoch;
        using var autoCancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);recoveryAutomation=autoCancel;
        var dialog=new Window{Title="F5 · "+guide.Name,Width=540,Height=440,Background=Canvas,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        recoveryDialog=dialog;
        dialog.Deactivated+=(_,_)=>Dispatcher.UIThread.Post(()=>{if(ReferenceEquals(recoveryDialog,dialog)&&!dialog.IsActive&&!IsActive&&Unlocked)LockAdmin();});
        var body=new StackPanel{Spacing=12,Margin=new Thickness(20)};
        body.Children.Add(Label("Восстановление · "+guide.Name,22,Ink));
        body.Children.Add(Label("Подтвердите, что ПК выделен для обслуживания и игра закрыта. Действия выполняет техник вручную. Не отключайте защиту и не вводите данные клиентов.",14,Muted));
        body.Children.Add(Label(guide.Steps,15,Ink));
        var consent=new CheckBox{Content="ПК свободен, согласен выполнить проверку",Foreground=Ink};body.Children.Add(consent);
        bool began=false;
        var open=new Button{Content="Открыть официальную инструкцию",IsEnabled=false};
        var ok=new Button{Content="Проверено техником: запуск успешен",IsEnabled=false};
        var fail=new Button{Content="Проверено техником: проблема осталась",IsEnabled=false};
        consent.IsCheckedChanged+=(_,_)=>{open.IsEnabled=consent.IsChecked==true;ok.IsEnabled=fail.IsEnabled=consent.IsChecked==true&&began;};
        open.Click+=(_,_)=>{if(!Unlocked||lockEpoch!=epoch||consent.IsChecked!=true)return;try{Open(guide.Url);began=true;ok.IsEnabled=fail.IsEnabled=true;}catch{body.Children.Add(Label("Не удалось открыть источник.",13,Accent));}};
        ok.Click+=(_,_)=>{if(Unlocked&&lockEpoch==epoch&&began&&consent.IsChecked==true)dialog.Close(new JobResult("completed",guide.Name+": техник подтвердил успешный запуск. Завершение проверки файлов автоматически не подтверждалось."));};
        fail.Click+=(_,_)=>{if(Unlocked&&lockEpoch==epoch&&began&&consent.IsChecked==true)dialog.Close(new JobResult("failed",guide.Name+": техник сообщил, что проблема осталась."));};
        var cancel=new Button{Content="Отменить / не проверено"};cancel.Click+=(_,_)=>dialog.Close(new JobResult("declined","Техник не подтвердил результат."));
        body.Children.Add(open);
        if(SteamGameVerification.Supports(job.Kind)||LauncherGameVerification.Supports(job.Kind)){
            bool steam=SteamGameVerification.Supports(job.Kind);
            body.Children.Add(Label(steam?"FlaUI: заранее откройте в Steam свойства нужной игры → Установленные файлы.":LauncherGameVerification.Instructions(job.Kind),13,Muted));
            body.Children.Add(Label("Окно лаунчера должно быть подготовлено до разблокировки агента. Один вызов только при однозначном распознавании игры и элемента. Не переключайтесь в другое приложение до вызова. Завершение проверки подтверждает техник.",13,Muted));
            var automationStatus=Label("Ожидает локального подтверждения.",13,Muted);
            var verify=new Button{Content="FlaUI · запустить проверку файлов",IsEnabled=false};
            bool attempted=false;
            consent.IsCheckedChanged+=(_,_)=>{verify.IsEnabled=consent.IsChecked==true&&!attempted;if(attempted&&consent.IsChecked!=true)autoCancel.Cancel();};
            verify.Click+=async(_,_)=>
            {
                if(attempted||!Unlocked||lockEpoch!=epoch||consent.IsChecked!=true)return;
                attempted=true;verify.IsEnabled=false;automationStatus.Text="Поиск разрешённого элемента в лаунчере…";
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(autoCancel.Token);
                var remaining=adminExpires-DateTimeOffset.UtcNow;
                if(remaining<=TimeSpan.Zero){automationStatus.Text="PIN-сеанс истёк.";return;}
                deadline.CancelAfter(remaining<TimeSpan.FromSeconds(15)?remaining:TimeSpan.FromSeconds(15));
                var token=deadline.Token;
                try{
                    var outcome=await Task.Run(()=>steam?SteamGameVerification.TryInvoke(job.Kind,token):LauncherGameVerification.TryInvoke(job.Kind,token)).WaitAsync(token);
                    automationStatus.Text=outcome.Message;
                    if(outcome.Invoked&&Unlocked&&lockEpoch==epoch){began=true;ok.IsEnabled=fail.IsEnabled=consent.IsChecked==true;}
                }catch(OperationCanceledException){automationStatus.Text="Время истекло или сеанс закрыт. Проверьте лаунчер вручную: нажатие могло уже произойти. Повтор не выполняется.";}
                catch(Exception){automationStatus.Text="FlaUI: результат не подтверждён. Продолжите вручную.";}
                finally{deadline.Cancel();}
            };
            body.Children.Add(verify);body.Children.Add(automationStatus);
        }
        body.Children.Add(ok);body.Children.Add(fail);body.Children.Add(cancel);dialog.Content=new ScrollViewer{Content=body};
        Reveal();
        try{return await dialog.ShowDialog<JobResult?>(this).WaitAsync(TimeSpan.FromMinutes(10),lifetime.Token)??new("declined","Окно закрыто без результата.");}
        catch(TimeoutException){dialog.Close();return new("declined","Время ручной проверки истекло; результат не подтверждён.");}
        catch(OperationCanceledException){dialog.Close();return new("declined","Проверка отменена.");}
        finally{autoCancel.Cancel();recoveryAutomation=null;recoveryDialog=null;}
    }
    async Task Tick(){if(TryPauseForUpdate())return;if(exiting||cfg==null||busy||localBusy){if(busy)wake=true;return;}busy=true;try{
        if(hintLoop==null||hintLoop.IsCompleted){if(hintLoop?.IsFaulted==true)_=hintLoop.Exception;hintLoop=ListenHints();}
        if(work is {IsCompleted:true}){var finished=work;work=null;try{pending=ResultRetry.Normalize(await finished);}catch(Exception e){pending=new("failed","Фоновая операция не завершилась: "+e.GetType().Name);WriteLog(e.GetType().Name);}}
        if(active!=null&&work==null&&DateTimeOffset.UtcNow-active.Created>TimeSpan.FromMinutes(120)){active=null;pending=null;testing=false;detail.Text="Срок задания истёк";}
        if(active!=null&&pending!=null&&resultRetry.Due(Environment.TickCount64)){try{pending=ResultRetry.Normalize(pending);using var r=await Send(HttpMethod.Post,$"jobs/{active.Id}/result",pending);if(r.StatusCode==System.Net.HttpStatusCode.NotFound){detail.Text="Сервер больше не принимает результат задания";WriteLog("Job result no longer accepted");}else{r.EnsureSuccessStatusCode();journal.Add("job-"+pending.State,active.Id);detail.Text=pending.Summary;}active=null;pending=null;testing=false;resultRetry.Reset();}catch(Exception e){resultRetry.Failed(Environment.TickCount64);journal.Add("result-delivery-failed",active?.Id);WriteLog("Result delivery retry: "+e.GetType().Name);}}
        if(scanWork is {IsCompleted:true})await Scan();if(scanWork==null&&(snapshot==null||DateTimeOffset.UtcNow-lastScan>TimeSpan.FromMinutes(10)))scanWork=Inventory.Read();
        if(rgbWatch==null||DateTimeOffset.UtcNow-rgbWatch.At>=TimeSpan.FromSeconds(30)){rgbWatch=await RgbLocal.ObserveWithSdk();rgbWatch=rgbWatch with{Recovery=rgbRecovery.Report};rgbWatchLabel.Text="Наблюдение RGB: "+string.Join(" · ",rgbWatch.Processes.Select(p=>p.Key+": "+(p.State=="observed"?"процесс обнаружен":p.State=="not-observed"?"не обнаружен":"неизвестно")));}
        if(aiProbe is {IsCompleted:true}){if(aiProbe.IsCompletedSuccessfully)aiRuntime=aiProbe.Result;else _=aiProbe.Exception;aiProbe=null;}
        if(aiProbe==null&&DateTimeOffset.UtcNow>=nextAiProbe){nextAiProbe=DateTimeOffset.UtcNow.AddSeconds(30);aiProbe=guest.ObserveRuntime(lifetime.Token);}
        var usage=await Task.Run(usageCollector.Collect);var heartbeatSession=adminSession;var heartbeatRgb=rgbWatch;bool allow=Unlocked&&allowRgb.IsChecked==true;bool full=snapshot!=null&&(!delta||!ReferenceEquals(snapshot,sent)||sentRgb!=allow||heartbeatRgb?.At!=rgbSent||(aiRuntime?.At??default)!=aiSent||DateTimeOffset.UtcNow-sentAt>TimeSpan.FromMinutes(5));using var resp=await Send(HttpMethod.Post,"heartbeat",new Heartbeat(full?snapshot! with{AgentVersion=ReleaseVersion.Current,MaintenanceAllowed=allow,Elevated=false,GameRecoveryReady=true,Rgb=heartbeatRgb,Ai=aiRuntime}:null,heartbeatSession,PinProtection:true,StationTools:true,Usage:usage));resp.EnsureSuccessStatusCode();var data=await resp.Content.ReadFromJsonAsync<PollResponse>();serviceJob=data?.ServiceJob;transferPending=data?.TransferPending==true;if(tray!=null)tray.ToolTipText=transferPending?"F5 DeviceOps · запрос передачи файла":"F5 DeviceOps";pinConfigured=data?.AdminPin?.Configured==true;if(heartbeatSession!=null&&adminSession==heartbeatSession&&data?.AdminPin?.SessionValid!=true)LockAdmin();if(adminSession==null&&!checkingPin)pinHint.Text=pinConfigured?(transferPending?"Есть запрос передачи файла. Введите PIN администратора.":"Введите PIN администратора."):"PIN не назначен в веб-панели.";await guest.Apply(data?.Guest);await DesktopWork();delta=data?.SnapshotStored==true;if(full){sent=snapshot;sentRgb=allow;rgbSent=heartbeatRgb?.At??default;aiSent=aiRuntime?.At??default;sentAt=DateTimeOffset.UtcNow;}status.Text="● В сети · "+DateTime.Now.ToString("HH:mm:ss");status.Foreground=Green;if(!connected){journal.Add("connected");connected=true;}timer.Interval=data?.Inspection!=null?TimeSpan.FromSeconds(2):TimeSpan.FromSeconds(10);
        if(data?.Job==null&&active==null&&serviceJob==null&&!guest.ActionRunning&&!localBusy&&!testing&&work==null&&(Unlocked||rgbRecovery.Persistent)&&rgbRecovery.Armed){
            var epoch=lockEpoch;var before=rgbRecovery.Report;await rgbRecovery.Tick(()=>(rgbRecovery.Persistent||Unlocked&&epoch==lockEpoch)&&!exiting&&active==null&&serviceJob==null&&!guest.ActionRunning&&DesktopShell.Idle()&&Automation.Program.DesktopReady()&&pinConfigured,lifetime.Token);
            var after=rgbRecovery.Report;if(after!=before){rgbRecoveryLabel.Text=after==null?"Автовосстановление выключено":"Watchdog: "+after.Controller+" · "+after.State+" · попытки "+after.Attempts+"/2";rgbWatch=null;}
        }
        if(data?.Inspection is {} lease){var canClose=Unlocked&&allowClose.IsChecked==true&&active==null&&data.Job==null;var ct=adminActions.Token;var report=await Task.Run(()=>LiveInspection.Read(lease,canClose,ct));using var r=await Send(HttpMethod.Post,"process-view",report);}
        if(active==null&&!guest.ActionRunning&&data?.Job is {} j){active=j;resultRetry.Reset();testing=false;journal.Add("job-started",j.Id);if(j.Kind=="device-test"){if(!Unlocked){pending=new("declined","Требуется PIN администратора для ручной проверки");wake=true;}else{Reveal();Navigate("Периферия");await OpenTests();}}else if(j.Kind=="inventory"){await Scan();pending=new(snapshot!.InventoryError==null?"completed":"failed",snapshot.InventoryError??$"Устройств: {snapshot.Devices.Length}");wake=true;}else if(j.Kind=="agent-fullscreen"){Full();pending=new("completed","Окно переведено в полноэкранный режим; фокус зависит от Windows");wake=true;}else if(j.Kind==OpenRgbCommand.Kind){var epoch=lockEpoch;work=RemoteOpenRgb(j,epoch);}else if(GameRecovery.Guide(j.Kind) is {} guide){work=Unlocked?GuideRecovery(j,guide):Task.FromResult(new JobResult("declined","Требуется PIN администратора"));}else if(LauncherReview.Url(j.Kind) is {} url){if(allow){Open(url);pending=new("completed","Открыт официальный источник; установка не выполнялась");}else pending=new("declined","Обслуживание не разрешено локально");wake=true;}else work=allow&&Unlocked?Task.Run(()=>Maintenance.Run(j)):Task.FromResult(new JobResult("declined","Обслуживание не разрешено локально"));}
        }catch(Exception e){if(adminSession!=null)LockAdmin();delta=false;status.Text="● Нет связи";status.Foreground=Accent;if(connected){journal.Add("disconnected");connected=false;}WriteLog(e.GetType().Name);timer.Interval=TimeSpan.FromSeconds(10);}finally{await journal.Flush(batch=>Send(HttpMethod.Post,"events",batch));busy=false;RefreshActivity();if(wake&&!exiting){wake=false;Dispatcher.UIThread.Post(async()=>await Tick());}}}
}
