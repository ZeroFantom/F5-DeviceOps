using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    // Уведомления администратора и карточка активности.
    // A non-activating activity card, distinct from admin notifications. Never keep it alive at idle.
    internal static bool ActivityVisible(bool stopping,bool guestEnabled,bool guestWorking,bool guestPreparing,bool guestUnloading,bool maintenance)=>!stopping&&(maintenance||guestEnabled&&(guestWorking||guestPreparing||guestUnloading));
    internal void MaintenanceActivity(bool running){if(maintenanceActive==running)return;maintenanceActive=running;SyncActivityNotice();}
    void SyncActivityNotice(){
        bool visible=ActivityVisible(stopping,enabled,working,preparing,unloading,maintenanceActive)&&!(noticeCentral&&notice?.WindowState==WindowState.Maximized);
        if(!visible){if(activityNotice is {} old){activityNotice=null;activityText=null;old.Close();}return;}
        string message=maintenanceActive?"Выполняется обслуживание ПК":explorationConsent!=null||displayConsent!=null?"Ожидаем подтверждения":unloading?"Освобождаем ресурсы":preparing?"Подготавливаем помощника":activityStage;
        if(activityNotice==null){
            var w=WindowBase(264,64,true);w.ShowActivated=false;w.Focusable=false;
            activityText=Text(message,12);activityText.MaxLines=2;activityText.TextTrimming=TextTrimming.CharacterEllipsis;
            var panel=new StackPanel{Spacing=5,Children={activityText,new ProgressBar{Height=3,IsIndeterminate=true}}};
            w.Content=new Border{Background=Bg,BorderBrush=Brush.Parse("#514566"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Padding=new Thickness(10,8),Child=panel};
            activityNotice=w;w.Closed+=(_,_)=>{if(ReferenceEquals(activityNotice,w)){activityNotice=null;activityText=null;}};
            w.Show();GuestFloating.NoActivate(w);Place(w,top:true);
            if(notice?.IsVisible==true&&!noticeCentral){var p=w.Position;var scale=w.Screens.Primary?.Scaling??1;w.Position=GuestFloating.Fit(w,new PixelPoint(p.X,p.Y+(int)Math.Ceiling(196*scale)));}
        }
        if(activityText!=null)activityText.Text=message;
        // Position once on creation; never reset a user-moved notification on a heartbeat.
    }
    void ShowNotice(GuestNotice n){
        var central=n.Kind=="center";var w=WindowBase(central?540:360,central?300:180,true);notice=w;noticeCentral=central;w.ShowActivated=central;
        var sender=Text("Администратор",19);sender.Foreground=Violet;var grip=new Border{Child=sender,Background=Brushes.Transparent,Padding=new Thickness(0,4)};
        if(!central)GuestFloating.Drag(w,grip,p=>toastAnchor=p,dismiss:()=>w.Close());
        var hint=Text(central?"Сообщение · 5 секунд":"Перетащите или смахните за край",12);var message=Text(n.Text,17);
        var close=Btn("Закрыть",()=>w.Close());close.IsEnabled=!central;var panel=new StackPanel{Spacing=12,Children={grip,hint,new ScrollViewer{MaxHeight=180,Content=message},close}};var card=Card(panel);
        var overlay=new Grid{Background=Brush.Parse("#A010101A")};card.Width=central?520:double.NaN;card.HorizontalAlignment=central?HorizontalAlignment.Center:HorizontalAlignment.Stretch;card.VerticalAlignment=central?VerticalAlignment.Center:VerticalAlignment.Stretch;overlay.Children.Add(card);w.Content=central?overlay:card;
        bool released=!central;var deadline=new DispatcherTimer{Interval=TimeSpan.FromSeconds(central?30:5)};deadline.Tick+=(_,_)=>{deadline.Stop();released=true;w.Close();};
        w.Closing+=(_,e)=>{if(!released&&!stopping)e.Cancel=true;};
        w.Closed+=(_,_)=>{deadline.Stop();toastWatcher.Stop();if(ReferenceEquals(notice,w)){notice=null;noticeCentral=false;guestTimer.Obscure(false);}SyncActivityNotice();};w.KeyDown+=(_,e)=>{if(!released){e.Handled=true;return;}if(e.Key==Key.Escape)w.Close();};w.Deactivated+=(_,_)=>{if(central&&released)w.Close();};
        if(central)guestTimer.Obscure(true);
        w.Show();if(central){w.WindowState=WindowState.Maximized;w.Activate();_ = Release();}else{
            GuestFloating.NoActivate(w);if(toastAnchor is {} p)w.Position=GuestFloating.Fit(w,p);else Place(w,top:true);toastWatcher.Start();
        }
        deadline.Start();SyncActivityNotice();
        async Task Release(){await Task.Delay(5000);if(!ReferenceEquals(notice,w))return;released=true;close.IsEnabled=true;hint.Text="Щёлкните вне окна, чтобы закрыть";w.Content=null;overlay.Children.Clear();w.Content=card;w.WindowState=WindowState.Normal;w.Width=540;w.Height=300;Place(w,center:true);guestTimer.Obscure(false);SyncActivityNotice();}
    }
}
