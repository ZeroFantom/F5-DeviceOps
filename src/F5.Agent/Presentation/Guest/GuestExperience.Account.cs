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
    // The local game warmup may verify the existing grant only; no new session is created here.
    internal string? WarmupGuestToken=>GuestSignedIn?guestAccount!.Token:null;
    bool GuestSignedIn=>guestAccount is {} current&&current.Expires>DateTimeOffset.UtcNow;
    string AccountLabel()=>GuestSignedIn?guestAccount!.Profile.Nick:"Гость";
    void CheckGuestAccount(){
        refreshAccount?.Invoke();refreshGtaAvailability?.Invoke();
        if(guestAccount is not {} grant)return;
        if(grant.Expires<=DateTimeOffset.UtcNow){ExpireAccount();return;}
        pollGta?.Invoke(accountPage is {IsEffectivelyVisible:true}&&TopLevel.GetTopLevel(accountPage) is Window{IsActive:true});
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
        gtaNetworkToken=null;gtaNetworkEnabled=null;gtaNetworkLastReply=null;gtaNetworkAt=default;
        _=mcp.ReleaseKeyboard();
        CloseGuestPages();CloseLanSurfaces();guestTimer.Stop();active?.Cancel();preparation?.Cancel();extraCancel?.Cancel();explorationConsent?.TrySetResult(false);displayConsent?.TrySetResult(false);ClearAction();
        lastUiResult=null;lastUiResultAt=default;if(history!=null)history.Clear();if(question!=null)question.Text="";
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
        refreshGtaAvailability=null;pollGta=null;gtaNetworkRevision++;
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
        var rooms=GuestLauncher.Link("Комнаты","Друзья");
        var chat=GuestLauncher.Link("Чат клуба","Комнаты");
        var faceit=GuestLauncher.Link("Мой FACEIT","FACEIT");
        chat.Click+=(_,_)=>OpenClub();faceit.Click+=(_,_)=>OpenClub(true);
        var hub=GuestLauncher.Link("Game Hub","Игры");
        var settings=GuestLauncher.Link("Настройки","Настройки");
        var assistant=GuestLauncher.Link("ИИ-помощник","Помощник");
        var assistantTitle=(TextBlock)((Grid)assistant.Content!).Children[1];
        var logout=GuestLauncher.Link("Выйти","Выход");
        rooms.Click+=(_,_)=>{OpenLan();lanWindow?.ShowCatalog();};
        settings.Click+=async(_,_)=>{if(TopLevel.GetTopLevel(settings) is Window window)await ShowGameHub(window,true);};
        hub.Click+=async(_,_)=>{if(TopLevel.GetTopLevel(hub) is Window window)await OpenGameHub(window);};
        assistant.Click+=(_,_)=>OpenAssistant();
        logout.Click+=async(_,_)=>{
            if(accountBusy)return;
            accountBusy=true;
            var logoutTask=LeaveGuestAccount();
            if(GuestEntryAvailable)ShowAccount(Destination.Profile);
            try{await logoutTask;}finally{accountBusy=false;refreshAccount?.Invoke();}
        };
        var network=GuestLauncher.Link("Подключения","Сеть");
        var gta=Portal.Button("Мультиплеер");
        gta.Click+=(_,_)=>OpenGtaLan();
        Button[] links=[rooms,hub,settings,chat,faceit,assistant,network];
        var game=GtaActions(gta);
        var main=GuestLauncher.Home(AccountLabel(),links,logout,game);
        var connections=GuestConnections(()=>{main.IsVisible=true;refreshAccount?.Invoke();},out var refreshNetwork);
        network.Click+=(_,_)=>{
            if(!LanAvailable||!networkTools)return;
            main.IsVisible=false;connections.IsVisible=true;refreshNetwork();
        };
        refreshAccount=()=>{
            network.IsVisible=networkTools;
            if(!networkTools)main.IsVisible=true;
            connections.IsVisible=!main.IsVisible;
            refreshNetwork();
            foreach(var link in links)link.IsEnabled=LanAvailable;
            assistant.IsEnabled=LanAvailable&&enabled;
            var step=ActiveStep();
            assistantTitle.Text=step?.Percent is int percent?$"ИИ · {percent}%":step!=null?"ИИ · подготовка":
                enabled&&manualPaused?"ИИ · выключен":enabled&&stageProblem!=null?"ИИ · ошибка":"ИИ-помощник";
            ToolTip.SetTip(assistant,step is {} current?current.Caption+" · "+current.Detail:InitialChatStatus());
            game.IsEnabled=LanAvailable;
            logout.IsEnabled=!accountBusy;
        };
        return new Grid{Children={main,connections}};
    }

    Control BuildSignIn(Func<bool>? gameValid=null,Action? signedIn=null){
        // The pre-launch prompt hosts only these credential fields. In particular
        // it does not enable the normal guest tools while an admin job is active.
        bool Available()=>gameValid?.Invoke()??GuestEntryAvailable;
        Action? refresh=null;
        bool creating=false;
        var title=Portal.Text("Вход в профиль",25,strong:true);
        var destination=Portal.Text("",13,Portal.Accent,true);
        destination.VerticalAlignment=VerticalAlignment.Center;
        var heading=new Grid{ColumnDefinitions=new("Auto,*"),ColumnSpacing=7,Children={title,destination}};
        Grid.SetColumn(destination,1);
        destination.IsVisible=gameValid==null;
        var nick=new TextBox{Watermark="Ваш ник",MaxLength=24};
        var password=new TextBox{Watermark="Пароль",MaxLength=128,PasswordChar='●'};
        var enter=Portal.Button("Войти",primary:true);
        var toggle=Portal.Button("Создать профиль",quiet:true);
        var error=Portal.Text("",13,Brush.Parse("#FFABB3"));error.IsVisible=false;
        var choices=new Grid{IsVisible=gameValid==null,ColumnDefinitions=new("*,*,*,*"),ColumnSpacing=4};
        (Destination Target,string Label,string Description)[] destinations=[
            (Destination.Profile,"Профиль","Профиль гостя, чат клуба и игры"),
            (Destination.Rooms,"Комнаты","Поиск игры, друзья и приглашения"),
            (Destination.GameHub,"Game Hub","Справочник, настройки экрана и мыши"),
            (Destination.Assistant,"ИИ-чат","Чат с ИИ-помощником")
        ];
        foreach(var (target,label,_) in destinations){
            var button=Portal.Button(label,quiet:true);button.FontSize=13;button.Padding=new(4,4);
            ToolTip.SetShowOnDisabled(button,true);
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
        var content=new StackPanel{Spacing=17,Children={heading,choices,fields,error,buttons}};
        Control page;
        Action? refreshInternet=null;
        if(gameValid==null){
            var openInternet=Portal.Button("Интернет без входа",quiet:true);
            openInternet.IsVisible=false;
            content.Children.Add(openInternet);
            var signIn=GuestLauncher.SignIn(content,choices,GtaActions(),(compact,stack)=>{
                Arrange(buttons,stack,3);Arrange(fields,stack,compact?5:8);
                title.FontSize=compact?17:21;
                foreach(Button button in choices.Children)button.MinHeight=compact?27:36;
                foreach(var field in new[]{userField,secretField}){
                    field.Spacing=compact?3:7;
                    var input=(TextBox)field.Children[1];
                    input.MinHeight=compact?33:44;
                    input.Padding=compact?new(9,5):new(14,10);
                }
                enter.MinHeight=compact?33:44;
                toggle.MinHeight=compact?28:36;
                toggle.Padding=compact?new(5,3):new(8,6);
                openInternet.MinHeight=compact?28:36;
                openInternet.Padding=toggle.Padding;
            });
            Control? connections=null;
            void Back(){
                signIn.IsVisible=true;
                if(connections!=null)connections.IsVisible=false;
            }
            connections=GuestConnections(Back,out var updateNetwork,beforeLogin:true);
            openInternet.Click+=(_,_)=>{
                if(!InternetBeforeLogin||!openInternet.IsEffectivelyVisible)return;
                password.Text="";
                signIn.IsVisible=false;
                connections.IsVisible=true;
                updateNetwork();
            };
            refreshInternet=()=>{
                openInternet.IsVisible=InternetBeforeLogin;
                if(!openInternet.IsVisible)Back();
                updateNetwork();
            };
            page=new Grid{Children={signIn,connections}};
        }else{
            // The GTA prompt already supplies the card and the single vertical scroll area.
            Arrange(buttons,false,6);
            Arrange(fields,false,12);
            title.FontSize=23;
            content.Spacing=12;
            page=content;
        }
        if(gameValid==null)clearCredentials=()=>{password.Text="";nick.Text="";};
        void Error(string text){error.Text=text;error.IsVisible=text.Length>0;}
        refresh=()=>{
            refreshInternet?.Invoke();
            if(!enabled&&afterLogin==Destination.Assistant)afterLogin=Destination.Profile;
            title.Text=creating?(gameValid==null?"Регистрация":"Новый профиль"):"Вход в F5";
            choices.IsEnabled=fields.IsEnabled=buttons.IsEnabled=!accountBusy&&Available();
            for(int i=0;i<destinations.Length;i++){
                var button=(Button)choices.Children[i];
                var (target,label,description)=destinations[i];
                button.IsEnabled=target!=Destination.Assistant||enabled;
                bool selected=target==afterLogin;
                if(selected)destination.Text="→ "+label;
                var hint=!button.IsEnabled?"ИИ-помощник отключён для этого ПК.":
                    (creating?"После регистрации":"После входа")+" откроется раздел «"+label+"». "+description+".";
                GuestPageChoice.Mark(button,selected,hint);
                ToolTip.SetTip(button,hint);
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
