using Avalonia.Controls;
using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    GuestGameHubWindow? gameHub;
    internal async Task OpenGameHub(Window owner){
        if(gameHub!=null||!owner.IsVisible||!LanAvailable||ActionRunning||working||unloading||preparing)return;
        await Suspend();
        if(gameHub!=null||!owner.IsVisible||!LanAvailable||ActionRunning||working||unloading)return;
        var hub=new GuestGameHubWindow(
            ()=>LanAvailable,
            (action,confirm,ct)=>RunGameHubAction(action,confirm,ct));
        gameHub=hub;
        try{await hub.ShowDialog(owner);}
        finally{if(gameHub==hub)gameHub=null;}
    }
    async Task<GuestActionResult> RunGameHubAction(GuestAction action,Func<CancellationToken,Task<bool>> confirm,CancellationToken ct){
        bool Display()=>action.Name==GuestPlanner.DisplayPreview;
        bool Allowed()=>!ct.IsCancellationRequested&&LanAvailable&&gameHub?.IsActive==true&&uiAutomation&&
            (Display()?displayChanges:peripheralChanges)&&GuestUiAutomation.GuestDesktop()&&GuestUiAutomation.ForegroundPid()==Environment.ProcessId;
        if(ActionRunning||working||unloading||!Allowed()||
            action.Name is not (GuestPlanner.DisplayPreview or GuestPlanner.PointerSet or GuestPlanner.PointerCheck))return new(false,GuestMcp.Denied);
        ActionRunning=true;
        try{
            if(Display())return await GuestDisplayPreview.Run(action.Value,Allowed,confirm,ct);
            bool Check(){
                var result=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Dispatcher.UIThread.Post(()=>result.TrySetResult(Allowed()));
                try{return result.Task.WaitAsync(TimeSpan.FromSeconds(1),ct).GetAwaiter().GetResult();}catch{return false;}
            }
            return await Task.Run(()=>GuestPeripheral.Run(action,Check,ct),ct);
        }catch(OperationCanceledException){return new(false,"Действие отменено.");}
        finally{ActionRunning=false;}
    }
}
