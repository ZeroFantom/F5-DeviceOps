using Avalonia.Controls;
using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    Window? peripheralHealthDialog;
    async Task OpenPeripheralHealth(){
        RequirePin();var result=await RunPeripheralHealth(null);detail.Text=result.Summary;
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
