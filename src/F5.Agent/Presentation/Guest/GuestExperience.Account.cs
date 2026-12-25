using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Portal=F5.AgentInternal.GuestPortalUi;
using Avalonia.Media;
using System.Net.Http.Json;
using F5.Shared;

namespace F5.AgentInternal;
internal sealed partial class GuestExperience {
    GuestAccountGrant? guestAccount;
    Control? accountPage;
    Action? clearCredentials,refreshAccount;
    DateTimeOffset nextAccountRenew;
    bool accountBusy;
    int accountEpoch;
    bool GuestSignedIn=>guestAccount is {} current&&current.Expires>DateTimeOffset.UtcNow;
    string AccountLabel()=>GuestSignedIn?guestAccount!.Profile.Nick:"Гость";
    void CheckGuestAccount(){
        refreshAccount?.Invoke();
        if(guestAccount is not {} grant)return;
        if(grant.Expires<=DateTimeOffset.UtcNow){ExpireAccount();return;}
        if(accountBusy||DateTimeOffset.UtcNow<nextAccountRenew||!GuestLeaseAvailable)return;
        nextAccountRenew=DateTimeOffset.UtcNow.AddSeconds(25);_=RenewGuestAccount(grant);
    }
    async Task RenewGuestAccount(GuestAccountGrant grant){
        accountBusy=true;
        try{
            using var response=await send(HttpMethod.Post,"guest-account/renew",new GuestAccountSession(grant.Token));
            if(!ReferenceEquals(guestAccount,grant))return;
            if(response.IsSuccessStatusCode){
                var value=await response.Content.ReadFromJsonAsync<AccountExpiry>();
                if(value!=null&&value.Expires>DateTimeOffset.UtcNow&&ReferenceEquals(guestAccount,grant))guestAccount=grant with{Expires=value.Expires};
            }else if((int)response.StatusCode==401)ExpireAccount();
        }catch{}finally{accountBusy=false;if(guestAccount?.Expires<=DateTimeOffset.UtcNow)ExpireAccount();}
    }
    sealed record AccountExpiry(DateTimeOffset Expires);
    void ExpireAccount(){
        bool wasVisible=GuestHost.IsVisible;
        ClearGuestAccount();
        if(wasVisible&&GuestEntryAvailable)ShowAccount(Destination.Profile);
    }
    void ClearGuestAccount(){
        guestAccount=null;
        _=mcp.ReleaseKeyboard();
        CloseGuestPages();CloseLanSurfaces();guestTimer.Stop();active?.Cancel();preparation?.Cancel();extraCancel?.Cancel();explorationConsent?.TrySetResult(false);displayConsent?.TrySetResult(false);ClearAction();
        lastUiResult=null;lastUiResultAt=default;if(history!=null)history.Text="";if(question!=null)question.Text="";
        animationEpoch++;chatAnimating=false;if(widget!=null){Render(false);PlaceChat();}
        _=Suspend();
    }
    async Task LeaveGuestAccount(){
        var old=guestAccount;ClearGuestAccount();
        if(old!=null)try{using var response=await send(HttpMethod.Post,"guest-account/logout",new GuestAccountSession(old.Token));}catch{}
    }
    internal void SetAdministratorMode(bool value){
        if(adminMode==value)return;
        if(!value)CloseAdminChat();
        adminMode=value;
        if(value){
            // Temporary technician overlay: preserve the existing guest grant, room and timer.
            CloseGuestPages();CloseLanSurfaces();
            PauseGuestActions();animationEpoch++;chatAnimating=false;expanded=false;widget?.Hide();
        }
    }
    bool desktopSessionAvailable=true;
    internal void SetDesktopSessionAvailable(bool available){
        desktopSessionAvailable=available;
        ChangeNoticeSession(available);
        // Both disconnect and reconnect are boundaries, not authorization. Never restore an old grant.
        RevokeGuestAccess();
    }
    internal bool HasGuestSession=>GuestSignedIn;
    internal void PauseGuestActions(){
        active?.Cancel();preparation?.Cancel();extraCancel?.Cancel();
        explorationConsent?.TrySetResult(false);displayConsent?.TrySetResult(false);ClearAction();
        _=Suspend();
    }
    internal void RevokeGuestAccess(){
        _ = LeaveGuestAccount();
        animationEpoch++;chatAnimating=false;expanded=false;widget?.Hide();
    }
    void OpenGuestAccount()=>OpenProfile();

    void CloseAccount(){
        clearCredentials?.Invoke();clearCredentials=null;refreshAccount=null;refreshGta=null;
        if(accountPage!=null)GuestHost.Children.Remove(accountPage);
        accountPage=null;afterLogin=Destination.Profile;requestedInvite=null;requestedLaunch=false;
    }

    void ShowAccount(Destination destination,string? invitation=null,bool launch=false){
        CloseTools();
        if(accountPage==null){
            accountPage=GuestSignedIn?BuildProfile():BuildSignIn();
            GuestHost.Children.Add(accountPage);
        }
        afterLogin=destination;requestedInvite=invitation;requestedLaunch=launch;
        UpdateGuestHost();refreshAccount?.Invoke();
    }

