using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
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
using Portal = F5.AgentInternal.GuestPortalUi;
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
/// <summary>Локальное обслуживание, проверка периферии и состояние операций.</summary>
internal sealed partial class LocalWindow {
    async Task Local(string title,Func<Task> action){if(localBusy||busy||guest.ActionRunning||active!=null||serviceJob!=null){detail.Text="ПК занят другой операцией. Повторите после её завершения.";return;}localBusy=true;localStage=title;RefreshActivity();try{await action();}finally{localBusy=false;localStage=null;localPercent=null;RefreshActivity();}}
    async Task Scan(){
        var task=scanWork??=Inventory.Read();
        Snapshot report;
        try{report=await task;}
        catch(Exception e){report=new Snapshot(Environment.MachineName,Environment.OSVersion.VersionString,[],"Ошибка инвентаризации: "+e.GetType().Name,InventoryAt:DateTimeOffset.UtcNow);}
        if(!ReferenceEquals(scanWork,task))return;
        scanWork=null;StoreInventory(report);
    }
    void StoreInventory(Snapshot report){
        snapshot=report;lastScan=DateTimeOffset.UtcNow;
        inventory.Text=snapshot.InventoryError??$"Устройств: {snapshot.Devices.Length} · проверено {lastScan.ToLocalTime():HH:mm:ss}";
        deviceList.SetItems(snapshot.Devices.Select(x=>new InspectorItem(x.Name,x.Class,x.Status,$"{x.Name} · {x.Class} · {x.Status}")));
        journal.Add(snapshot.InventoryError==null?"inventory-completed":"inventory-failed");
    }
    async Task OpenTests(){if(localBusy)return;testResumeUntil=default;testing=true;foreach(var c in checks)c.SelectedIndex=0;localBusy=true;localStage="Открываем тесты";try{var errors=0;for(int i=0;i<DeviceTests.Urls.Length;i++){try{Open(DeviceTests.Urls[i]);}catch{errors++;}localPercent=(i+1)*25;RefreshActivity();await Task.Yield();}detail.Text=errors==0?"Отметьте результаты четырёх тестов":"Не все страницы открылись. Повторите вручную.";journal.Add(errors==0?"device-tests-opened":"device-tests-error",active?.Id);}finally{localBusy=false;localStage=null;localPercent=null;RefreshActivity();}}
    async Task FinishTests(){if(!testing||checks.Any(x=>x.SelectedIndex==0))throw new InvalidOperationException("Отметьте все четыре результата.");var result=string.Join("; ",DeviceTests.Names.Select((n,i)=>n+": "+checks[i].SelectedItem));detail.Text=result;WriteLog(result);journal.Add(checks.Any(x=>x.SelectedIndex==2)?"device-tests-defect":"device-tests-passed",active?.Id);testing=false;testResumeUntil=default;if(active?.Kind==CommandId.DeviceTest){pending=new("completed",result);await Tick();}RefreshActivity();}
    /// <summary>Обновляет только существующие элементы интерфейса. Фоновая работа не требует нового окна.</summary>
    void RefreshActivity()
    {
        var running = !exiting && (localBusy || testing || work != null || active != null ||
            serviceJob != null || pending != null);
        guest.MaintenanceActivity(running);

        var tooltip = ActivityPresentation.TrayTooltip(running, transferPending, audioStatusEnabled) + (transitionTimer.IsEnabled ? " · Наблюдение кнопок в играх" : useTimer.IsEnabled ? " · Периферия: замеры" : "");
        if (!exiting && tray != null && tray.ToolTipText != tooltip)
            tray.ToolTipText = tooltip;

        var value = localPercent ?? (testing
            ? checks.Count(x => x.SelectedIndex > 0) * 100 / checks.Length
            : ActivityPresentation.Progress(serviceJob?.Progress));
        stage.Text = localStage ?? ActivityStage();
        progress.IsVisible = IsVisible && running;
        progress.IsIndeterminate = value == null && progress.IsVisible;
        progress.Value = value ?? 0;
        decline.IsEnabled = active?.Kind == CommandId.DeviceTest;
        webResults.IsVisible = testing || decline.IsEnabled;
        submit.IsEnabled = testing;
        RefreshOverview();
        refreshBrowserModes?.Invoke();
    }

