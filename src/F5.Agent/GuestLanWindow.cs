using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using F5.Shared;

namespace F5.AgentInternal;

// Independent guest surface: only station-scoped LAN endpoints, no PIN grant or admin controls.
internal sealed class GuestLanWindow : Window {
    readonly Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send;
    readonly Func<bool> allowed;
    readonly ComboBox game=Choice(["cs2","minecraft","dota2"]),duration=Choice(["15","30","60","120"]),dotaMode=Choice(GuestGamePresets.DotaModes()),dotaDifficulty=Choice(GuestGamePresets.DotaDifficulties()),csMode=Choice(GuestGamePresets.CsModes()),armor=Choice(["0","1","2"]),mcMode=Choice(GuestGamePresets.McModes()),worldType=Choice(GuestGamePresets.WorldTypes()),difficulty=Choice(GuestGamePresets.Difficulties());
    readonly TextBox name=new(){Text="Моя комната",MaxLength=48},port=new(){Text="27015",MaxLength=5},password=new(){PasswordChar='●',MaxLength=64,Watermark="4–64 символа"},maps=new(){Text="de_mirage, de_dust2",MaxLength=160},rounds=new(){Text="24",MaxLength=2},money=new(){Text="800",MaxLength=5},bots=new(){Text="0",MaxLength=2},world=new(){Text="Мой мир",MaxLength=48},joinPassword=new(){PasswordChar='●',MaxLength=64,Watermark="Пароль закрытой комнаты"};
    readonly CheckBox locked=new(){Content="Закрытая комната каталога F5"},restart=new(){Content="Перезапуск после настройки",IsChecked=true},rotate=new(){Content="Чередовать карты вручную",IsChecked=true},cheats=new(){Content="Разрешить команды (Minecraft)",IsChecked=false},confirmHost=new(){Content="Сервер / мир уже открыт в игре; параметры применены"},confirmJoin=new(){Content="Хочу присоединиться к выбранной комнате"};
    readonly ListBox rooms=new(){MinHeight=140,MaxHeight=280},invitations=new(){MinHeight=80,MaxHeight=160};
    readonly TextBox guide=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=120,MaxHeight=260},
        hostGuide=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=100,MaxHeight=230,Watermark="Здесь появятся настройки для выбранной игры"};
    readonly ComboBox extendDuration=Choice(["15","30","60","120"]);
    readonly StackPanel quickPresets=new(){Spacing=7};
    readonly Dictionary<string,Button> gameCards=new(StringComparer.Ordinal);
    readonly Dictionary<string,CheckBox> mapChecks=new(StringComparer.Ordinal);
    bool syncingMaps;
    readonly TextBlock memberInfo=new(){TextWrapping=TextWrapping.Wrap},status=new(){TextWrapping=TextWrapping.Wrap,Foreground=Brush.Parse("#D9CCFF")};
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
    readonly TextBlock connection=Label("Подключаемся к клубу…"),counts=Label("Комнаты · —"),ownRoom=Label("Нет опубликованной комнаты"),selectedCount=Label("Выбрано: 0");
    readonly DispatcherTimer refreshTimer=new(){Interval=TimeSpan.FromSeconds(4)};
    readonly TextBox peerSearch=new(){Watermark="Найти по нику или ПК",MaxLength=80};
    readonly TextBox friendNick=new(){Watermark="Точный ник друга",MaxLength=24};
    readonly StackPanel friendCards=new(){Spacing=8};
    readonly TextBlock friendStatus=Label("Заявки и друзья привязаны к вашему профилю.");
    GuestFriendView[] friendRows=[];
    string? selfId;bool closed;string? pendingInvitation;bool pendingAutoJoin;GuestLanHostPlan? preparation;string? seenPreparation;
    TabControl tabs=null!;
    Button inviteButton=null!,chatSendButton=null!;
    readonly ComboBox chatPicker=new(){HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly StackPanel chatFeed=new(){Spacing=8};
    readonly ScrollViewer chatScroll=new(){MinHeight=180,MaxHeight=360};
    readonly TextBox chatInput=new(){Watermark="Напишите друзьям…",MaxLength=300};
    readonly TextBlock chatHint=Label("Создайте комнату или присоединитесь к ней.");
    GuestLanChatRoom[] chatRooms=[];GuestLanChatMessage[] chatMessages=[];
    string? displayedChat;bool switchingChat,lobbyFresh;
    readonly ComboBox filter=Choice(["Все игры","cs2","minecraft","dota2"]);
    readonly TextBox search=new(){Watermark="Поиск по названию или ПК",MaxLength=80};
    readonly TextBox presetText=new(){Watermark="Вставьте JSON пресета",MaxLength=GuestPresetExchange.Limit,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=80,MaxHeight=160};
    readonly CheckBox publicOnly=new(){Content="Только открытые комнаты"};
    bool busy;string? attendanceReceipt;GuestLanJoin? receivedJoin;DateTimeOffset joinUntil;string? copyValue;
    static ComboBox Choice(string[] options)=>new(){ItemsSource=options,SelectedIndex=0,HorizontalAlignment=HorizontalAlignment.Stretch};
    static string Selected(ComboBox c)=>c.SelectedItem as string??"";
    static TextBlock Label(string s,int size=13)=>new(){Text=s,FontSize=size,Foreground=Brush.Parse("#F4F1FF"),TextWrapping=TextWrapping.Wrap};
    static Border Card(Control c)=>NeonUi.Panel(c);
    static void Field(StackPanel panel,string title,Control control){panel.Children.Add(Label(title));panel.Children.Add(control);}
    Button Button(string title,Func<Task> run){
        var primary=title is "Опубликовать комнату" or "Подключиться" or "Пригласить друзей";
        var b=Ui.ActionButton(title,primary,wrap:true);
        b.Click+=async(_,_)=>{if(busy)return;busy=true;b.IsEnabled=false;try{if(!allowed()){status.Text="Гостевой режим отключён или нет свежей связи.";return;}await run();}catch{status.Text="Операция не подтверждена. Проверьте связь и параметры.";}finally{busy=false;b.IsEnabled=true;RefreshPeerSelection();}};
        return b;
    }
    readonly TextBlock guestIdentity=Label("Гость"),homeRoom=Label("Ожидание данных"),homeCommunity=Label("Ожидание данных");
    readonly Func<string>? accountLabel;
    public GuestLanWindow(Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send,Func<bool> allowed,string? invitation=null,bool launchOnAccept=false,Action? openAccount=null,Func<string>? accountLabel=null,Func<Window,Task>? openHub=null){
        this.accountLabel=accountLabel;
        pendingInvitation=invitation;pendingAutoJoin=launchOnAccept;
        this.send=send;this.allowed=allowed;Title="F5 · Игровой лаунчер";Width=1200;Height=760;MinWidth=480;MinHeight=360;WindowStartupLocation=WindowStartupLocation.CenterScreen;Background=NeonUi.Canvas;
        var root=new StackPanel{Spacing=10,Margin=new Thickness(16)};
        var title=new StackPanel{Spacing=3,Children={NeonUi.Text("F5 DeviceOps",12,NeonUi.Violet),Label("Игровой лаунчер",24),connection}};
        var accountPanel=new StackPanel{Spacing=3,Children={guestIdentity}};
        if(openAccount!=null)accountPanel.Children.Add(Button("Мой профиль",()=>{openAccount();return Task.CompletedTask;}));
        guestIdentity.Text=accountLabel?.Invoke()??"Гость";
        root.Children.Add(NeonUi.Panel(NeonUi.AdaptiveGrid(200,title,accountPanel),NeonUi.Gradient("#32264D","#192D41"),12));
        tabs=new TabControl{TabStripPlacement=Dock.Left};
        var left=new StackPanel{Spacing=8};left.Children.Add(Label("Комнаты клуба",20));left.Children.Add(search);left.Children.Add(filter);left.Children.Add(publicOnly);search.TextChanged+=(_,_)=>FilterRooms();filter.SelectionChanged+=(_,_)=>FilterRooms();publicOnly.IsCheckedChanged+=(_,_)=>FilterRooms();left.Children.Add(rooms);left.Children.Add(memberInfo);rooms.SelectionChanged+=(_,_)=>ShowMembers();left.Children.Add(joinPassword);
        var joinActions=new WrapPanel();joinActions.Children.Add(Button("Подключиться",Join));joinActions.Children.Add(Button("Найти мир Minecraft Java",FindMinecraftWorld));left.Children.Add(joinActions);
        left.Children.Add(Label("Приглашения",18));left.Children.Add(invitations);var invActions=new WrapPanel();invActions.Children.Add(Button("Принять",()=>Decide(true)));invActions.Children.Add(Button("Отклонить",()=>Decide(false)));left.Children.Add(invActions);
        left.Children.Add(Label("Адрес и инструкции",18));left.Children.Add(guide);left.Children.Add(Button("Копировать",async()=>{if(Clipboard!=null)await Clipboard.SetTextAsync(copyValue??guide.Text??"");}));launchButton=Button("Запустить CS2 и подключиться",LaunchJoin);launchButton.IsVisible=false;left.Children.Add(launchButton);var attendanceButtons=new WrapPanel();attendanceButtons.Children.Add(Button("Я вошёл в матч",()=>ReportAttendance(true)));attendanceButtons.Children.Add(Button("Я вышел из комнаты",()=>ReportAttendance(false)));left.Children.Add(attendanceButtons);left.Children.Add(Label("Состояние участников — подтверждение гостей, не данные самой игры."));
        var right=new StackPanel{Spacing=11};right.Children.Add(Label("Выберите игру",20));
        var gameGrid=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*,*"),ColumnSpacing=8};
        var gameIndex=0;
        foreach(var key in new[]{"cs2","minecraft","dota2"}){
            var id=key;
            var hint=id=="cs2"?"Локальный матч":id=="minecraft"?"Совместный мир":"Лобби";
            var b=Button(GuestLanGames.Label(id),()=>{game.SelectedItem=id;return Task.CompletedTask;});
            b.Content=new StackPanel{Spacing=6,Children={Label(id=="cs2"?"CS2":id=="minecraft"?"MC":"DOTA",23),Label(GuestLanGames.Label(id),14),Label(hint,11)}};
            b.HorizontalAlignment=HorizontalAlignment.Stretch;b.HorizontalContentAlignment=HorizontalAlignment.Left;
            gameCards[id]=b;Grid.SetColumn(b,gameIndex++);gameGrid.Children.Add(b);
        }
        right.Children.Add(gameGrid);right.Children.Add(Label("Готовые настройки",20));right.Children.Add(quickPresets);
        Field(right,"Название комнаты",name);Field(right,"Порт сервера",port);Field(right,"Срок публикации, мин",duration);duration.SelectedIndex=2;
        right.Children.Add(locked);right.Children.Add(password);password.IsVisible=false;locked.IsCheckedChanged+=(_,_)=>{password.IsVisible=locked.IsChecked==true;if(!password.IsVisible)password.Text="";};
        Field(cs,"Режим CS2",csMode);cs.Children.Add(Label("Выберите карты"));
        var mapGrid=new WrapPanel();
        foreach(var map in GuestGamePresets.Maps()){
            var check=new CheckBox{Content=map.Replace("de_",""),Margin=new Thickness(0,0,12,6)};
            mapChecks[map]=check;mapGrid.Children.Add(check);
            check.IsCheckedChanged+=(_,_)=>{if(syncingMaps)return;maps.Text=string.Join(", ",mapChecks.Where(x=>x.Value.IsChecked==true).Select(x=>x.Key));confirmHost.IsChecked=false;};
        }
        cs.Children.Add(mapGrid);maps.TextChanged+=(_,_)=>SyncMapChoices();SyncMapChoices();Field(cs,"Максимум раундов",rounds);Field(cs,"Стартовые деньги",money);Field(cs,"Броня: 0 — нет, 1 — жилет, 2 — жилет и шлем",armor);Field(cs,"Число ботов (0 — убрать всех)",bots);cs.Children.Add(restart);cs.Children.Add(rotate);
        Field(mc,"Название мира",world);Field(mc,"Режим игры",mcMode);Field(mc,"Тип генерации мира",worldType);Field(mc,"Сложность",difficulty);mc.Children.Add(cheats);difficulty.SelectedIndex=2;
        Field(dota,"Название лобби Dota 2",dotaLobby);Field(dota,"Режим",dotaMode);dota.Children.Add(dotaBots);Field(dota,"Сложность ботов",dotaDifficulty);dotaDifficulty.SelectedIndex=2;dota.Children.Add(Label("В игре выберите Local Host, если доступно. Вход в Steam обязателен. Прямое подключение необходимо проверить."));
        var advanced=new StackPanel{Spacing=10,Children={cs,mc,dota}};
        right.Children.Add(new Expander{Header="Дополнительные настройки",Content=advanced});
        mc.IsVisible=false;dota.IsVisible=false;game.SelectionChanged+=(_,_)=>{cs.IsVisible=Selected(game)=="cs2";mc.IsVisible=Selected(game)=="minecraft";dota.IsVisible=Selected(game)=="dota2";port.Text=mc.IsVisible?"":"27015";confirmHost.IsChecked=false;hostGuide.Text="";RenderGamePresets();};
        RenderGamePresets();
        right.Children.Add(Label("Запуск и публикация",20));right.Children.Add(Button("Подготовить настройки",()=>{var preset=Preset();hostGuide.Text=GuestGamePresets.Guide(Selected(game),preset);status.Text="Примените настройки в игре, затем подтвердите и опубликуйте комнату.";return Task.CompletedTask;}));right.Children.Add(Button("Запустить хост CS2 через Steam",LaunchHost));right.Children.Add(Button("Копировать настройки после загрузки карты",async()=>{if(Selected(game)!="cs2"){status.Text="Только CS2.";return;}var settings=string.Join("; ",GuestGamePresets.Cs2Settings(Preset().Cs2!));hostGuide.Text=settings;if(Clipboard!=null)await Clipboard.SetTextAsync(settings);status.Text="Вставьте в консоль локального хоста после загрузки карты.";}));right.Children.Add(hostGuide);right.Children.Add(confirmHost);var portable=new StackPanel{Spacing=6};portable.Children.Add(Label("Переносимые настройки · без IP и пароля"));portable.Children.Add(presetText);var exchange=new WrapPanel();exchange.Children.Add(Button("Экспорт пресета",ExportPreset));exchange.Children.Add(Button("Импорт пресета",ImportPreset));portable.Children.Add(exchange);right.Children.Add(new Expander{Header="Поделиться конфигурацией",Content=portable});
        var hostActions=new WrapPanel();hostActions.Children.Add(Button("Опубликовать комнату",Open));right.Children.Add(hostActions);
        right.Children.Add(Label("Пароль защищает выдачу адреса в F5. Для защиты самой игры включите её собственный пароль / список разрешённых игроков."));
        inviteButton=Button("Пригласить друзей",Invite);inviteButton.IsEnabled=false;
        peerSearch.TextChanged+=(_,_)=>RenderPeers();
        extendDuration.SelectedIndex=2;
        var friends=new StackPanel{Spacing=12,Children={Label("Моя комната",20),ownRoom,Label("Участники и приглашения",18),outgoingPanel,Label("Продлить на (мин)"),extendDuration,Button("Сервер работает · продлить",Extend),Button("Закрыть мою комнату",CloseRoom),Label("Кого пригласить?",20),Label("Отметьте гостей по нику или ПК. Можно выбрать до 20."),peerSearch,new ScrollViewer{Content=peerList,MaxHeight=280},selectedCount,inviteButton}};
        var home=new StackPanel{Spacing=12};
        var homeActions=new WrapPanel();
        homeActions.Children.Add(Button("Найти комнату",()=>{tabs.SelectedIndex=1;return Task.CompletedTask;}));
        homeActions.Children.Add(Button("Без пароля",()=>{search.Text="";filter.SelectedIndex=0;publicOnly.IsChecked=true;FilterRooms();tabs.SelectedIndex=1;return Task.CompletedTask;}));
        homeActions.Children.Add(Button("Мои друзья",()=>{tabs.SelectedIndex=5;return Task.CompletedTask;}));if(openHub!=null)homeActions.Children.Add(Button("Game Studio",()=>openHub(this)));
        home.Children.Add(NeonUi.Panel(new StackPanel{Spacing=7,Children={NeonUi.IconLabel("Комнаты",Label("Игровые комнаты",24)),counts,homeActions}},NeonUi.Gradient("#573084","#153D61"),18));
        var homeGames=new[]{"cs2","dota2","minecraft"}.Select(key=>NeonUi.GameTile(
            GuestLanGames.Label(key),key=="cs2"?"Локальный матч":key=="dota2"?"Лобби":"Совместный мир",key,
            Button("Настроить комнату",()=>{game.SelectedItem=key;tabs.SelectedIndex=2;return Task.CompletedTask;}))).ToArray();
        home.Children.Add(NeonUi.Section("Игры · LAN",NeonUi.AdaptiveGrid(180,homeGames),"Игры"));
        home.Children.Add(NeonUi.AdaptiveGrid(220,
            NeonUi.Section("Моя комната",new StackPanel{Spacing=8,Children={homeRoom,Button("Управление комнатой",()=>{tabs.SelectedIndex=3;return Task.CompletedTask;})}},"Комнаты"),
            NeonUi.Section("Клубное сообщество",new StackPanel{Spacing=8,Children={homeCommunity,Button("Мои приглашения",()=>{tabs.SelectedIndex=1;Dispatcher.UIThread.Post(()=>{invitations.Focus();invitations.BringIntoView();});return Task.CompletedTask;})}},"Друзья")));
        home.Children.Add(NeonUi.Text("Доступность игры проверяйте на этой станции. Каталог не подтверждает, что игра установлена.",12,NeonUi.Muted));
        tabs.Items.Add(new TabItem{Header="Главная",Content=home});
        tabs.Items.Add(new TabItem{Header="Комнаты",Content=Card(left)});
        tabs.Items.Add(new TabItem{Header="Создать",Content=Card(right)});
        tabs.Items.Add(new TabItem{Header="Моя комната",Content=Card(friends)});
        chatScroll.Content=chatFeed;chatSendButton=Button("Отправить",SendChat);chatSendButton.IsEnabled=false;
        chatPicker.SelectionChanged+=(_,_)=>{if(switchingChat)return;ClearChat();RefreshPeerSelection();if(!busy)_=RefreshLive();};
        chatInput.TextChanged+=(_,_)=>RefreshPeerSelection();
        var composer=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=8};
        composer.Children.Add(chatInput);Grid.SetColumn(chatSendButton,1);composer.Children.Add(chatSendButton);
        tabs.Items.Add(new TabItem{Header="Чат",Content=Card(new StackPanel{Spacing=12,Children={Label("Чат комнаты",22),chatHint,chatPicker,chatScroll,composer,Label("Сообщения доступны только участникам и исчезают при закрытии комнаты.",12)}})});
        tabs.Items.Add(new TabItem{Header="Друзья",Content=Card(new StackPanel{Spacing=12,Children={Label("Мои друзья",24),Label("Ник остаётся с гостем при переходе на другой компьютер."),friendNick,Button("Добавить в друзья",RequestFriend),friendStatus,new ScrollViewer{Content=friendCards,MaxHeight=410}}})});
        tabs.SelectionChanged+=(_,_)=>{if((tabs.SelectedIndex==4||tabs.SelectedIndex==5)&&!busy)_=RefreshLive();};
        root.Children.Add(tabs);root.Children.Add(status);tabs.SelectedIndex=0;
        Content=new ScrollViewer{Content=root,VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled};
        SizeChanged+=(_,_)=>{var compact=Bounds.Width<760;root.Margin=new Thickness(compact?10:16);tabs.TabStripPlacement=compact?Dock.Top:Dock.Left;gameGrid.ColumnDefinitions=new ColumnDefinitions(compact?"*":"*,*,*");gameGrid.RowDefinitions=new RowDefinitions(compact?"Auto,Auto,Auto":"Auto");gameGrid.RowSpacing=6;int i=0;foreach(var card in gameCards.Values){Grid.SetColumn(card,compact?0:i);Grid.SetRow(card,compact?i:0);i++;}};
        Closed+=(_,_)=>{closed=true;refreshTimer.Stop();password.Text="";joinPassword.Text="";presetText.Text="";guide.Text="";hostGuide.Text="";receivedJoin=null;copyValue=null;attendanceReceipt=null;chatInput.Text="";ClearChat();};
        refreshTimer.Tick+=async(_,_)=>await RefreshLive();
        Opened+=async(_,_)=>{Ui.FitWindow(this);refreshTimer.Start();await RefreshLive();};
    }
    static InvalidDataException FieldFailure(TextBox box,string reason){box.Focus();return new InvalidDataException(reason);}
    static int Number(TextBox box,string label,int min,int max){
        if(!int.TryParse(box.Text,out var n)||n<min||n>max)throw FieldFailure(box,label+": введите целое число от "+min+" до "+max+".");
        return n;
    }
    int RoomPort()=>Selected(game)=="minecraft"?Number(port,"Порт Minecraft",1024,65535):Number(port,"Порт CS2 / Dota 2",27015,27050);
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
        GuestGamePreset preset=type=="dota2"?new(Dota:new(RoomName(dotaLobby,"Название лобби"),Selected(dotaMode),dotaBots.IsChecked==true,Selected(dotaDifficulty))):type=="cs2"?new(new(Selected(csMode),RoomMaps(),Number(rounds,"Раунды",2,60),Number(money,"Стартовые деньги",0,16000),int.Parse(Selected(armor)),Number(bots,"Количество ботов",0,10),restart.IsChecked==true,rotate.IsChecked==true)):new(Minecraft:new(RoomName(world,"Название мира"),Selected(mcMode),Selected(worldType),Selected(difficulty),cheats.IsChecked==true));
        if(!GuestGamePresets.Valid(type,preset))throw new InvalidDataException("Проверьте параметры комнаты.");return preset;
    }
    Task ExportPreset(){presetText.Text=GuestPresetExchange.Export(Selected(game),Preset());status.Text="Пресет готов. Скопируйте текст и сохраните у себя; на ПК он не записывается.";return Task.CompletedTask;}
    void SyncMapChoices(){
        var values=(maps.Text??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        syncingMaps=true;try{foreach(var (key,check) in mapChecks)check.IsChecked=values.Contains(key,StringComparer.Ordinal);}finally{syncingMaps=false;}
    }
    void RenderGamePresets(){
        var current=Selected(game);
        foreach(var (id,card) in gameCards){card.Background=Brush.Parse(id==current?"#51436B":"#302A40");card.BorderBrush=Brush.Parse(id==current?"#BCAEFF":"#393348");card.BorderThickness=new Thickness(1);}
        quickPresets.Children.Clear();
        foreach(var preset in GuestGamePresets.Quick(current)){
            var option=preset;
            var b=Button(option.Title,()=>{ApplyPreset(option.Preset);hostGuide.Text=GuestGamePresets.Guide(option.Game,option.Preset);status.Text="Выбрано: "+option.Title;return Task.CompletedTask;});
            b.Content=new StackPanel{Spacing=4,Children={Label(option.Title,15),Label(option.Description,12)}};
            b.HorizontalAlignment=HorizontalAlignment.Stretch;b.HorizontalContentAlignment=HorizontalAlignment.Left;quickPresets.Children.Add(b);
        }
    }
    void ApplyPreset(GuestGamePreset p){if(p.Cs2 is {} c){csMode.SelectedItem=c.Mode;maps.Text=string.Join(", ",c.Maps);rounds.Text=c.Rounds.ToString();money.Text=c.Money.ToString();armor.SelectedItem=c.Armor.ToString();bots.Text=c.Bots.ToString();restart.IsChecked=c.Restart;rotate.IsChecked=c.Rotate;}if(p.Minecraft is {} m){world.Text=m.World;mcMode.SelectedItem=m.Mode;worldType.SelectedItem=m.WorldType;difficulty.SelectedItem=m.Difficulty;cheats.IsChecked=m.Cheats;}if(p.Dota is {} d){dotaLobby.Text=d.Lobby;dotaMode.SelectedItem=d.Mode;dotaBots.IsChecked=d.FillBots;dotaDifficulty.SelectedItem=d.BotDifficulty;}confirmHost.IsChecked=false;hostGuide.Text="";}
    Task ImportPreset(){var value=GuestPresetExchange.Import(presetText.Text);game.SelectedItem=value.Game;ApplyPreset(value.Preset);password.Text="";locked.IsChecked=false;hostGuide.Text=GuestGamePresets.Guide(value.Game,value.Preset);status.Text="Настройки загружены. Проверьте их перед созданием комнаты.";return Task.CompletedTask;}
    void FilterRooms(){var selected=rooms.SelectedIndex>=0&&rooms.SelectedIndex<roomRows.Length?roomRows[rooms.SelectedIndex].HostId:null;var term=(search.Text??"").Trim();var type=Selected(filter);roomRows=allRooms.Where(r=>r.Expires>DateTimeOffset.UtcNow&&(!publicOnly.IsChecked.GetValueOrDefault()||!r.Locked)&&(type=="Все игры"||r.Game==type)&&(term.Length==0||r.Name.Contains(term,StringComparison.OrdinalIgnoreCase)||r.HostName.Contains(term,StringComparison.OrdinalIgnoreCase))).ToArray();rooms.ItemsSource=roomRows.Select(x=>(x.Locked?"🔒 ":"")+x.Name+" · "+GuestLanGames.Label(x.Game)+" · "+x.HostName+" · адресов "+(x.Members?.Length??0)+" · до "+x.Expires.ToLocalTime().ToString("HH:mm")).ToArray();rooms.SelectedIndex=Array.FindIndex(roomRows,r=>r.HostId==selected);ShowMembers();}
    void ShowMembers(){if(rooms.SelectedIndex<0||rooms.SelectedIndex>=roomRows.Length){memberInfo.Text="Выберите комнату, чтобы увидеть участников.";joinPassword.IsVisible=false;return;}var row=roomRows[rooms.SelectedIndex];joinPassword.IsVisible=row.Locked&&row.HostId!=selfId;memberInfo.Text=string.Join("\n",new[]{"Хост: "+row.HostName}.Concat((row.Members??[]).Select(m=>m.Station+" · "+(m.State=="reported"?"подтвердил вход":"получил адрес")).Concat((row.Teams??[]).Select(t=>t.Station+" · "+GuestLanTeams.Label(row.Game,t.Team)))));}
    async Task ReportAttendance(bool joined){if(attendanceReceipt==null){status.Text="Сначала получите адрес комнаты.";return;}using var r=await send(HttpMethod.Post,"game-rooms/attendance",new GuestLanAttendanceUpdate(attendanceReceipt,joined,true));if(!r.IsSuccessStatusCode){attendanceReceipt=null;status.Text="Комната или подтверждение недоступны; получите свежий адрес.";return;}if(!joined){attendanceReceipt=null;receivedJoin=null;joinedGame=null;copyValue=null;guide.Text="";}await Refresh();status.Text=joined?"Ваш вход отмечен со слов гостя.":"Выход отмечен в каталоге; завершите игру самостоятельно.";}
    void RefreshPeerSelection(){
        var n=peerChecks.Values.Count(x=>x.IsChecked==true&&x.IsEnabled);
        foreach(var (id,card) in peerCards){var selected=peerChecks.TryGetValue(id,out var check)&&check.IsChecked==true&&check.IsEnabled;
            card.Background=Brush.Parse(selected?"#42335B":"#272334");card.BorderBrush=Brush.Parse(selected?"#BCAEFF":"#393348");}
        if(launchButton!=null){launchButton.IsVisible=joinedGame=="cs2";launchButton.IsEnabled=!busy&&!closed&&allowed()&&lobbyFresh&&receivedJoin!=null&&DateTimeOffset.UtcNow<joinUntil;}
        selectedCount.Text="Выбрано: "+n+" / 20";
        if(inviteButton!=null){inviteButton.Content=n==0?"Пригласить друзей":"Пригласить ("+n+")";inviteButton.IsEnabled=!busy&&!closed&&allowed()&&lobbyFresh&&n is >0 and <=20&&allRooms.Any(r=>r.HostId==selfId);}
        if(chatSendButton!=null)chatSendButton.IsEnabled=!busy&&!closed&&allowed()&&lobbyFresh&&SelectedChat()!=null&&!string.IsNullOrWhiteSpace(chatInput.Text);
    }
    string? SelectedChat()=>chatPicker.SelectedIndex>=0&&chatPicker.SelectedIndex<chatRooms.Length?chatRooms[chatPicker.SelectedIndex].HostId:null;
    void ClearChat(){displayedChat=null;chatMessages=[];chatFeed.Children.Clear();}
    void UpdateChatRooms(GuestLanChatRoom[] next){
        if(chatRooms.SequenceEqual(next))return;
        var selected=SelectedChat();switchingChat=true;
        try{chatRooms=next;chatPicker.ItemsSource=next.Select(x=>x.Name).ToArray();
            var index=Array.FindIndex(next,x=>x.HostId==selected);
            chatPicker.SelectedIndex=index>=0?index:next.Length>0?0:-1;
        }finally{switchingChat=false;}
        if(SelectedChat()!=selected)ClearChat();
        chatHint.Text=next.Length==0?"Создайте комнату или присоединитесь к ней.":"Выберите комнату. Общайтесь перед матчем и во время паузы.";
    }
    async Task ReadChat(){
        var host=SelectedChat();if(host==null){ClearChat();return;}
        using var r=await send(HttpMethod.Get,"game-rooms/chat/"+host,null);
        if(!r.IsSuccessStatusCode){ClearChat();chatHint.Text="Чат недоступен. Проверьте участие в комнате.";return;}
        var rows=await r.Content.ReadFromJsonAsync<GuestLanChatMessage[]>()??[];
        if(closed||SelectedChat()!=host)return;
        if(displayedChat==host&&chatMessages.SequenceEqual(rows))return;
        displayedChat=host;chatMessages=rows;chatFeed.Children.Clear();
        foreach(var message in rows){
            var header=Label(message.Station+" · "+message.At.ToLocalTime().ToString("HH:mm"),11);header.Foreground=Brush.Parse("#BCAEFF");
            chatFeed.Children.Add(new Border{Background=Brush.Parse("#302A40"),CornerRadius=new CornerRadius(14),Padding=new Thickness(10),Child=new StackPanel{Spacing=4,Children={header,Label(message.Text,14)}}});
        }
        if(rows.Length==0)chatFeed.Children.Add(Label("Пока нет сообщений. Поздоровайтесь!"));
        Dispatcher.UIThread.Post(()=>{if(!closed&&SelectedChat()==host)chatScroll.ScrollToEnd();});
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
            outgoingPanel.Children.Add(new Border{Background=Brush.Parse("#272334"),CornerRadius=new CornerRadius(14),Padding=new Thickness(10),Child=new StackPanel{Spacing=3,Children={Label(row.Station,15),label}}});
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
            var check=new CheckBox{Content=peer.Station,IsEnabled=canInvite,IsChecked=canInvite&&selected.Contains(peer.Id)};
            check.IsCheckedChanged+=(_,_)=>RefreshPeerSelection();peerChecks.Add(peer.Id,check);
            if(!peer.Station.Contains(term,StringComparison.OrdinalIgnoreCase))continue;
            var note=Label(InviteStatus(state),11);note.Foreground=Brush.Parse(state is "pending"?"#E5BA87":state is "declined" or "expired"?"#B1AEC4":"#79DBB8");
            var card=new Border{Width=190,MinHeight=84,CornerRadius=new CornerRadius(16),BorderThickness=new Thickness(1),Padding=new Thickness(12),Margin=new Thickness(0,0,8,8),Child=new StackPanel{Spacing=5,Children={check,note}}};
            peerCards[peer.Id]=card;peerList.Children.Add(card);
        }
        if(peerList.Children.Count==0)peerList.Children.Add(Label(peerRows.Length==0?"Нет доступных компьютеров":"Ничего не найдено"));
        RefreshPeerSelection();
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
    async Task InviteFriend(GuestFriendView row){
        using var result=await send(HttpMethod.Post,"game-rooms/invite-friend",new GuestFriendInvite(row.ProfileId,true));
        friendStatus.Text=result.IsSuccessStatusCode?"Приглашение отправлено или уже ожидает ответа.":"Нужна открытая комната и друг в сети.";
        await RefreshFriends();
    }
    async Task RefreshFriends(){
        try{
            using var response=await send(HttpMethod.Get,"guest-friends",null);response.EnsureSuccessStatusCode();
            var rows=await response.Content.ReadFromJsonAsync<GuestFriendView[]>()??[];
            if(closed)return;
            friendRows=rows;friendCards.Children.Clear();
            if(rows.Length==0)friendCards.Children.Add(Label("Пока нет друзей. Добавьте по нику."));
            foreach(var row in rows){
                var buttons=new WrapPanel();
                if(row.State=="incoming"){buttons.Children.Add(Button("Принять",()=>FriendAction(row,"accept")));buttons.Children.Add(Button("Отклонить",()=>FriendAction(row,"decline")));}
                else if(row.State=="outgoing")buttons.Children.Add(Button("Отменить заявку",()=>FriendAction(row,"remove")));
                else{if(row.Online)buttons.Children.Add(Button("Пригласить в комнату",()=>InviteFriend(row)));buttons.Children.Add(Button("Удалить из друзей",()=>FriendAction(row,"remove")));}
                var detail=row.State=="incoming"?"Входящая заявка":row.State=="outgoing"?"Ожидает принятия":row.Online?"В сети · "+row.Station:"Не в сети клуба";
                friendCards.Children.Add(Card(new StackPanel{Spacing=6,Children={Label(row.Nick,18),Label(detail,13),buttons}}));
            }
        }catch{friendRows=[];friendCards.Children.Clear();friendCards.Children.Add(Label("Список друзей недоступен. Повторяем подключение."));}
    }
    void MarkLobbyStale(){
        lobbyFresh=false;ClearChat();counts.Text="Комнаты · —";homeRoom.Text="Нет свежих данных о комнате";homeCommunity.Text="Нет свежих данных о каталоге и приглашениях";
    }
    async Task RefreshLive(){
        if(busy||closed)return;
        guestIdentity.Text=accountLabel?.Invoke()??"Гость";
        if(!allowed()){MarkLobbyStale();connection.Text="Связь или гостевой режим недоступны · повторяем";connection.Foreground=Brush.Parse("#E5BA87");RefreshPeerSelection();return;}
        busy=true;
        try{await Refresh();if(tabs.SelectedIndex==5)await RefreshFriends();}
        catch{if(!closed){MarkLobbyStale();connection.Text="Нет свежих данных · повторяем подключение";connection.Foreground=Brush.Parse("#E5BA87");if(inviteButton!=null)inviteButton.IsEnabled=false;}}
        finally{busy=false;RefreshPeerSelection();}
        if(!closed&&allowed()&&lobbyFresh&&pendingInvitation is {} id){
            pendingInvitation=null;var launch=pendingAutoJoin;pendingAutoJoin=false;
            var index=Array.FindIndex(inviteRows,x=>x.Id==id);
            if(index<0){status.Text="Приглашение уже недоступно.";return;}
            tabs.SelectedIndex=1;invitations.SelectedIndex=index;busy=true;
            try{await Decide(true,launch);}catch{status.Text="Приглашение недоступно. Проверьте связь.";}finally{busy=false;RefreshPeerSelection();}
        }
    }
    async Task Refresh(){
        using var r=await send(HttpMethod.Get,"game-rooms/lobby",null);r.EnsureSuccessStatusCode();
        var lobby=await r.Content.ReadFromJsonAsync<GuestLanLobby>()??throw new InvalidDataException("Empty lobby");
        if(closed)return;
        var inviteId=invitations.SelectedIndex>=0&&invitations.SelectedIndex<inviteRows.Length?inviteRows[invitations.SelectedIndex].Id:null;
        lobbyFresh=true;UpdateChatRooms(lobby.ChatRooms??[]);
        selfId=lobby.SelfId;
        if(lobby.Preparation is {} plan&&plan.Id!=seenPreparation&&plan.Expires>DateTimeOffset.UtcNow){
            preparation=plan;seenPreparation=plan.Id;game.SelectedItem=plan.Game;ApplyPreset(plan.Preset);
            name.Text=plan.Name;port.Text=plan.Port.ToString();duration.SelectedItem=plan.DurationMinutes.ToString();
            locked.IsChecked=false;password.Text="";hostGuide.Text=GuestGamePresets.Guide(plan.Game,plan.Preset);tabs.SelectedIndex=2;
            status.Text="Администратор подготовил комнату. Запустите игру, примените настройки и опубликуйте её. Выбранные ПК получат приглашения автоматически.";
        }else if(preparation!=null&&lobby.Preparation?.Id!=preparation.Id){
            preparation=null;confirmHost.IsChecked=false;status.Text="Задание администратора завершено или отменено.";
        }
        allRooms=lobby.Rooms;FilterRooms();inviteRows=lobby.Invitations;
        invitations.ItemsSource=inviteRows.Select(x=>(x.Locked?"🔒 ":"")+(x.RoomName??GuestLanGames.Label(x.Game))+" · "+x.HostName+(x.Team==null?"":" · "+GuestLanTeams.Label(x.Game,x.Team))+" · до "+x.Expires.ToLocalTime().ToString("HH:mm")).ToArray();
        invitations.SelectedIndex=Array.FindIndex(inviteRows,x=>x.Id==inviteId);
        var nextOutgoing=lobby.Outgoing??[];
        var changed=!outgoing.SequenceEqual(nextOutgoing);
        outgoing=nextOutgoing;
        if(changed||outgoingPanel.Children.Count==0)RenderOutgoing();
        if(changed||!peerRows.SequenceEqual(lobby.Peers)||peerList.Children.Count==0){peerRows=lobby.Peers;RenderPeers();}
        var own=allRooms.FirstOrDefault(x=>x.HostId==selfId);
        ownRoom.Text=own==null?"Нет опубликованной комнаты":own.Name+" · "+GuestLanGames.Label(own.Game)+" · до "+own.Expires.ToLocalTime().ToString("HH:mm");
        counts.Text="Комнат: "+allRooms.Length+"  ·  Приглашений: "+inviteRows.Length;
        homeRoom.Text=ownRoom.Text;homeCommunity.Text="Приглашений: "+inviteRows.Length;
        connection.Text="● На связи · "+DateTime.Now.ToString("HH:mm:ss");connection.Foreground=Brush.Parse("#79DBB8");
        // Refresh completes under the busy gate; enable only after release.
        if(tabs.SelectedIndex==4)await ReadChat();
        Dispatcher.UIThread.Post(RefreshPeerSelection);
    }
    async Task Open(){
        if(confirmHost.IsChecked!=true){status.Text="Сначала запустите игровой сервер и подтвердите настройки.";return;}
        var type=Selected(game);var p=RoomPort();var preset=Preset();var title=RoomName(name,"Название комнаты");
        if(!GuestLanGames.Valid(type,p)){status.Text="Выбранная игра не поддерживает этот порт.";port.Focus();return;}
        var secret=locked.IsChecked==true?password.Text:null;if(locked.IsChecked==true&&(secret==null||secret.Length is <4 or >64)){status.Text="Пароль закрытой комнаты: от 4 до 64 символов.";password.Focus();return;}
        if(preparation is {} plan&&(plan.Expires<=DateTimeOffset.UtcNow||type!=plan.Game||title!=plan.Name||secret!=null||int.Parse(Selected(duration))!=plan.DurationMinutes)){
            status.Text="Задание администратора изменено или истекло. Обновите комнату.";return;
        }
        var ips=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up).SelectMany(n=>n.GetIPProperties().UnicastAddresses).Select(a=>a.Address.ToString()).Where(GuestLanGames.PrivateIPv4).Distinct().Take(16).ToArray();
        using var response=await send(HttpMethod.Post,"game-rooms/open",new GuestLanOpen(type,p,ips,true,title,secret,preset,int.Parse(Selected(duration)),preparation?.Id));response.EnsureSuccessStatusCode();password.Text="";confirmHost.IsChecked=false;preparation=null;await Refresh();tabs.SelectedIndex=3;status.Text="Комната опубликована на выбранный срок. Это не подтверждает запуск игрового сервера.";
    }
    async Task Join(){
        if(rooms.SelectedIndex<0||rooms.SelectedIndex>=roomRows.Length){status.Text="Выберите комнату.";return;}
        var row=roomRows[rooms.SelectedIndex];if(row.HostId==selfId){status.Text="Это ваша комната. Откройте вкладку «Моя комната и друзья».";return;}var secret=joinPassword.Text;joinPassword.Text="";confirmJoin.IsChecked=false;
        using var r=await send(HttpMethod.Post,"game-rooms/join",new GuestLanJoinRequest(row.HostId,row.Locked?secret:null,true));
        if(!r.IsSuccessStatusCode){status.Text=(int)r.StatusCode==403?"Пароль неверен.":(int)r.StatusCode==429?"Слишком много попыток.":"Комната недоступна.";return;}
        await ShowJoin(r);
    }
    async Task FindMinecraftWorld(){
        receivedJoin=null;joinedGame=null;attendanceReceipt=null;copyValue=null;guide.Text="";
        using var response=await send(HttpMethod.Post,"game-rooms/minecraft-host",new{});
        if(closed||!allowed())return;
        if((int)response.StatusCode==409){status.Text="Сейчас нет свободного выделенного мира Minecraft.";return;}
        response.EnsureSuccessStatusCode();
        var world=await response.Content.ReadFromJsonAsync<MinecraftWorld>();
        if(closed||!allowed()||world==null||GuestLanGames.Instruction("minecraft",world.Address,25565) is not {} instruction)return;
        copyValue=GuestLanGames.ConnectText("minecraft",world.Address,25565);
        guide.Text=$"Minecraft Java {world.Version} · игроки {world.Players}/{world.Capacity}\n{instruction}";
        status.Text="Мир найден. Скопируйте адрес для себя или друзей.";
    }
    Task LaunchHost(){if(Selected(game)!="cs2"){status.Text="Для этой игры откройте мир или лобби в игровом клиенте.";return Task.CompletedTask;}var result=GuestSteamLan.Host(Preset(),RoomPort(),allowed);status.Text=result.Message;confirmHost.IsChecked=false;return Task.CompletedTask;}
    Task LaunchJoin(){if(receivedJoin==null||DateTimeOffset.UtcNow>=joinUntil){status.Text="Сначала получите свежий адрес комнаты.";return Task.CompletedTask;}var result=GuestSteamLan.Join(receivedJoin,allowed);status.Text=result.Message;if(result.Ok)receivedJoin=null;return Task.CompletedTask;}
    async Task ShowJoin(HttpResponseMessage r){
        var join=await r.Content.ReadFromJsonAsync<GuestLanJoin>();var instruction=join==null?null:GuestLanGames.Instruction(join.Game,join.Address,join.Port);if(instruction==null){status.Text="Адрес не подтверждён.";return;}
        attendanceReceipt=join!.Receipt;joinedGame=join.Game;receivedJoin=join;joinUntil=DateTimeOffset.UtcNow.AddSeconds(30);guide.Text=instruction;var value=GuestLanGames.ConnectText(join!.Game,join.Address,join.Port)!;
        copyValue=value;try{if(Clipboard!=null)await Clipboard.SetTextAsync(value);}catch{}status.Text="Адрес получен. Завершите подключение в игре.";
    }
    async Task Decide(bool accept,bool launch=false){
        if(invitations.SelectedIndex<0||invitations.SelectedIndex>=inviteRows.Length){status.Text="Выберите приглашение.";return;}

        var invitation=inviteRows[invitations.SelectedIndex];var id=invitation.Id;
        if(accept&&invitation.Locked){search.Text="";filter.SelectedIndex=0;publicOnly.IsChecked=false;FilterRooms();rooms.SelectedIndex=Array.FindIndex(roomRows,x=>x.HostId==invitation.HostId);joinPassword.Focus();status.Text="Введите пароль комнаты и нажмите «Подключиться».";return;}
        confirmJoin.IsChecked=false;using var r=await send(HttpMethod.Post,"game-rooms/invitations/"+id,new GuestLanDecision(accept,true));
        if((int)r.StatusCode==409){status.Text="Закрытая комната: выберите её в каталоге и введите пароль.";return;}r.EnsureSuccessStatusCode();if(accept){await ShowJoin(r);if(launch&&receivedJoin?.Game=="cs2")await LaunchJoin();try{await Refresh();}catch{lobbyFresh=false;}}else{await Refresh();status.Text="Приглашение отклонено.";}
    }
    async Task Extend(){if(!allRooms.Any(r=>r.HostId==selfId)){status.Text="Сначала опубликуйте свою комнату.";return;}using var r=await send(HttpMethod.Post,"game-rooms/extend",new GuestLanExtend(int.Parse(Selected(extendDuration)),true));r.EnsureSuccessStatusCode();await Refresh();status.Text="Срок публикации обновлён. Приглашения сохранены." ;}
    async Task CloseRoom(){using var r=await send(HttpMethod.Post,"game-rooms/close",new GuestLanDecision(false,true));r.EnsureSuccessStatusCode();await Refresh();status.Text="Комната закрыта в каталоге; игровой сервер остановите в игре.";}
    async Task Invite(){
        if(!allRooms.Any(x=>x.HostId==selfId)){status.Text="Сначала опубликуйте свою комнату.";return;}
        var ids=peerChecks.Where(x=>x.Value.IsChecked==true&&x.Value.IsEnabled).Select(x=>x.Key).ToArray();
        if(ids.Length is <1 or >20){status.Text="Выберите от 1 до 20 компьютеров.";return;}
        using var r=await send(HttpMethod.Post,"game-rooms/invite-peers",new GuestLanPeerInvite(ids,true));
        r.EnsureSuccessStatusCode();foreach(var check in peerChecks.Values)check.IsChecked=false;await Refresh();status.Text="Приглашения отправлены на 2 минуты.";
    }
}
