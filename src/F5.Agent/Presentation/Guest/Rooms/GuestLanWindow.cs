using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System.Net.Http.Json;
using F5.Shared;

namespace F5.AgentInternal;

// Hosted guest surface. Uses only station-scoped LAN endpoints and has no admin controls.
internal sealed partial class GuestLanWindow : UserControl {
    Avalonia.Input.Platform.IClipboard? Clipboard=>TopLevel.GetTopLevel(this)?.Clipboard;
    readonly Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send;
    readonly Func<bool> allowed;
    static readonly string[] Games=["cs2","minecraft","dota2","gta6"];
    readonly GuestViceLinkRoom viceLink;
    readonly Func<Task<(bool Started,string Message)>> playGta;
    string? gtaHost;
    readonly ComboBox game=Choice(Games),duration=Choice(["15","30","60","120"]),dotaMode=Choice(GuestGamePresets.DotaModes()),dotaDifficulty=Choice(GuestGamePresets.DotaDifficulties()),csMode=Choice(GuestGamePresets.CsModes()),armor=Choice(["0","1","2"]),mcMode=Choice(GuestGamePresets.McModes()),worldType=Choice(GuestGamePresets.WorldTypes()),difficulty=Choice(GuestGamePresets.Difficulties());
    readonly TextBox name=new(){Text="Моя комната",MaxLength=48},password=new(){PasswordChar='●',IsUndoEnabled=false,MaxLength=64,Watermark="4–64 символа"},maps=new(){Text="de_mirage, de_dust2",MaxLength=160},rounds=new(){Text="24",MaxLength=2},money=new(){Text="800",MaxLength=5},bots=new(){Text="0",MaxLength=2},world=new(){Text="Мой мир",MaxLength=48},joinPassword=new(){PasswordChar='●',IsUndoEnabled=false,MaxLength=64,Watermark="Пароль закрытой комнаты"};
    readonly CheckBox openGta=new(){Content="Открытая для гостей клуба"};
    readonly TextBox gtaPrivatePassword=new(){PasswordChar='●',IsUndoEnabled=false,MaxLength=32,Watermark="Необязательно: F5 создаст пароль"};
    readonly CheckBox locked=new(){Content="Вход по паролю"},restart=new(){Content="Перезапуск после настройки",IsChecked=true},rotate=new(){Content="Чередовать карты вручную",IsChecked=true},cheats=new(){Content="Разрешить команды (Minecraft)",IsChecked=false},confirmHost=new(){Content="Запустил игру и применил настройки"};
    readonly ListBox rooms=new(){MaxHeight=290},invitations=new(){MaxHeight=146};
    readonly TextBox hostGuide=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MaxHeight=180};
    readonly ComboBox extendDuration=Choice(["15","30","60","120"]);
    readonly StackPanel quickPresets=new(){Spacing=7};
    readonly Dictionary<string,Button> gameCards=new(StringComparer.Ordinal);
    readonly Dictionary<string,CheckBox> mapChecks=new(StringComparer.Ordinal);
    bool syncingMaps;
    readonly TextBlock memberInfo=Hint(""),status=new(){TextWrapping=TextWrapping.Wrap,Foreground=Brush.Parse("#D9CCFF")};
    readonly StackPanel cs=new(){Spacing=8},mc=new(){Spacing=8},dota=new(){Spacing=8};
    readonly TextBox dotaLobby=new(){Text="Матч F5",MaxLength=48};readonly CheckBox dotaBots=new(){Content="Заполнить свободные места ботами"};
    GuestLanRoomView[] allRooms=[],roomRows=[];GuestLanInvitation[] inviteRows=[];GuestLanPeer[] peerRows=[];
    readonly Dictionary<string,CheckBox> peerChecks=new(StringComparer.Ordinal);
    readonly WrapPanel peerList=new();
    readonly StackPanel outgoingPanel=new(){Spacing=6};
    readonly Dictionary<string,Border> peerCards=new(StringComparer.Ordinal);
    GuestLanInviteStatus[] outgoing=[];
    Button launchButton=null!;
    string? joinedGame;
    const string Disconnected="Связь с клубом прервалась. Повторяем подключение…";
    readonly TextBlock connection=Hint("Подключение…"),ownRoom=Label(""),selectedCount=Hint("Выбрано · 0");
    readonly DispatcherTimer refreshTimer=new(){Interval=TimeSpan.FromSeconds(4)};
    readonly TextBox peerSearch=new(){Watermark="Найти по нику или ПК",MaxLength=80};
    readonly TextBox friendNick=new(){Watermark="Точный ник друга",MaxLength=24};
    readonly StackPanel friendCards=new(){Spacing=8};
    readonly TextBlock friendStatus=Hint("Введите ник, чтобы отправить заявку.");
    GuestFriendView[] friendRows=[];bool friendListLoaded;
    string? selfId;bool closed;string? pendingInvitation;bool pendingAutoJoin;GuestLanHostPlan? preparation;string? seenPreparation;

    Button inviteButton=null!,chatSendButton=null!;
    readonly ComboBox chatPicker=new(){HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly StackPanel chatFeed=new(){Spacing=8};
    readonly ScrollViewer chatScroll=new();
    readonly Control chatWelcome=GuestConversation.Empty("Все на связи?","Договоритесь с командой, когда начать игру.");
    readonly TextBox chatInput=new(){Watermark="Напишите друзьям…",MaxLength=300};
    readonly TextBlock chatHint=Hint("История исчезнет после закрытия комнаты.");
    GuestLanChatRoom[] chatRooms=[];GuestLanChatMessage[] chatMessages=[];
    string? displayedChat;bool switchingChat,lobbyFresh,gtaLanAllowed;
    readonly ComboBox filter=Choice(["Все игры",..Games.Select(GuestLanGames.Label)]);
    readonly TextBox search=new(){Watermark="Название или ПК",MaxLength=80};
    readonly TextBox presetText=new(){Watermark="Вставьте JSON пресета",MaxLength=GuestPresetExchange.Limit,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=80,MaxHeight=160};
    readonly ComboBox access=Choice(["Все комнаты","Открытые","Вход по паролю"]);
    bool busy;string? attendanceReceipt;GuestLanJoin? receivedJoin;DateTimeOffset joinUntil;string? copyValue;
    static ComboBox Choice(string[] options)=>new(){ItemsSource=options,SelectedIndex=0,HorizontalAlignment=HorizontalAlignment.Stretch};
    static string Selected(ComboBox c)=>c.SelectedItem as string??"";
    Button Button(string title,Func<Task> run,Action<string>? onReject=null){
        void Reject(string reason){
            if(closed)return;
            if(onReject!=null)onReject(reason);else status.Text=reason;
        }
        var b=ActionStyle(title,title is "Играть" or "Запустить CS2 и создать комнату" or "Создать комнату GTA 6" or "Создать комнату" or "Пригласить друзей" or "Отправить" or "Добавить в друзья" or "Принять");
        b.Click+=async(_,_)=>{
            if(closed||!b.IsEnabled)return;
            if(busy){onReject?.Invoke("Обновляем комнату. Повторите запуск через несколько секунд.");return;}
            busy=true;b.IsEnabled=false;
            try{
                if(!allowed()){Reject("Гостевой режим временно недоступен. Проверьте подключение и вход в профиль.");return;}
                await run();
            }catch(InvalidDataException e){Reject(e.Message);}
            catch{Reject("Операция не подтверждена. Проверьте связь и параметры.");}
            finally{busy=false;b.IsEnabled=true;if(!closed)RefreshPeerSelection();}
        };
        return b;
    }

    readonly Func<string>? accountLabel;
    public GuestLanWindow(Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send,Func<bool> allowed,GuestViceLinkRoom viceLink,Func<Task<(bool Started,string Message)>> playGta,string? invitation=null,bool launchOnAccept=false,Action? openAccount=null,Func<string>? accountLabel=null,Func<Window,Task>? openHub=null,Action? openAssistant=null,Func<GtaSessionPhase>? readGtaPhase=null,Func<Window,Task>? openSettings=null){
        this.readGtaPhase=readGtaPhase;this.accountLabel=accountLabel;this.viceLink=viceLink;this.playGta=playGta;
        pendingInvitation=invitation;pendingAutoJoin=launchOnAccept;
        this.send=send;this.allowed=()=>!closed&&allowed();Background=CanvasColor;
        pages=[
            new(){Header="Главная",Icon="Главная",Title="Игровой лаунчер",Content=BuildHome()},
            new(){Header="Комнаты",Icon="browse",Title="Комнаты клуба",Content=BuildRooms()},
            new(){Header="Создать",Icon="plus",Title="Новая комната",Content=BuildCreate()},
            new(){Header="Моя комната",Icon="host",Title="Моя комната",Content=BuildHosting()},
            new(){Header="Чат комнаты",Icon="Комнаты",Title="Чат комнаты",Content=BuildChat()},
            new(){Header="Друзья",Icon="Друзья",Title="Мои друзья",Content=BuildFriends()}
        ];
        Content=BuildShell(openAccount,openHub,openAssistant,openSettings);
        refreshTimer.Tick+=async(_,_)=>await RefreshLive();
        AttachedToVisualTree+=(_,_)=>UpdatePolling();
        DetachedFromVisualTree+=(_,_)=>refreshTimer.Stop();
        PropertyChanged+=(_,e)=>{if(e.Property==IsVisibleProperty)UpdatePolling();};
    }
    void UpdatePolling(){
        if(closed||!IsVisible||TopLevel.GetTopLevel(this)==null){refreshTimer.Stop();return;}
        if(refreshTimer.IsEnabled)return;
        refreshTimer.Start();
        _=RefreshLive();
    }
    internal void Dispose(){
        if(closed)return;
        closed=true;refreshTimer.Stop();
        friendCode.Text=hostCode.Text=password.Text=gtaPrivatePassword.Text=joinPassword.Text=presetText.Text=guide.Text=hostGuide.Text=chatInput.Text="";
        receivedJoin=null;copyValue=null;attendanceReceipt=null;pendingInvitation=null;ClearChat();
    }
    static InvalidDataException FieldFailure(TextBox box,string reason){box.Focus();return new InvalidDataException(reason);}
    static int Number(TextBox box,string label,int min,int max){
        if(!int.TryParse(box.Text,out var n)||n<min||n>max)throw FieldFailure(box,label+": введите целое число от "+min+" до "+max+".");
        return n;
    }
    static string RoomName(TextBox box,string label){
        var value=(box.Text??"").Trim();
        if(!GuestGamePresets.SafeName(value,48))throw FieldFailure(box,label+": от 1 до 48 символов. Допустимы буквы, цифры, пробел, дефис и подчёркивание.");
        return value;
    }
    string[] RoomMaps(){
        var values=(maps.Text??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(values.Length is <1 or >8||values.Any(x=>!GuestGamePresets.Maps().Contains(x))||values.Distinct().Count()!=values.Length)
            throw FieldFailure(maps,"Карты CS2: выберите от 1 до 8 поддерживаемых карт без повторов.");
        return values;
    }
    GuestGamePreset Preset(){
        var type=Selected(game);
        GuestGamePreset preset=type=="gta6"?GuestGamePresets.Default(type):type=="dota2"?new(Dota:new(RoomName(dotaLobby,"Название лобби"),Selected(dotaMode),dotaBots.IsChecked==true,Selected(dotaDifficulty))):type=="cs2"?new(new(Selected(csMode),RoomMaps(),Number(rounds,"Раунды",2,60),Number(money,"Стартовые деньги",0,16000),int.Parse(Selected(armor)),Number(bots,"Количество ботов",0,10),restart.IsChecked==true,rotate.IsChecked==true)):new(Minecraft:new(RoomName(world,"Название мира"),Selected(mcMode),Selected(worldType),Selected(difficulty),cheats.IsChecked==true,WorldVersion()));
        if(!GuestGamePresets.Valid(type,preset))throw new InvalidDataException("Проверьте параметры комнаты.");return preset;
    }
    Task ExportPreset(){presetText.Text=GuestPresetExchange.Export(Selected(game),Preset());status.Text="Пресет готов. Скопируйте текст и сохраните у себя; на ПК он не записывается.";return Task.CompletedTask;}
    void SyncMapChoices(){
        var values=(maps.Text??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        syncingMaps=true;try{foreach(var (key,check) in mapChecks)check.IsChecked=values.Contains(key,StringComparer.Ordinal);}finally{syncingMaps=false;}
    }
    Task ImportPreset(){var value=GuestPresetExchange.Import(presetText.Text);game.SelectedItem=value.Game;ApplyPreset(value.Preset);password.Text=gtaPrivatePassword.Text="";openGta.IsChecked=false;locked.IsChecked=value.Game=="gta6";hostGuide.Text=GuestGamePresets.Guide(value.Game,value.Preset);status.Text="Настройки загружены. Проверьте их перед созданием комнаты.";return Task.CompletedTask;}
    string? passwordHost,passwordInstance;
    void FilterRooms(){
        var selected=rooms.SelectedIndex>=0&&rooms.SelectedIndex<roomRows.Length?roomRows[rooms.SelectedIndex].HostId:null;
        var term=(search.Text??"").Trim();
        var type=filter.SelectedIndex>0?Games[filter.SelectedIndex-1]:null;
        var next=allRooms.Where(r=>r.Expires>DateTimeOffset.UtcNow&&
            (access.SelectedIndex==0||access.SelectedIndex==1&&GuestLanGames.OpenAdmission(r)||access.SelectedIndex==2&&!GuestLanGames.OpenAdmission(r))&&(type==null||r.Game==type)&&
            (term.Length==0||r.Name.Contains(term,StringComparison.OrdinalIgnoreCase)||r.HostName.Contains(term,StringComparison.OrdinalIgnoreCase))).ToArray();
        // Keep the list, keyboard focus and scroll position when only member states change.
        static (string,string,string,string,DateTimeOffset,bool,bool,string?,string?) Key(GuestLanRoomView x)=>(x.HostId,x.Name,x.Game,x.HostName,x.Expires,x.Locked,x.OpenToClub,x.RoomInstance,x.Preset?.Minecraft?.Version);
        var changed=!roomRows.Select(Key).SequenceEqual(next.Select(Key));
        roomRows=next;
        if(changed){
            rooms.ItemsSource=roomRows.Select(x=>RoomRow(x.Name,x.Game,x.HostName,x.Expires,!GuestLanGames.OpenAdmission(x),x.Preset?.Minecraft?.Version)).ToArray();
            rooms.SelectedIndex=Array.FindIndex(roomRows,r=>r.HostId==selected);
        }
        ShowRoomResults();
        ShowMembers();
    }
    void ShowMembers(){
        joinPanel.IsVisible=rooms.SelectedIndex>=0&&rooms.SelectedIndex<roomRows.Length;
        if(!joinPanel.IsVisible){joinPassword.IsVisible=false;return;}
        var row=roomRows[rooms.SelectedIndex];
        if(joinedHost!=null&&joinedHost!=row.HostId&&!busy)ClearJoin();
        manageAction.IsVisible=row.HostId==selfId;
        joinConsent.IsVisible=joinAction.IsVisible=!manageAction.IsVisible&&
            (joinedHost!=row.HostId||joinedGame is "cs2" or "minecraft"&&DateTimeOffset.UtcNow>=joinUntil);
        joinAction.IsEnabled=CanStart(row.Game);
        joinConsent.Text=row.Game switch{
            "gta6"=>"«Играть» запустит GTA 6. Вход в Vice Link вручную, с паролем.",
            "cs2"=>"«Играть» отправит Steam запрос запуска и подключения к матчу CS2.",
            "minecraft"=>"«Играть» откроет TLauncher. Выберите версию и войдите в мир вручную.",
            _=>"Примите приглашение в лобби Dota 2 до начала матча. «Играть» покажет инструкцию."};
        joinPassword.IsVisible=!GuestLanGames.OpenAdmission(row)&&joinAction.IsVisible;
        joinPassword.Watermark=row.Game=="gta6"?"Пароль от хоста Vice Link":"Пароль закрытой комнаты";
        if(passwordHost!=row.HostId||passwordInstance!=row.RoomInstance){joinPassword.Text="";passwordHost=row.HostId;passwordInstance=row.RoomInstance;}
        var members=(row.Members??[]).Select(m=>m.Station+" · "+(m.State=="reported"?"отметил вход вручную":"получил адрес"));
        var teams=(row.Teams??[]).Select(t=>t.Station+" · "+GuestLanTeams.Label(row.Game,t.Team));
        memberInfo.Text=string.Join("\n",new[]{"Хост · "+row.HostName,Details(row)}.Concat(members).Concat(teams));
        if(!joinAction.IsVisible&&!manageAction.IsVisible&&row.Preset==null&&!members.Any()&&!teams.Any())joinPanel.IsVisible=false;
    }
    async Task ReportAttendance(bool joined){
        var receipt=attendanceReceipt;
        if(receipt==null){status.Text="Сначала получите адрес комнаты.";return;}
        using var r=await send(HttpMethod.Post,"game-rooms/attendance",new GuestLanAttendanceUpdate(receipt,joined,true));
        if(closed||!allowed()||attendanceReceipt!=receipt)return;
        if(!r.IsSuccessStatusCode){attendanceReceipt=null;status.Text="Обновите доступ к комнате.";return;}
        if(!joined)ClearJoin();
        else reportedAttendance=true;
        await Refresh();
        status.Text=joined?"Вы отметили вход в матч.":"Вы покинули комнату F5. Игра продолжит работать.";
    }
    void RefreshPeerSelection(){
        var n=peerChecks.Values.Count(x=>x.IsChecked==true&&x.IsEnabled);
        foreach(var (id,card) in peerCards){var selected=peerChecks.TryGetValue(id,out var check)&&check.IsChecked==true&&check.IsEnabled;
            card.Background=selected?Active:Raised;}
        UpdatePlayControls();
        selectedCount.Text="Выбрано: "+n+" / 20";
        if(inviteButton!=null){inviteButton.Content=n==0?"Пригласить друзей":"Пригласить ("+n+")";inviteButton.IsEnabled=!busy&&!closed&&allowed()&&lobbyFresh&&n is >0 and <=20&&allRooms.Any(r=>r.HostId==selfId);}
        guidePanel.IsVisible=!string.IsNullOrEmpty(guide.Text);
        UpdateAttendance();
        if(chatSendButton!=null)chatSendButton.IsEnabled=!busy&&!closed&&allowed()&&lobbyFresh&&SelectedChat()!=null&&!string.IsNullOrWhiteSpace(chatInput.Text);
    }
    string? SelectedChat()=>chatPicker.SelectedIndex>=0&&chatPicker.SelectedIndex<chatRooms.Length?chatRooms[chatPicker.SelectedIndex].HostId:null;
    void ClearChat(){chatWelcome.IsVisible=false;displayedChat=null;chatMessages=[];chatFeed.Children.Clear();}
    void UpdateChatRooms(GuestLanChatRoom[] next){
        chatEmpty.IsVisible=next.Length==0;chatPanel.IsVisible=next.Length!=0;FitChat();
        if(chatRooms.SequenceEqual(next))return;
        var selected=SelectedChat();switchingChat=true;
        try{chatRooms=next;chatPicker.ItemsSource=next.Select(x=>x.Name).ToArray();
            var index=Array.FindIndex(next,x=>x.HostId==selected);
            chatPicker.SelectedIndex=index>=0?index:next.Length>0?0:-1;
        }finally{switchingChat=false;}
        if(SelectedChat()!=selected)ClearChat();
        chatHint.Text="История исчезнет после закрытия комнаты.";
    }
    async Task ReadChat(){
        var host=SelectedChat();if(host==null){ClearChat();return;}
        using var r=await send(HttpMethod.Get,"game-rooms/chat/"+host,null);
        if(!r.IsSuccessStatusCode){ClearChat();chatHint.Text="Чат недоступен. Проверьте участие в комнате.";return;}
        var rows=await r.Content.ReadFromJsonAsync<GuestLanChatMessage[]>()??[];
        if(closed||SelectedChat()!=host)return;
        if(displayedChat==host&&chatMessages.SequenceEqual(rows))return;
        bool follow=displayedChat!=host||chatScroll.Extent.Height-chatScroll.Viewport.Height-chatScroll.Offset.Y<64;
        displayedChat=host;chatMessages=rows;chatFeed.Children.Clear();
        chatWelcome.IsVisible=rows.Length==0;
        foreach(var message in rows)
            chatFeed.Children.Add(GuestConversation.Bubble(chatScroll,message.FromThisStation,message.Station,message.At,message.Text,station:true));
        if(follow)Dispatcher.UIThread.Post(()=>{if(!closed&&SelectedChat()==host)chatScroll.ScrollToEnd();},DispatcherPriority.Loaded);
    }
    async Task SendChat(){
        var host=SelectedChat();var text=(chatInput.Text??"").Trim();
        if(host==null||!lobbyFresh||text.Length==0)return;
        using var r=await send(HttpMethod.Post,"game-rooms/chat/"+host,new GuestLanChatSend(text));
        if(!r.IsSuccessStatusCode){chatHint.Text=(int)r.StatusCode==429?"Слишком много сообщений. Попробуйте чуть позже.":"Чат комнаты недоступен.";return;}
        if(chatInput.Text?.Trim()==text)chatInput.Text="";
        await ReadChat();
    }
    static string InviteStatus(string? state)=>state switch{
        "pending"=>"Ожидает ответа","accepted"=>"Принял · адрес получен","reported"=>"Подтвердил вход",
        "declined"=>"Отклонил","expired"=>"Время истекло","unavailable"=>"Нет связи",_=>"В сети"};
    void RenderOutgoing(){
        outgoingPanel.Children.Clear();
        foreach(var row in outgoing){
            var label=Label(InviteStatus(row.State),12);
            label.Foreground=Brush.Parse(row.State is "accepted" or "reported"?"#79DBB8":row.State=="pending"?"#E5BA87":"#B1AEC4");
            outgoingPanel.Children.Add(new Border{Background=Raised,CornerRadius=new CornerRadius(14),Padding=new Thickness(10),Child=new StackPanel{Spacing=3,Children={Label(row.Station,15),label}}});
        }
        if(outgoing.Length==0)outgoingPanel.Children.Add(Label("Пока никто не приглашён."));
    }
    void RenderPeers(){
        var term=(peerSearch.Text??"").Trim();peerList.Children.Clear();peerCards.Clear();
        var states=outgoing.ToDictionary(x=>x.TargetId,x=>x.State,StringComparer.Ordinal);
        // Keep only selection data; controls are recreated so a check never retains an old visual parent.
        var selected=peerChecks.Where(x=>x.Value.IsChecked==true).Select(x=>x.Key).ToHashSet(StringComparer.Ordinal);
        peerChecks.Clear();
        foreach(var peer in peerRows){
            var state=states.GetValueOrDefault(peer.Id);
            var canInvite=state is not ("pending" or "accepted" or "reported");
            var check=new CheckBox{Content=Label(peer.Station,14),IsEnabled=canInvite,IsChecked=canInvite&&selected.Contains(peer.Id)};
            check.IsCheckedChanged+=(_,_)=>RefreshPeerSelection();peerChecks.Add(peer.Id,check);
            if(!peer.Station.Contains(term,StringComparison.OrdinalIgnoreCase))continue;
            var note=Label(InviteStatus(state),11);note.Foreground=Brush.Parse(state is "pending"?"#E5BA87":state is "declined" or "expired"?"#B1AEC4":"#79DBB8");
            var card=new Border{Width=175,MinHeight=70,CornerRadius=new CornerRadius(10),Padding=new Thickness(10),Margin=new Thickness(0,0,8,8),Child=new StackPanel{Spacing=5,Children={check,note}}};
            peerCards[peer.Id]=card;peerList.Children.Add(card);
        }
        if(peerList.Children.Count==0)peerList.Children.Add(Label(peerRows.Length==0?"Нет доступных компьютеров":"Ничего не найдено"));
        RefreshPeerSelection();
    }
    internal void SelectGta(){
        ResetFilters();filter.SelectedIndex=Array.IndexOf(Games,"gta6")+1;
        game.SelectedItem="gta6";
        Navigate(Rooms);
    }
    internal void SelectInvitation(string id,bool launchOnAccept=false){pendingInvitation=id;pendingAutoJoin=launchOnAccept;if(!busy)_=RefreshLive();}
    async Task RequestFriend(){
        var nick=(friendNick.Text??"").Trim();if(nick.Length<2){friendStatus.Text="Введите ник друга.";return;}
        using var result=await send(HttpMethod.Post,"guest-friends/request",new GuestFriendRequest(nick));
        if(!result.IsSuccessStatusCode){friendStatus.Text=(int)result.StatusCode switch{409=>"Заявка уже существует.",429=>"Достигнут лимит заявок.",_=>"Ник не найден или недоступен."};return;}
        friendNick.Text="";friendStatus.Text="Заявка отправлена.";await RefreshFriends();
    }
    async Task FriendAction(GuestFriendView row,string action){
        using var result=await send(HttpMethod.Post,"guest-friends/decision",new GuestFriendDecision(row.ProfileId,action));
        if(!result.IsSuccessStatusCode){friendStatus.Text="Заявка изменилась. Обновите список.";await RefreshFriends();return;}
        friendStatus.Text=action=="accept"?"Друг добавлен.":"Список обновлён.";await RefreshFriends();
    }
    async Task InviteFriend(GuestFriendView row,bool share=false){
        if(!lobbyFresh||!row.Online||row.State!="friend")return;
        var secret=share?viceLink.Password:null;
        if(share&&secret==null){status.Text="Комната Vice Link уже закрыта.";return;}
        using var result=await send(HttpMethod.Post,"game-rooms/invite-friend",new GuestFriendInvite(row.ProfileId,true,secret));
        if(!allowed())return;
        status.Text=friendStatus.Text=result.IsSuccessStatusCode
            ?share?"Приглашение для "+row.Nick+" отправлено. Пароль откроется после принятия.":
             "Приглашение отправлено или уже ожидает ответа."
            :"Проверьте, что комната открыта и друг в сети.";
        if(result.IsSuccessStatusCode)await Refresh();
        await RefreshFriends();
    }
    async Task RefreshFriends(){
        try{
            using var response=await send(HttpMethod.Get,"guest-friends",null);response.EnsureSuccessStatusCode();
            var rows=await response.Content.ReadFromJsonAsync<GuestFriendView[]>()??[];
            if(closed||!allowed())return;
            if(friendListLoaded&&friendRows.SequenceEqual(rows))return;
            friendListLoaded=true;
            friendRows=rows;friendCards.Children.Clear();onlineFriends.Children.Clear();
            foreach(var friend in rows.Where(row=>row.State=="friend"&&row.Online)){
                onlineFriends.Children.Add(Button("Пригласить с паролем · "+friend.Nick,()=>InviteFriend(friend,true)));
            }
            if(onlineFriends.Children.Count==0)onlineFriends.Children.Add(Hint("Сейчас в клубе нет друзей в сети."));
            if(rows.Length==0)friendCards.Children.Add(Empty("Друзья","Здесь будут ваши друзья","Добавьте друга по нику или найдите компанию в комнатах клуба.",FindRooms()));
            foreach(var row in rows){
                var buttons=new WrapPanel();
                if(row.State=="incoming"){buttons.Children.Add(Button("Принять",()=>FriendAction(row,"accept")));buttons.Children.Add(Button("Отклонить",()=>FriendAction(row,"decline")));}
                else if(row.State=="outgoing")buttons.Children.Add(Button("Отменить заявку",()=>FriendAction(row,"remove")));
                else{if(row.Online){
                    bool share=viceLink.Password!=null;
                    buttons.Children.Add(Button(share?"Пригласить в GTA 6 с паролем":"Пригласить в комнату",()=>InviteFriend(row,share)));
                }buttons.Children.Add(Button("Удалить из друзей",()=>FriendAction(row,"remove")));}
                var detail=row.State=="incoming"?"Входящая заявка":row.State=="outgoing"?"Ожидает принятия":row.Online?"В сети · "+row.Station:"Не в сети клуба";
                friendCards.Children.Add(Card(NeonUi.AdaptiveGrid(205,Stack(4,Heading(row.Nick,16),Hint(detail)),buttons)));
            }
        }catch{if(closed)return;friendListLoaded=false;friendRows=[];onlineFriends.Children.Clear();friendCards.Children.Clear();friendCards.Children.Add(Label("Список друзей недоступен. Повторяем подключение."));}
    }
    void MarkLobbyStale(){
        lobbyFresh=false;gtaLanAllowed=false;ClearChat();ClearJoin();
        HideHostConnection();
        connection.Text="●  Нет связи";connection.Foreground=Brush.Parse("#E5BA87");
        counts.Text=homeRoom.Text=homeCommunity.Text="Нет связи";
        status.Text=Disconnected;
        homeRows=[];homeList.Children.Clear();
    }
    async Task RefreshLive(){
        if(busy||closed||!IsVisible)return;
        UpdateIdentity();
        if(!allowed()){MarkLobbyStale();RefreshPeerSelection();return;}
        busy=true;
        try{await Refresh();if(!closed&&(current==Friends||current==Hosting&&viceLink.Active))await RefreshFriends();}
        catch{if(!closed)MarkLobbyStale();}
        finally{busy=false;RefreshPeerSelection();}
        if(!closed&&IsVisible&&allowed()&&lobbyFresh&&pendingInvitation is {} id){
            pendingInvitation=null;var launch=pendingAutoJoin;pendingAutoJoin=false;
            var index=Array.FindIndex(inviteRows,x=>x.Id==id);
            if(index<0){status.Text="Приглашение уже недоступно.";return;}
            Navigate(Rooms);invitations.SelectedIndex=index;busy=true;
            try{await Decide(true,launch);}catch{status.Text="Приглашение недоступно. Проверьте связь.";}finally{busy=false;RefreshPeerSelection();}
        }
    }
    async Task Refresh(){
        if(closed)return;
        using var r=await send(HttpMethod.Get,"game-rooms/lobby",null);r.EnsureSuccessStatusCode();
        var lobby=await r.Content.ReadFromJsonAsync<GuestLanLobby>()??throw new InvalidDataException("Empty lobby");
        if(closed||!allowed())return;
        var inviteId=invitations.SelectedIndex>=0&&invitations.SelectedIndex<inviteRows.Length?inviteRows[invitations.SelectedIndex].Id:null;
        lobbyFresh=true;gtaLanAllowed=lobby.ViceLinkEnabled==true;UpdateChatRooms(lobby.ChatRooms??[]);
        selfId=lobby.SelfId;
        if(lobby.Preparation is {} plan&&plan.Game!="gta6"&&plan.Id!=seenPreparation&&plan.Expires>DateTimeOffset.UtcNow){
            preparation=plan;seenPreparation=plan.Id;game.SelectedItem=plan.Game;ApplyPreset(plan.Preset);
            name.Text=plan.Name;duration.SelectedItem=plan.DurationMinutes.ToString();
            locked.IsChecked=false;password.Text="";hostGuide.Text=GuestGamePresets.Guide(plan.Game,plan.Preset);Navigate(Create);
            status.Text="Администратор подготовил комнату. Запустите игру, примените настройки и опубликуйте её. Выбранные ПК получат приглашения автоматически.";
        }else if(preparation!=null&&lobby.Preparation?.Id!=preparation.Id){
            preparation=null;confirmHost.IsChecked=false;status.Text="Задание администратора завершено или отменено.";
        }
        if(!inviteRows.SequenceEqual(lobby.Invitations)){
            inviteRows=lobby.Invitations;
            invitationPanel.IsVisible=inviteRows.Length>0;
            invitations.ItemsSource=inviteRows.Select(x=>RoomRow(x.RoomName??GuestLanGames.Label(x.Game),x.Game,
                x.HostName+(x.ViceLinkFriend?" · Пароль откроется после принятия":x.Team==null?"":" · "+GuestLanTeams.Label(x.Game,x.Team)),x.Expires,x.Locked&&!lobby.Rooms.Any(r=>r.HostId==x.HostId&&GuestLanGames.OpenGtaRoom(r)))).ToArray();
            invitations.SelectedIndex=inviteRows.Length==1?0:Array.FindIndex(inviteRows,x=>x.Id==inviteId);
        }
        allRooms=lobby.Rooms;FilterRooms();
        if(joinedHost!=null&&(!HasJoinedRoom()||joinedGame=="gta6"&&!gtaLanAllowed)){
            if(joinedGame=="gta6")status.Text=GtaRoomUnavailable(false);
            ClearJoin();ShowMembers();
        }
        var nextOutgoing=lobby.Outgoing??[];
        var changed=!outgoing.SequenceEqual(nextOutgoing);
        outgoing=nextOutgoing;
        if(changed||outgoingPanel.Children.Count==0)RenderOutgoing();
        if(changed||!peerRows.SequenceEqual(lobby.Peers)||peerList.Children.Count==0){peerRows=lobby.Peers;RenderPeers();}
        var own=allRooms.FirstOrDefault(x=>x.HostId==selfId);
        viceLink.Update(own);
        bool hostingGta=own?.Game=="gta6"&&gtaLanAllowed&&viceLink.ReadyToPlay;
        if(hostingGta){
            if(!hostConnection.IsVisible)friendListLoaded=false;
            friendInvites.IsVisible=hostConnection.IsVisible=true;
            hostCode.Text=viceLink.Password;
        }else if(hostConnection.IsVisible){
            HideHostConnection();
            status.Text=GtaRoomUnavailable(true);
        }
        hostingEmpty.IsVisible=own==null;hostingPanel.IsVisible=own!=null;
        ownRoom.Text=own==null?"":own.Name+" · "+GuestLanGames.Label(own.Game)+" · "+(GuestLanGames.OpenAdmission(own)?"Открыта для клуба":"Вход по паролю")+" · до "+own.Expires.ToLocalTime().ToString("HH:mm")+"\n"+Details(own);
        UpdateHome(own);
        RefreshGtaState();
        if(status.Text==Disconnected)status.Text="";
        connection.Text="●  В сети";connection.Foreground=Brush.Parse("#79DBB8");
        // Refresh completes under the busy gate; enable only after release.
        if(current==Chat&&IsVisible)await ReadChat();
        Dispatcher.UIThread.Post(RefreshPeerSelection);
    }
    async Task FindMinecraftWorld(){
        ClearJoin();
        using var response=await send(HttpMethod.Post,"game-rooms/minecraft-host",new{});
        if(closed||!allowed())return;
        if((int)response.StatusCode==409){status.Text="Сейчас нет свободного выделенного мира Minecraft.";return;}
        response.EnsureSuccessStatusCode();
        var world=await response.Content.ReadFromJsonAsync<MinecraftWorld>();
        if(closed||!allowed()||world==null||GuestLanGames.ConnectText("minecraft",world.Address,25565)==null||GuestLanGames.PlayerSteps("minecraft") is not {} instruction)return;
        copyValue=GuestLanGames.ConnectText("minecraft",world.Address,25565);
        joinTitle.Text="Minecraft Java";
        SetCopyLabel("minecraft");
        joinProgress.Text=$"Мир найден · игроки {world.Players}/{world.Capacity}";
        guide.Text=MinecraftSteps(world.Version,instruction);
        ShowRoomResults();
        viewport.ScrollToHome();
        status.Text="";
    }
    void ClearJoin(){
        receivedJoin=null;joinedGame=null;attendanceReceipt=null;copyValue=gtaHost=joinedHost=joinedRoomInstance=null;joinedSecretExpires=null;joinedOpen=false;
        copiedJoin=reportedAttendance=false;
        boundRoom=null;joinTitle.Text=joinProgress.Text=guide.Text=friendCode.Text="";
        ShowRoomResults();
        guidePanel.IsVisible=launchButton.IsVisible=friendAccess.IsVisible=playGuest.IsVisible=false;
        ClearLaunchHint(guestLaunchHint);
    }

    string? joinedHost,joinedRoomInstance;
    DateTimeOffset? joinedSecretExpires;
    bool joinedOpen;
    bool HasJoinedRoom()=>joinedHost!=null&&allRooms.Any(r=>SameRoom(boundRoom,r)&&r.HostId==joinedHost&&r.Game==joinedGame&&r.Expires>DateTimeOffset.UtcNow&&
        (joinedRoomInstance==null||r.RoomInstance==joinedRoomInstance&&r.Locked&&(!joinedOpen||GuestLanGames.OpenGtaRoom(r))&&
         (joinedSecretExpires==null||joinedSecretExpires>DateTimeOffset.UtcNow)));
    bool CanCopyJoin()=>lobbyFresh&&allowed()&&copyValue!=null&&(joinedHost==null||HasJoinedRoom());
    async Task<bool> FreshCopyJoin(){
        if(joinedHost!=null){try{await Refresh();}catch{MarkLobbyStale();return false;}}
        return CanCopyJoin();
    }
    bool HasGtaRoom()=>gtaHost!=null&&allRooms.Any(r=>r.HostId==gtaHost&&r.Game=="gta6"&&r.Locked&&r.Expires>DateTimeOffset.UtcNow);
    async Task ShowJoin(HttpResponseMessage r,string? hostId,bool friend=false,string? expectedOpenInstance=null){
        var join=await r.Content.ReadFromJsonAsync<GuestLanJoin>();
        if(!allowed()){ClearJoin();return;}
        ClearJoin();
        if(join==null||GuestLanGames.ConnectText(join.Game,join.Address,join.Port)==null||GuestLanGames.PlayerSteps(join.Game) is not {} instruction||
           (friend?(join.Game!="gta6"||!GuestLanGames.ValidGtaPassword(join.ViceLinkPassword)||!Guid.TryParseExact(join.Receipt,"N",out _)):join.ViceLinkPassword!=null)||
           (expectedOpenInstance!=null?(friend||join.Game!="gta6"||join.RoomInstance!=expectedOpenInstance||!Guid.TryParseExact(join.Receipt,"N",out _)||!GuestLanGames.ValidGtaPassword(join.OpenTransportPassword)):join.OpenTransportPassword!=null)){
            status.Text="Не удалось подтвердить адрес или доступ к комнате.";return;
        }
        var expected=allRooms.FirstOrDefault(x=>x.HostId==hostId&&x.Game==join.Game);
        if(expected==null||expected.Expires<=DateTimeOffset.UtcNow){status.Text="Комната больше не доступна.";return;}
        bool hasSecret=friend||expectedOpenInstance!=null;
        bool modernInstance=join.Game=="gta6"&&Guid.TryParseExact(join.RoomInstance,"N",out var instance)&&instance!=Guid.Empty;
        if(!modernInstance&&(hasSecret||join.Game=="gta6"&&join.RoomInstance!=null)){
            // Old servers cannot prove which room issued a friend password. Do not retain or copy it.
            status.Text="Не удалось подтвердить экземпляр комнаты. Получите пароль у хоста и войдите через список или обновите сервер.";
            return;
        }
        try{await Refresh();}catch{MarkLobbyStale();return;}
        if(!allowed()||!lobbyFresh||!allRooms.Any(x=>SameRoom(expected,x))){
            ClearJoin();status.Text="Комната изменилась. Выберите её заново.";return;
        }
        if(modernInstance){
            // All modern GTA admissions, including friend/password rooms, must match a fresh exact room.
            if(!allowed()||!lobbyFresh||!allRooms.Any(x=>x.HostId==hostId&&x.Game=="gta6"&&x.Locked&&x.RoomInstance==join.RoomInstance&&
                (expectedOpenInstance==null||GuestLanGames.OpenGtaRoom(x))&&x.Expires>DateTimeOffset.UtcNow)){
                ClearJoin();status.Text="Комната изменилась или недоступна. Получите доступ снова.";return;
            }
            joinedRoomInstance=join.RoomInstance;joinedOpen=expectedOpenInstance!=null;
            joinedSecretExpires=hasSecret?DateTimeOffset.UtcNow.AddMinutes(5):null;
        }
        if(join.Game=="gta6"){
            gtaHost=hostId;
            if(!HasGtaRoom()){ClearJoin();status.Text="Комната уже недоступна.";return;}
            playGuest.IsVisible=true;
            friendAccess.IsVisible=friend||expectedOpenInstance!=null;
            connectionPasswordLabel.Text=friend?"Друг открыл доступ. Vice Link может сохранить введённый пароль.":"Открытая комната клуба. Vice Link может сохранить введённый пароль.";
            if(friend||expectedOpenInstance!=null)friendCode.Text=friend?join.ViceLinkPassword:join.OpenTransportPassword;
        }
        boundRoom=expected;
        if(rooms.SelectedIndex>=0&&(rooms.SelectedIndex>=roomRows.Length||roomRows[rooms.SelectedIndex].HostId!=hostId))rooms.SelectedIndex=-1;
        joinTitle.Text=expected.Name;
        SetCopyLabel(join.Game);
        joinProgress.Text=GuestLanGames.Label(join.Game)+" · "+expected.HostName+" · Адрес получен";
        attendanceReceipt=join.Receipt;joinedGame=join.Game;joinedHost=hostId;receivedJoin=join with{ViceLinkPassword=null,OpenTransportPassword=null};
        joinUntil=DateTimeOffset.UtcNow.AddSeconds(30);
        guide.Text=join.Game switch{
            "cs2"=>"Steam не подключил? Вставьте команду в консоль CS2 (Ctrl+V).",
            "gta6"=>"Войдите вручную с паролем в Vice Link.",
            "minecraft"=>MinecraftSteps(expected.Preset?.Minecraft?.Version,instruction),
            _=>instruction};
        ShowMembers();
        ShowRoomResults();
        copyValue=GuestLanGames.ConnectText(join.Game,join.Address,join.Port)!;
        Dispatcher.UIThread.Post(()=>{if(!closed&&current==Rooms&&joinedHost==hostId)viewport.ScrollToHome();});
        status.Text="";
    }
    async Task Decide(bool accept,bool launch=false){
        if(invitations.SelectedIndex<0||invitations.SelectedIndex>=inviteRows.Length){status.Text="Выберите приглашение.";return;}

        var invitation=inviteRows[invitations.SelectedIndex];var id=invitation.Id;
        var friend=invitation.Game=="gta6"&&invitation.ViceLinkFriend;
        if(accept){
            var original=allRooms.FirstOrDefault(room=>room.HostId==invitation.HostId&&room.Game==invitation.Game);
            await Refresh();
            if(!allowed()||!lobbyFresh||invitation.Expires<=DateTimeOffset.UtcNow||!inviteRows.Contains(invitation)||
               !allRooms.Any(room=>SameRoom(original,room))){
                status.Text="Приглашение или комната изменились. Попросите новое приглашение.";return;
            }
        }
        if(accept&&invitation.Locked&&!friend){
            ResetFilters();
            rooms.SelectedIndex=Array.FindIndex(roomRows,x=>x.HostId==invitation.HostId);
            if(rooms.SelectedIndex<0){status.Text="Комната больше не доступна.";return;}
            if(GuestLanGames.OpenGtaRoom(roomRows[rooms.SelectedIndex])){
                if(launch)await Join();else status.Text="Выберите «Играть», чтобы получить пароль Vice Link и запустить GTA 6.";
                return;
            }
            joinPassword.Focus();status.Text=invitation.Game=="gta6"?"Получите пароль у хоста. Он понадобится здесь и в Vice Link.":
                "Введите пароль комнаты и нажмите «Играть».";return;
        }
        using var r=await send(HttpMethod.Post,"game-rooms/invitations/"+id,new GuestLanDecision(accept,true));
        if((int)r.StatusCode==409){status.Text="Закрытая комната: выберите её в каталоге и введите пароль.";return;}r.EnsureSuccessStatusCode();if(accept){await ShowJoin(r,invitation.HostId,friend);if(launch&&receivedJoin!=null)await LaunchJoin();try{await Refresh();}catch{MarkLobbyStale();}}else{await Refresh();status.Text="Приглашение отклонено.";}
    }
    async Task Extend(){if(!allRooms.Any(r=>r.HostId==selfId)){status.Text="Сначала опубликуйте свою комнату.";return;}using var r=await send(HttpMethod.Post,"game-rooms/extend",new GuestLanExtend(int.Parse(Selected(extendDuration)),true));r.EnsureSuccessStatusCode();await Refresh();status.Text="Срок публикации обновлён. Приглашения сохранены." ;}
    async Task CloseRoom(){
        var gta=viceLink.Active;
        if(gta){viceLink.Stop();HideHostConnection();}
        using var r=await send(HttpMethod.Post,"game-rooms/close",new GuestLanDecision(false,true));
        r.EnsureSuccessStatusCode();
        await Refresh();
        status.Text=gta?"Комната закрыта. Сервер Vice Link остановлен.":"Комната закрыта в каталоге. Завершите игру самостоятельно.";
    }
    async Task Invite(){
        if(!allRooms.Any(x=>x.HostId==selfId)){status.Text="Сначала опубликуйте свою комнату.";return;}
        var ids=peerChecks.Where(x=>x.Value.IsChecked==true&&x.Value.IsEnabled).Select(x=>x.Key).ToArray();
        if(ids.Length is <1 or >20){status.Text="Выберите от 1 до 20 компьютеров.";return;}
        using var r=await send(HttpMethod.Post,"game-rooms/invite-peers",new GuestLanPeerInvite(ids,true));
        r.EnsureSuccessStatusCode();foreach(var check in peerChecks.Values)check.IsChecked=false;await Refresh();status.Text="Приглашения отправлены на 2 минуты.";
    }
}
