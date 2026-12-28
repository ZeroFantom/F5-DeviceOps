using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using F5.Shared;
using System.Net.Http.Json;
using Portal=F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    // New hooks deliberately have no legacy fallback: personal saves and multiplayer are different decisions.
    internal Func<bool,bool,Task<(bool Started,string Message)>>? PlayGtaMode {get;set;}
    internal Func<Task<GuestLanPreparationResult>>? PrepareViceLinkDetailed {get;set;}
    internal bool HostingViceLink=>viceLinkRoom?.Active==true;
    internal bool GtaAvailable=>GuestLeaseAvailable&&!adminMode;
    sealed record GtaSaveInfo(bool Saved,DateTimeOffset? UpdatedAt,long Bytes,int Slots,bool? ViceLink=null);
    string? gtaNetworkToken;
    bool? gtaNetworkEnabled;
    DateTimeOffset gtaNetworkAt;
    DateTimeOffset? gtaNetworkLastReply;
    Action<bool>? pollGta;
    DateTimeOffset nextGtaCheck;
    long gtaNetworkRevision;
    Action? refreshGtaAvailability;
    bool? CurrentGtaNetworkPolicy=>LanAvailable&&gtaNetworkToken==guestAccount?.Token&&
        DateTimeOffset.UtcNow-gtaNetworkAt is {Ticks:>=0} age&&age<TimeSpan.FromSeconds(15)?gtaNetworkEnabled:null;
    bool GtaNetworkAvailable=>CurrentGtaNetworkPolicy==true;
    void ObserveGtaNetwork(string? token,long revision,bool? enabled){
        if(token==null||!LanAvailable||guestAccount?.Token!=token||revision!=gtaNetworkRevision)return;
        if(token!=gtaNetworkToken)gtaNetworkLastReply=null;
        gtaNetworkToken=token;gtaNetworkEnabled=enabled;gtaNetworkAt=DateTimeOffset.UtcNow;
        if(enabled.HasValue)gtaNetworkLastReply=gtaNetworkAt;
        refreshGtaAvailability?.Invoke();
    }
    Action? refreshGta;
    internal void RefreshGtaStatus()=>refreshGta?.Invoke();
    Control GtaActions(Button? lan=null){
        var basic=Portal.Button("Играть",primary:true);
        var plus=lan??Portal.Button("Мультиплеер");
        plus.IsEnabled=false;
        var feedback=Portal.Text("",14);
        feedback.IsVisible=false;
        void ShowFeedback(string message,bool warning){
            feedback.Text=message;
            feedback.Foreground=warning?Brush.Parse("#FFC387"):Portal.Ink;
            feedback.IsVisible=true;
            AutomationProperties.SetHelpText(basic,message);
        }
        basic.Click+=async(_,_)=>{
            if(!basic.IsEnabled)return;
            if(accountBusy){ShowFeedback("Профиль обновляется. Повторите запуск через несколько секунд.",true);return;}
            if(!GuestEntryAvailable||PlayGtaMode is not {} play){
                ShowFeedback("Станция пока недоступна. Проверьте подключение к F5 и дождитесь окончания текущей операции.",true);
                return;
            }
            var page=accountPage;
            var epoch=accountEpoch;
            var token=WarmupGuestToken;
            bool SamePage()=>epoch==accountEpoch&&ReferenceEquals(page,accountPage)&&token==WarmupGuestToken;
            basic.IsEnabled=false;
            ShowFeedback("Проверяем готовность GTA 6…",false);
            try{
                var result=await play(GuestSignedIn,false);
                if(SamePage())ShowFeedback(result.Message,!result.Started);
            }catch(Exception e) when(e is not OutOfMemoryException){
                if(SamePage())ShowFeedback("Запуск не подтверждён. Проверьте окно GTA 6 или обратитесь к администратору.",true);
            }finally{
                if(!SamePage()){
                    feedback.IsVisible=false;
                    feedback.Text="";
                    AutomationProperties.SetHelpText(basic,"");
                }
                basic.IsEnabled=true;
            }
        };
        var hint=Portal.Text("",13,Portal.Muted);
        refreshGtaAvailability=()=>{
            plus.IsEnabled=lan!=null&&GtaNetworkAvailable;
            hint.Text=!GuestSignedIn?"«Конец пути» · пройдено 65 % сюжета. Для сети войдите в профиль.":
                "Клубное и личное сохранения — в игре. "+(CurrentGtaNetworkPolicy switch{true=>"Сеть включена.",false=>"Сеть отключена в клубе.",_=>"Сеть не подтверждена."});
            if(GuestSignedIn&&gtaNetworkToken==guestAccount?.Token&&gtaNetworkLastReply is {} reply)
                hint.Text+=$" Последний ответ в {reply.ToLocalTime():HH:mm:ss}.";
            ToolTip.SetTip(plus,plus.IsEnabled?"Комнаты GTA 6 в клубе":"Мультиплеер доступен после входа и подтверждения настройки Vice Link клуба.");
        };
        refreshGtaAvailability();
        var row=new Grid{ColumnDefinitions=new("Auto,*"),ColumnSpacing=7,Children={basic,plus}};
        Grid.SetColumn(plus,1);
        var mint=Brush.Parse("#71E0C4");
        var heading=Portal.Text(GuestSignedIn?"СОХРАНЕНИЯ":"БЫСТРЫЙ СТАРТ",13,mint,true);
        heading.VerticalAlignment=VerticalAlignment.Center;
        var check=Portal.Button("Обновить",quiet:true);
        check.MinHeight=26;check.Padding=new(4,2);check.FontSize=13;
        var header=new Grid{ColumnDefinitions=new("*,Auto"),Children={heading,check}};
        Grid.SetColumn(check,1);
        var status=Portal.Text("Войдите для личных сохранений и игры с друзьями.",13,Portal.Muted);
        var details=new StackPanel{Spacing=8,Children={header,status,hint,feedback,row}};
        check.IsVisible=GuestSignedIn;
        if(GuestSignedIn&&guestAccount is {} owner){
            int revision=0;
            bool? wasActive=null;
            var epoch=accountEpoch;
            async Task Refresh(bool background=false){
                if(!OwnsGta(owner)||epoch!=accountEpoch)return;
                nextGtaCheck=DateTimeOffset.UtcNow.AddSeconds(10);
                var request=++revision;var policyRevision=++gtaNetworkRevision;
                check.IsEnabled=false;
                if(!background)status.Text="Проверяем сохранения…";
                bool Current()=>revision==request&&epoch==accountEpoch&&OwnsGta(owner);
                try{
                    using var response=await send(HttpMethod.Get,"gaming-profile/gta6/status",null);
                    response.EnsureSuccessStatusCode();
                    var info=await response.Content.ReadFromJsonAsync<GtaSaveInfo>()??throw new InvalidDataException();
                    if(!Current())return;
                    ObserveGtaNetwork(owner.Token,policyRevision,info.ViceLink);
                    status.Foreground=Portal.Ink;
                    status.Text=info.Saved&&info.UpdatedAt is {} date
                        ?$"Сохранено {date.ToLocalTime():dd.MM в HH:mm}  ·  Слотов {info.Slots}  ·  {info.Bytes/1048576d:0.##} МиБ"
                        :"Первую игру можно сохранить в профиль после выхода.";
                }catch(Exception e) when(e is not OutOfMemoryException){
                    if(!Current())return;
                    ObserveGtaNetwork(owner.Token,policyRevision,null);
                    status.Foreground=Brush.Parse("#FFC387");
                    status.Text="Хранилище не ответило. Можно начать обычную игру без изменения профиля.";
                }finally{if(Current())check.IsEnabled=true;}
            }
            // The desktop invitation poll is intentionally paused while the Agent has focus.
            // Keep the visible card current without scanning the lobby or opening invitations.
            pollGta=active=>{
                active=active&&details.IsEffectivelyVisible&&LanAvailable;
                bool resumed=wasActive==false&&active;
                wasActive=active;
                if(active&&check.IsEnabled&&(resumed||DateTimeOffset.UtcNow>=nextGtaCheck))
                    _=Refresh(background:true);
            };
            refreshGta=()=>_ = Refresh();
            check.Click+=(_,_)=>RefreshGtaStatus();
            RefreshGtaStatus();
        }
        var cover=GtaCover.Banner();
        cover.Height=double.NaN;
        cover.MinHeight=72;
        var layout=new Grid{RowDefinitions=new("*,Auto"),Children={cover,details}};
        Grid.SetRow(details,1);
        // Keep the illustration flush with the controls. Limit the whole card so QHD
        // does not stretch the bundled 2172 × 724 artwork to the height of the desktop.
        var card=new Border{Child=layout,CornerRadius=new(14),ClipToBounds=true,
            Background=NeonUi.Gradient("#232D3D","#282538")};
        void FitCard(){
            if(layout.Bounds.Width>0&&details.Bounds.Height>0)
                card.MaxHeight=Math.Clamp(layout.Bounds.Width/2.25,230,724)+details.Bounds.Height+details.Margin.Top+details.Margin.Bottom;
        }
        details.SizeChanged+=(_,_)=>FitCard();
        layout.SizeChanged+=(_,e)=>{
            FitCard();
            bool compact=e.NewSize.Height<460,narrow=e.NewSize.Width<306;
            details.Margin=compact?new(12,7,12,11):new(22,16,22,20);
            details.Spacing=compact?5:10;
            hint.FontSize=compact?12:14;
            status.FontSize=compact?13:15;
            row.ColumnDefinitions=new(narrow?"*":"2*,3*");
            row.RowDefinitions=new(narrow?"Auto,Auto":"Auto");
            row.RowSpacing=5;
            Grid.SetRow(plus,narrow?1:0);Grid.SetColumn(plus,narrow?0:1);
            foreach(var button in new[]{basic,plus}){
                if(button==null)continue;
                button.MinHeight=compact?34:46;
                button.Padding=new(compact?8:16,compact?5:9);
                button.FontSize=compact?13:15;
            }
        };
        return card;
    }

    // All guest lease reads (including renewals) are confined to the UI thread.
    internal bool OwnsGta(GuestAccountGrant owner)=>GuestLeaseAvailable&&!adminMode&&GuestSignedIn&&
        guestAccount!.Profile.Id==owner.Profile.Id&&guestAccount.Token==owner.Token;

    internal GuestAccountGrant? CurrentGtaPlayer(string? expectedToken)=>expectedToken!=null&&
        guestAccount is {} owner&&OwnsGta(owner)&&owner.Token==expectedToken?owner:null;

    internal async Task<GuestAccountGrant?> GtaPlayer(Func<bool> job){
        if(!GuestLeaseAvailable||adminMode)return null;
        if(!GuestSignedIn&&!accountBusy){
            bool Available()=>GuestLeaseAvailable&&!adminMode&&job();
            await GtaQuestion("Продолжить на любом ПК",
                "Войдите или создайте профиль F5. После игры вы сами решите, сохранять ли прогресс.",
                "Войти или создать профиль","Отменить запуск",Available,login:true);
        }
        return guestAccount is {} owner&&OwnsGta(owner)?owner:null;
    }

    internal Task<bool> GtaConsent(GuestAccountGrant owner,Func<bool> available,bool retry)=>
        GtaQuestion(retry?"Сервер не подтвердил запись":"Сохранить прогресс?",
            (retry?"Попробуйте отправить ещё раз. ":"")+
            "Профиль «"+owner.Profile.Nick+"» получит сохранение на любом ПК клуба. На станции останется «Конец пути».",
            retry?"Повторить отправку":"Сохранить в профиль","Не сохранять",()=>OwnsGta(owner)&&available());

    async Task<bool> GtaQuestion(string title,string text,string yes,string no,Func<bool> available,bool login=false){
        if(!available())return false;
        var done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var accept=Portal.Button(yes,primary:true);
        var skip=Portal.Button(no);
        var line=Portal.Text("",13,Portal.Muted);
        var form=new ContentControl{IsVisible=false};
        var heading=Portal.Text(title,23,strong:true);
        var hint=Portal.Text(text,15,Portal.Muted);
        var actions=new StackPanel{Spacing=8,Children={accept,skip}};
        var popup=GtaDialog(login?"ПРОФИЛЬ":"СОХРАНЕНИЯ",heading,hint,form,actions,line);
        var end=Environment.TickCount64+(login?120_000:90_000);
        bool Live()=>!done.Task.IsCompleted&&Environment.TickCount64<end&&available();
        void Refresh(){
            if(!Live()){done.TrySetResult(false);return;}
            var left=(end-Environment.TickCount64+999)/1000;
            line.Text=(login?"До отмены запуска · ":"Без ответа прогресс не отправится · ")+left+" с";
        }
        var poll=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(300)};
        poll.Tick+=(_,_)=>Refresh();
        popup.Closed+=(_,_)=>done.TrySetResult(false);
        skip.Click+=(_,_)=>done.TrySetResult(false);
        accept.Click+=(_,_)=>{
            if(!Live())return;
            if(!login){done.TrySetResult(true);return;}
            end=Environment.TickCount64+120_000;
            accept.IsVisible=heading.IsVisible=hint.IsVisible=false;
            form.IsVisible=true;
            form.Content=BuildSignIn(Live,()=>{
                if(IsAccountPage){CloseAccount();ShowAccount(Destination.Profile);}
                done.TrySetResult(true);
            });
            popup.Activate();
        };
        try{
            Refresh();poll.Start();popup.Show();
            return await done.Task&&available();
        }finally{poll.Stop();popup.Close();}
    }

    internal void GtaMessage(string message){
        if(!desktopSessionAvailable||stopping||adminMode)return;
        var toast=WindowBase(375,128,true);
        toast.Title="F5 · GTA 6";
        toast.SizeToContent=SizeToContent.Height;
        toast.Content=Card(new StackPanel{Spacing=6,Children={
            Portal.Text("GTA 6",13,Portal.Accent,true),Portal.Text(message,14)}});
        toast.Show();GuestFloating.NoActivate(toast);Place(toast,top:true);
        DispatcherTimer.RunOnce(toast.Close,TimeSpan.FromSeconds(7));
    }
}
