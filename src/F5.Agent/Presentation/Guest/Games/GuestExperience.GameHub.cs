using Avalonia.Controls;
using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    GuestGameHubWindow? gameHub;
    readonly GuestMouseTuning hubMouse=new();
    internal Task OpenGameHub(Window owner)=>ShowGameHub(owner,openSettings:false);
    async Task ShowGameHub(Window owner,bool openSettings){
        if(!GuestEntryAvailable||gameHub!=null||!owner.IsVisible)return;
        RevealGuest?.Invoke();
        if(!GuestSignedIn){ShowAccount(Destination.GameHub);return;}
        var hub=new GuestGameHubWindow(
            ()=>LanAvailable&&gameHub?.IsEffectivelyVisible==true,send,
            (action,confirm,ct)=>RunGameHubAction(action,confirm,ct),ReturnToGuest);
        hub.RefreshPermissions(uiAutomation,displayChanges,peripheralChanges);
        if(openSettings)hub.ShowPreferences();
        // Open the page immediately. Disable hub work until the chat model has paused.
        CloseAssistant();HideDesktopChat();gameHub=hub;
        GuestHost.Children.Add(hub);UpdateGuestHost();
        hub.SetPreparing(true);
        try{await Suspend();}
        finally{if(ReferenceEquals(gameHub,hub))hub.SetPreparing(false);}
    }
    void CloseGameHub(){
        if(gameHub is not {} hub)return;
        gameHub=null;hub.Dispose();GuestHost.Children.Remove(hub);
        UpdateGuestHost();
    }
    async Task<GuestActionResult> RunGameHubAction(GuestAction action,Func<CancellationToken,Task<bool>> confirm,CancellationToken ct){
        bool Display()=>action.Name==GuestPlanner.DisplayPreview;
        bool Allowed()=>!ct.IsCancellationRequested&&LanAvailable&&gameHub?.IsActive==true&&uiAutomation&&
            (action.Name==GuestGameDoctor.Action|| (Display()?displayChanges:peripheralChanges))&&GuestUiAutomation.GuestDesktop()&&GuestUiAutomation.ForegroundPid()==Environment.ProcessId;
        if(ActionRunning||working||unloading||preparing||!Allowed()||
            !(Display()||GuestMouseTuning.Supports(action.Name)||action.Name==GuestGameDoctor.Action))return new(false,GuestMcp.Denied);
        ActionRunning=true;
        try{
            if(action.Name==GuestMouseTuning.Speed)return await hubMouse.PreviewSpeed(action.Value,Allowed,confirm,ct);
            if(Display())return await GuestDisplayPreview.Run(action.Value,Allowed,confirm,ct);
            bool Check(){
                var result=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Dispatcher.UIThread.Post(()=>result.TrySetResult(Allowed()));
                try{return result.Task.WaitAsync(TimeSpan.FromSeconds(1),ct).GetAwaiter().GetResult();}catch{return false;}
            }
            return await Task.Run(()=>{
                if(action.Name==GuestGameDoctor.Action)return GuestGameDoctor.Run(action.Value,Check,ct);
                bool MouseAllowed()=>!ct.IsCancellationRequested&&Check()&&GuestUiAutomation.GuestDesktop();
                return hubMouse.Run(action,MouseAllowed);
            },ct);
        }catch(OperationCanceledException){return new(false,"Действие отменено.");}
        finally{ActionRunning=false;}
    }
}
