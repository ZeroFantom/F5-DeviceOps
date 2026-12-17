using F5.Shared;
using Avalonia.Controls;
using Avalonia.Layout;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    readonly Avalonia.Controls.TextBlock peripheralStatus=Label("",13,Muted);
    PeripheralHealthPanel? peripheralTest;
    void ShowPeripheralStatus(string message){detail.Text=message;peripheralStatus.Text=message;peripheralStatus.IsVisible=message.Length>0;}
    void LeavePeripheralTest(){
        if(peripheralTest is not {} panel)return;
        peripheralTest=null;
        panel.Cancel();
        if(remotePanel.Child is ScrollViewer scroll&&ReferenceEquals(scroll.Content,panel))ClearRemotePanel();
        else {pageScroll.Content=page;pageScroll.Offset=default;}
    }
    void ClearRemotePanel(){remotePanel.Child=null;remotePanel.IsVisible=false;pinOverlay.IsEnabled=true;}
    void ShowRemotePanel(Control content){
        pinOverlay.IsEnabled=false;
        remotePanel.Child=new ScrollViewer{Content=content};
        remotePanel.IsVisible=true;
        Reveal();
    }
    // A server job exposes only its own controls, never the navigation or local admin pages.
    async Task<JobResult> RemoteWebTests(Job job,CancellationToken token){
        if(!RemoteJob(job)||localBusy||GuestResources.GameRunning())return new("declined","Для проверки нужен свободный ПК.");
        var result=new TaskCompletionSource<JobResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var body=new StackPanel{Spacing=12,MaxWidth=650};
        var rows=DeviceTests.Names.Select(_=>new ComboBox{ItemsSource=new[]{"Не проверено","Исправно","Неисправно"},SelectedIndex=0,MinWidth=185}).ToArray();
        body.Children.Add(Label("Проверка устройств по запросу клуба",22,Ink));
        var status=Label("Проверьте устройства в браузере и отметьте результаты.",14,Muted);
        body.Children.Add(status);
        for(int i=0;i<rows.Length;i++){
            var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=14};
            row.Children.Add(Label(DeviceTests.Names[i],15,Ink));row.Children.Add(rows[i]);body.Children.Add(row);
        }
        var finish=Ui.ActionButton("Отправить результат",primary:true);
        finish.Click+=(_,_)=>{
            if(rows.Any(c=>c.SelectedIndex<=0)){status.Text="Отметьте результат каждого теста.";return;}
            if(RemoteJob(job))result.TrySetResult(new("completed",string.Join("; ",DeviceTests.Names.Select((name,i)=>name+": "+rows[i].SelectedItem))));
        };
        var cancel=Ui.Button("Отмена");
        cancel.Click+=(_,_)=>result.TrySetResult(new("declined","Проверка отменена на станции."));
        body.Children.Add(finish);body.Children.Add(cancel);
        LockAdmin();
        ShowRemotePanel(body);
        try{
            foreach(var address in DeviceTests.Urls){
                token.ThrowIfCancellationRequested();
                if(!RemoteJob(job))return new("declined","Задание недоступно.");
                try{Open(address);}catch{status.Text="Не все страницы открылись. Проверьте браузер или отмените задание.";}
            }
            var until=DateTimeOffset.UtcNow.AddMinutes(10);
            while(!result.Task.IsCompleted&&RemoteJob(job)&&DateTimeOffset.UtcNow<until)
                await Task.WhenAny(result.Task,Task.Delay(500,token));
            if(!result.Task.IsCompleted)token.ThrowIfCancellationRequested();
            return result.Task.IsCompleted?await result.Task:new("declined","Проверка прервана или истекло время.");
        }finally{ClearRemotePanel();}
    }
    async Task OpenPeripheralHealth(){
        RequirePin();var initialEpoch=lockEpoch;var result=await RunPeripheralHealth(null);
        if(!Unlocked||initialEpoch!=lockEpoch)return;
        ShowPeripheralStatus(result.Summary);
        if(result.State!="completed")return;
        if(adminSession is not {} session)return;
        var report=new LocalPeripheralReport(Guid.NewGuid().ToString("N"),session,result);
        try{using var response=await Send(System.Net.Http.HttpMethod.Post,"admin-pin/peripheral-report",report);response.EnsureSuccessStatusCode();if(Unlocked&&initialEpoch==lockEpoch)ShowPeripheralStatus("Заключение сохранено на сервере. "+result.Summary);}
        catch(Exception e){if(Unlocked&&initialEpoch==lockEpoch)ShowPeripheralStatus("Заключение не подтверждено сервером. "+result.Summary);WriteLog("Peripheral report: "+e.GetType().Name);}
    }
    async Task<JobResult> RunPeripheralHealth(Job? job,CancellationToken token=default){
        if(job==null&&(!Unlocked||!IsActive))return new("declined","Откройте окно Agent и войдите в режим администратора.");
        if(peripheralTest!=null||localBusy||serviceJob!=null||guest.ActionRunning||(job==null?active!=null:active?.Id!=job.Id))
            return new("declined","Дождитесь завершения текущего задания на ПК.");
        if(job!=null&&!RemoteReady)return new("declined","Для проверки требуется связь с сервером и открытый сеанс Windows.");
        if(GuestResources.GameRunning())return new("declined","Закройте игру на ПК и повторите проверку.");
        if(job==null)Navigate("Периферия");
        else{
            LockAdmin();
            // Windows can defer foreground activation. Do not start the focus-sensitive test until the operator switches back.
            ShowRemotePanel(Label("Для проверки устройств перейдите в окно F5 Agent.",16,Ink));
            try{
                var deadline=DateTimeOffset.UtcNow.AddSeconds(45);
                while(!IsActive&&RemoteJob(job)&&IsVisible&&DateTimeOffset.UtcNow<deadline)
                    await Task.Delay(200,token);
                token.ThrowIfCancellationRequested();
                if(!RemoteJob(job))return new("declined","Во время запуска проверки сеанс или задание стали недоступны.");
                if(!IsActive||!IsVisible)return new("declined","Окно F5 Agent не стало активным. Откройте его на ПК и повторите команду.");
                if(GuestResources.GameRunning())return new("declined","Закройте игру на ПК и повторите проверку.");
            }finally{ClearRemotePanel();}
        }
        var epoch=lockEpoch;
        bool Allowed()=>IsActive&&IsVisible&&RemoteReady&&serviceJob==null&&(job==null?Unlocked&&epoch==lockEpoch&&active==null:RemoteJob(job)&&remotePanel.IsVisible);
        var panel=new PeripheralHealthPanel(Allowed,job!=null,()=>peripheralTest?.StartMenu.Paused==true);
        peripheralTest=panel;
        if(job!=null)ShowRemotePanel(panel);else{pageScroll.Content=panel;pageScroll.Offset=default;}
        try{
            if(job==null)return await panel.Result;
            // Do not block all further jobs if the remote test is left open beyond server retention.
            var remaining=job.Created.AddMinutes(120)-DateTimeOffset.UtcNow;
            if(remaining>TimeSpan.Zero){
                try{return await panel.Result.WaitAsync(remaining,token);}
                catch(TimeoutException){}
            }
            return new("declined","Истёк срок проверки. Отправьте новое задание.");
        }
        finally{if(ReferenceEquals(peripheralTest,panel))LeavePeripheralTest();}
    }
}
