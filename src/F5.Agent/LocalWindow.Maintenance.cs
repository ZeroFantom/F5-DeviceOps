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
    async Task Scan(){var task=scanWork??=Inventory.Read();try{snapshot=await task;}catch(Exception e){snapshot=new Snapshot(Environment.MachineName,Environment.OSVersion.VersionString,[],"Ошибка инвентаризации: "+e.GetType().Name,InventoryAt:DateTimeOffset.UtcNow);}finally{scanWork=null;lastScan=DateTimeOffset.UtcNow;}inventory.Text=snapshot.InventoryError??$"Устройств: {snapshot.Devices.Length} · проверено {lastScan.ToLocalTime():HH:mm:ss}";deviceList.SetItems(snapshot.Devices.Select(x=>new InspectorItem(x.Name,x.Class,x.Status,$"{x.Name} · {x.Class} · {x.Status}")));journal.Add(snapshot.InventoryError==null?"inventory-completed":"inventory-failed");}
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
        using var response=await Send(HttpMethod.Get,"desktop/work");
        if((int)response.StatusCode==204||!response.IsSuccessStatusCode){desktopJobPending=false;return;}
        var job=await response.Content.ReadFromJsonAsync<DesktopTask>(cancellationToken:lifetime.Token);
        if(exiting)return;
        if(job==null||!Guid.TryParseExact(job.Id,"N",out _)||job.ExpiresAt<=DateTimeOffset.UtcNow){desktopJobPending=false;return;}
        desktopJobPending=true;
        // Preempt only on a real delivered job. The server repeats delivered jobs until result or expiry.
        if(guest.ActionRunning){guest.PauseGuestActions();return;}
        if(!RemoteReady||!DesktopShell.Idle()){desktopJobPending=false;return;}
        if(!desktopDone.Add(job.Id)){desktopPending=new(job.Id,false,"Повторное выполнение заблокировано");return;}if(desktopDone.Count>1000)desktopDone.Clear();
        try{desktopPending=job.Kind switch{
            "apply-edited" or "apply-content-edited" when DesktopLayout.Valid(job.Grid)&&job.Renames is {Length:>0}&&
                (job.Kind=="apply-edited"||DesktopContentRules.Valid(job.Content))=>await ApplyEditedDesktop(job),
            "capture" or "capture-content"=>await CaptureDesktop(job),
            "apply-content" when DesktopLayout.Valid(job.Grid)&&DesktopContentRules.Valid(job.Content)=>await ApplyDesktopContent(job),"apply" when DesktopLayout.Valid(job.Grid)=>new(job.Id,true,DesktopShell.Apply(job.Grid!,folder,job.Id)),"repair" or "repair-only"=>new(job.Id,true,await Task.Run(()=>DesktopShortcutRepair.Run(folder,job.Id,quarantine:job.Kind=="repair"))),_=>new(job.Id,false,"Неизвестная операция")};}catch(Exception e){journal.Add("desktop-operation-failed",job.Id);WriteLog("Desktop operation: "+e.GetType().Name);desktopPending=new(job.Id,false,"Операция рабочего стола не подтверждена: "+e.GetType().Name+". Проверьте состояние вручную.");}
        desktopJobPending=false;
        journal.Add(desktopPending.Success?"desktop-operation-completed":"desktop-operation-failed",job.Id);
    }
    async Task<DesktopTaskResult> CaptureDesktop(DesktopTask job){
        var readingFiles=false;
        try{
            var grid=DesktopShell.Capture(out var preview,out var skipped);
            var summary=$"Сетка получена. Значков {grid.Icons.Length}.";
            if(skipped>0)summary+=$" Пропущено значков с неоднозначным именем или недоступной позицией {skipped}.";
            if(preview==null)summary+=" Снимок недоступен, показана схема.";
            if(job.Kind=="capture")return new(job.Id,true,summary,grid,Preview:preview);
            readingFiles=true;
            var captured=await Task.Run(DesktopContentTransfer.Capture);
            if(!DesktopShell.Idle())return new(job.Id,false,"ПК занят. Содержимое не отправлено.");
            return new(job.Id,true,summary+$" Объектов {captured.Content.Entries.Length}, исключено {captured.Skipped}.",grid,captured.Content,preview);
        }catch(Exception e){
            var reason=DesktopRead.Describe(e,readingFiles);
            WriteLog($"Desktop capture · {e.GetType().Name} 0x{e.HResult:X8} · {reason}");
            return new(job.Id,false,reason);
        }
    }
    async Task<DesktopTaskResult> ApplyEditedDesktop(DesktopTask job){
        int count;
        try{DesktopShell.RequireManualLayout();}
        catch(Exception){return new(job.Id,false,"Проверьте доступность Проводника и отключите автоматическое упорядочивание значков.");}
        try{count=await Task.Run(()=>DesktopContentTransfer.Rename(job.Grid!,job.Renames!));}
        catch(Exception){return new(job.Id,false,"Переименование прервано. Проверьте конфликты имён, права и состояние общего рабочего стола.");}
        var prefix=$"Переименовано ярлыков · {count}. ";
        try{
            if(count>0)await Task.Delay(1500,lifetime.Token);
            if(!DesktopShell.Idle())return new(job.Id,false,prefix+"ПК занят, позиции не менялись.");
            if(job.Kind=="apply-edited")return new(job.Id,true,prefix+DesktopShell.Apply(job.Grid!,folder,job.Id));
            var result=await ApplyDesktopContent(job);
            return result with{Summary=prefix+result.Summary};
        }catch(Exception){return new(job.Id,false,prefix+"Позиции или содержимое не подтверждены. Проверьте автоматическое упорядочивание Explorer.");}
    }
    async Task<DesktopTaskResult> ApplyDesktopContent(DesktopTask job){
        var summary=await Task.Run(()=>DesktopContentTransfer.Apply(job.Content!,folder,job.Id));
        // Repair existing local shortcuts as well; do not quarantine unresolved links during sync.
        if(!DesktopShell.Idle())return new(job.Id,false,summary+" ПК больше не свободен; сетка не применена.");
        summary+=" "+await Task.Run(()=>DesktopShortcutRepair.Run(folder,job.Id,quarantine:false));
        await Task.Delay(1500,lifetime.Token);
        if(!DesktopShell.Idle())return new(job.Id,false,summary+" ПК больше не свободен; сетка не применена.");
        if(job.Grid!.Icons.Length==0)return new(job.Id,true,summary+" Все значки исключены из сетки.");
        try{return new(job.Id,true,summary+" "+DesktopShell.Apply(job.Grid!,folder,job.Id));}
        catch(Exception){return new(job.Id,false,summary+" Положение значков не подтверждено; созданные файлы сохранены.");}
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
        if(!RemoteJob(job)||guest.HasGuestSession||DateTimeOffset.UtcNow-job.Created>TimeSpan.FromMinutes(10))return new("declined","Сеанс или запрос истёк.");
        var update=GameRecovery.UpdateGame(job.Kind);
        using var autoCancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);recoveryAutomation=autoCancel;
        var dialog=new Window{Title="F5 · "+guide.Name,Width=540,Height=440,Background=Canvas,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        recoveryDialog=dialog;
        dialog.Deactivated+=(_,_)=>Dispatcher.UIThread.Post(()=>{if(ReferenceEquals(recoveryDialog,dialog)&&!dialog.IsActive&&!IsActive&&Unlocked)LockAdmin();});
        var body=new StackPanel{Spacing=12,Margin=new Thickness(20)};
        body.Children.Add(Label((update!=null?"Обновление · ":"Восстановление · ")+guide.Name,22,Ink));
        body.Children.Add(Label("Подтвердите, что ПК выделен для обслуживания и игра закрыта. Действия выполняет техник вручную. Не отключайте защиту и не вводите данные клиентов.",14,Muted));
        body.Children.Add(Label(guide.Steps,15,Ink));
        var consent=new CheckBox{Content="ПК свободен, согласен выполнить проверку",Foreground=Ink};body.Children.Add(consent);
        bool began=false;Task<GuestActionResult>? verification=null;
        var open=new Button{Content="Открыть официальную инструкцию",IsEnabled=false};
        var ok=new Button{Content="Проверено техником: запуск успешен",IsEnabled=false};
        var fail=new Button{Content="Проверено техником: проблема осталась",IsEnabled=false};
        consent.IsCheckedChanged+=(_,_)=>{open.IsEnabled=consent.IsChecked==true;ok.IsEnabled=fail.IsEnabled=consent.IsChecked==true&&began;};
        open.Click+=(_,_)=>{if(!RemoteJob(job)||consent.IsChecked!=true)return;try{Open(guide.Url);began=true;ok.IsEnabled=fail.IsEnabled=true;}catch{body.Children.Add(Label("Не удалось открыть источник.",13,Accent));}};
        ok.Click+=(_,_)=>{if(RemoteJob(job)&&began&&consent.IsChecked==true)dialog.Close(new JobResult("completed",guide.Name+": на станции отмечен успешный запуск. Завершение проверки файлов автоматически не подтверждалось."));};
        fail.Click+=(_,_)=>{if(RemoteJob(job)&&began&&consent.IsChecked==true)dialog.Close(new JobResult("failed",guide.Name+": на станции отмечено, что проблема осталась."));};
        var cancel=new Button{Content="Отменить / не проверено"};cancel.Click+=(_,_)=>dialog.Close(new JobResult("declined","Техник не подтвердил результат."));
        body.Children.Add(open);
        if(update!=null||SteamGameVerification.Supports(job.Kind)||LauncherGameVerification.Supports(job.Kind)){
            bool steam=SteamGameVerification.Supports(job.Kind);
            body.Children.Add(Label(update!=null?"FlaUI: заранее откройте отдельное окно выбранной игры с кнопкой обновления.":steam?"FlaUI: заранее откройте в Steam свойства нужной игры → Установленные файлы.":LauncherGameVerification.Instructions(job.Kind),13,Muted));
            body.Children.Add(Label("Окно лаунчера должно быть подготовлено до отправки задания. Один вызов только при однозначном распознавании игры и элемента. Не переключайтесь в другое приложение до вызова. Завершение проверки подтверждает техник.",13,Muted));
            var automationStatus=Label("Ожидает локального подтверждения.",13,Muted);
            var verify=new Button{Content=update!=null?"FlaUI · запросить обновление игры":"FlaUI · запустить проверку файлов",IsEnabled=false};
            bool attempted=false;
            consent.IsCheckedChanged+=(_,_)=>{verify.IsEnabled=consent.IsChecked==true&&!attempted;if(attempted&&consent.IsChecked!=true)autoCancel.Cancel();};
            verify.Click+=async(_,_)=>
            {
                if(attempted||!RemoteJob(job)||consent.IsChecked!=true)return;
                attempted=true;verify.IsEnabled=false;automationStatus.Text="Поиск разрешённого элемента в лаунчере…";
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(autoCancel.Token);
                var remaining=job.Created.AddMinutes(10)-DateTimeOffset.UtcNow;
                if(remaining<=TimeSpan.Zero){automationStatus.Text="Срок задания истёк.";return;}
                deadline.CancelAfter(remaining<TimeSpan.FromSeconds(15)?remaining:TimeSpan.FromSeconds(15));
                var token=deadline.Token;
                try{
                    int guards=0;
                    bool Ready()=>!token.IsCancellationRequested&&RemoteJob(job)&&consent.IsChecked==true&&ReferenceEquals(recoveryDialog,dialog)&&dialog.IsVisible&&!exiting&&active?.Id==job.Id&&!guest.HasGuestSession&&serviceJob==null;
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
                    if(outcome.Ok&&RemoteJob(job)){began=true;ok.IsEnabled=fail.IsEnabled=consent.IsChecked==true;}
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
        finally{autoCancel.Cancel();if(verification!=null){try{await verification;}catch(Exception e){WriteLog("Recovery worker: "+e.GetType().Name);}}recoveryAutomation=null;recoveryDialog=null;}
    }
}