    Control BuildProfile(){
        var heading=Portal.Text(AccountLabel(),25,strong:true);
        var account=new StackPanel{Spacing=3,Children={Portal.Text("Мой профиль",13,Portal.Muted),heading}};
        var rooms=Portal.Button("Игровые комнаты");
        var chat=Portal.Button("Чат клуба",primary:true);
        var faceit=Portal.Button("Мой FACEIT");
        chat.Click+=(_,_)=>OpenClub();faceit.Click+=(_,_)=>OpenClub(true);
        var social=new Grid{ColumnDefinitions=new("*,*"),ColumnSpacing=9,Children={chat,faceit}};
        Grid.SetColumn(faceit,1);
        var header=NeonUi.Panel(account,NeonUi.Gradient("#332945","#202631"),14);
        var hub=Portal.Button("Game Hub");
        var assistant=Portal.Button("ИИ-помощник");
        var logout=Portal.Button("Выйти из профиля",quiet:true);
        rooms.Click+=(_,_)=>OpenLan();
        hub.Click+=async(_,_)=>{if(TopLevel.GetTopLevel(hub) is Window window)await OpenGameHub(window);};
        assistant.Click+=(_,_)=>OpenAssistant();
        logout.Click+=async(_,_)=>{
            if(accountBusy)return;
            accountBusy=true;
            var logoutTask=LeaveGuestAccount();
            if(GuestEntryAvailable)ShowAccount(Destination.Profile);
            try{await logoutTask;}finally{accountBusy=false;refreshAccount?.Invoke();}
        };
        var network=Portal.Button("Сетевые подключения");
        var gta=Portal.Button("GTA 6 · создать LAN-комнату");
        gta.Click+=(_,_)=>OpenGtaLan();
        var actions=new StackPanel{Spacing=9,Children={GtaActions(),gta,social,rooms,hub,assistant,network}};
        var main=new StackPanel{Spacing=16,Children={header,actions,logout}};
        var connections=GuestConnections(()=>{main.IsVisible=true;refreshAccount?.Invoke();},out var refreshNetwork);
        network.Click+=(_,_)=>{
            if(!LanAvailable||!networkTools)return;
            main.IsVisible=false;connections.IsVisible=true;refreshNetwork();
        };
        var page=Portal.Center(new(){Spacing=0,Children={main,connections}},compact=>{
            main.Spacing=compact?8:16;
            actions.Spacing=compact?5:9;
            chat.MinHeight=faceit.MinHeight=rooms.MinHeight=gta.MinHeight=hub.MinHeight=assistant.MinHeight=network.MinHeight=compact?36:44;
        });
        refreshAccount=()=>{
            network.IsVisible=networkTools;
            if(!networkTools)main.IsVisible=true;
            connections.IsVisible=!main.IsVisible;
            refreshNetwork();
            actions.IsEnabled=LanAvailable;
            logout.IsEnabled=!accountBusy;
        };
        return page;
    }

