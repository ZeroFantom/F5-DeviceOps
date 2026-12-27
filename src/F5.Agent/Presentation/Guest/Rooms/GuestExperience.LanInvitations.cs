using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using F5.Shared;
using System.Net.Http.Json;
using System.Net.NetworkInformation;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    GuestLanWindow? lanWindow;
    GuestViceLinkRoom? viceLinkRoom;
    Window? lanInvitationNotice;
    readonly Dictionary<string,DateTimeOffset> lanShown=new(StringComparer.Ordinal);
    DateTimeOffset nextLanCheck;
    bool lanChecking;

    internal void OpenGtaLan(){
        if(!GtaNetworkAvailable)return;
        OpenLan();
        if(LanAvailable)lanWindow?.SelectGta();
    }

    // Guest-only surface; no administrative window or PIN grant is opened.
    internal void OpenLan(string? inviteId=null,bool launchOnAccept=false){
        if(!GuestEntryAvailable)return;
        RevealGuest?.Invoke();
        if(!GuestSignedIn){ShowAccount(Destination.Rooms,inviteId,launchOnAccept);return;}
        lanInvitationNotice?.Close();CloseTools();CloseAccount();
        if(lanWindow==null){
            var token=guestAccount!.Token;
            bool Current()=>LanAvailable&&guestAccount?.Token==token;
            Task<HttpResponseMessage> SendCurrent(HttpMethod method,string path,object? body)=>
                Current()?send(method,path,body):Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
            Task Play()=>Current()&&PlayGtaMode is {} play?play(true,true):throw new InvalidDataException("Запуск GTA 6 сейчас недоступен.");
            viceLinkRoom??=new GuestViceLinkRoom(send,()=>GuestSignedIn&&GuestLeaseAvailable&&guestAccount?.Token==token,
                ()=>PrepareViceLinkDetailed?.Invoke()??Task.FromResult(new GuestLanPreparationResult(GuestLanPreparationState.Unknown)));
            lanWindow=new GuestLanWindow(SendCurrent,Current,viceLinkRoom,Play,inviteId,launchOnAccept,OpenGuestAccount,AccountLabel,OpenGameHub,OpenAssistant);
            GuestHost.Children.Add(lanWindow);
        }else if(inviteId!=null)lanWindow.SelectInvitation(inviteId,launchOnAccept);
        UpdateGuestHost();
    }

    void CloseLanPage(){
        if(lanWindow is not {} page)return;
        lanWindow=null;page.Dispose();GuestHost.Children.Remove(page);
    }
    void CloseLanSurfaces(){
        lanInvitationNotice?.Close();CloseLanPage();lanShown.Clear();
        if(!GuestSignedIn||!GuestLeaseAvailable){viceLinkRoom?.Dispose();viceLinkRoom=null;}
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
        var token=guestAccount?.Token;var policyRevision=++gtaNetworkRevision;
        bool Current()=>LanAvailable&&guestAccount?.Token==token;
        try{
            using var response=await send(HttpMethod.Get,"game-rooms/lobby",null);
            if(!response.IsSuccessStatusCode){ObserveGtaNetwork(token,policyRevision,null);return;}
            var lobby=await response.Content.ReadFromJsonAsync<GuestLanLobby>();
            ObserveGtaNetwork(token,policyRevision,lobby?.ViceLinkEnabled);
            if(lobby==null)return;var pending=lobby.Invitations;
            if(!Current()||!DesktopForeground()||lanWindow!=null||notice!=null||lanInvitationNotice!=null)return;
            if(lobby.Preparation is {} plan&&plan.Game!="gta6"&&plan.Expires>DateTimeOffset.UtcNow&&!lanShown.ContainsKey(plan.Id)){
                if(plan.AutoStart&&plan.Game=="cs2"){
                    using var claim=await send(HttpMethod.Post,"game-rooms/launch",new GuestLanLaunchReport(plan.Id,"claim"));
                    if(claim.IsSuccessStatusCode&&Current()){
                        var result=GuestSteamLan.Host(plan.Preset,plan.Port,()=>Current()&&DesktopForeground()&&DateTimeOffset.UtcNow<plan.Expires);
                        try{
                            using var report=await send(HttpMethod.Post,"game-rooms/launch",new GuestLanLaunchReport(plan.Id,result.Ok?"steam-requested":"launch-failed"));
                            if(result.Ok&&report.IsSuccessStatusCode&&Current())_=VerifyLaunchedRoom(plan,Current);
                        }catch{}
                    }
                }
                if(Current()&&DesktopForeground()&&lanWindow==null&&notice==null&&lanInvitationNotice==null)ShowLanPreparation(plan);
                return;
            }
            var invitation=pending.Where(x=>x.Expires>DateTimeOffset.UtcNow&&!lanShown.ContainsKey(x.Id)).OrderBy(x=>x.Expires).FirstOrDefault();
            if(invitation!=null)ShowLanInvitation(invitation);
        }catch{ObserveGtaNetwork(token,policyRevision,null);/* Retry on next scheduled desktop tick, no guest error spam. */}
        finally{lanChecking=false;}
    }

    async Task VerifyLaunchedRoom(GuestLanHostPlan plan,Func<bool> current){
        var until=DateTimeOffset.UtcNow.AddSeconds(100);
        try{
            while(current()&&DateTimeOffset.UtcNow<until&&DateTimeOffset.UtcNow<plan.Expires){
                await Task.Delay(TimeSpan.FromSeconds(5));
                if(!current()||DateTimeOffset.UtcNow>=plan.Expires)break;
                var ips=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up)
                    .SelectMany(n=>n.GetIPProperties().UnicastAddresses).Select(a=>a.Address.ToString())
                    .Where(GuestLanGames.PrivateIPv4).Distinct().Take(16).ToArray();
                using var result=await send(HttpMethod.Post,"game-rooms/open",new GuestLanOpen(plan.Game,plan.Port,ips,true,plan.Name,null,plan.Preset,plan.DurationMinutes,plan.Id,true));
                if(result.IsSuccessStatusCode||((int)result.StatusCode is not (425 or 429)))return;
            }
        }catch{/* Leave the manual preparation available. */}
        if(current())try{using var report=await send(HttpMethod.Post,"game-rooms/launch",new GuestLanLaunchReport(plan.Id,"probe-timeout"));}catch{}
    }

    void ShowLanPreparation(GuestLanHostPlan plan){
        if(!Guid.TryParseExact(plan.Id,"N",out _))return;
        var window=WindowBase(390,235,true);
        window.Content=Card(new StackPanel{Spacing=8,Children={Text("LAN PLAY · ЗАДАНИЕ АДМИНИСТРАТОРА",13),Text(plan.Name,22),Text(GuestLanGames.Label(plan.Game)+" · "+plan.TargetIds.Length+" приглашений",14),Text("Настройки уже готовы. Откройте игру и подтвердите запуск.",12),new WrapPanel{Children={Btn("Подготовить комнату",()=>{window.Close();OpenLan();}),Btn("Позже",()=>window.Close())}}}},20);
        lanShown[plan.Id]=plan.Expires;lanInvitationNotice=window;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        timer.Tick+=(_,_)=>{if(!LanAvailable||DateTimeOffset.UtcNow>=plan.Expires)window.Close();};
        window.Closed+=(_,_)=>{timer.Stop();if(ReferenceEquals(lanInvitationNotice,window))lanInvitationNotice=null;};
        window.Show();Place(window,top:true);timer.Start();
    }
    void ShowLanInvitation(GuestLanInvitation invitation){
        if(!Guid.TryParseExact(invitation.Id,"N",out _))return;
        bool direct=invitation.Game=="gta6"&&invitation.ViceLinkFriend;
        var window=WindowBase(390,direct?270:235,true);
        var title=Text("LAN PLAY  ·  ПРИГЛАШЕНИЕ",13);title.Foreground=Violet;
        var heading=Text(invitation.RoomName??GuestLanGames.Label(invitation.Game),22);
        var from=Text(invitation.HostName+" приглашает вас · "+GuestLanGames.Label(invitation.Game)+(invitation.Team==null?"":" · "+GuestLanTeams.Label(invitation.Game,invitation.Team)),14);
        var expiry=Text("Действует до "+invitation.Expires.ToLocalTime().ToString("HH:mm")+
            (direct?" · Друг поделился доступом. После принятия вы увидите адрес и пароль Vice Link.":
             invitation.Game=="gta6"?" · Пароль выдаёт хост. В игре нажмите F11.":""),12);
        var launch=invitation.Game=="cs2"&&!invitation.Locked;
        var join=Btn(direct?"Принять приглашение":invitation.Locked?"Открыть комнату":launch?"Принять и запустить CS2":"Принять",()=>{window.Close();OpenLan(invitation.Id,launch);});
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
