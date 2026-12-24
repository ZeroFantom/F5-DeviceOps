using Portal=F5.AgentInternal.GuestPortalUi;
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
/// <summary>Построение административных разделов. Команды сохраняют общий PIN-guard и жизненный цикл LocalWindow.</summary>
internal sealed partial class LocalWindow {
    void BuildLighting(){
        var rgb=New("Подсветка");
        var libraries=new StackPanel{Spacing=10};
        var sdkStatus=new FluentAvalonia.UI.Controls.InfoBar{Title="RGB SDK",Message=Lighting.Status(),IsOpen=true,IsClosable=false,Severity=FluentAvalonia.UI.Controls.InfoBarSeverity.Informational};
        libraries.Children.Add(sdkStatus);
        libraries.Children.Add(Btn("Проверить наличие SDK",()=>{sdkStatus.Message=Lighting.Status();return Task.CompletedTask;}));
        libraries.Children.Add(Label("F5 проверяет контрольные суммы SDK. Загруженные вручную библиотеки сохранятся.",12,Muted));
        foreach(var (key,title) in new[]{("ghub","Logitech LED")}){
            libraries.Children.Add(Btn("Загрузить · "+title,()=>Local("Проверка SDK",async()=>{
                RequirePin();var epoch=lockEpoch;var ct=adminActions.Token;
                bool Allowed()=>!ct.IsCancellationRequested&&Unlocked&&epoch==lockEpoch&&!exiting&&active==null&&serviceJob==null;
                try{
                    var note=await RgbSdkProvisioning.Refresh(key,Allowed,ct);
                    if(Allowed())detail.Text=note;
                }catch(OperationCanceledException){if(Allowed())detail.Text="Время загрузки SDK истекло. Кэш сохранён.";}
                catch(HttpRequestException){if(Allowed())detail.Text="Сайт производителя недоступен. Проверьте подключение и повторите.";}
                finally{if(Allowed()){rgbWatch=null;sdkStatus.Message=Lighting.Status();}}
            })));
        }
        var deviceArt=new StationArt{Width=300,Height=164,IsHitTestVisible=false};
        var art=new Border{Child=new Viewbox{Stretch=Stretch.Uniform,Child=deviceArt},
            Padding=new(10),CornerRadius=new(14),Height=185,Background=NeonUi.Gradient("#2A2541","#1C1B2F")};
        var swatches=new Dictionary<string,Button>(StringComparer.OrdinalIgnoreCase);
        var color=new TextBox{Text="#F54927",MaxLength=7,MinWidth=104,VerticalAlignment=VerticalAlignment.Center};
        Avalonia.Automation.AutomationProperties.SetName(color,"Код цвета HEX");
        var colors=new WrapPanel();
        foreach(var hex in new[]{"#F54927","#FFB645","#65DDAE","#20C8FF","#B3A0FF","#FF368C","#FFFFFF","#000000"}){
            var sw=Btn(hex,()=>{color.Text=hex;return Task.CompletedTask;});
            sw.Content=new Border{Width=25,Height=25,CornerRadius=new(13),Background=Brush.Parse(hex)};
            sw.MinWidth=0;sw.Width=36;sw.Height=36;sw.CornerRadius=new(18);sw.Padding=new(0);sw.Background=NeonUi.Raised;
            sw.HorizontalContentAlignment=HorizontalAlignment.Center;sw.VerticalContentAlignment=VerticalAlignment.Center;
            sw.Margin=new(0,0,5,4);sw.BorderThickness=new(2);swatches.Add(hex,sw);ToolTip.SetTip(sw,hex);Avalonia.Automation.AutomationProperties.SetName(sw,"Цвет "+hex);colors.Children.Add(sw);
        }
        var picker=new Avalonia.Controls.ColorPicker{Color=Color.Parse("#F54927"),IsAlphaEnabled=false};
        picker.ColorChanged+=(_,_)=>{var c=picker.Color;var hex=$"#{c.R:X2}{c.G:X2}{c.B:X2}";if(color.Text!=hex)color.Text=hex;};
        var colorRow=new WrapPanel();
        picker.Margin=new(0,0,10,6);color.Margin=new(0,0,16,6);
        colorRow.Children.Add(picker);colorRow.Children.Add(color);
        var modes=new (string title,string job)[]{
            ("ПК · доступные зоны MSI","rgb-pc"),("MSI · материнская плата",MaintenanceJobs.MsiBoard),
            ("MSI · память",MaintenanceJobs.MsiRam),("MSI · плата и память",MaintenanceJobs.MsiBoth),
            ("ПК · OpenRGB",OpenRgbMachine.Command),("OpenRGB · плата",OpenRgbMachine.Board),
            ("OpenRGB · память",OpenRgbMachine.Ram),("OpenRGB · плата и память",OpenRgbMachine.Both),
            ("Мышь · G HUB","rgb-mouse"),(UcalLabel,UcalMode)};
        var target=new ComboBox{ItemsSource=modes.Select(x=>x.title).ToArray(),SelectedIndex=0,MinWidth=248,Margin=new(0,0,12,6)};
        Avalonia.Automation.AutomationProperties.SetName(target,"Куда применить цвет");
        var validation=Label("Введите цвет в формате #RRGGBB.",13,Brush.Parse("#FFAA94"));
        int keyboard=Array.FindIndex(modes,x=>x.job==UcalMode);
        var keyboardNote=Label("F5 поддерживает цвет, пока работает агент, и вернёт его после входа. Новый цвет заменит предыдущий. «Вернуть свой эффект» отключит восстановление.",13,Muted);
        var keyboardInfo=new StackPanel{Spacing=4,Children={keyboardNote,keyboardResult}};
        var restore=Btn("Вернуть свой эффект",()=>RunUcal(true,null));
        var apply=Btn("Применить цвет",()=>target.SelectedIndex==keyboard
            ?RunUcal(false,color.Text)
            :Local("Применяем подсветку",async()=>{
                if(target.SelectedIndex<0||target.SelectedIndex>=modes.Length)throw new InvalidOperationException("Выберите устройство");
                var kind=modes[target.SelectedIndex].job;
                if(active!=null||serviceJob!=null)throw new InvalidOperationException("Дождитесь завершения задания");
                var selected=color.Text;var epoch=lockEpoch;
                var result=await Task.Run(()=>Maintenance.Run(new Job(Guid.NewGuid().ToString("N"),kind,DateTimeOffset.UtcNow,Color:selected),()=>Unlocked&&epoch==lockEpoch&&!exiting&&active==null&&serviceJob==null,allowMsiUi:()=>!guest.ActionRunning));
                sdkStatus.Message=Lighting.Status();rgbWatch=null;detail.Text=result.Summary;WriteLog(result.Summary);journal.Add(result.State=="completed"?"local-rgb-applied":
                    kind=="rgb-mouse"?EventCodes.MouseLightingFailed:"local-rgb-failed");
            }),true);
        void SyncColor(){
            var ucal=target.SelectedIndex==keyboard;
            keyboardInfo.IsVisible=restore.IsVisible=ucal;
            var label=ucal?"Сохранить цвет в F5":"Применить цвет";
            if(apply.Content is TextBlock caption)caption.Text=label;
            else apply.Content=label;
            Avalonia.Automation.AutomationProperties.SetName(apply,label);
            var valid=MaintenanceJobs.Valid("rgb-pc",color.Text);
            apply.IsEnabled=valid;validation.IsVisible=!valid;
            foreach(var (hex,swatch) in swatches)
                swatch.BorderBrush=string.Equals(hex,color.Text,StringComparison.OrdinalIgnoreCase)?Portal.Ink:Brushes.Transparent;
            if(!valid){deviceArt.Preview(null,false,false,false,ucal);return;}
            var c=Color.Parse(color.Text!);
            if(c!=picker.Color)picker.Color=c;
            if(target.SelectedIndex<0||target.SelectedIndex>=modes.Length)return;
            var kind=modes[target.SelectedIndex].job;
            deviceArt.Preview(Brush.Parse(color.Text!),!ucal&&kind is not (MaintenanceJobs.MsiRam or OpenRgbMachine.Ram or "rgb-mouse"),
                !ucal&&kind is not (MaintenanceJobs.MsiBoard or OpenRgbMachine.Board or "rgb-mouse"),kind=="rgb-mouse",ucal);
        }
        selectUcal=control=>{
            target.SelectedIndex=keyboard;
            if(control==UcalControl.Restore)restore.Focus();
            else{color.Focus();color.SelectAll();}
        };
        adminBody.PropertyChanged+=(_,e)=>{
            if(e.Property==IsVisibleProperty&&!adminBody.IsVisible)keyboardResult.Text="";
        };
        target.SelectionChanged+=(_,_)=>{if(target.SelectedIndex>=0)SyncColor();};
        color.TextChanged+=(_,_)=>SyncColor();SyncColor();
        var palette=new StackPanel{Spacing=8,Children={
            colorRow,validation,colors,new WrapPanel{Children={target,apply,restore}},keyboardInfo,rgbWatchLabel}};
        var preview=new StackPanel{Spacing=6,Children={art,Label("Предпросмотр цвета",12,Muted)}};
        var body=new Grid{ColumnDefinitions=new("3*,2*"),ColumnSpacing=18,Children={palette,preview}};
        Grid.SetColumn(preview,1);
        body.SizeChanged+=(_,_)=>{
            bool wide=body.Bounds.Width>=730;
            if(wide==preview.IsVisible)return;
            preview.IsVisible=wide;body.ColumnDefinitions=new(wide?"3*,2*":"*,0");
        };
        rgb.Children.Add(NeonUi.Section("Цвет и устройство",body,"Подсветка"));
        var brightness=new TextBox{Text="50",MaxLength=3,Watermark="0–100",Width=80,Margin=new(0,0,8,6)};
        Avalonia.Automation.AutomationProperties.SetName(brightness,"Яркость SignalRGB в процентах");
        var signalActions=new WrapPanel{Children={brightness}};
        async Task ApplySignal(string mode,int value){
            RequirePin();var epoch=lockEpoch;var ct=adminActions.Token;
            bool Allowed()=>!ct.IsCancellationRequested&&Unlocked&&epoch==lockEpoch&&!exiting&&active==null&&serviceJob==null;
            var result=await RgbLocal.Signal(mode,value,Allowed,ct);
            if(!Allowed())return;
            detail.Text=result;journal.Add("local-rgb-applied");
        }
        signalActions.Children.Add(Btn("Установить яркость",()=>Local("SignalRGB API",async()=>{if(active!=null||serviceJob!=null)throw new InvalidOperationException("ПК занят");if(!int.TryParse(brightness.Text,out var value)||value is <0 or >100)throw new InvalidOperationException("Яркость 0–100");await ApplySignal("brightness",value);})));
        foreach(var (mode,label) in new[]{("on","Включить"),("off","Выключить")})signalActions.Children.Add(Btn(label,()=>Local("SignalRGB API",async()=>{if(active!=null||serviceJob!=null)throw new InvalidOperationException("ПК занят");await ApplySignal(mode,0);})));
        var signal=new StackPanel{Spacing=12,Children={
            Label("Яркость для всех устройств SignalRGB, от 0 до 100 %.",13,Muted),signalActions}};
        var open=new StackPanel{Spacing=8,Children={
            Label("Включите SDK Server на порту 6742 и выберите устройство в Direct Mode.",13,Muted)}};
        var sdkDevices=new ComboBox{MinWidth=220};OpenRgbSdk.Device[] sdkList=[];DateTimeOffset sdkAt=default;int sdkEpoch=-1;
        open.Children.Add(Btn("Найти устройства",()=>Local("OpenRGB SDK",async()=>{
            if(active!=null||serviceJob!=null)throw new InvalidOperationException("ПК занят");
            sdkList=[];sdkDevices.ItemsSource=null;sdkEpoch=lockEpoch;
            var found=await OpenRgbSdk.List();if(OpenRgbProfile.Owned())found=found.Where(d=>OpenRgbSdk.PcTarget(d,"all")).ToArray();if(!Unlocked||sdkEpoch!=lockEpoch)return;sdkList=found;sdkAt=DateTimeOffset.UtcNow;
            sdkDevices.ItemsSource=found.Select((d,i)=>$"{i+1}. {d.Public.Name} · {d.Public.Leds} LED · {d.Public.Mode}").ToArray();sdkDevices.SelectedIndex=-1;
            detail.Text=found.Length==0?"SDK доступен; устройств нет":"Выберите устройство из "+found.Length;
        })));
        open.Children.Add(sdkDevices);
        open.Children.Add(Btn("Применить цвет",()=>Local("OpenRGB SDK",async()=>{
            if(active!=null||serviceJob!=null||sdkEpoch!=lockEpoch||DateTimeOffset.UtcNow-sdkAt>TimeSpan.FromMinutes(2)||sdkDevices.SelectedIndex<0||sdkDevices.SelectedIndex>=sdkList.Length)throw new InvalidOperationException("ПК занят или требуется заново выбрать устройство");
            var target=sdkList[sdkDevices.SelectedIndex];var epoch=lockEpoch;
            detail.Text=await OpenRgbSdk.Apply(target,color.Text??"",()=>Unlocked&&epoch==lockEpoch&&!exiting&&active==null&&serviceJob==null);
            journal.Add("local-rgb-applied");
        }),true));
        rgb.Children.Add(new Expander{Header="Ручная настройка SignalRGB и OpenRGB",
            Content=NeonUi.AdaptiveGrid(350,NeonUi.Section("SignalRGB",signal),NeonUi.Section("OpenRGB",open)),
            HorizontalAlignment=HorizontalAlignment.Stretch});
        var recovery=new StackPanel{Spacing=10,Children={
            Label("Перезапускать G HUB в трее после сбоя. Автозапуск OpenRGB определяется выбором подсветки ПК.",13,Muted)}};
        var rememberRecovery=new CheckBox{Content="Сохранить разрешение между сеансами Windows и перезапусками агента"};recovery.Children.Add(rememberRecovery);
        recovery.Children.Add(Btn("Разрешить автовосстановление",()=>Local("RGB Watchdog",async()=>{
            if(active!=null||serviceJob!=null)throw new InvalidOperationException("ПК занят");
            var epoch=lockEpoch;var remember=rememberRecovery.IsChecked==true;const string key="ghub";
            var approved=await Task.Run(()=>RgbRecovery.Approve(key));
            if(!Unlocked||epoch!=lockEpoch)throw new InvalidOperationException("PIN-сеанс завершён");
            rgbRecovery.Arm(approved,remember);rgbRecoveryLabel.Text="Watchdog: "+key+(remember?" · сохранено":" · разрешён до блокировки PIN");rgbWatch=null;
        })));
        recovery.Children.Add(Btn("Отключить автовосстановление",()=>{rgbRecovery.Disable();rgbWatch=null;rgbRecoveryLabel.Text="Автовосстановление выключено";return Task.CompletedTask;}));
        recovery.Children.Add(rgbRecoveryLabel);
        rgb.Children.Add(new Expander{Header="Библиотека Logitech LED",Content=libraries,HorizontalAlignment=HorizontalAlignment.Stretch});
        rgb.Children.Add(new Expander{Header="Автовосстановление G HUB",Content=recovery,HorizontalAlignment=HorizontalAlignment.Stretch});
    }

