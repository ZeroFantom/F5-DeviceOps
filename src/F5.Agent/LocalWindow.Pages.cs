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
        var processes=New("Процессы");processes.Children.Add(Btn("Обновить процессы",()=>Local("Читаем процессы",ReadProcesses),true));processes.Children.Add(processesList.View);processesList.SelectionChanged+=()=>confirmClose.IsChecked=false;processes.Children.Add(confirmClose);processes.Children.Add(Btn("Закрыть окно",()=>Local("Закрываем окно",async()=>{var r=processesList.Selected;if(confirmClose.IsChecked!=true||r==null||!r.CanClose)throw new InvalidOperationException("Выберите доступное окно и подтвердите закрытие.");var epoch=lockEpoch;var ct=adminActions.Token;confirmClose.IsChecked=false;var result=await Task.Run(()=>LiveInspection.Read(new ProcessLease("local",new ProcessClose(Guid.NewGuid().ToString("N"),r.Pid,r.StartedUtcTicks)),true,ct));if(!Unlocked||epoch!=lockEpoch)return;detail.Text=result.Result;RenderProcesses(result.Processes);journal.Add("process-close-request");})));processes.Children.Add(allowClose);
    }

    void BuildMaintenance(){
        var maintenancePage=New("Обслуживание");maintenancePage.Children.Add(Label("Действия только на этом ПК. Административные операции требуют подтверждения Windows; ход задания показывает служба.",14,Muted));
        var confirm=new CheckBox{Content="ПК свободен. Подтверждаю выбранное действие."};maintenancePage.Children.Add(confirm);
        var actions=new WrapPanel{Orientation=Orientation.Horizontal};
        foreach(var (kind,name) in new[]{("update-software-scan","Обновить инвентаризацию ПО"),("update-nvidia-check","Проверить драйвер NVIDIA"),("update-nvidia-driver","Обновить драйвер NVIDIA"),("update-nvidia-app","Обновить NVIDIA App"),("update-ghub","Обновить G HUB"),("update-steam","Обновить Steam"),("fix-apex-network","Включить Zapret · Discord / YouTube / Apex"),("browser-normal","Обычный режим браузеров"),("browser-private","Принудительное инкогнито"),("browser-no-private","Запрет инкогнито"),("restart-pc","Перезагрузить ПК")})actions.Children.Add(Btn(name,async()=>{if(confirm.IsChecked!=true)throw new InvalidOperationException("Подтвердите выбранное действие.");confirm.IsChecked=false;await Local("Отправляем запрос службе",async()=>{using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,"--local-operation "+kind){UseShellExecute=true,Verb="runas"})??throw new IOException("Не запущено подтверждение Windows");await child.WaitForExitAsync();detail.Text=child.ExitCode==0?"Задание принято сервером. Смотрите прогресс.":"Задание не принято. Проверьте службу, сервер и готовность автоматизации.";});await Tick();}));
        maintenancePage.Children.Add(actions);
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
