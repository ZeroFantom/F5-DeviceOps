using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using F5.Shared;

namespace F5.AgentInternal;

// Independent guest surface: only station-scoped LAN endpoints, no PIN grant or admin controls.
internal sealed class GuestLanWindow : Window {
    readonly Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send;
    readonly Func<bool> allowed;
    readonly ComboBox game=Choice(["cs2","minecraft","dota2"]),duration=Choice(["15","30","60","120"]),dotaMode=Choice(GuestGamePresets.DotaModes()),dotaDifficulty=Choice(GuestGamePresets.DotaDifficulties()),csMode=Choice(GuestGamePresets.CsModes()),armor=Choice(["0","1","2"]),mcMode=Choice(GuestGamePresets.McModes()),worldType=Choice(GuestGamePresets.WorldTypes()),difficulty=Choice(GuestGamePresets.Difficulties());
    readonly TextBox name=new(){Text="Моя комната",MaxLength=48},port=new(){Text="27015",MaxLength=5},password=new(){PasswordChar='●',MaxLength=64,Watermark="4–64 символа"},maps=new(){Text="de_mirage, de_dust2",MaxLength=160},rounds=new(){Text="24",MaxLength=2},money=new(){Text="800",MaxLength=5},bots=new(){Text="0",MaxLength=2},world=new(){Text="Мой мир",MaxLength=48},joinPassword=new(){PasswordChar='●',MaxLength=64,Watermark="Пароль закрытой комнаты"},inviteNames=new(){Watermark="Имена ПК через запятую",MaxLength=240};
    readonly CheckBox locked=new(){Content="Закрытая комната каталога F5"},restart=new(){Content="Перезапуск после настройки",IsChecked=true},rotate=new(){Content="Чередовать карты вручную",IsChecked=true},cheats=new(){Content="Разрешить команды (Minecraft)",IsChecked=false},confirmHost=new(){Content="Сервер / мир уже открыт в игре; параметры применены"},confirmJoin=new(){Content="Хочу присоединиться к выбранной комнате"};
    readonly ListBox rooms=new(){MinHeight=140,MaxHeight=280},invitations=new(){MinHeight=80,MaxHeight=160};
    readonly TextBox guide=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=120,MaxHeight=260};
    readonly TextBlock memberInfo=new(){TextWrapping=TextWrapping.Wrap},status=new(){TextWrapping=TextWrapping.Wrap,Foreground=Brush.Parse("#D9CCFF")};
    readonly StackPanel cs=new(){Spacing=8},mc=new(){Spacing=8},dota=new(){Spacing=8};
    readonly TextBox dotaLobby=new(){Text="Матч F5",MaxLength=48};readonly CheckBox dotaBots=new(){Content="Заполнить свободные места ботами"};
    GuestLanRoomView[] allRooms=[],roomRows=[];GuestLanInvitation[] inviteRows=[];
    readonly ComboBox filter=Choice(["Все игры","cs2","minecraft","dota2"]);
    readonly TextBox search=new(){Watermark="Поиск по названию или ПК",MaxLength=80};
    readonly TextBox presetText=new(){Watermark="Вставьте JSON пресета",MaxLength=GuestPresetExchange.Limit,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=80,MaxHeight=160};
    readonly CheckBox publicOnly=new(){Content="Только открытые комнаты"};
    bool busy;string? attendanceReceipt;GuestLanJoin? receivedJoin;DateTimeOffset joinUntil;string? copyValue;
    static ComboBox Choice(string[] options)=>new(){ItemsSource=options,SelectedIndex=0,HorizontalAlignment=HorizontalAlignment.Stretch};
    static string Selected(ComboBox c)=>c.SelectedItem as string??"";
    static TextBlock Label(string s,int size=13)=>new(){Text=s,FontSize=size,Foreground=Brush.Parse("#F4F1FF"),TextWrapping=TextWrapping.Wrap};
    static Border Card(Control c)=>new(){Background=Brush.Parse("#242133"),CornerRadius=new CornerRadius(16),Padding=new Thickness(16),Child=c};
    static void Field(StackPanel panel,string title,Control control){panel.Children.Add(Label(title));panel.Children.Add(control);}
    Button Button(string title,Func<Task> run){
        var b=new Button{Content=title,CornerRadius=new CornerRadius(10),Padding=new Thickness(12,9),Margin=new Thickness(0,0,6,6)};
        b.Click+=async(_,_)=>{if(busy)return;busy=true;b.IsEnabled=false;try{if(!allowed()){status.Text="Гостевой режим отключён или нет свежей связи.";return;}await run();}catch{status.Text="Операция не подтверждена. Проверьте связь и параметры.";}finally{busy=false;b.IsEnabled=true;}};
        return b;
    }
    public GuestLanWindow(Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send,Func<bool> allowed){
        this.send=send;this.allowed=allowed;Title="F5 · Играть вместе";Width=940;Height=740;MinWidth=650;MinHeight=500;WindowStartupLocation=WindowStartupLocation.CenterOwner;Background=Brush.Parse("#171622");
        var root=new StackPanel{Spacing=12,Margin=new Thickness(22)};root.Children.Add(Label("F5 / LAN PLAY",25));root.Children.Add(Label("Гостевой режим · только игровые комнаты вашего клуба. Административные функции требуют PIN."));
        var body=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*"),ColumnSpacing=12};
        var left=new StackPanel{Spacing=8};left.Children.Add(Label("Комнаты клуба",20));left.Children.Add(search);left.Children.Add(filter);left.Children.Add(publicOnly);search.TextChanged+=(_,_)=>FilterRooms();filter.SelectionChanged+=(_,_)=>FilterRooms();publicOnly.IsCheckedChanged+=(_,_)=>FilterRooms();left.Children.Add(rooms);left.Children.Add(memberInfo);rooms.SelectionChanged+=(_,_)=>ShowMembers();left.Children.Add(joinPassword);left.Children.Add(confirmJoin);
        var joinActions=new WrapPanel();joinActions.Children.Add(Button("Обновить",Refresh));joinActions.Children.Add(Button("Подключиться",Join));left.Children.Add(joinActions);
        left.Children.Add(Label("Приглашения",18));left.Children.Add(invitations);var invActions=new WrapPanel();invActions.Children.Add(Button("Принять",()=>Decide(true)));invActions.Children.Add(Button("Отклонить",()=>Decide(false)));left.Children.Add(invActions);
        left.Children.Add(Label("Адрес и инструкции",18));left.Children.Add(guide);left.Children.Add(Button("Копировать",async()=>{if(Clipboard!=null)await Clipboard.SetTextAsync(copyValue??guide.Text??"");}));left.Children.Add(Button("Запустить CS2 и подключиться",LaunchJoin));var attendanceButtons=new WrapPanel();attendanceButtons.Children.Add(Button("Я вошёл в матч",()=>ReportAttendance(true)));attendanceButtons.Children.Add(Button("Я вышел из комнаты",()=>ReportAttendance(false)));left.Children.Add(attendanceButtons);left.Children.Add(Label("Состояние участников — подтверждение гостей, не данные самой игры."));
        var right=new StackPanel{Spacing=8};right.Children.Add(Label("Создать комнату",20));Field(right,"Игра",game);Field(right,"Название комнаты",name);Field(right,"Порт сервера",port);Field(right,"Срок публикации, мин",duration);duration.SelectedIndex=2;right.Children.Add(locked);right.Children.Add(password);password.IsVisible=false;locked.IsCheckedChanged+=(_,_)=>{password.IsVisible=locked.IsChecked==true;if(!password.IsVisible)password.Text="";};
        Field(cs,"Режим CS2",csMode);Field(cs,"Карты через запятую",maps);cs.Children.Add(Label("Доступные карты: "+string.Join(", ",GuestGamePresets.Maps())));Field(cs,"Максимум раундов",rounds);Field(cs,"Стартовые деньги",money);Field(cs,"Броня: 0 — нет, 1 — жилет, 2 — жилет и шлем",armor);Field(cs,"Число ботов (0 — убрать всех)",bots);cs.Children.Add(restart);cs.Children.Add(rotate);
        Field(mc,"Название мира",world);Field(mc,"Режим игры",mcMode);Field(mc,"Тип генерации мира",worldType);Field(mc,"Сложность",difficulty);mc.Children.Add(cheats);difficulty.SelectedIndex=2;
        Field(dota,"Название лобби Dota 2",dotaLobby);Field(dota,"Режим",dotaMode);dota.Children.Add(dotaBots);Field(dota,"Сложность ботов",dotaDifficulty);dotaDifficulty.SelectedIndex=2;dota.Children.Add(Label("В игре выберите Local Host, если доступно. Вход в Steam обязателен. Прямое подключение необходимо проверить."));
        right.Children.Add(cs);right.Children.Add(mc);right.Children.Add(dota);mc.IsVisible=false;dota.IsVisible=false;game.SelectionChanged+=(_,_)=>{cs.IsVisible=Selected(game)=="cs2";mc.IsVisible=Selected(game)=="minecraft";dota.IsVisible=Selected(game)=="dota2";port.Text=mc.IsVisible?"":"27015";confirmHost.IsChecked=false;};
        right.Children.Add(Button("Подготовить настройки",()=>{var preset=Preset();copyValue=null;guide.Text=GuestGamePresets.Guide(Selected(game),preset);status.Text="Примените настройки в игре, затем подтвердите и опубликуйте комнату.";return Task.CompletedTask;}));right.Children.Add(Button("Запустить хост CS2 через Steam",LaunchHost));right.Children.Add(Button("Копировать настройки после загрузки карты",async()=>{if(Selected(game)!="cs2"){status.Text="Только CS2.";return;}var settings=string.Join("; ",GuestGamePresets.Cs2Settings(Preset().Cs2!));guide.Text=settings;copyValue=settings;if(Clipboard!=null)await Clipboard.SetTextAsync(settings);status.Text="Вставьте в консоль локального хоста после загрузки карты.";}));right.Children.Add(confirmHost);var portable=new StackPanel{Spacing=6};portable.Children.Add(Label("Переносимые настройки · без IP и пароля"));portable.Children.Add(presetText);var exchange=new WrapPanel();exchange.Children.Add(Button("Экспорт пресета",ExportPreset));exchange.Children.Add(Button("Импорт пресета",ImportPreset));portable.Children.Add(exchange);right.Children.Add(new Expander{Header="Поделиться конфигурацией",Content=portable});
        var hostActions=new WrapPanel();hostActions.Children.Add(Button("Опубликовать комнату",Open));hostActions.Children.Add(Button("Продлить мою комнату",Extend));hostActions.Children.Add(Button("Закрыть мою комнату",CloseRoom));right.Children.Add(hostActions);right.Children.Add(inviteNames);right.Children.Add(Button("Пригласить друзей",Invite));
        right.Children.Add(Label("Пароль защищает выдачу адреса в F5. Для защиты самой игры включите её собственный пароль / список разрешённых игроков."));
        var leftCard=Card(left);body.Children.Add(leftCard);var rightCard=Card(right);Grid.SetColumn(rightCard,1);body.Children.Add(rightCard);root.Children.Add(body);root.Children.Add(status);Content=new ScrollViewer{Content=root,VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto};
        Closed+=(_,_)=>{password.Text="";joinPassword.Text="";presetText.Text="";guide.Text="";receivedJoin=null;copyValue=null;attendanceReceipt=null;};
        Opened+=async(_,_)=>{if(allowed())try{await Refresh();}catch{status.Text="Не удалось загрузить комнаты.";}};
    }
    static int Number(TextBox b)=>int.TryParse(b.Text,out var n)?n:throw new InvalidDataException("Проверьте число.");
    GuestGamePreset Preset(){
        var type=Selected(game);
        GuestGamePreset preset=type=="dota2"?new(Dota:new((dotaLobby.Text??"").Trim(),Selected(dotaMode),dotaBots.IsChecked==true,Selected(dotaDifficulty))):type=="cs2"?new(new(Selected(csMode),(maps.Text??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries),Number(rounds),Number(money),int.Parse(Selected(armor)),Number(bots),restart.IsChecked==true,rotate.IsChecked==true)):new(Minecraft:new((world.Text??"").Trim(),Selected(mcMode),Selected(worldType),Selected(difficulty),cheats.IsChecked==true));
        if(!GuestGamePresets.Valid(type,preset))throw new InvalidDataException("Проверьте параметры комнаты.");return preset;
    }
    Task ExportPreset(){presetText.Text=GuestPresetExchange.Export(Selected(game),Preset());status.Text="Пресет готов. Скопируйте текст и сохраните у себя; на ПК он не записывается.";return Task.CompletedTask;}
    Task ImportPreset(){var value=GuestPresetExchange.Import(presetText.Text);game.SelectedItem=value.Game;var p=value.Preset;if(p.Cs2 is {} c){csMode.SelectedItem=c.Mode;maps.Text=string.Join(", ",c.Maps);rounds.Text=c.Rounds.ToString();money.Text=c.Money.ToString();armor.SelectedItem=c.Armor.ToString();bots.Text=c.Bots.ToString();restart.IsChecked=c.Restart;rotate.IsChecked=c.Rotate;}if(p.Minecraft is {} m){world.Text=m.World;mcMode.SelectedItem=m.Mode;worldType.SelectedItem=m.WorldType;difficulty.SelectedItem=m.Difficulty;cheats.IsChecked=m.Cheats;}if(p.Dota is {} d){dotaLobby.Text=d.Lobby;dotaMode.SelectedItem=d.Mode;dotaBots.IsChecked=d.FillBots;dotaDifficulty.SelectedItem=d.BotDifficulty;}confirmHost.IsChecked=false;password.Text="";locked.IsChecked=false;guide.Text="";copyValue=null;receivedJoin=null;status.Text="Настройки загружены. Проверьте их перед созданием комнаты.";return Task.CompletedTask;}
    void FilterRooms(){var selected=rooms.SelectedIndex>=0&&rooms.SelectedIndex<roomRows.Length?roomRows[rooms.SelectedIndex].HostId:null;var term=(search.Text??"").Trim();var type=Selected(filter);roomRows=allRooms.Where(r=>r.Expires>DateTimeOffset.UtcNow&&(!publicOnly.IsChecked.GetValueOrDefault()||!r.Locked)&&(type=="Все игры"||r.Game==type)&&(term.Length==0||r.Name.Contains(term,StringComparison.OrdinalIgnoreCase)||r.HostName.Contains(term,StringComparison.OrdinalIgnoreCase))).ToArray();rooms.ItemsSource=roomRows.Select(x=>(x.Locked?"🔒 ":"")+x.Name+" · "+GuestLanGames.Label(x.Game)+" · "+x.HostName+" · адресов "+(x.Members?.Length??0)+" · до "+x.Expires.ToLocalTime().ToString("HH:mm")).ToArray();rooms.SelectedIndex=Array.FindIndex(roomRows,r=>r.HostId==selected);ShowMembers();}
    void ShowMembers(){if(rooms.SelectedIndex<0||rooms.SelectedIndex>=roomRows.Length){memberInfo.Text="";return;}var row=roomRows[rooms.SelectedIndex];memberInfo.Text=string.Join("\n",new[]{"Хост: "+row.HostName}.Concat((row.Members??[]).Select(m=>m.Station+" · "+(m.State=="reported"?"подтвердил вход":"получил адрес"))));}
    async Task ReportAttendance(bool joined){if(attendanceReceipt==null){status.Text="Сначала получите адрес комнаты.";return;}using var r=await send(HttpMethod.Post,"game-rooms/attendance",new GuestLanAttendanceUpdate(attendanceReceipt,joined,true));if(!r.IsSuccessStatusCode){attendanceReceipt=null;status.Text="Комната или подтверждение недоступны; получите свежий адрес.";return;}if(!joined){attendanceReceipt=null;receivedJoin=null;copyValue=null;guide.Text="";}await Refresh();status.Text=joined?"Ваш вход отмечен со слов гостя.":"Выход отмечен в каталоге; завершите игру самостоятельно.";}
    async Task Refresh(){
        using var r=await send(HttpMethod.Get,"game-rooms",null);r.EnsureSuccessStatusCode();allRooms=await r.Content.ReadFromJsonAsync<GuestLanRoomView[]>()??[];FilterRooms();
        using var i=await send(HttpMethod.Get,"game-rooms/invitations",null);i.EnsureSuccessStatusCode();inviteRows=await i.Content.ReadFromJsonAsync<GuestLanInvitation[]>()??[];
        invitations.ItemsSource=inviteRows.Select(x=>x.HostName+" · "+GuestLanGames.Label(x.Game)).ToArray();status.Text="Комнат: "+roomRows.Length+" · приглашений: "+inviteRows.Length;
    }
    async Task Open(){
        if(confirmHost.IsChecked!=true){status.Text="Сначала запустите игровой сервер и подтвердите настройки.";return;}
        var type=Selected(game);var p=Number(port);var preset=Preset();var title=(name.Text??"").Trim();
        if(!GuestLanGames.Valid(type,p)||!GuestGamePresets.SafeName(title,48)){status.Text="Проверьте имя и порт.";return;}
        var secret=locked.IsChecked==true?password.Text:null;if(locked.IsChecked==true&&(secret==null||secret.Length<4)){status.Text="Укажите пароль (4–64 символа).";return;}
        password.Text="";confirmHost.IsChecked=false;
        var ips=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up).SelectMany(n=>n.GetIPProperties().UnicastAddresses).Select(a=>a.Address.ToString()).Where(GuestLanGames.PrivateIPv4).Distinct().Take(16).ToArray();
        using var response=await send(HttpMethod.Post,"game-rooms/open",new GuestLanOpen(type,p,ips,true,title,secret,preset,int.Parse(Selected(duration))));response.EnsureSuccessStatusCode();await Refresh();status.Text="Комната опубликована на выбранный срок. Это не подтверждает запуск игрового сервера.";
    }
    async Task Join(){
        if(rooms.SelectedIndex<0||rooms.SelectedIndex>=roomRows.Length||confirmJoin.IsChecked!=true){status.Text="Выберите комнату и подтвердите подключение.";return;}
        var row=roomRows[rooms.SelectedIndex];var secret=joinPassword.Text;joinPassword.Text="";confirmJoin.IsChecked=false;
        using var r=await send(HttpMethod.Post,"game-rooms/join",new GuestLanJoinRequest(row.HostId,row.Locked?secret:null,true));
        if(!r.IsSuccessStatusCode){status.Text=(int)r.StatusCode==403?"Пароль неверен.":(int)r.StatusCode==429?"Слишком много попыток.":"Комната недоступна.";return;}
        await ShowJoin(r);
    }
    Task LaunchHost(){if(Selected(game)!="cs2"){status.Text="Для Minecraft запустите мир в игре.";return Task.CompletedTask;}var result=GuestSteamLan.Host(Preset(),Number(port),allowed);status.Text=result.Message;confirmHost.IsChecked=false;return Task.CompletedTask;}
    Task LaunchJoin(){if(receivedJoin==null||DateTimeOffset.UtcNow>=joinUntil){status.Text="Сначала получите свежий адрес комнаты.";return Task.CompletedTask;}var result=GuestSteamLan.Join(receivedJoin,allowed);status.Text=result.Message;receivedJoin=null;return Task.CompletedTask;}
    async Task ShowJoin(HttpResponseMessage r){
        var join=await r.Content.ReadFromJsonAsync<GuestLanJoin>();var instruction=join==null?null:GuestLanGames.Instruction(join.Game,join.Address,join.Port);if(instruction==null){status.Text="Адрес не подтверждён.";return;}
        attendanceReceipt=join!.Receipt;receivedJoin=join;joinUntil=DateTimeOffset.UtcNow.AddSeconds(30);guide.Text=instruction;var value=GuestLanGames.ConnectText(join!.Game,join.Address,join.Port)!;
        copyValue=value;if(Clipboard!=null)await Clipboard.SetTextAsync(value);status.Text="Адрес получен. Завершите подключение в игре.";
    }
    async Task Decide(bool accept){
        if(invitations.SelectedIndex<0||invitations.SelectedIndex>=inviteRows.Length){status.Text="Выберите приглашение.";return;}
        if(accept&&confirmJoin.IsChecked!=true){status.Text="Подтвердите желание присоединиться.";return;}
        var id=inviteRows[invitations.SelectedIndex].Id;confirmJoin.IsChecked=false;using var r=await send(HttpMethod.Post,"game-rooms/invitations/"+id,new GuestLanDecision(accept,true));
        if((int)r.StatusCode==409){status.Text="Закрытая комната: выберите её в каталоге и введите пароль.";return;}r.EnsureSuccessStatusCode();if(accept)await ShowJoin(r);else{await Refresh();status.Text="Приглашение отклонено.";}
    }
    async Task Extend(){if(confirmHost.IsChecked!=true){status.Text="Подтвердите, что сервер продолжает работать.";return;}confirmHost.IsChecked=false;using var r=await send(HttpMethod.Post,"game-rooms/extend",new GuestLanExtend(int.Parse(Selected(duration)),true));r.EnsureSuccessStatusCode();await Refresh();status.Text="Срок публикации обновлён. Приглашения сохранены." ;}
    async Task CloseRoom(){using var r=await send(HttpMethod.Post,"game-rooms/close",new GuestLanDecision(false,true));r.EnsureSuccessStatusCode();await Refresh();status.Text="Комната закрыта в каталоге; игровой сервер остановите в игре.";}
    async Task Invite(){var ids=(inviteNames.Text??"").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);using var r=await send(HttpMethod.Post,"game-rooms/invite",new GuestLanNames(ids,true));r.EnsureSuccessStatusCode();inviteNames.Text="";status.Text="Приглашения отправлены на 2 минуты.";}
}