    void BuildSoftware(){
        var apps=New("ПО и игры");
        var scan=Btn("Обновить список",()=>Local("Получаем инвентаризацию",ReadSoftware),true);
        apps.Children.Add(new WrapPanel{Children={scan,software}});
        apps.Children.Add(NeonUi.Section("Программы и лаунчеры",softwareList.View,"Периферия"));
        apps.Children.Add(NeonUi.Section("Установленные игры",gameList.View,"Игры"));
        var sourceButtons=new WrapPanel{Orientation=Orientation.Horizontal};foreach(var (kind,name) in new[]{("software-review-msi","MSI Center"),("software-review-warp","WARP"),("software-review-fixnet","Fixnet"),("launcher-review-steam","Steam"),("launcher-review-epic","Epic Games"),("launcher-review-riot","Riot Client"),("launcher-review-battlenet","Battle.net"),("launcher-review-tlauncher","TLauncher")})sourceButtons.Children.Add(Btn(name,()=>{if(LauncherReview.Url(kind) is {} url){Open(url);journal.Add("local-source-opened");}return Task.CompletedTask;}));
        var sources=new StackPanel{Spacing=10,Children={
            Label("Сайты разработчиков откроются в браузере. Установка автоматически не запускается.",13,Muted),sourceButtons}};
        var repairButtons=new WrapPanel{Orientation=Orientation.Horizontal};
        foreach(var guide in GameRepairCatalog.Read())repairButtons.Children.Add(Btn(""+guide.Name,()=>{RequirePin();Open(guide.SourceUrl);journal.Add("local-repair-guide-opened");return Task.CompletedTask;}));
        var guides=new StackPanel{Spacing=10,Children={
            Label("Откройте инструкцию для нужной игры. Перед проверкой файлов закройте соответствующую игру.",13,Muted),repairButtons}};
        apps.Children.Add(NeonUi.AdaptiveGrid(340,NeonUi.Section("Источники обновлений",sources,"Браузеры"),
            NeonUi.Section("Проверка и восстановление",guides,"Обслуживание")));
    }

