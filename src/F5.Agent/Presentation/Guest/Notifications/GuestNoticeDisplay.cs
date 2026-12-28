using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;

// Both notices use ordinary window focus/Z order. Only an explicit important
// notice may request the short Windows input guard, never a global hook or a focus fight.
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
    GuestNoticeInputGuard? inputGuard;
    bool inputAttempted;
    readonly Action<string> receipt;
    long inputTryUntil;
    bool initialActivation;

    internal GuestNoticeDisplay(Window window,GuestNotice message,Action<string>? receipt=null){
        this.receipt=receipt??(_=>{});
        this.window=window;this.message=message;center=message.Kind=="center";
        window.Title="F5 · Сообщение администратора";
        window.Topmost=true;
        window.ShowActivated=center;
        window.Focusable=center;
        window.Closed+=(_,_)=>Stop();
        // Fullscreen creation can generate Deactivated before the first active frame.
        // Never re-acquire after an actual focus loss.
        window.Deactivated+=(_,_)=>{if(initialActivation||inputGuard!=null)StopInput("focus");};
        frame.Tick+=(_,_)=>Refresh();
    }

    /// <summary>Показывает уведомление на мониторе активного приложения, сохраняя фокус гостя для обычного сообщения; запускает независимую проверку срока показа.</summary>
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
        inputTryUntil=now+Math.Min(3000,clock.TimeoutMs(now));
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
        UpdateInput(now);
        if(center&&probeAvailable&&!probing&&window.IsVisible&&now>=nextProbe){
            nextProbe=now+300;
            _=CheckDesktop(sessionEpoch);
        }
    }

    internal static string? SkipReason(bool paused,bool active,bool hasLayout,bool fits,bool timedOut){
        if(paused)return "desktop";
        if(hasLayout&&!fits&&timedOut)return "scroll";
        if(!active&&timedOut)return "focus";
        return timedOut?"timeout":null;
    }

    /// <summary>Однократно запрашивает ограничение ввода только для видимого активного важного уведомления, если весь текст помещается на экране.</summary>
    /// <param name="now">Монотонное время текущего кадра, в миллисекундах.</param>
    void UpdateInput(long now){
        if(!center||card==null||clock==null)return;
        // Never block a notice whose complete text cannot be seen without scrolling.
        if(!inputAttempted){
            var hwnd=window.TryGetPlatformHandle()?.Handle??IntPtr.Zero;
            var foreground=window.IsActive&&window.IsVisible&&NoticeDesktop.IsOwnForegroundVisible(hwnd);
            initialActivation|=foreground;
            if(SkipReason(clock.Paused,foreground,card.HasLayout,card.CanBlockInput,now>=inputTryUntil) is {} skip)
                StopInput(skip);
            else if(foreground&&card.CanBlockInput){
                inputAttempted=true;
                inputGuard=GuestNoticeInputGuard.Start(hwnd,clock.TimeoutMs(now),receipt);
                if(inputGuard==null)receipt("focus");
            }
        }
        if(inputGuard!=null&&(!window.IsActive||!window.IsVisible||clock.Paused||!card.CanBlockInput))StopInput();
        card.InputStatus(inputGuard?.Current??(inputAttempted?GuestNoticeInputGuard.State.Unavailable:GuestNoticeInputGuard.State.Pending));
    }
    void StopInput(string reason="desktop"){
        if(!center)return;
        if(!inputAttempted)receipt(reason);
        inputAttempted=true;
        inputGuard?.Stop();
        inputGuard=null;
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
            if(away)StopInput();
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
    /// <summary>При потере интерактивного сеанса освобождает ввод и скрывает уведомление; возобновление не повторяет доставку и не запрашивает новую блокировку.</summary>
    /// <param name="available">Доступен ли интерактивный сеанс пользователя.</param>
    internal void SetSession(bool available){
        if(closed||interactive==available)return;
        if(!center){Close();return;}
        sessionEpoch++;interactive=available;
        if(!available)StopInput();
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
        if(clock!=null)StopInput(card is {HasLayout:true,CanBlockInput:false}?"scroll":initialActivation?"timeout":"focus");
        frame.Stop();
        deadline?.Dispose();deadline=null;
    }
    internal void Close(){
        if(closed)return;
        Stop();
        window.Close();
    }
}
