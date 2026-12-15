using F5.Shared;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    string? appRequested,lastApp;
    volatile AppReceipt? appReceipt;
    Task? appTask;

    // Login, a second factor and EULAs belong only to the vendor. This modeless
    // window accepts a request to check the installed version again, never input.
    async Task<bool> WaitForVendor(Job job,CancellationToken stop){
        var done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatcher.UIThread.InvokeAsync(()=>{
            if(!CanUseAutomation()||appRequested!=job.Id||serviceJob is not {CancelRequested:false} current||current.Id!=job.Id||DesktopApps.Product(job.Kind) is not {} product){
                done.TrySetResult(false);return;
            }
            var window=new Window{Title="F5 · "+product.Name,Width=450,SizeToContent=SizeToContent.Height,Background=Canvas,
                CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterScreen};
            var panel=new StackPanel{Spacing=12,Margin=new Thickness(22)};
            panel.Children.Add(Label("Обновление · "+product.Name,20,Ink));
            panel.Children.Add(Label("Завершите обновление в окне издателя. Если он запросил вход, введите логин, пароль и код подтверждения только там. F5 не получает данные для входа.",15,Ink));
            var check=new Button{Content="Проверить версию снова"};
            var close=new Button{Content="Завершить без проверки"};
            panel.Children.Add(check);panel.Children.Add(close);
            check.Click+=(_,_)=>{done.TrySetResult(true);window.Close();};
            close.Click+=(_,_)=>window.Close();
            window.Closed+=(_,_)=>done.TrySetResult(false);
            window.Content=panel;
            window.Show();
            var expires=Environment.TickCount64+120_000;
            DispatcherTimer.Run(()=>{
                if(!window.IsVisible)return false;
                if(stop.IsCancellationRequested||exiting||guest.HasGuestSession||serviceJob?.Id!=job.Id||serviceJob.CancelRequested||Environment.TickCount64>expires){
                    window.Close();return false;
                }
                return true;
            },TimeSpan.FromSeconds(1));
        });
        return await done.Task.WaitAsync(stop);
    }

    void LaunchRequestedApplication(PollResponse? data){
        if(appRequested is not {} id||id==lastApp||appTask is {IsCompleted:false}||
           data?.ServiceJob is not {State:"delivered"} job||job.Id!=id||!DesktopApps.Allowed(job)||job.Kind==DesktopApps.Stop)return;
        lastApp=id;
        if(AgentJobControl.Matches(job,data)){appReceipt=new(id,"cancelled-before-start");return;}
        if(!CanUseAutomation()||!GuestUiAutomation.GuestDesktop()||data.Recording!=null){
            appReceipt=new(id,"declined");return;
        }
        var stop=lifetime.Token;
        bool Guard(){
            if(stop.IsCancellationRequested)return false;
            var t=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.UIThread.Post(()=>t.TrySetResult(RemoteReady&&serviceJob?.Id==id&&!serviceJob.CancelRequested&&appRequested==id&&CanUseAutomation()));
            try{return t.Task.WaitAsync(TimeSpan.FromSeconds(2),stop).GetAwaiter().GetResult()&&GuestUiAutomation.GuestDesktop();}
            catch{return false;}
        }
        appTask=Task.Run(async()=>{
            var code="failed";
            try{code=await Automation.Program.RunDesktopApp(job,Guard,()=>WaitForVendor(job,stop),stop);}
            catch(OperationCanceledException){code="declined";}
            catch(Exception e){WriteLog("Applications "+e.GetType().Name);}
            finally{appReceipt=new(id,code);}
        });
    }
}