    void BuildProcesses(){
        var processes=New("Процессы");processes.Children.Add(Btn("Обновить процессы",()=>Local("Читаем процессы",ReadProcesses),true));
        processes.Children.Add(NeonUi.Panel(processesList.View));
        processesList.SelectionChanged+=()=>{confirmClose.IsChecked=false;};processes.Children.Add(confirmClose);processes.Children.Add(Btn("Закрыть окно",()=>Local("Закрываем окно",async()=>{var r=processesList.Selected;if(confirmClose.IsChecked!=true||r==null||!r.CanClose)throw new InvalidOperationException("Выберите доступное окно и подтвердите закрытие.");var epoch=lockEpoch;var ct=adminActions.Token;confirmClose.IsChecked=false;var result=await Task.Run(()=>LiveInspection.Read(new ProcessLease("local",new ProcessClose(Guid.NewGuid().ToString("N"),r.Pid,r.StartedUtcTicks)),true,ct));if(!Unlocked||epoch!=lockEpoch)return;detail.Text=result.Result;RenderProcesses(result.Processes);journal.Add("process-close-request");})));
    }

    Action? refreshBrowserModes;
    void BuildMaintenance(){
        var view=New("Обслуживание");
        view.Children.Add(new FluentAvalonia.UI.Controls.InfoBar{Title="Автоматизация",Message="При обновлении G HUB, NVIDIA и выполнении сценариев FlaUI запускается автоматически. Windows может запросить права администратора.",Severity=FluentAvalonia.UI.Controls.InfoBarSeverity.Informational,IsOpen=true,IsClosable=false});
        async Task Run(string kind){
            if(MaintenanceJobs.NeedsAutomation(kind)&&(!CanUseAutomation()||serviceJob!=null))
                throw new InvalidOperationException("Проверьте доступ к рабочему столу и дождитесь завершения текущего задания.");
            await Local("Отправляем запрос службе",async()=>{
                RequirePin();
                var requestId=Guid.NewGuid().ToString("N");var epoch=lockEpoch;
                using var approval=await Send(HttpMethod.Post,"admin-pin/local-operation",new LocalApproval(kind,requestId,adminSession!));
                if(!approval.IsSuccessStatusCode||epoch!=lockEpoch||!Unlocked)throw new InvalidOperationException("Не удалось подтвердить команду. Проверьте PIN и связь с сервером.");
                using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,"--local-operation "+kind+" "+requestId){UseShellExecute=true,Verb="runas"})??throw new IOException("Не запущено подтверждение Windows");
                await child.WaitForExitAsync();
                if(epoch==lockEpoch&&Unlocked)detail.Text=LocalAdmin.Describe(child.ExitCode);
            });
            await Tick();
        }
        var browserView=New("Браузеры");
        var browserPanel=new StackPanel{Spacing=8};
        browserPanel.Children.Add(Label("Принудительный приватный режим",19,Ink));
        browserPanel.Children.Add(Label("Выключение возвращает обычный режим с доступным инкогнито. Показана машинная политика Windows, не состояние открытых окон. После штатного перезапуска проверьте применение в самом браузере.",12,Muted));
        var browserButtons=new List<(string Key,ToggleSwitch Button,TextBlock Status)>();bool renderingBrowser=false,changingBrowser=false;
        foreach(var key in BrowserModes.Browsers.Select(b=>b.Key).Prepend("all")){
            var label=key=="all"?"Все браузеры":BrowserModes.Browsers.Single(b=>b.Key==key).Label;
            var state=Label("Читаем политику…",12,Muted);
            var button=new ToggleSwitch{OnContent="Выключить",OffContent="Включить",VerticalAlignment=VerticalAlignment.Center};
            button.IsCheckedChanged+=async(_,_)=>{
                if(renderingBrowser||changingBrowser)return;changingBrowser=true;
                try{
                    RequirePin();
                    var rows=BrowserModes.Read().Where(r=>key=="all"||r.Key==key).ToArray();
                    if(rows.Any(r=>r.State=="unknown"))throw new IOException("Состояние политики не подтверждено");
                    // Restore observed state before the asynchronous command. No optimistic success.
                    renderingBrowser=true;try{button.IsChecked=rows.All(r=>r.State=="forced");}finally{renderingBrowser=false;}
                    await Run("browser-"+key+(rows.All(r=>r.State=="forced")?"-normal":"-force"));
                }catch(Exception e){stage.Text=e.Message;WriteLog(e.GetType().Name);}
                finally{changingBrowser=false;refreshBrowserModes?.Invoke();}
            };
            var row=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=12};
            row.Children.Add(new StackPanel{Spacing=3,Children={Label(label,15,Ink),state}});
            Grid.SetColumn(button,1);row.Children.Add(button);browserPanel.Children.Add(row);
            browserButtons.Add((key,button,state));
        }
        refreshBrowserModes=()=>{
            if(currentPage!="Браузеры"||!Unlocked)return;
            var rows=BrowserModes.Read();
            foreach(var (key,button,status) in browserButtons){
                var selected=rows.Where(r=>key=="all"||r.Key==key).ToArray();
                var unknown=selected.Any(r=>r.State=="unknown");var forced=selected.All(r=>r.State=="forced");
                status.Text=unknown?"Неизвестно":forced?"Принудительно":selected.All(r=>r.State=="normal")?"Обычный режим":selected.All(r=>r.State=="disabled")?"Запрещено политикой":"Смешанное состояние";
                var text=forced?"Выключить":"Включить";renderingBrowser=true;try{button.IsChecked=forced;}finally{renderingBrowser=false;}Avalonia.Automation.AutomationProperties.SetName(button,text+" · "+key);
                button.IsEnabled=!unknown&&!localBusy&&!changingBrowser&&active==null&&serviceJob==null;
            }
        };
        browserView.Children.Add(NeonUi.Section("Приватность",browserPanel,"Браузеры"));
        foreach(var (title,items) in new[]{
            ("Инвентаризация и драйверы",new[]{("update-software-scan","Проверить ПО"),("update-nvidia-check","Проверить NVIDIA"),("update-nvidia-driver","Обновить драйвер NVIDIA"),("update-nvidia-app","Обновить NVIDIA App"),("update-ghub","Обновить G HUB")}),
            ("Система",new[]{("restart-pc","Перезагрузить ПК")})
        }){

            var actions=new WrapPanel{Orientation=Orientation.Horizontal};foreach(var (kind,name) in items)actions.Children.Add(Btn(name,()=>Run(kind)));
            view.Children.Add(NeonUi.Section(title,actions,title=="Система"?"Настройки":"Обслуживание"));
        }
        view.Children.Add(Label("Обслуживание Steam и утверждённые сетевые профили запускаются из веб-панели на пилотном ПК.",12,Muted));
    }

    void BuildJournal(){
        var journalPage=New("Журнал");journalPage.Children.Add(Btn("Обновить журнал",()=>Local("Читаем журнал",async()=>{var epoch=lockEpoch;var path=Path.Combine(folder,"agent.log");var lines=await Task.Run(()=>File.Exists(path)?File.ReadLines(path).TakeLast(1000).Reverse().ToArray():Array.Empty<string>());if(!Unlocked||epoch!=lockEpoch)return;logs.SetItems(lines.Select(x=>new InspectorItem(x,"Локальный журнал","",x)));logStatus.Text="Последние записи: "+lines.Length+" (до 1000)";})));journalPage.Children.Add(logStatus);journalPage.Children.Add(NeonUi.Panel(logs.View));
    }

    void BuildTransfer(){
        var transferPage=New("Передача файлов");transfers=new TransferPanel(this,Send,()=>Unlocked?adminSession:null,()=>cfg?.Id);transfers.AddTo(transferPage,(label,action,primary)=>Btn(label,action,primary));
    }

    void BuildSettings(){
        var config=New("Настройки");
        var connection=new StackPanel{Spacing=11,Children={
            Portal.Text("Служба F5 подключает станцию к серверу автоматически.",14,Muted),
            new WrapPanel{Children={Btn("Проверить связь",Tick,true),
                Btn("Параметры подключения",()=>OpenAutomation("--setup")),
                Btn("Свернуть в трей",()=>{MinimizeToTray();return Task.CompletedTask;})}}
        }};
        config.Children.Add(NeonUi.Section("Подключение",connection,"Сеть"));
        config.Children.Add(NeonUi.Section("Сценарии и автоматизация",new StackPanel{Spacing=11,Children={
            Portal.Text("Для защищённых операций Windows может запросить права администратора. После завершения потребуется PIN.",13,Muted),
            new WrapPanel{Children={Btn("Редактор сценариев",()=>OpenAutomation("--studio")),
                Btn("Записать гостевой сценарий",()=>OpenAutomation("--guest-scenario-recorder")),
                Btn("Автоматизация FlaUI",()=>OpenAutomation("--worker"))}}
        }},"Обслуживание"));
    }

}
