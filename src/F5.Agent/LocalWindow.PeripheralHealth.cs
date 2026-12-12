using Avalonia.Controls;
using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    Window? peripheralHealthDialog;
    async Task OpenPeripheralHealth(){
        RequirePin();var result=await RunPeripheralHealth(null);detail.Text=result.Summary;
        if(result.State!="completed")return;
        if(!Unlocked||adminSession is not {} session){detail.Text="Итог не сохранён: PIN-сеанс завершён.";return;}
        var report=new LocalPeripheralReport(Guid.NewGuid().ToString("N"),session,result);
        try{using var response=await Send(System.Net.Http.HttpMethod.Post,"admin-pin/peripheral-report",report);response.EnsureSuccessStatusCode();detail.Text="Заключение сохранено на сервере. "+result.Summary;}
        catch(Exception e){detail.Text="Заключение не подтверждено сервером. "+result.Summary+" "+result.OperatorNote;WriteLog("Peripheral report: "+e.GetType().Name);}
    }
    async Task<JobResult> RunPeripheralHealth(Job? job){
        if(!Unlocked||!IsActive||peripheralHealthDialog!=null||localBusy||serviceJob!=null||guest.ActionRunning||
            (job==null?active!=null:active?.Id!=job.Id)||GuestResources.GameRunning())
            return new("declined","Нужен свободный ПК без запущенной игры и активное окно с PIN администратора.");
        var epoch=lockEpoch;
        bool Allowed()=>Unlocked&&epoch==lockEpoch&&!exiting&&serviceJob==null&&(job==null?active==null:active?.Id==job.Id);
        var dialog=new PeripheralHealthWindow(Allowed,job!=null);peripheralHealthDialog=dialog;
        dialog.Deactivated+=(_,_)=>Dispatcher.UIThread.Post(()=>{if(ReferenceEquals(peripheralHealthDialog,dialog)&&!dialog.IsActive&&!IsActive&&Unlocked)LockAdmin();});
        try{
            var result=await dialog.ShowDialog<JobResult?>(this);
            return result??new("declined","Локальный тест закрыт без подтверждённого итога.");
        }finally{if(ReferenceEquals(peripheralHealthDialog,dialog))peripheralHealthDialog=null;}
    }
}
