using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    GuestTimerBadge? timerBadge;
    internal Control TimerBadge => timerBadge ??= new GuestTimerBadge(guestTimer, TimerNotification);
    Window? timerNotice;

    // Only the expiry is a notification. Never raise LocalWindow over a game or take focus.
    void TimerNotification(bool show){
        if(!show){CloseTimerNotice();return;}
        if(stopping||!enabled||!desktopSessionAvailable||!GuestSignedIn||timerNotice!=null)return;
        if(TimerBadge.IsEffectivelyVisible&&TopLevel.GetTopLevel(TimerBadge) is Window{IsActive:true,WindowState:not WindowState.Minimized})return;
        try{ShowTimerNotice();}
        catch(Exception e) when(e is not OutOfMemoryException){
            // A display or desktop switch can invalidate the native window during Show.
            CloseTimerNotice();
        }
    }
    void CloseTimerNotice(){
        var old=timerNotice;
        timerNotice=null;
        try{old?.Close();}catch(Exception e) when(e is not OutOfMemoryException){/* Native window already gone. */}
    }
    void ShowTimerNotice(){
        var w=WindowBase(224,58,true);
        w.Title="F5 · Таймер";w.Focusable=false;w.IsHitTestVisible=false;
        var title=GuestPortalUi.Text("Время вышло",16,strong:true);
        title.VerticalAlignment=VerticalAlignment.Center;
        var timer=GuestPortalUi.Text("Таймер",13,GuestPortalUi.Accent);
        timer.VerticalAlignment=VerticalAlignment.Center;
        w.Content=new Border{
            Background=GuestPortalUi.Panel,CornerRadius=new(14),BorderThickness=new(1),
            BorderBrush=Brush.Parse("#514566"),Child=new StackPanel{
                Orientation=Orientation.Horizontal,Spacing=12,HorizontalAlignment=HorizontalAlignment.Center,
                VerticalAlignment=VerticalAlignment.Center,Children={timer,title}
            }
        };
        timerNotice=w;
        w.Closed+=(_,_)=>{if(ReferenceEquals(timerNotice,w))timerNotice=null;};
        w.Show();GuestFloating.NoActivate(w);
        if(w.Screens.Primary is {} screen){
            var area=screen.WorkingArea;
            int width=(int)Math.Ceiling(w.Width*screen.Scaling);
            w.Position=GuestFloating.Fit(w,new PixelPoint(area.X+(area.Width-width)/2,area.Y+16));
        }
    }
}
