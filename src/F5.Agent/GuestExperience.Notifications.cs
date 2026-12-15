using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    readonly GuestNoticeInbox noticeInbox=new();
    readonly HashSet<string> acknowledging=new(StringComparer.Ordinal);
    GuestNoticeDisplay? displayNotice;

    internal static bool ActivityVisible(bool stopping,bool guestEnabled,bool guestWorking,bool guestPreparing,bool guestUnloading,bool maintenance)=>!stopping&&(maintenance||guestEnabled&&(guestWorking||guestPreparing||guestUnloading));
    internal void MaintenanceActivity(bool running){if(maintenanceActive==running)return;maintenanceActive=running;SyncActivityNotice();}
    void SyncActivityNotice(){
        bool visible=ActivityVisible(stopping,enabled,working,preparing,unloading,maintenanceActive)&&notice==null&&desktopSessionAvailable;
        if(!visible){if(activityNotice is {} old){activityNotice=null;activityText=null;old.Close();}return;}
        string message=maintenanceActive?"Выполняется обслуживание ПК":explorationConsent!=null||displayConsent!=null?"Ожидаем подтверждения":unloading?"Освобождаем ресурсы":preparing?"Подготавливаем помощника":activityStage;
        if(activityNotice==null){
            var w=WindowBase(264,64,true);w.ShowActivated=false;w.Focusable=false;
            activityText=Text(message,12);activityText.MaxLines=2;activityText.TextTrimming=TextTrimming.CharacterEllipsis;
            var panel=new StackPanel{Spacing=5,Children={activityText,new ProgressBar{Height=3,IsIndeterminate=true}}};
            w.Content=new Border{Background=Brush.Parse("#191B22"),BorderBrush=Brush.Parse("#34363F"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Padding=new Thickness(10,8),Child=panel};
            activityNotice=w;w.Closed+=(_,_)=>{if(ReferenceEquals(activityNotice,w)){activityNotice=null;activityText=null;}};
            w.Show();GuestFloating.NoActivate(w);Place(w,top:true);
        }
        if(activityText!=null)activityText.Text=message;
    }

    // Station notices are delivered even with the assistant disabled, no guest
    // account, or a game in front. Never wait for an ACK on the heartbeat path.
    void ReceiveNotices(GuestNotice[] batch){
        foreach(var id in noticeInbox.Receive(batch,DateTimeOffset.UtcNow))_ = AckNotice(id);
        PresentNextNotice();
    }
    async Task AckNotice(string id){
        if(stopping||!acknowledging.Add(id))return;
        try{using var response=await send(HttpMethod.Post,"guest-notice/ack",new GuestNoticeAck(id));}
        catch(Exception e) when(e is not OutOfMemoryException){/* Retry on redelivery from the server. */}
        finally{acknowledging.Remove(id);}
    }
    void ChangeNoticeSession(bool available){
        displayNotice?.SetSession(available);
        if(available)PresentNextNotice();
        SyncActivityNotice();
    }
    void PresentNextNotice(){
        if(stopping||noticeInbox.Next(DateTimeOffset.UtcNow,desktopSessionAvailable,noticeCentral) is not {} n)return;
        // A central announcement pre-empts a toast. A newer toast replaces its
        // predecessor. A displayed ID is never queued for a second showing.
        displayNotice?.Close();
        var central=n.Kind=="center";
        var w=WindowBase(400,180,!central);
        var display=new GuestNoticeDisplay(w,n);
        notice=w;noticeCentral=central;displayNotice=display;
        w.Closed+=(_,_)=>{
            if(!ReferenceEquals(notice,w))return;
            notice=null;noticeCentral=false;displayNotice=null;
            // Do not re-enter Show from Closed or flash activity cards between announcements.
            Dispatcher.UIThread.Post(()=>{
                if(stopping)return;
                PresentNextNotice();
                if(notice==null){guestTimer.Obscure(false);SyncActivityNotice();}
            });
        };
        try{
            SyncActivityNotice();
            lanInvitationNotice?.Close();
            guestTimer.Obscure(true);
            display.Show();
            if(!w.IsVisible)return;
            noticeInbox.Displayed(n);
            _=AckNotice(n.Id);
        }catch{
            // A failed native Show must not leave the notification UI wedged or
            // acknowledge delivery. Retry only from a new heartbeat.
            notice=null;noticeCentral=false;displayNotice=null;
            display.Close();
            guestTimer.Obscure(false);SyncActivityNotice();
        }
    }
}
