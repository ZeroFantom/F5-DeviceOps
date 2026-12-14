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
        var rgb=New("Подсветка");var sdkStatus=new FluentAvalonia.UI.Controls.InfoBar{Title="RGB SDK",Message=Lighting.Status(),IsOpen=true,IsClosable=false,Severity=FluentAvalonia.UI.Controls.InfoBarSeverity.Informational};rgb.Children.Add(sdkStatus);rgb.Children.Add(Btn("Проверить наличие SDK",()=>{sdkStatus.Message=Lighting.Status();return Task.CompletedTask;}));
        rgb.Children.Add(Label("Agent проверяет архив и DLL по SHA-256. Загрузка использует версию, утверждённую в этой сборке F5. Для замены ручного импорта откройте Setup.",12,Muted));
        foreach(var (key,title) in new[]{("ghub","Logitech LED"),("msi","Mystic Light")}){
            rgb.Children.Add(Btn("Проверить и загрузить SDK · "+title,()=>Local("Проверка SDK",async()=>{
                RequirePin();var epoch=lockEpoch;var ct=adminActions.Token;
                bool Allowed()=>!ct.IsCancellationRequested&&Unlocked&&epoch==lockEpoch&&!exiting&&active==null&&serviceJob==null;
                try{
                    var note=await RgbSdkProvisioning.Refresh(key,Allowed,ct);
                    if(Allowed())detail.Text=note;
                }catch(OperationCanceledException){if(Allowed())detail.Text="Время загрузки SDK истекло. Кэш сохранён.";}
                catch(HttpRequestException){if(Allowed())detail.Text="Сайт производителя недоступен. Проверьте подключение и повторите.";}
                finally{if(Allowed()){rgbWatch=null;sdkStatus.Message=Lighting.Status();}}
            }),true));
        }
        var color=new TextBox{Text="#F54927",MaxLength=7};var colors=new WrapPanel{Orientation=Orientation.Horizontal};foreach(var hex in new[]{"#F54927","#B3A0FF","#65DDAE","#20C8FF","#FFFFFF","#FF368C","#000000"}){var sw=Btn(hex,()=>{color.Text=hex;return Task.CompletedTask;});sw.Background=Brush.Parse(hex);sw.Foreground=hex is "#000000"?Ink:Canvas;colors.Children.Add(sw);}rgb.Children.Add(colors);var picker=new Avalonia.Controls.ColorPicker{Color=Color.Parse("#F54927"),IsAlphaEnabled=false};picker.ColorChanged+=(_,_)=>{var c=picker.Color;var hex=$"#{c.R:X2}{c.G:X2}{c.B:X2}";if(color.Text!=hex)color.Text=hex;};color.TextChanged+=(_,_)=>{if(MaintenanceJobs.Valid("rgb-pc",color.Text)){var c=Color.Parse(color.Text!);if(c!=picker.Color)picker.Color=c;}};var colorRow=new Grid{ColumnDefinitions=new ColumnDefinitions("Auto,*"),ColumnSpacing=12};colorRow.Children.Add(picker);Grid.SetColumn(color,1);colorRow.Children.Add(color);rgb.Children.Add(colorRow);foreach(var (kind,name) in new[]{("rgb-pc","Применить к ПК · Mystic Light SDK"),("rgb-mouse","Применить к мыши · G HUB SDK")})rgb.Children.Add(Btn(name,()=>Local("Применяем подсветку",async()=>{if(active!=null||serviceJob!=null)throw new InvalidOperationException("Дождитесь завершения задания");var selected=color.Text;var epoch=lockEpoch;var result=await Task.Run(()=>Maintenance.Run(new Job(Guid.NewGuid().ToString("N"),kind,DateTimeOffset.UtcNow,Color:selected),()=>Unlocked&&epoch==lockEpoch&&!exiting&&active==null&&serviceJob==null));sdkStatus.Message=Lighting.Status();rgbWatch=null;detail.Text=result.Summary;WriteLog(result.Summary);journal.Add(result.State=="completed"?"local-rgb-applied":"local-rgb-failed");}),true));rgb.Children.Add(rgbWatchLabel);rgb.Children.Add(Label("SignalRGB · весь управляемый им парк устройств этого ПК. Использует установленную программу; не изменяет цвет отдельных зон.",13,Muted));var brightness=new TextBox{Text="50",MaxLength=3,Watermark="0–100"};rgb.Children.Add(brightness);
        async Task ApplySignal(string mode,int value){
            RequirePin();var epoch=lockEpoch;var ct=adminActions.Token;
            bool Allowed()=>!ct.IsCancellationRequested&&Unlocked&&epoch==lockEpoch&&!exiting&&active==null&&serviceJob==null;
            var result=await RgbLocal.Signal(mode,value,Allowed,ct);
            if(!Allowed())return;
            detail.Text=result;journal.Add("local-rgb-applied");
        }
        rgb.Children.Add(Btn("SignalRGB · яркость",()=>Local("SignalRGB API",async()=>{if(active!=null||serviceJob!=null)throw new InvalidOperationException("ПК занят");if(!int.TryParse(brightness.Text,out var value)||value is <0 or >100)throw new InvalidOperationException("Яркость 0–100");await ApplySignal("brightness",value);})));
        foreach(var (mode,label) in new[]{("on","SignalRGB · включить"),("off","SignalRGB · выключить")})rgb.Children.Add(Btn(label,()=>Local("SignalRGB API",async()=>{if(active!=null||serviceJob!=null)throw new InvalidOperationException("ПК занят");await ApplySignal(mode,0);})));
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
        rgb.Children.Add(Label("Цвет из панели клуба применяется автоматически. Местные настройки доступны администратору.",13,Muted));
    }

    void BuildSoftware(){
        var apps=New("ПО и игры");apps.Children.Add(Btn("Получить список ПО и игр",()=>Local("Получаем инвентаризацию",ReadSoftware),true));apps.Children.Add(software);apps.Children.Add(Label("Программы и лаунчеры",18,Ink));apps.Children.Add(softwareList.View);apps.Children.Add(Label("Установленные игры",18,Ink));apps.Children.Add(gameList.View);apps.Children.Add(Label("Источники обновлений · откроются в браузере этого ПК; автоматическая установка не выполняется.",13,Muted));var sourceButtons=new WrapPanel{Orientation=Orientation.Horizontal};foreach(var (kind,name) in new[]{("software-review-msi","MSI Center"),("software-review-warp","WARP"),("software-review-fixnet","Fixnet"),("launcher-review-steam","Steam"),("launcher-review-epic","Epic Games"),("launcher-review-riot","Riot Client"),("launcher-review-battlenet","Battle.net"),("launcher-review-tlauncher","TLauncher")})sourceButtons.Children.Add(Btn(name,()=>{if(LauncherReview.Url(kind) is {} url){Open(url);journal.Add("local-source-opened");}return Task.CompletedTask;}));apps.Children.Add(sourceButtons);
        apps.Children.Add(Label("Штатная проверка и восстановление",18,Ink));
        apps.Children.Add(Label("Только на свободной станции. Справка открывается локально; ремонт не запускается автоматически.",13,Muted));
        var repairButtons=new WrapPanel{Orientation=Orientation.Horizontal};
        foreach(var guide in GameRepairCatalog.Read())repairButtons.Children.Add(Btn("Проверка: "+guide.Name,()=>{RequirePin();Open(guide.SourceUrl);journal.Add("local-repair-guide-opened");return Task.CompletedTask;},true));
        apps.Children.Add(repairButtons);
        apps.Children.Add(Label("Игры на диске D: регулярно обновляет сервер клуба. Проверка и ремонт игры доступны по запросу. Обновления лаунчеров на C: выполняются отдельно.",13,Muted));
    }

    void BuildProcesses(){
        var processes=New("Процессы");processes.Children.Add(Btn("Обновить процессы",()=>Local("Читаем процессы",ReadProcesses),true));processes.Children.Add(processesList.View);processesList.SelectionChanged+=()=>{confirmClose.IsChecked=false;};processes.Children.Add(confirmClose);processes.Children.Add(Btn("Закрыть окно",()=>Local("Закрываем окно",async()=>{var r=processesList.Selected;if(confirmClose.IsChecked!=true||r==null||!r.CanClose)throw new InvalidOperationException("Выберите доступное окно и подтвердите закрытие.");var epoch=lockEpoch;var ct=adminActions.Token;confirmClose.IsChecked=false;var result=await Task.Run(()=>LiveInspection.Read(new ProcessLease("local",new ProcessClose(Guid.NewGuid().ToString("N"),r.Pid,r.StartedUtcTicks)),true,ct));if(!Unlocked||epoch!=lockEpoch)return;detail.Text=result.Result;RenderProcesses(result.Processes);journal.Add("process-close-request");})));
    }

    Action? refreshBrowserModes,resetMaintenanceConsent;
    void BuildMaintenance(){
        var view=New("Обслуживание");
        view.Children.Add(new FluentAvalonia.UI.Controls.InfoBar{Title="Обслуживание",Message="Для системных изменений требуется свободный ПК и подтверждение Windows.",Severity=FluentAvalonia.UI.Controls.InfoBarSeverity.Informational,IsOpen=true,IsClosable=false});
        var confirm=new ToggleSwitch{Content="ПК свободен",OnContent="Подтверждено",OffContent="Не подтверждено"};
        view.Children.Add(confirm);
        view.Children.Add(Label("Для установки G HUB, NVIDIA App и драйвера нужен FlaUI Worker. Для проверки версий запускать его не требуется.",13,Muted));
        view.Children.Add(Btn("Запустить FlaUI Worker",()=>{
            RequirePin();
            if(confirm.IsChecked!=true||guest.HasGuestSession||guest.ActionRunning||GuestResources.GameRunning()||active!=null||serviceJob!=null||localBusy)
                throw new InvalidOperationException("Нужен свободный ПК без игр, активных заданий и гостевой сессии. Подтвердите, что ПК свободен.");
            confirm.IsChecked=false;
            StartMode("--worker",true);
            detail.Text="Подтвердите запуск в окне Worker. Дождитесь готовности и отдельно выберите обновление. Установка ещё не запущена.";
            return Task.CompletedTask;
        }));
        var browserConfirm=new ToggleSwitch{Content="ПК свободен",OnContent="Подтверждено",OffContent="Не подтверждено"};resetMaintenanceConsent=()=>{confirm.IsChecked=false;browserConfirm.IsChecked=false;};
        async Task Run(string kind){
            var confirmation=BrowserModes.Command(kind)?browserConfirm:confirm;
            if(confirmation.IsChecked!=true)throw new InvalidOperationException("Подтвердите, что ПК свободен.");
            confirmation.IsChecked=false;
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
        var browserView=New("Браузеры");browserView.Children.Add(browserConfirm);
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
            var group=new StackPanel{Spacing=8};group.Children.Add(Label(title,18,Ink));
            var actions=new WrapPanel{Orientation=Orientation.Horizontal};foreach(var (kind,name) in items)actions.Children.Add(Btn(name,()=>Run(kind)));
            group.Children.Add(actions);view.Children.Add(new Border{Background=Surface,CornerRadius=new CornerRadius(16),Padding=new Thickness(16),Child=group});
        }
        view.Children.Add(Label("Обслуживание Steam и утверждённые сетевые профили запускаются из веб-панели на пилотном ПК.",12,Muted));
    }

    void BuildJournal(){
        var journalPage=New("Журнал");journalPage.Children.Add(Btn("Обновить журнал",()=>Local("Читаем журнал",async()=>{var epoch=lockEpoch;var path=Path.Combine(folder,"agent.log");var lines=await Task.Run(()=>File.Exists(path)?File.ReadLines(path).TakeLast(1000).Reverse().ToArray():Array.Empty<string>());if(!Unlocked||epoch!=lockEpoch)return;logs.SetItems(lines.Select(x=>new InspectorItem(x,"Локальный журнал","",x)));logStatus.Text="Последние записи: "+lines.Length+" (до 1000)";})));journalPage.Children.Add(logStatus);journalPage.Children.Add(logs.View);
    }

    void BuildTransfer(){
        var transferPage=New("Передача файлов");transfers=new TransferPanel(this,Send,()=>Unlocked?adminSession:null,()=>cfg?.Id);transfers.AddTo(transferPage,(label,action,primary)=>Btn(label,action,primary));
    }

    void BuildSettings(){
        var config=New("Настройки");config.Children.Add(Label("Сетевое подключение управляется службой F5 автоматически. Логин пользователя F5 не требуется.",14,Muted));config.Children.Add(Btn("Подключение и обслуживание",()=>{StartMode("--setup",true);return Task.CompletedTask;}));config.Children.Add(Btn("Автоматизация FlaUI",()=>{StartMode("--worker",true);return Task.CompletedTask;}));config.Children.Add(Btn("Редактор сценариев",()=>{StartMode("--studio",true);return Task.CompletedTask;}));config.Children.Add(Btn("Запись гостевого сценария FlaUI",()=>{StartMode("--guest-scenario-recorder",true);return Task.CompletedTask;}));config.Children.Add(Btn("Проверить связь",Tick));config.Children.Add(Btn("Свернуть в трей",()=>{MinimizeToTray();return Task.CompletedTask;}));
    }

}
