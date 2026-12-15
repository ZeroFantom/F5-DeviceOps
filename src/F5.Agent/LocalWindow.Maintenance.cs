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
    async Task FinishTests(){if(!testing||checks.Any(x=>x.SelectedIndex==0))throw new InvalidOperationException("Отметьте все четыре результата.");var result=string.Join("; ",DeviceTests.Names.Select((n,i)=>n+": "+checks[i].SelectedItem));detail.Text=result;WriteLog(result);journal.Add(checks.Any(x=>x.SelectedIndex==2)?"device-tests-defect":"device-tests-passed",active?.Id);testing=false;testResumeUntil=default;if(active?.Kind=="device-test"){pending=new("completed",result);await Tick();}RefreshActivity();}
    void RefreshActivity(){var job=serviceJob;guest.MaintenanceActivity(!exiting&&(localBusy||testing||work!=null||active!=null||job!=null||pending!=null));var value=localPercent??(testing?checks.Count(x=>x.SelectedIndex>0)*25:(int?)null);if(value==null&&job!=null){var match=System.Text.RegularExpressions.Regex.Match(job.Progress??"",@"(\d{1,3})\s*%");if(match.Success&&int.TryParse(match.Groups[1].Value,out var n))value=Math.Clamp(n,0,99);}stage.Text=localStage??(testing?"Проверка устройств":pending!=null?"Отправка результата":work!=null?"Обслуживание":job?.Progress??(job!=null?job.Kind:"Готов к работе"));progress.IsVisible=IsVisible&&(localBusy||testing||work!=null||job!=null||pending!=null);progress.IsIndeterminate=value==null&&progress.IsVisible;progress.Value=value??0;decline.IsEnabled=active?.Kind=="device-test";webResults.IsVisible=testing||active?.Kind=="device-test";submit.IsEnabled=testing;RefreshOverview();refreshBrowserModes?.Invoke();}
    // Bulk model data is not JSON IPC: only this fixed endpoint uses the registered station HTTPS origin.

    async Task<JobResult> RemoteOpenRgb(Job job){
        bool Permitted()=>RemoteJob(job)&&DateTimeOffset.UtcNow-job.Created<=TimeSpan.FromSeconds(90)&&job.Created<=DateTimeOffset.UtcNow.AddSeconds(5);
        if(!Permitted()||!OpenRgbCommand.Ready(rgbWatch,job.Color,DateTimeOffset.UtcNow))return new("declined","OpenRGB: истёк запрос, разрешение или данные устройства");
        try{return new("completed",await OpenRgbSdk.ApplyRemote(job.Color,Permitted));}catch(Exception){return new("failed","OpenRGB: результат не подтверждён; обновите список и проверьте цвет визуально. Автоповтора нет.");}
    }

    async Task DesktopWork(){
        if(exiting)return;
        if(desktopPending!=null){using var sent=await Send(HttpMethod.Post,"desktop/result",desktopPending);if(sent.IsSuccessStatusCode||(int)sent.StatusCode is 400 or 404 or 409 or 413)desktopPending=null;return;}
        if(!RemoteReady||remoteJobPending||active!=null||serviceJob!=null||localBusy||!DesktopShell.Idle()){desktopJobPending=false;return;}
        using var response=await Send(HttpMethod.Get,"desktop/work?shortcuts=1");
        if((int)response.StatusCode==204||!response.IsSuccessStatusCode){desktopJobPending=false;return;}
        var job=await response.Content.ReadFromJsonAsync<DesktopTask>(cancellationToken:lifetime.Token);
        if(exiting)return;
        if(job==null||!Guid.TryParseExact(job.Id,"N",out _)||job.ExpiresAt<=DateTimeOffset.UtcNow){desktopJobPending=false;return;}
        desktopJobPending=true;
        // Preempt only on a real delivered job. The server repeats delivered jobs until result or expiry.
        if(guest.ActionRunning){guest.PauseGuestActions();return;}
        if(!RemoteReady||!DesktopShell.Idle()){desktopJobPending=false;return;}
        if(!desktopDone.Add(job.Id)){desktopPending=new(job.Id,false,"Повторное выполнение заблокировано");return;}if(desktopDone.Count>1000)desktopDone.Clear();
        try{
            desktopPending=job.Kind switch{
                "capture" or "capture-content"=>await CaptureDesktop(job),
                "wallpaper-desktop" or "wallpaper-lock" or "wallpaper-both" when job.Kind=="wallpaper-"+job.Background?.Target=>
                    await DesktopImages.Apply(job,folder,lifetime.Token),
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
        desktopJobPending=false;
        journal.Add(desktopPending.Success?"desktop-operation-completed":"desktop-operation-failed",job.Id);
    }
    async Task<DesktopTaskResult> CaptureDesktop(DesktopTask job){
        var source=DesktopShell.Capture(out var skipped);
        var (grid,links)=await Task.Run(()=>DesktopContentTransfer.Capture(source));
        if(!DesktopShell.Idle())return new(job.Id,false,"ПК занят, эталон не отправлен.");
        var summary=$"Получено ярлыков · {grid.Icons.Length}. С иконками · {grid.Icons.Count(i=>i.OriginalIconPng!=null)}.";
        if(skipped>0)summary+=$" Неоднозначные или недоступные позиции · {skipped}.";
        return new(job.Id,true,summary,grid,job.Kind=="capture-content"?links:null);
    }
    async Task<DesktopTaskResult> ApplyGrid(DesktopTask job){
        try{DesktopShell.RequireManualLayout();}
        catch(InvalidOperationException){return new(job.Id,false,"Отключите автоматическое упорядочивание значков в Проводнике.");}
        string summary="";
        if(job.Renames is {Length:>0}){
            var count=await Task.Run(()=>DesktopContentTransfer.Rename(job.Grid!,job.Renames));
            summary=$"Переименовано · {count}. ";
        }
        if(job.Content!=null||job.Grid!.Icons.Any(i=>i.Customized))
            summary+=await Task.Run(()=>DesktopContentTransfer.Apply(job,folder));
        if(summary.Length>0)await Task.Delay(1500,lifetime.Token);
        if(!DesktopShell.Idle())return new(job.Id,false,summary+"ПК занят, позиции не менялись.");
        try{return new(job.Id,true,summary+DesktopShell.Apply(job.Grid!,folder,job.Id));}
        catch(Exception e){return new(job.Id,false,summary+$"Не удалось подтвердить позиции (0x{e.HResult:X8}). Проверьте совпадение имён и свободное место в сетке.");}
    }
    bool TryPauseForUpdate(){
        if(replay is {IsCompleted:false}||!EntryPoint.Managed||exiting||busy||localBusy||testing||Unlocked||active!=null||serviceJob!=null||pending!=null||work!=null||desktopPending!=null||guest.ActionRunning||transfers?.Working==true||scanWork is {IsCompleted:false})return false;
        try{
            var installed=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent");
            if(!Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar).Equals(installed,StringComparison.OrdinalIgnoreCase))return false;
            var marker=Path.Combine(installed,UpdatePause.FileName);if(!File.Exists(marker)||new FileInfo(marker).Length>1024||(File.GetAttributes(marker)&FileAttributes.ReparsePoint)!=0)return false;
            var request=System.Text.Json.JsonSerializer.Deserialize<UpdatePause>(File.ReadAllText(marker));if(request==null||!request.Valid(DateTimeOffset.UtcNow)||!DesktopShell.Idle())return false;
            StopForShutdown();desktop.Shutdown();return true;
        }catch{return false;}
    }
    async Task<JobResult> GuideRecovery(Job job,GameRecoveryGuide guide,AgentJobControl control){
        if(!RemoteJob(job)||guest.HasGuestSession||DateTimeOffset.UtcNow-job.Created>TimeSpan.FromMinutes(10))return new("declined","Сеанс или запрос истёк.");
        var update=GameRecovery.UpdateGame(job.Kind);
        using var autoCancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);recoveryAutomation=autoCancel;
        var dialog=new Window{Title="F5 · "+guide.Name,Width=540,Height=440,Background=Canvas,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        recoveryDialog=dialog;
        dialog.Deactivated+=(_,_)=>Dispatcher.UIThread.Post(()=>{if(ReferenceEquals(recoveryDialog,dialog)&&!dialog.IsActive&&!IsActive&&Unlocked)LockAdmin();});
        var body=new StackPanel{Spacing=12,Margin=new Thickness(20)};
        body.Children.Add(Label((update!=null?"Обновление · ":"Восстановление · ")+guide.Name,22,Ink));
        body.Children.Add(Label("Действия выполняет техник вручную. Не отключайте защиту и не вводите данные клиентов.",14,Muted));
        body.Children.Add(Label(guide.Steps,15,Ink));
        bool began=false;Task<GuestActionResult>? verification=null;
        var open=new Button{Content="Открыть официальную инструкцию"};
        var ok=new Button{Content="Проверено техником: запуск успешен",IsEnabled=false};
        var fail=new Button{Content="Проверено техником: проблема осталась",IsEnabled=false};
        open.Click+=(_,_)=>{if(!RemoteJob(job))return;try{Open(guide.Url);began=true;ok.IsEnabled=fail.IsEnabled=true;}catch{body.Children.Add(Label("Не удалось открыть источник.",13,Accent));}};
        ok.Click+=(_,_)=>{if(RemoteJob(job)&&began)dialog.Close(new JobResult("completed",guide.Name+": на станции отмечен успешный запуск. Завершение проверки файлов автоматически не подтверждалось."));};
        fail.Click+=(_,_)=>{if(RemoteJob(job)&&began)dialog.Close(new JobResult("failed",guide.Name+": на станции отмечено, что проблема осталась."));};
        var cancel=new Button{Content="Отменить / не проверено"};cancel.Click+=(_,_)=>dialog.Close(new JobResult("declined","Техник не подтвердил результат."));
        body.Children.Add(open);
        if(update!=null||SteamGameVerification.Supports(job.Kind)||LauncherGameVerification.Supports(job.Kind)){
            bool steam=SteamGameVerification.Supports(job.Kind);
            body.Children.Add(Label(update!=null?"FlaUI: заранее откройте отдельное окно выбранной игры с кнопкой обновления.":steam?"FlaUI: заранее откройте в Steam свойства нужной игры → Установленные файлы.":LauncherGameVerification.Instructions(job.Kind),13,Muted));
            body.Children.Add(Label("Окно лаунчера должно быть подготовлено до отправки задания. Один вызов только при однозначном распознавании игры и элемента. Не переключайтесь в другое приложение до вызова. Завершение проверки подтверждает техник.",13,Muted));
            var automationStatus=Label("Ожидает локального подтверждения.",13,Muted);
            var verify=new Button{Content=update!=null?"FlaUI · запросить обновление игры":"FlaUI · запустить проверку файлов"};
            bool attempted=false;
            verify.Click+=async(_,_)=>
            {
                if(attempted||!RemoteJob(job))return;
                attempted=true;verify.IsEnabled=false;automationStatus.Text="Поиск разрешённого элемента в лаунчере…";
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(autoCancel.Token);
                var remaining=job.Created.AddMinutes(10)-DateTimeOffset.UtcNow;
                if(remaining<=TimeSpan.Zero){automationStatus.Text="Срок задания истёк.";return;}
                deadline.CancelAfter(remaining<TimeSpan.FromSeconds(15)?remaining:TimeSpan.FromSeconds(15));
                var token=deadline.Token;
                try{
                    int guards=0;
                    bool Ready()=>!token.IsCancellationRequested&&RemoteJob(job)&&ReferenceEquals(recoveryDialog,dialog)&&dialog.IsVisible&&!exiting&&active?.Id==job.Id&&!guest.HasGuestSession&&serviceJob==null;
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
                    if(outcome.Ok&&RemoteJob(job)){began=true;ok.IsEnabled=fail.IsEnabled=true;}
                }catch(OperationCanceledException){automationStatus.Text="Время истекло или сеанс закрыт. Проверьте лаунчер вручную: нажатие могло уже произойти. Повтор не выполняется.";}
                catch(Exception){automationStatus.Text="FlaUI: результат не подтверждён. Продолжите вручную.";}
                finally{deadline.Cancel();}
            };
            body.Children.Add(verify);body.Children.Add(automationStatus);
        }
        body.Children.Add(ok);body.Children.Add(fail);body.Children.Add(cancel);dialog.Content=new ScrollViewer{Content=body};
        Reveal();
        try{return await dialog.ShowDialog<JobResult?>(this).WaitAsync(TimeSpan.FromMinutes(10),control.Token)??new("declined","Окно закрыто без результата.");}
        catch(TimeoutException){dialog.Close();return new("declined","Время ручной проверки истекло; результат не подтверждён.");}
        catch(OperationCanceledException) when(control.Requested){
            dialog.Close();
            if(!began&&verification==null)return AgentJobControl.Cancelled("Запрос восстановления отменён до действий в лаунчере.");
            // A vendor UI action can already have been delivered. Do not terminate the client
            // or report rollback. Keep the next job blocked until this invocation settles.
            if(verification!=null){
                try{await verification;}catch(Exception e){WriteLog("Recovery cancellation: "+e.GetType().Name);}
            }
            return new("declined","Подтверждение остановлено. Действие в лаунчере могло начаться, проверьте состояние игры.");
        }
        catch(OperationCanceledException){dialog.Close();return new("declined","Проверка отменена.");}
        finally{autoCancel.Cancel();if(verification!=null){try{await verification;}catch(Exception e){WriteLog("Recovery worker: "+e.GetType().Name);}}recoveryAutomation=null;recoveryDialog=null;}
    }
}
