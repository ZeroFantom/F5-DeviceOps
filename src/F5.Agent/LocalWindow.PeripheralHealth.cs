using Avalonia.Controls;
using Avalonia.Threading;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    Window? peripheralHealthDialog;
    async Task OpenPeripheralHealth(){
        RequirePin();if(peripheralHealthDialog!=null||localBusy||serviceJob!=null||guest.ActionRunning)return;
        var epoch=lockEpoch;
        bool Allowed()=>Unlocked&&epoch==lockEpoch&&!exiting&&serviceJob==null;
        var dialog=new PeripheralHealthWindow(Allowed);peripheralHealthDialog=dialog;
        dialog.Deactivated+=(_,_)=>Dispatcher.UIThread.Post(()=>{if(ReferenceEquals(peripheralHealthDialog,dialog)&&!dialog.IsActive&&!IsActive&&Unlocked)LockAdmin();});
        try{await dialog.ShowDialog(this);}
        finally{if(ReferenceEquals(peripheralHealthDialog,dialog))peripheralHealthDialog=null;}
    }
}
