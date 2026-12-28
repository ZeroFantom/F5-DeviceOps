using F5.Shared;

namespace F5.AgentInternal;

internal static class GuestNoticeTests {
    internal static void Run(){
        static void Check(bool value){if(!value)throw new InvalidOperationException("Guest notification display policy failed");}
        // The Windows monitor rectangle is physical, not a DIP or primary-only rectangle.
        Check(NoticeDesktop.CenterOfMonitor(-1920,0,0,1080)==new Avalonia.PixelPoint(-960,540));
        Check(NoticeDesktop.CenterOfMonitor(1920,-200,4480,1240)==new Avalonia.PixelPoint(3200,520));
        Check(NoticeDesktop.CenterOfMonitor(0,0,0,100)==null);
        Check(!NoticeDesktop.RaiseOwnNotice(0));
        Check(!NoticeDesktop.IsOwnForegroundVisible(0));
        Check(GuestNoticeInputGuard.Deadline(100,999999)==30100);
        Check(GuestNoticeInputGuard.Deadline(100,-1)==100);
        // All guard tests use fakes; they never block input on the machine which runs tests.
        void CheckGuard(int loseAt,bool granted,int cancelAt,int deadline,int expectedAcquire,int expectedRelease){
            long ticks=0;
            var calls=new List<bool>();var states=new List<GuestNoticeInputGuard.State>();
            GuestNoticeInputGuard.Run(()=>ticks<loseAt,enable=>{calls.Add(enable);return !enable||granted;},
                ()=>ticks,deadline,()=>ticks>=cancelAt,d=>ticks+=d,states.Add);
            Check(calls.Count(x=>x)==expectedAcquire&&calls.Count(x=>!x)==expectedRelease);
            Check(ticks<=deadline);
            if(expectedRelease==1)Check(states.Contains(GuestNoticeInputGuard.State.Blocked)&&
                states.Last()==GuestNoticeInputGuard.State.Released);
            else Check(states.Last()==GuestNoticeInputGuard.State.Unavailable);
        }
        CheckGuard(999,true,999,200,1,1); // deadline
        CheckGuard(60,true,999,200,1,1); // lost foreground
        CheckGuard(999,true,30,200,1,1); // close/session cancellation
        CheckGuard(999,false,999,200,1,0); // OS refused, no retry
        CheckGuard(0,true,999,200,0,0); // no visible foreground
        CheckGuard(999,true,0,200,0,0); // cancelled before acquire
        CheckGuard(999,true,999,0,0,0); // already expired
        Check(GuestNoticeDisplay.SkipReason(false,false,false,false,false)==null);
        Check(GuestNoticeDisplay.SkipReason(false,false,true,true,true)=="focus");
        Check(GuestNoticeDisplay.SkipReason(false,true,true,false,true)=="scroll");
        Check(GuestNoticeDisplay.SkipReason(true,true,true,true,false)=="desktop");
        Check(GuestNoticeDisplay.SkipReason(false,true,true,true,false)==null);
        var utc=DateTimeOffset.UtcNow;
        GuestNotice Notice(string kind,int? duration=null)=>new(Guid.NewGuid().ToString("N"),kind,"Сообщение",utc.AddSeconds(kind=="center"?120:20),duration);
        var inbox=new GuestNoticeInbox();
        var toast=Notice("toast",300);
        var center=Notice("center");
        var expired=Notice("toast") with {Expires=utc};
        var disabled=new GuestState(false,[toast,center,expired,Notice("unknown")]);
        Check(inbox.Receive(disabled.Notices,utc).Length==0);
        Check(inbox.Next(utc,false,false)==null&&inbox.Next(utc,true,false)==center);
        inbox.Displayed(center);
        Check(inbox.Next(utc,true,true)==null);
        Check(inbox.Receive(disabled.Notices,utc).SequenceEqual([center.Id]));
        Check(inbox.Next(utc,true,false)==toast);
        inbox.Displayed(toast);
        Check(inbox.Next(utc,true,false)==null);
        var later=Notice("center",30);
        Check(inbox.Receive([toast,later],utc).SequenceEqual([toast.Id]));
        Check(inbox.Next(utc,true,false)==later);
        inbox.Displayed(later);
        Check(inbox.Next(utc,true,false)==null);
        inbox.Receive([expired,Notice("unknown"),toast with {Id="invalid"}],utc);
        Check(inbox.Next(utc,true,false)==null);
        var longMessage=Notice("toast") with {Text=new string('Я',1000)};
        inbox.Receive([longMessage,longMessage with {Id=Guid.NewGuid().ToString("N"),Text=new string('X',1001)}],utc);
        Check(inbox.Next(utc,true,false)==longMessage&&inbox.Next(utc.AddSeconds(20),true,false)==null);
        var clock=new GuestNoticeClock(center,0,utc);
        Check(clock.Seconds(0)==5&&clock.Seconds(999)==5&&clock.Seconds(1000)==4);
        Check(clock.SetPaused(true,1800)&&clock.SetPaused(true,2000)&&clock.Remaining(7100)==3200);
        Check(clock.SetPaused(false,7200)&&clock.Remaining(7200)==3200);
        Check(clock.SetPaused(true,7400)&&clock.SetPaused(false,9400)&&clock.Remaining(9400)==3000);
        Check(clock.Fraction(9400)==.6&&clock.Seconds(12399)==1&&clock.TimeoutMs(12400)==0);
        Check(!clock.SetPaused(true,12500));
        var stale=new GuestNoticeClock(center,0,utc);
        Check(stale.SetPaused(true,1000)&&stale.TimeoutMs(1000)==119000&&!stale.SetPaused(false,120000));
        Check(new GuestNoticeClock(toast,0,utc).Seconds(20000)==280);
        Check(new GuestNoticeClock(Notice("center",500),0,utc).Seconds(0)==30);
        Check(new GuestNoticeClock(Notice("toast",0),0,utc).Seconds(0)==1);
        Check(new GuestNoticeClock(Notice("toast"),0,utc).Seconds(0)==5);
        Console.WriteLine("PASS: station notices with AI off, priority, ACK replay, limits, lock and virtual desktop pause, timeout");
    }
}
