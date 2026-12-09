using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using F5.Shared;
using System.Net.Http.Json;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    GuestLanWindow? lanWindow;
    Window? lanInvitationNotice;
    readonly Dictionary<string,DateTimeOffset> lanShown=new(StringComparer.Ordinal);
    DateTimeOffset nextLanCheck;
    bool lanChecking;

    // Guest-only surface; no administrative window or PIN grant is opened.
    internal void OpenLan(string? inviteId=null){
        if(!LanAvailable)return;
        lanInvitationNotice?.Close();
        if(lanWindow is {} existing){if(inviteId!=null)existing.SelectInvitation(inviteId);existing.Activate();return;}
        var window=new GuestLanWindow(send,()=>LanAvailable,inviteId);
        lanWindow=window;
        window.Closed+=(_,_)=>{if(ReferenceEquals(lanWindow,window))lanWindow=null;};
        window.Show();window.Activate();
    }

    void CloseLanSurfaces(){
        lanInvitationNotice?.Close();lanWindow?.Close();lanShown.Clear();
    }

    void CheckLanInvitations(){
        var now=DateTimeOffset.UtcNow;
        if(!LanAvailable){lanInvitationNotice?.Close();return;}
        // Never interrupt a running game or steal focus from the desktop.
        if(!DesktopForeground()&&lanInvitationNotice?.IsActive!=true){lanInvitationNotice?.Close();return;}
        if(lanChecking||lanWindow!=null||lanInvitationNotice!=null||notice!=null||now<nextLanCheck)return;
        nextLanCheck=now.AddSeconds(5);
        foreach(var id in lanShown.Where(x=>x.Value<=now).Select(x=>x.Key).ToArray())lanShown.Remove(id);
        _=PollLanInvitations();
    }

    async Task PollLanInvitations(){
        lanChecking=true;
        try{
            using var response=await send(HttpMethod.Get,"game-rooms/invitations",null);
            if(!response.IsSuccessStatusCode)return;
            var pending=await response.Content.ReadFromJsonAsync<GuestLanInvitation[]>()??[];
            if(!LanAvailable||!DesktopForeground()||lanWindow!=null||notice!=null||lanInvitationNotice!=null)return;
            var invitation=pending.Where(x=>x.Expires>DateTimeOffset.UtcNow&&!lanShown.ContainsKey(x.Id)).OrderBy(x=>x.Expires).FirstOrDefault();
            if(invitation!=null)ShowLanInvitation(invitation);
        }catch{/* Retry on next scheduled desktop tick, no guest error spam. */}
        finally{lanChecking=false;}
    }

    void ShowLanInvitation(GuestLanInvitation invitation){
        if(!Guid.TryParseExact(invitation.Id,"N",out _))return;
        var window=WindowBase(380,225,true);
        var title=Text("LAN PLAY  ·  ПРИГЛАШЕНИЕ",13);title.Foreground=Violet;
        var heading=Text(invitation.RoomName??GuestLanGames.Label(invitation.Game),22);
        var from=Text(invitation.HostName+" приглашает вас · "+GuestLanGames.Label(invitation.Game),14);
        var expiry=Text("Действует до "+invitation.Expires.ToLocalTime().ToString("HH:mm"),12);
        var join=Btn(invitation.Locked?"Открыть комнату":"Принять",()=>{window.Close();OpenLan(invitation.Id);});
        var decline=Btn("Отклонить",()=>{window.Close();_ = DeclineLanInvitation(invitation);});
        var dismiss=Btn("Позже",()=>window.Close());
        window.Content=Card(new StackPanel{Spacing=8,Children={title,heading,from,expiry,new WrapPanel{Children={join,decline,dismiss}}}},20);
        lanShown[invitation.Id]=invitation.Expires;lanInvitationNotice=window;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        timer.Tick+=(_,_)=>{if(!LanAvailable||DateTimeOffset.UtcNow>=invitation.Expires)window.Close();};
        window.Closed+=(_,_)=>{timer.Stop();if(ReferenceEquals(lanInvitationNotice,window))lanInvitationNotice=null;};
        window.Show();Place(window,top:true);timer.Start();
    }

    async Task DeclineLanInvitation(GuestLanInvitation invitation){
        if(!LanAvailable||invitation.Expires<=DateTimeOffset.UtcNow)return;
        try{using var response=await send(HttpMethod.Post,"game-rooms/invitations/"+invitation.Id,new GuestLanDecision(false,true));if(!response.IsSuccessStatusCode)lanShown.Remove(invitation.Id);}
        catch{lanShown.Remove(invitation.Id);}
    }
}