    /// <summary>Подбирает пояснение этапа для открытого раздела обслуживания.</summary>
    string ActivityStage()
    {
        if (testing) return "Проверка устройств";
        if (pending != null) return "Отправка результата";
        if (work != null || active != null) return "Обслуживание";
        return serviceJob?.Progress ?? serviceJob?.Kind ?? "Готов к работе";
    }

    // Bulk model data is not JSON IPC: only this fixed endpoint uses the registered station HTTPS origin.

    async Task<JobResult> RemoteOpenRgb(Job job){
        bool Permitted()=>RemoteJob(job)&&DateTimeOffset.UtcNow-job.Created<=TimeSpan.FromSeconds(90)&&job.Created<=DateTimeOffset.UtcNow.AddSeconds(5);
        if(!Permitted()||!OpenRgbCommand.Ready(rgbWatch,job.Color,DateTimeOffset.UtcNow))return new("declined","OpenRGB: истёк запрос, разрешение или данные устройства");
        try{return new("completed",await OpenRgbSdk.ApplyRemote(job.Color,Permitted));}catch(Exception){return new("failed","OpenRGB: результат не подтверждён; обновите список и проверьте цвет визуально. Автоповтора нет.");}
    }

    async Task SendDesktopResult(){
        if(desktopPending==null||exiting)return;
        using var sent=await Send(HttpMethod.Post,"desktop/result",desktopPending);
        if(sent.IsSuccessStatusCode||(int)sent.StatusCode is 404 or 409)desktopPending=null;
        else if((int)sent.StatusCode is 400 or 413){
            desktopPending=new(desktopPending.Id,false,"Сервер отклонил размер или формат результата.");
            using var rejected=await Send(HttpMethod.Post,"desktop/result",desktopPending);
            if(rejected.IsSuccessStatusCode||(int)rejected.StatusCode is 400 or 404 or 409 or 413)desktopPending=null;
        }
    }
    async Task DesktopWork(){
        if(exiting)return;
        await SendDesktopResult();
        if(desktopPending!=null||exiting)return;
        using var response=await Send(HttpMethod.Get,LocalTransport.DesktopWorkPath);
        if((int)response.StatusCode==204)return;
        response.EnsureSuccessStatusCode();
        var job=await response.Content.ReadFromJsonAsync<DesktopTask>(cancellationToken:lifetime.Token);
        if(exiting||job==null||!Guid.TryParseExact(job.Id,"N",out _))return;
        desktopJobPending=true;
        try{
            if(job.ExpiresAt<=DateTimeOffset.UtcNow)desktopPending=new(job.Id,false,"Срок задания истёк. Проверьте часы станции.");
            else if(!RemoteReady||!DesktopShell.CommandReady())desktopPending=new(job.Id,false,"Разблокируйте рабочий стол Windows и повторите задание.");
            else if(remoteJobPending||active!=null||serviceJob!=null||localBusy||testing||replay is {IsCompleted:false})
                desktopPending=new(job.Id,false,"ПК занят другой операцией. Повторите после её завершения.");
            else if(!desktopDone.Add(job.Id))desktopPending=new(job.Id,false,"Повторное выполнение заблокировано.");
            else{
                if(desktopDone.Count>1000){desktopDone.Clear();desktopDone.Add(job.Id);}
                if(guest.ActionRunning){
                    guest.PauseGuestActions();
                    for(var n=0;guest.ActionRunning&&n<10;n++)await Task.Delay(100,lifetime.Token);
                }
                if(guest.ActionRunning||!RemoteReady||!DesktopShell.CommandReady())
                    desktopPending=new(job.Id,false,"Рабочий стол недоступен. Повторите задание после завершения текущего действия.");
                else await ExecuteDesktop(job);
            }
            if(desktopPending!=null)journal.Add(desktopPending.Success?"desktop-operation-completed":"desktop-operation-failed",job.Id);
            // Do not wait for another heartbeat to acknowledge or trigger the next step.
            await SendDesktopResult();
        }finally{desktopJobPending=false;}
    }
    async Task ExecuteDesktop(DesktopTask job){
        if(job.AlignToGrid.HasValue&&job.Kind is not ("apply-content-exact" or "apply-content-exact-edited")){
            desktopPending=new(job.Id,false,"Выбор выравнивания допустим только при точной синхронизации.");return;
        }
        try{
            desktopPending=job.Kind switch{
                "capture" or "capture-content"=>await CaptureDesktop(job),
                "wallpaper-desktop" or "wallpaper-lock" or "wallpaper-both" when job.Background!=null&&job.Kind=="wallpaper-"+job.Background.Target=>
                    job.Background.Slideshow==null?await DesktopImages.Apply(job,folder,lifetime.Token):
                        await Task.Run(()=>ApplyDesktopSlides(job,lifetime.Token),lifetime.Token),
                "apply-content-exact" or "apply-content-exact-edited" when DesktopContentTransfer.ExactRequest(job)=>
                    await ApplyReference(job),
                "apply" or "apply-content" or "apply-edited" or "apply-content-edited" when
                    DesktopLayout.ShortcutsOnly(job.Grid)&&DesktopLayout.ValidRenames(job.Grid!,job.Renames)&&
                    (job.Kind.Contains("content")?DesktopContentRules.Valid(job.Content):job.Content==null)=>await ApplyGrid(job),
                "repair" or "repair-only"=>new(job.Id,true,await Task.Run(()=>DesktopShortcutRepair.Run(folder,job.Id,quarantine:job.Kind=="repair"))),
                _=>new(job.Id,false,"Операция или формат рабочего стола не поддерживаются.")
            };
        }catch(Exception e){
            var stage=job.Kind switch{"capture" or "capture-content"=>"Снятие эталона","repair" or "repair-only"=>"Ремонт ярлыков",
                _ when job.Background!=null=>"Обои",_=>"Применение сетки"};
            WriteLog($"Desktop {job.Kind}: {e.GetType().Name} 0x{e.HResult:X8}");
            desktopPending=new(job.Id,false,stage+" · "+DesktopRead.Describe(e,job.Kind.Contains("content")));
        }
    }
    async Task<DesktopTaskResult> CaptureDesktop(DesktopTask job){
        var source=DesktopShell.Capture(out var skipped);
        var ct=lifetime.Token;
        var (grid,links)=await Task.Run(()=>DesktopContentTransfer.Capture(source,job.CaptureBackgrounds!=null),ct);
        if(!DesktopShell.CommandReady())return new(job.Id,false,"Рабочий стол заблокирован, эталон не отправлен.");
        var (images,notes)=await Task.Run(()=>DesktopBackgroundCapture.Read(job.CaptureBackgrounds,ct,
            (screen,frames,interval,shuffle,position)=>UploadDesktopSlides(job,screen,frames,interval,shuffle,position,ct)),ct);
        if(!RemoteReady||!DesktopShell.CommandReady())return new(job.Id,false,"Сеанс изменился, эталон не отправлен.");
        if(grid.Icons.Length==0&&images==null)return new(job.Id,false,"Нет доступных ярлыков или фонов. Предыдущий эталон сохранён.");
        var summary=$"Получено ярлыков · {grid.Icons.Length}. С иконками · {grid.Icons.Count(i=>i.OriginalIconPng!=null)}.";
        if(skipped>0)summary+=$" Неоднозначные или недоступные позиции · {skipped}.";
        if(notes.Length>0)summary+=" "+notes;
        bool? incomplete=null;
        if(job.Kind=="capture-content"){
            incomplete=skipped!=0||source.Icons.Length!=grid.Icons.Length||
                !await Task.Run(()=>DesktopContentTransfer.CompleteInventory(grid),ct);
            if(incomplete==true)summary+=" Список ярлыков неполный. Точная синхронизация недоступна.";
        }
        DesktopFolderArchive? archive=null;
        if(job.IncludeFolders){
            if(incomplete!=false)return new(job.Id,false,"Неполный список ярлыков. Предыдущий эталон сохранён.");
            var folders=DesktopShell.CaptureFolders(grid);
            archive=await Task.Run(()=>UploadFolders(job,grid,folders,ct),ct);
            if(!DesktopShell.CaptureFolders(grid).OrderBy(i=>i.Key).SequenceEqual(folders.OrderBy(i=>i.Key)))
                return new(job.Id,false,"Пока передавались данные, рабочий стол изменился. Повторите снятие эталона.");
            summary+=$" Папок · {folders.Length}. Файлов · {archive.FileCount}. Исключено · {archive.Excluded}.";
        }
        var result=new DesktopTaskResult(job.Id,true,summary,grid,job.Kind=="capture-content"?links:null,Backdrops:images,IncompleteGrid:incomplete,Archive:archive,Partial:incomplete==true||
            job.CaptureBackgrounds!=null&&images?.Select(job.CaptureBackgrounds)==null);
        if(JsonSerializer.SerializeToUtf8Bytes(result,JsonSerializerOptions.Web).Length>LocalTransport.DesktopResultLimit)
            return new(job.Id,false,"Эталон слишком большой. Попробуйте снять его с одним фоном.");
        return result;
    }
    async Task<DesktopTaskResult> ApplyGrid(DesktopTask job){
        try{DesktopShell.RequireManualLayout();}
        catch(InvalidOperationException){return new(job.Id,false,"Отключите автоматическое упорядочивание значков в Проводнике.");}
        string summary="";
        if(job.Renames is {Length:>0}){
            var count=await Task.Run(()=>DesktopContentTransfer.Rename(job.Grid!,job.Renames));
            summary=$"Переименовано · {count}. ";
        }
        bool partial=false;
        if(job.Content!=null||job.Grid!.Icons.Any(i=>i.Customized)){
            var links=await Task.Run(()=>DesktopContentTransfer.Apply(job,folder));
            partial=links.Partial;
            summary+=links.Summary;
        }
        if(summary.Length>0)await Task.Delay(1500,lifetime.Token);
        if(!DesktopShell.CommandReady())return new(job.Id,false,summary+"ПК занят, позиции не менялись.");
        try{
            var placement=await DesktopContentTransfer.OnDesktopThread(()=>DesktopShell.Arrange(job.Grid!,folder,job.Id));
            return new(job.Id,true,summary+placement.Summary,Partial:partial||placement.Partial);
        }
        catch(DesktopReadError e){return new(job.Id,false,summary+e.Message);}
        catch(Exception e){return new(job.Id,false,summary+$"Не удалось подтвердить позиции (0x{e.HResult:X8}). Проверьте совпадение имён и свободное место в сетке.");}
    }
    bool TryPauseForUpdate(){
        if(replay is {IsCompleted:false}||exiting||busy||localBusy||testing||active!=null||serviceJob!=null||pending!=null||work!=null||desktopPending!=null||guest.ActionRunning||transfers?.Working==true||scanWork is {IsCompleted:false})return false;
        try{
            var installed=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent");
            if(!Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar).Equals(installed,StringComparison.OrdinalIgnoreCase))return false;
            var marker=Path.Combine(installed,UpdatePause.FileName);if(!File.Exists(marker)||new FileInfo(marker).Length>1024||(File.GetAttributes(marker)&FileAttributes.ReparsePoint)!=0)return false;
            var request=System.Text.Json.JsonSerializer.Deserialize<UpdatePause>(File.ReadAllText(marker));
            if(request==null||!request.Valid(DateTimeOffset.UtcNow)||
                !request.AllowsExit(EntryPoint.Managed,Unlocked,!request.Installer&&DesktopShell.CommandReady(),
                    Volatile.Read(ref gtaSession)!=0||guest.HostingViceLink))return false;
        }catch(Exception e){
            WriteLog($"Agent update pause · validation · {e.GetType().Name} · 0x{e.HResult:X8}");
            return false;
        }
        return shutdown.Request(()=>desktop.Shutdown(),StopForShutdown);
    }
    async Task<JobResult> GuideRecovery(Job job,GameRecoveryGuide guide,AgentJobControl control){
        var remainingTime=job.Created.AddMinutes(10)-DateTimeOffset.UtcNow;
        if(!RemoteJob(job)||guest.ActionRunning||remainingTime<=TimeSpan.Zero||remainingTime>TimeSpan.FromMinutes(10)+TimeSpan.FromSeconds(5))
            return new("declined","Сеанс или запрос истёк.");
        if(InteractionOpen||checkingPin||localBusy||transfers?.Working==true)return new("declined","На станции выполняется другая операция.");
        // The technician must be able to visit the official guide without leaving an
        // administrative session open or invalidating the recovery when focus changes.
        if(adminSession!=null)LockAdmin();
        var update=GameRecovery.UpdateGame(job.Kind);
        using var autoCancel=CancellationTokenSource.CreateLinkedTokenSource(control.Token);
        autoCancel.CancelAfter(remainingTime);
        var title=(update!=null?"Обновление · ":"Восстановление · ")+guide.Name;
        var body=new StackPanel{Spacing=12};
        body.Children.Add(Portal.Text(guide.Steps,15));
        body.Children.Add(Portal.Text("Не отключайте защиту и не вводите данные клиентов.",13,Portal.Muted));
        bool began=false;Task<GuestActionResult>? verification=null;
        JobResult? result=null;
        bool Available()=>!autoCancel.IsCancellationRequested&&IsActive&&IsVisible&&interactionLayer.Current(body)&&
            RemoteJob(job)&&!guest.ActionRunning&&DateTimeOffset.UtcNow<job.Created.AddMinutes(10);
        var open=Portal.Button("Официальная инструкция");
        var ok=Portal.Button("Игра запускается",primary:true);
        var fail=Portal.Button("Проблема осталась");
        ok.IsEnabled=fail.IsEnabled=false;
        var sourceError=Portal.Text("Не удалось открыть источник.",13,Accent);sourceError.IsVisible=false;
        open.Click+=(_,_)=>{
            if(!Available())return;
            try{Open(guide.Url);began=true;ok.IsEnabled=fail.IsEnabled=true;sourceError.IsVisible=false;}
            catch{sourceError.IsVisible=true;}
        };
        void Report(JobResult outcome){
            if(!Available()||!began||verification is { IsCompleted:false })return;
            result=outcome;FinishInteraction(body);
        }
        ok.Click+=(_,_)=>Report(new("completed",guide.Name+": на станции отмечен успешный запуск. Завершение проверки файлов автоматически не подтверждалось."));
        fail.Click+=(_,_)=>Report(new("failed",guide.Name+": на станции отмечено, что проблема осталась."));
        var cancel=Portal.Button("Отменить",quiet:true);
        cancel.Click+=(_,_)=>FinishInteraction(body,false);
        body.Children.Add(open);body.Children.Add(sourceError);
        if(update!=null||SteamGameVerification.Supports(job.Kind)||LauncherGameVerification.Supports(job.Kind)){
            bool steam=SteamGameVerification.Supports(job.Kind);
            body.Children.Add(Portal.Text(update!=null?"Откройте отдельное окно игры с кнопкой обновления.":steam?"В Steam откройте свойства игры → Установленные файлы.":LauncherGameVerification.Instructions(job.Kind),13,Portal.Muted));
            body.Children.Add(Portal.Text("Во время запуска оставайтесь в Agent. Доступна одна попытка.",13,Portal.Muted));
            var automationStatus=Portal.Text("",13,Portal.Muted);automationStatus.IsVisible=false;
            var verify=Portal.Button(update!=null?"Запросить обновление игры":"Запустить проверку файлов");
            bool attempted=false;
            verify.Click+=async(_,_)=>
            {
                if(attempted||!Available())return;
                attempted=true;verify.IsEnabled=open.IsEnabled=ok.IsEnabled=fail.IsEnabled=false;automationStatus.IsVisible=true;automationStatus.Text="Поиск разрешённого элемента в лаунчере…";
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(autoCancel.Token);
                var remaining=job.Created.AddMinutes(10)-DateTimeOffset.UtcNow;
                if(remaining<=TimeSpan.Zero){automationStatus.Text="Срок задания истёк.";return;}
                deadline.CancelAfter(remaining<TimeSpan.FromSeconds(15)?remaining:TimeSpan.FromSeconds(15));
                var token=deadline.Token;
                try{
                    int guards=0;
                    bool Ready()=>!token.IsCancellationRequested&&Available();
                    bool Allowed(){
                        var check=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        var count=Interlocked.Increment(ref guards);
                        Dispatcher.UIThread.Post(async()=>{
                            try{
                                if(!Ready()){check.TrySetResult(false);return;}
                                if(update==null||count==1){check.TrySetResult(true);return;}
                                if(count!=2){check.TrySetResult(false);return;}
                                using var permit=await Send(HttpMethod.Post,"jobs/"+job.Id+"/game-update-permit",new {});
                                check.TrySetResult(permit.StatusCode==System.Net.HttpStatusCode.NoContent&&Ready());
                            }catch{check.TrySetResult(false);}
                        });
                        try{return check.Task.WaitAsync(TimeSpan.FromSeconds(3),token).GetAwaiter().GetResult();}catch{return false;}
                    }
                    verification=Task.Run(()=>update!=null?GuestUiaIsolation.UpdatePilot(Allowed,token,update):GuestUiaIsolation.VerifyGame(job.Kind,Allowed,token),token);
                    var outcome=await verification;
                    automationStatus.Text=outcome.Message;
                    if(outcome.Ok&&RemoteJob(job))began=true;
                }catch(OperationCanceledException){automationStatus.Text="Время истекло или сеанс закрыт. Проверьте лаунчер вручную: нажатие могло уже произойти. Повтор не выполняется.";}
                catch(Exception){automationStatus.Text="FlaUI: результат не подтверждён. Продолжите вручную.";}
                finally{deadline.Cancel();open.IsEnabled=true;ok.IsEnabled=fail.IsEnabled=began;}
            };
            body.Children.Add(verify);body.Children.Add(automationStatus);
        }
        body.Children.Add(Portal.Text("Результат ручной проверки",14,strong:true));
        Grid.SetColumn(fail,1);
        body.Children.Add(new Grid{ColumnDefinitions=new("*,*"),ColumnSpacing=10,Children={ok,fail}});
        body.Children.Add(cancel);
        recoveryAutomation=autoCancel;
        try{
            Reveal();
            // The official guide opens in a browser. Returning to the sheet is allowed,
            // but no UI automation can be authorized while Agent is in the background.
            bool confirmed=await ShowInteractionAsync(title,body,open,autoCancel.Token,dismissOnDeactivate:false);
            if(confirmed&&result!=null)return result;
            if(control.Requested){
                if(!began&&verification==null)return AgentJobControl.Cancelled("Запрос восстановления отменён до действий в лаунчере.");
                return new("declined","Подтверждение остановлено. Действие в лаунчере могло начаться, проверьте состояние игры.");
            }
            if(DateTimeOffset.UtcNow>=job.Created.AddMinutes(10))return new("declined","Время ручной проверки истекло. Результат не подтверждён.");
            return new("declined","Техник не подтвердил результат.");
        }finally{
            autoCancel.Cancel();
            // An action may already have reached the launcher. Keep the queue blocked
            // until the worker settles without trying to roll back the vendor operation.
            if(verification!=null){try{await verification;}catch(Exception e){WriteLog("Recovery worker: "+e.GetType().Name);}}
            recoveryAutomation=null;
        }
    }
}
