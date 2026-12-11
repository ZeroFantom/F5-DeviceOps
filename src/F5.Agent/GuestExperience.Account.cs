using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System.Net.Http.Json;
using F5.Shared;

namespace F5.AgentInternal;
internal sealed partial class GuestExperience {
    GuestAccountGrant? guestAccount;
    Window? accountWindow;
    DateTimeOffset nextAccountRenew;
    bool accountBusy;
    int accountEpoch;
    bool GuestSignedIn=>guestAccount is {} current&&current.Expires>DateTimeOffset.UtcNow;
    bool openLanAfterLogin;
    string AccountLabel()=>!GuestSignedIn?"Гость · войти или зарегистрироваться":guestAccount!.Profile.Nick+" · мой профиль";
    void CheckGuestAccount(){
        if(guestAccount is not {} grant)return;
        if(grant.Expires<=DateTimeOffset.UtcNow){ClearGuestAccount();return;}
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
            }else if((int)response.StatusCode==401)ClearGuestAccount();
        }catch{}finally{accountBusy=false;if(guestAccount?.Expires<=DateTimeOffset.UtcNow)ClearGuestAccount();}
    }
    sealed record AccountExpiry(DateTimeOffset Expires);
    void ClearGuestAccount(){
        accountEpoch++;guestAccount=null;CloseLanSurfaces();guestTimer.Stop();active?.Cancel();preparation?.Cancel();extraCancel?.Cancel();explorationConsent?.TrySetResult(false);displayConsent?.TrySetResult(false);ClearAction();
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
        adminMode=value;
        if(value){
            // Temporary technician overlay: preserve the existing guest grant, room and timer.
            accountEpoch++;accountWindow?.Close();openLanAfterLogin=false;CloseLanSurfaces();
            PauseGuestActions();animationEpoch++;chatAnimating=false;expanded=false;widget?.Hide();
        }
    }
    bool desktopSessionAvailable=true;
    internal void SetDesktopSessionAvailable(bool available){
        desktopSessionAvailable=available;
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
        accountWindow?.Close();openLanAfterLogin=false;_ = LeaveGuestAccount();
        animationEpoch++;chatAnimating=false;expanded=false;widget?.Hide();
    }
    void OpenGuestAccount()=>ShowGuestAccount(false);
    internal void ShowGuestAccount(bool enterLan){
        if(!GuestEntryAvailable)return;
        openLanAfterLogin|=enterLan;
        if(accountWindow is {} existing){existing.Activate();return;}
        var w=new Window{Title="F5 · Профиль гостя",Width=430,Height=410,MinWidth=360,MinHeight=350,CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterScreen,Background=Brush.Parse("#171622")};
        accountWindow=w;
        var panel=new StackPanel{Spacing=12,Margin=new Thickness(22)};
        var heading=Text("Профиль гостя",26);var state=Text(AccountLabel(),14);var status=Text("",13);status.Foreground=Violet;
        var nick=new TextBox{Watermark="Ник",MaxLength=24};var password=new TextBox{Watermark="Пароль",MaxLength=128,PasswordChar='●'};
        var enter=new Button{Content="Войти",CornerRadius=new CornerRadius(14),Padding=new Thickness(14,10)};
        var register=new Button{Content="Создать профиль",CornerRadius=new CornerRadius(14),Padding=new Thickness(14,10)};
        var logout=new Button{Content="Выйти из профиля",CornerRadius=new CornerRadius(14),Padding=new Thickness(14,10)};
        var fields=new StackPanel{Spacing=10,Children={Text("Войдите, чтобы пользоваться гостевыми функциями. Нужны только ник и пароль.",13),nick,password,new WrapPanel{Children={enter,register}}}};
        void Refresh(){
            state.Text=AccountLabel();fields.IsVisible=!GuestSignedIn;logout.IsVisible=GuestSignedIn;
            enter.IsEnabled=register.IsEnabled=logout.IsEnabled=!accountBusy&&GuestEntryAvailable;
        }
        async Task Submit(bool create){
            if(accountBusy||!GuestEntryAvailable)return;
            var secret=password.Text??"";password.Text="";
            var value=(nick.Text??"").Trim();
            if(value.Length<2||secret.Length<4){status.Text="Введите ник и пароль (не менее 4 символов).";return;}
            var epoch=accountEpoch;accountBusy=true;Refresh();
            try{
                using var response=await send(HttpMethod.Post,create?"guest-account/register":"guest-account/login",new GuestAccountCredentials(value,secret));
                if(!response.IsSuccessStatusCode){status.Text=(int)response.StatusCode switch{409=>"Ник уже занят. Войдите или выберите другой.",401=>"Неверный ник или пароль.",429=>"Слишком много попыток. Попробуйте позже.",_=>"Проверьте ник и пароль."};return;}
                var grant=await response.Content.ReadFromJsonAsync<GuestAccountGrant>();
                if(grant==null){status.Text="Вход не подтверждён.";return;}
                if(epoch!=accountEpoch||!ReferenceEquals(accountWindow,w)||!GuestEntryAvailable){
                    // A late response must not recreate a guest lease after a role switch.
                    try{using var revoked=await send(HttpMethod.Post,"guest-account/logout",new GuestAccountSession(grant.Token));}catch{}
                    status.Text="Вход отменён: режим станции изменился.";return;
                }
                guestAccount=grant;nextAccountRenew=DateTimeOffset.UtcNow.AddSeconds(25);status.Text=create?"Профиль создан.":"Вы вошли в профиль.";
                if(openLanAfterLogin){openLanAfterLogin=false;w.Close();OpenLan();}
            }catch{status.Text="Сервер недоступен. Повторите попытку.";}
            finally{accountBusy=false;Refresh();}
        }
        enter.Click+=async(_,_)=>await Submit(false);
        register.Click+=async(_,_)=>await Submit(true);
        logout.Click+=async(_,_)=>{if(accountBusy)return;accountBusy=true;Refresh();try{await LeaveGuestAccount();status.Text="Вы вышли из профиля.";}finally{accountBusy=false;Refresh();}};
        panel.Children.Add(Text("F5 / GUEST ACCOUNT",12));panel.Children.Add(heading);panel.Children.Add(state);panel.Children.Add(fields);panel.Children.Add(logout);panel.Children.Add(status);panel.Children.Add(Text("Используйте тот же ник и пароль на другом ПК. Перед уходом выйдите из профиля.",12));
        var refreshTimer=new Avalonia.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};refreshTimer.Tick+=(_,_)=>Refresh();
        w.Content=Card(panel,20);w.Closed+=(_,_)=>{refreshTimer.Stop();password.Text="";openLanAfterLogin=false;if(ReferenceEquals(accountWindow,w))accountWindow=null;};Refresh();w.Show();w.Activate();refreshTimer.Start();
    }
}
