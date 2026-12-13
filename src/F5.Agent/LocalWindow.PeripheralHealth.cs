using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    readonly Avalonia.Controls.TextBlock peripheralStatus=Label("",13,Muted);
    PeripheralHealthPanel? peripheralTest;
    void ShowPeripheralStatus(string message){detail.Text=message;peripheralStatus.Text=message;peripheralStatus.IsVisible=message.Length>0;}
    void LeavePeripheralTest(){
        if(peripheralTest is not {} panel)return;
        peripheralTest=null;
        panel.Cancel();
        pageScroll.Content=page;pageScroll.Offset=default;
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
    async Task<JobResult> RunPeripheralHealth(Job? job){
        if(!Unlocked||!IsActive||peripheralTest!=null||localBusy||serviceJob!=null||guest.ActionRunning||
            (job==null?active!=null:active?.Id!=job.Id)||GuestResources.GameRunning())
            return new("declined","Нужен свободный ПК без запущенной игры и активное окно с PIN администратора.");
        Navigate("Периферия");
        var epoch=lockEpoch;
        bool Allowed()=>IsActive&&IsVisible&&connected&&Unlocked&&epoch==lockEpoch&&!exiting&&serviceJob==null&&(job==null?active==null:active?.Id==job.Id);
        var panel=new PeripheralHealthPanel(Allowed,job!=null);
        peripheralTest=panel;
        pageScroll.Content=panel;pageScroll.Offset=default;
        try{
            var result=await panel.Result;
            if(job!=null&&Unlocked&&epoch==lockEpoch)ShowPeripheralStatus(result.Summary);
            return result;
        }
        finally{if(ReferenceEquals(peripheralTest,panel))LeavePeripheralTest();}
    }
}