    Control BuildSignIn(Func<bool>? gameValid=null,Action? signedIn=null){
        // The pre-launch prompt hosts only these credential fields. In particular
        // it does not enable the normal guest tools while an admin job is active.
        bool Available()=>gameValid?.Invoke()??GuestEntryAvailable;
        Action? refresh=null;
        bool creating=false;
        var title=Portal.Text("Вход в профиль",25,strong:true);
        var nick=new TextBox{Watermark="Ваш ник",MaxLength=24};
        var password=new TextBox{Watermark="Пароль",MaxLength=128,PasswordChar='●'};
        var enter=Portal.Button("Войти",primary:true);
        var toggle=Portal.Button("Создать профиль",quiet:true);
        var error=Portal.Text("",13,Brush.Parse("#FFABB3"));error.IsVisible=false;
        var choices=new Grid{IsVisible=gameValid==null,ColumnDefinitions=new("*,*,*,*"),ColumnSpacing=4};
        (Destination Target,string Label)[] destinations=[(Destination.Profile,"Профиль"),(Destination.Rooms,"Комнаты"),(Destination.GameHub,"Game Hub"),(Destination.Assistant,"ИИ-чат")];
        foreach(var (target,label) in destinations){
            var button=Portal.Button(label,quiet:true);button.FontSize=13;button.Padding=new(4,5);
            button.Click+=(_,_)=>{
                afterLogin=target;
                if(target!=Destination.Rooms){requestedInvite=null;requestedLaunch=false;}
                refresh?.Invoke();
            };
            Grid.SetColumn(button,choices.Children.Count);choices.Children.Add(button);
        }
        var buttons=new Grid{ColumnSpacing=9,Children={enter,toggle}};
        var userField=Portal.Input("Ник",nick);var secretField=Portal.Input("Пароль",password);
        var fields=new Grid{ColumnSpacing=10,Children={userField,secretField}};
        void Arrange(Grid grid,bool compact,double space){
            grid.ColumnDefinitions=new(compact?"*,*":"*");
            grid.RowDefinitions=new(compact?"Auto":"Auto,Auto");grid.RowSpacing=space;
            Grid.SetColumn(grid.Children[1],compact?1:0);Grid.SetRow(grid.Children[1],compact?0:1);
        }
        var content=new StackPanel{Spacing=17,Children={title,choices,fields,error,buttons}};
        if(gameValid==null)content.Children.Add(GtaActions());
        var page=Portal.Center(content,compact=>{
            Arrange(buttons,compact,6);Arrange(fields,compact,14);
            title.FontSize=compact?21:25;
        });
        if(gameValid==null)clearCredentials=()=>{password.Text="";nick.Text="";};
        void Error(string text){error.Text=text;error.IsVisible=text.Length>0;}
        refresh=()=>{
            title.Text=creating?"Новый профиль":"Вход в F5";
            choices.IsEnabled=fields.IsEnabled=buttons.IsEnabled=!accountBusy&&Available();
            for(int i=0;i<destinations.Length;i++){
                var button=(Button)choices.Children[i];
                bool selected=destinations[i].Target==afterLogin;
                button.Background=selected?Portal.Field:Brushes.Transparent;
                button.Foreground=selected?Portal.Accent:Portal.Muted;
            }
            enter.Content=accountBusy?"Подождите…":creating?"Создать":gameValid!=null?"Войти и играть":afterLogin switch{
                Destination.GameHub=>"Войти в Game Hub",Destination.Rooms=>"Войти в комнаты",Destination.Assistant=>"Войти в ИИ-чат",_=>"Войти"
            };
            toggle.Content=creating?"У меня есть профиль":"Создать профиль";
        };
        async Task Submit(){
            if(accountBusy||!Available()||GuestSignedIn||(gameValid==null&&!ReferenceEquals(accountPage,page)))return;
            var value=(nick.Text??"").Trim();
            var secret=password.Text??"";password.Text="";
            if(value.Length is <2 or >24||!value.All(c=>char.IsLetterOrDigit(c)||c is '-' or '_' or '.')){
                Error("Ник — от 2 до 24 букв, цифр или знаков . - _");nick.Focus();return;
            }
            if(secret.Length is <4 or >128||secret.Any(char.IsControl)){
                Error("Пароль должен содержать от 4 до 128 символов.");password.Focus();return;
            }
            var epoch=accountEpoch;accountBusy=true;Error("");refresh?.Invoke();
            try{
                using var response=await send(HttpMethod.Post,creating?"guest-account/register":"guest-account/login",new GuestAccountCredentials(value,secret));
                if(!response.IsSuccessStatusCode){
                    Error((int)response.StatusCode switch{409=>"Ник уже занят. Войдите или выберите другой.",401=>"Вход не разрешён: проверьте ник, пароль и доступ станции к гостевому профилю.",403=>"Гостевой доступ на станции запрещён.",429=>"Слишком много попыток. Попробуйте позже.",_=>"Проверьте ник и пароль."});
                    return;
                }
                var grant=await response.Content.ReadFromJsonAsync<GuestAccountGrant>();
                if(grant?.Profile==null||string.IsNullOrWhiteSpace(grant.Profile.Nick)||grant.Token is not {Length:64}||
                    !grant.Token.All(Uri.IsHexDigit)||grant.Expires<=DateTimeOffset.UtcNow){Error("Сервер не подтвердил вход.");return;}
                if(epoch!=accountEpoch||(gameValid==null&&!ReferenceEquals(accountPage,page))||!Available()){
                    // An old response must not recreate a guest lease after a role or session switch.
                    try{using var revoked=await send(HttpMethod.Post,"guest-account/logout",new GuestAccountSession(grant.Token));}catch{}
                    Error("Вход отменён. Попробуйте ещё раз.");return;
                }
                guestAccount=grant;nextAccountRenew=DateTimeOffset.UtcNow.AddSeconds(25);
                if(signedIn!=null){signedIn();return;}
                var target=afterLogin;var invite=requestedInvite;var launch=requestedLaunch;
                CloseAccount();ShowAccount(Destination.Profile);
                switch(target){
                    case Destination.Rooms:OpenLan(invite,launch);break;
                    case Destination.GameHub:if(TopLevel.GetTopLevel(GuestHost) is Window owner)await OpenGameHub(owner);break;
                    case Destination.Assistant:OpenAssistant();break;
                }
            }catch{Error("Сервер недоступен. Повторите попытку.");}
            finally{accountBusy=false;refreshAccount?.Invoke();if(gameValid!=null)refresh?.Invoke();}
        }
        enter.Click+=async(_,_)=>await Submit();
        nick.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;password.Focus();}};
        password.KeyDown+=async(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;await Submit();}};
        toggle.Click+=(_,_)=>{
            creating=!creating;password.Text="";Error("");
            nick.Watermark=creating?"От 2 до 24 символов":"Ваш ник";
            password.Watermark=creating?"Минимум 4 символа":"Пароль";
            refresh?.Invoke();nick.Focus();
        };
        Dispatcher.UIThread.Post(()=>{if(page.IsEffectivelyVisible&&(gameValid!=null||ReferenceEquals(page,accountPage)))nick.Focus();});
        if(gameValid==null)refreshAccount=refresh;else refresh();
        return page;
    }
}
