using Avalonia.Controls;
using Avalonia.Threading;
using F5.Shared;
using System.Net.Http.Json;
using System.Net.NetworkInformation;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    internal Func<GtaSessionPhase>? ReadGtaPhase {get;set;}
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
            Task<(bool Started,string Message)> Play()=>Current()&&PlayGtaMode is {} play
                ?play(true,true)
                :Task.FromResult((false,"Гостевой сеанс недоступен. Войдите в профиль снова."));
            viceLinkRoom??=new GuestViceLinkRoom(send,()=>GuestSignedIn&&GuestLeaseAvailable&&guestAccount?.Token==token,
                ()=>PrepareViceLinkDetailed?.Invoke()??Task.FromResult(new GuestLanPreparationResult(GuestLanPreparationState.Unknown)));
            lanWindow=new GuestLanWindow(SendCurrent,Current,viceLinkRoom,Play,inviteId,launchOnAccept,OpenGuestAccount,AccountLabel,OpenGameHub,OpenAssistant,ReadGtaPhase,owner=>ShowGameHub(owner,true));
            lanWindow.ShowCatalog();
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
                        int selectedPort=plan.AutoPort?GuestRoomPort.AvailableCs2Port():plan.Port;
                        var result=GuestSteamLan.Host(plan.Preset,selectedPort,()=>Current()&&DesktopForeground()&&DateTimeOffset.UtcNow<plan.Expires);
                        try{
                            using var report=await send(HttpMethod.Post,"game-rooms/launch",new GuestLanLaunchReport(plan.Id,result.Ok?"steam-requested":"launch-failed"));
                            if(result.Ok&&report.IsSuccessStatusCode&&Current())_=VerifyLaunchedRoom(plan with{Port=selectedPort},Current);
                        }catch{}
                    }
                }
                if(Current()&&DesktopForeground()&&lanWindow==null&&notice==null&&lanInvitationNotice==null)ShowLanPreparation(plan);
                return;
            }
            var invitation=pending.Where(x=>x.Expires>DateTimeOffset.UtcNow&&!lanShown.ContainsKey(x.Id)).OrderBy(x=>x.Expires).FirstOrDefault();
            if(invitation!=null)ShowLanInvitation(invitation,lobby.Rooms.Any(r=>
                r.HostId==invitation.HostId&&GuestLanGames.OpenGtaRoom(r)&&r.Expires>DateTimeOffset.UtcNow));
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

    /// <summary>Shares the notice layout and lifetime. Dismissing a notice never accepts an invitation.</summary>
    void ShowRoomNotice(Window window, string id, DateTimeOffset expires, string title, params Control[] details)
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(GuestPortalUi.Text(title, 13, GuestPortalUi.Accent, true));
        foreach (var detail in details)
            body.Children.Add(detail);
        FitGameWindow(window, body);
        lanShown[id] = expires;
        lanInvitationNotice = window;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            if (!LanAvailable || DateTimeOffset.UtcNow >= expires) window.Close();
        };
        window.Closed += (_, _) =>
        {
            timer.Stop();
            if (ReferenceEquals(lanInvitationNotice, window)) lanInvitationNotice = null;
        };
        window.Show();
        Place(window, top: true);
        timer.Start();
    }

    void ShowLanPreparation(GuestLanHostPlan plan)
    {
        if (!Guid.TryParseExact(plan.Id, "N", out _)) return;
        var window = WindowBase(408, 235, true);
        var prepare = GuestPortalUi.Button("Подготовить комнату", primary: true);
        prepare.Click += (_, _) => { window.Close(); OpenLan(); };
        var later = GuestPortalUi.Button("Позже", quiet: true);
        later.Click += (_, _) => window.Close();
        ShowRoomNotice(window, plan.Id, plan.Expires, "КОМНАТЫ   /   ЗАДАНИЕ АДМИНИСТРАТОРА",
            GuestPortalUi.Text(plan.Name, 22, strong: true),
            GuestPortalUi.Text(GuestLanGames.Label(plan.Game) + " · Приглашений " + plan.TargetIds.Length, 15),
            GuestPortalUi.Text("Настройки готовы. Откройте игру и подтвердите запуск.", 14, GuestPortalUi.Muted),
            prepare, later);
    }

    void ShowLanInvitation(GuestLanInvitation invitation,bool openGta)
    {
        if (!Guid.TryParseExact(invitation.Id, "N", out _)) return;
        var window = WindowBase(408, 235, true);
        var direct = invitation.Game == "gta6" && (invitation.ViceLinkFriend || openGta);
        var launch = direct || (!invitation.Locked && invitation.Game is "cs2" or "minecraft");
        var game = GuestLanGames.Label(invitation.Game);
        var team = invitation.Team == null ? "" : " · " + GuestLanTeams.Label(invitation.Game, invitation.Team);
        var hint = direct ? " · После принятия откройте Vice Link через F11 и введите адрес и пароль." :
            invitation.Game == "gta6" ? " · Пароль выдаёт хост. В игре нажмите F11." : "";
        var join = GuestPortalUi.Button(direct ? "Принять и запустить GTA 6" : invitation.Locked ? "Открыть комнату" :
            launch ? invitation.Game=="minecraft"?"Принять и открыть TLauncher":"Принять и запустить CS2" : "Принять", primary: true);
        join.Click += (_, _) => { window.Close(); OpenLan(invitation.Id, launch); };
        var decline = GuestPortalUi.Button("Отклонить");
        decline.Click += (_, _) => { window.Close(); _ = DeclineLanInvitation(invitation); };
        var later = GuestPortalUi.Button("Позже", quiet: true);
        later.Click += (_, _) => window.Close();
        Grid.SetColumn(later, 1);
        ShowRoomNotice(window, invitation.Id, invitation.Expires, "КОМНАТЫ   /   ПРИГЛАШЕНИЕ",
            GuestPortalUi.Text(invitation.RoomName ?? game, 22, strong: true),
            GuestPortalUi.Text(invitation.HostName + " приглашает вас · " + game + team, 15),
            GuestPortalUi.Text("Действует до " + invitation.Expires.ToLocalTime().ToString("HH:mm") + hint, 14, GuestPortalUi.Muted),
            join, new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 8, Children = { decline, later } });
    }

    async Task DeclineLanInvitation(GuestLanInvitation invitation){
        if(!LanAvailable||invitation.Expires<=DateTimeOffset.UtcNow)return;
        try{using var response=await send(HttpMethod.Post,"game-rooms/invitations/"+invitation.Id,new GuestLanDecision(false,true));if(!response.IsSuccessStatusCode)lanShown.Remove(invitation.Id);}
        catch{lanShown.Remove(invitation.Id);}
    }
}
