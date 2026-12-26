using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;

// This window receives input through ordinary Windows focus only. Never hook
// keyboard/mouse input, disable the desktop or fight a change of foreground app.
internal sealed class GuestNoticeDisplay {
    readonly Window window;
    readonly GuestNotice message;
    readonly bool center;
    readonly DispatcherTimer frame=new(){Interval=TimeSpan.FromMilliseconds(33)};
    GuestNoticeCard? card;
    GuestNoticeClock? clock;
    System.Threading.Timer? deadline;
    bool closed,interactive=true,otherDesktop,probing;
    bool probeAvailable=OperatingSystem.IsWindows();
    long nextProbe;
    int sessionEpoch;

    internal GuestNoticeDisplay(Window window,GuestNotice message){
        this.window=window;this.message=message;center=message.Kind=="center";
        window.Title="F5 · Сообщение администратора";
        window.Topmost=true;
        window.ShowActivated=center;
        window.Focusable=center;
        window.Closed+=(_,_)=>Stop();
        frame.Tick+=(_,_)=>Refresh();
    }

    internal void Show(){
        // Resolve the monitor BEFORE showing; after activation the foreground
        // window may already be this notice, rather than the guest's game.
        var point=NoticeDesktop.ForegroundMonitorPoint();
        var screen=(point is {} p?GuestFloating.ScreenAt(window,p):null)??window.Screens.Primary??window.Screens.All.FirstOrDefault();
        var area=(center?screen?.Bounds:screen?.WorkingArea)??new PixelRect(0,0,800,540);
        double scale=screen?.Scaling??1;
        double width=area.Width/scale,height=area.Height/scale;
        card=new GuestNoticeCard(message.Text.Trim(),center,width,height,Close);
        if(center){
            window.Content=new Grid{Background=Brush.Parse("#BD07080D"),Children={card}};
            window.Width=width;window.Height=height;window.Position=area.Position;
            window.WindowState=WindowState.FullScreen;
            // Windows restores a window hidden by Show Desktop itself. Restore the
            // original layout on that event only, without reactivating or resetting it.
            window.PropertyChanged+=(_,e)=>{
                if(e.Property==Window.WindowStateProperty&&e.OldValue is WindowState.Minimized&&
                    window.WindowState==WindowState.Normal&&interactive&&!closed&&clock?.TimeoutMs(Environment.TickCount64)>0)
                    window.WindowState=WindowState.FullScreen;
            };
        }else{
            window.Content=card;
            window.Width=card.Width;
            window.SizeToContent=SizeToContent.Height;
            window.Position=ToastPosition(area,scale);
            GuestFloating.Drag(window,card.Grip,_=>{},dismiss:Close);
            GuestFloating.NoActivate(window);
        }
        window.Show();
        if(closed)return;
        long now=Environment.TickCount64;
        clock=new GuestNoticeClock(message,now,DateTimeOffset.UtcNow);
        // Keep the deadline independent from the animation cadence. If the UI was
        // busy or asleep we re-check the monotonic deadline before painting again.
        deadline=new System.Threading.Timer(_=>Dispatcher.UIThread.Post(CheckDeadline,DispatcherPriority.Send));
        ScheduleDeadline(now);
        if(!center){
            GuestFloating.NoActivate(window);
            window.Position=GuestFloating.Fit(window,ToastPosition(area,scale));
        }
        RaiseAfterShow(activate:center);
        frame.Start();Refresh();
    }
    // Reassert the ordinary topmost Z order once after native Show. A toast
    // remains non-activating. Important notices get one best-effort activation;
    // Windows may refuse it, and we must not steal focus in a loop.
    void RaiseAfterShow(bool activate){
        if(closed||!interactive||!window.IsVisible)return;
        if(!center)GuestFloating.NoActivate(window);
        var hwnd=window.TryGetPlatformHandle()?.Handle??IntPtr.Zero;
        NoticeDesktop.RaiseOwnNotice(hwnd);
        if(center&&activate&&!window.IsActive)window.Activate();
    }
    PixelPoint ToastPosition(PixelRect area,double scale){
        int margin=(int)Math.Ceiling(16*scale);
        return new(area.Right-(int)Math.Ceiling(window.Width*scale)-margin,area.Y+margin);
    }
    void ScheduleDeadline(long now)=>deadline?.Change(Math.Max(1,clock!.TimeoutMs(now)),Timeout.Infinite);
    void CheckDeadline(){
        if(closed||clock==null)return;
        long now=Environment.TickCount64;
        if(clock.TimeoutMs(now)==0)Close();
        else ScheduleDeadline(now);
    }
    void Refresh(){
        if(closed||clock==null)return;
        long now=Environment.TickCount64;
        if(clock.TimeoutMs(now)==0){Close();return;}
        if(!interactive)return;
        if(!clock.Paused)card!.Update(clock,now);
        if(center&&probeAvailable&&!probing&&window.IsVisible&&now>=nextProbe){
            nextProbe=now+300;
            _=CheckDesktop(sessionEpoch);
        }
    }

    async Task CheckDesktop(int epoch){
        probing=true;
        try{
            var hwnd=window.TryGetPlatformHandle()?.Handle??IntPtr.Zero;
            if(hwnd==IntPtr.Zero)return;
            bool? current;
            try{current=await NoticeDesktop.IsCurrentAsync(hwnd).WaitAsync(TimeSpan.FromSeconds(1));}
            catch{current=null;}
            if(closed||epoch!=sessionEpoch||!interactive)return;
            // Windows without the public API must still release on schedule.
            if(current==null)probeAvailable=false;
            bool away=current==false;
            if(otherDesktop==away)return;
            otherDesktop=away;
            SyncClock();
        }finally{probing=false;}
    }
    bool SyncClock(){
        if(clock==null||closed)return false;
        long now=Environment.TickCount64;
        if(!clock.SetPaused(!interactive||otherDesktop,now)){Close();return false;}
        ScheduleDeadline(now);
        frame.Interval=TimeSpan.FromMilliseconds(clock.Paused?150:33);
        return true;
    }
    internal void SetSession(bool available){
        if(closed||interactive==available)return;
        if(!center){Close();return;}
        sessionEpoch++;interactive=available;
        if(!SyncClock())return;
        if(!interactive){
            frame.Stop();
            window.Hide();
        }else{
            // Same Agent session, same capped deadline, no second delivery or ACK.
            if(!window.IsVisible){window.WindowState=WindowState.FullScreen;window.Show();RaiseAfterShow(activate:true);}
            nextProbe=0;
            frame.Start();
            Refresh();
        }
    }
    void Stop(){
        closed=true;
        frame.Stop();
        deadline?.Dispose();deadline=null;
    }
    internal void Close(){
        if(closed)return;
        Stop();
        window.Close();
    }
}
