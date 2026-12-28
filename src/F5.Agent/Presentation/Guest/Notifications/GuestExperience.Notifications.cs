using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using F5.Shared;
using ActivityText = F5.Shared.DeviceOpsDefaults.Agent.Activity;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    readonly GuestNoticeInbox noticeInbox=new();
    readonly HashSet<string> acknowledging=new(StringComparer.Ordinal);
    GuestNoticeDisplay? displayNotice;

    /// <summary>Сохраняет занятость для пула ИИ и загрузки моделей без показа уведомления об обслуживании.</summary>
    internal void MaintenanceActivity(bool running)
    {
        if (maintenanceActive == running) return;
        maintenanceActive = running;
        SyncActivityNotice();
    }

    /// <summary>Подсказки помощника видны на рабочем столе или в активном чате. Поверх игры окно не создаётся.</summary>
    void SyncActivityNotice()
    {
        bool show = ActivityPresentation.CanShowAssistant(
            enabled && desktopSessionAvailable && !stopping && notice == null,
            working || preparing || unloading,
            maintenanceActive) && (AssistantActive || DesktopForeground());
        if (!show)
        {
            activityNotice?.Close();
            return;
        }

        if (activityNotice == null) ShowAssistantActivity();
        if (activityText != null) activityText.Text = AssistantActivityText();
    }

    /// <summary>Показывает текущую причину ожидания до следующего этапа запроса гостя.</summary>
    string AssistantActivityText()
    {
        if (explorationConsent != null || displayConsent != null) return ActivityText.AssistantWaiting;
        if (unloading) return ActivityText.AssistantUnloading;
        return preparing ? ActivityText.AssistantPreparing : activityStage;
    }

    /// <summary>Устанавливает запрет активации до первого показа вспомогательного окна.</summary>
    void ShowAssistantActivity()
    {
        var window = WindowBase(264, 64, true);
        window.Focusable = false;
        window.IsHitTestVisible = false;
        activityText = Text(AssistantActivityText(), 12);
        activityText.MaxLines = 2;
        activityText.TextTrimming = TextTrimming.CharacterEllipsis;
        window.Content = new Border
        {
            Background = Brush.Parse("#191B22"),
            BorderBrush = Brush.Parse("#34363F"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 8),
            Child = new StackPanel
            {
                Spacing = 5,
                Children = { activityText, new ProgressBar { Height = 3, IsIndeterminate = true } }
            }
        };
        activityNotice = window;
        window.Closed += OnActivityClosed;
        GuestFloating.NoActivate(window);
        window.Show();
        Place(window, top: true);
    }

    /// <summary>Очищает ссылки только для закрытого окна, сохраняя актуальное уведомление.</summary>
    void OnActivityClosed(object? sender, EventArgs args)
    {
        if (!ReferenceEquals(activityNotice, sender)) return;
        activityNotice = null;
        activityText = null;
    }

    // Station notices are delivered even with the assistant disabled, no guest
    // account, or a game in front. Never wait for an ACK on the heartbeat path.
    void ReceiveNotices(GuestNotice[] batch){
        foreach(var id in noticeInbox.Receive(batch,DateTimeOffset.UtcNow))_ = AckNotice(id);
        PresentNextNotice();
    }
    async Task AckNotice(string id,string? status=null){
        var key=id+":"+status;
        if(stopping||!acknowledging.Add(key))return;
        try{using var response=await send(HttpMethod.Post,"guest-notice/ack",new GuestNoticeAck(id,status));}
        catch(Exception e) when(e is not OutOfMemoryException){/* Retry on redelivery from the server. */}
        finally{acknowledging.Remove(key);}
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
        var w=WindowBase(400,180,true);
        var display=new GuestNoticeDisplay(w,n,status=>{_=AckNotice(n.Id,status);});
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
