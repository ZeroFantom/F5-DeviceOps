using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestLanWindow {
    Control hostingEmpty=null!,hostingPanel=null!,chatEmpty=null!,chatPanel=null!;
    Control guidePanel=null!,joinPanel=null!,invitationPanel=null!,attendanceActions=null!;
    Control roomsEmpty=null!,roomsFiltered=null!,results=null!,filters=null!;
    Button joinAction=null!,manageAction=null!,worldButton=null!,worldEmptyButton=null!;
    static Grid Fill(Control content,Control empty){
        content.IsVisible=false;
        return new Grid{Children={content,empty}};
    }
    static Control RoomRow(string name,string game,string host,DateTimeOffset until,bool locked,string? version=null){
        var summary=Stack(4,Heading(name,15),Hint(GuestLanGames.Label(game)+(game=="minecraft"&&GuestGamePresets.ValidMinecraftVersion(version)?" "+version:"")+" · "+host));
        var state=Hint(locked?"Вход по паролю":"Открыта");
        if(!locked)state.Foreground=Brush.Parse("#79DBB8");
        var row=Row("*,Auto,Auto",summary,state,Hint("до "+until.ToLocalTime().ToString("HH:mm")));
        row.Margin=new Thickness(0,6);return row;
    }
    void ResetFilters(){search.Text="";filter.SelectedIndex=0;access.SelectedIndex=0;FilterRooms();}
    void ShowRoomResults(){
        bool allGames=filter.SelectedIndex==0;
        bool minecraft=allGames||filter.SelectedIndex==Array.IndexOf(Games,"minecraft")+1;
        worldButton.IsVisible=worldEmptyButton.IsVisible=minecraft;
        filters.IsVisible=allRooms.Length>0||!allGames||access.SelectedIndex!=0;
        rooms.IsVisible=roomRows.Length>0;
        roomsFiltered.IsVisible=filters.IsVisible&&!rooms.IsVisible;
        roomsEmpty.IsVisible=!filters.IsVisible&&inviteRows.Length==0&&string.IsNullOrEmpty(guide.Text);
        results.IsVisible=!roomsEmpty.IsVisible;
    }
    readonly TextBox friendCode=new(){IsReadOnly=true,IsUndoEnabled=false,PasswordChar='●'};
    Control friendAccess=null!,friendInvites=null!;
    Button playGuest=null!,copyJoin=null!,markEntered=null!;
    readonly TextBlock joinTitle=Heading("",18),guide=Hint("");
    bool copiedJoin,reportedAttendance;

    void SetCopyLabel(string game){
        var label=game is "cs2" or "dota2"?"Копировать команду":"Копировать адрес";
        ((TextBlock)copyJoin.Content!).Text=label;
        Avalonia.Automation.AutomationProperties.SetName(copyJoin,label);
    }

    /// <summary>Отметка гостя добровольна. До запуска или ручного подключения показываем только действия для входа.</summary>
    void UpdateAttendance(){
        attendanceActions.IsVisible=attendanceReceipt!=null;
        markEntered.IsVisible=!reportedAttendance&&(copiedJoin||receivedJoin==null||joinedGame=="dota2"||
            joinedGame=="gta6"&&readGtaPhase?.Invoke()==GtaSessionPhase.WindowConfirmed);
        guide.IsVisible=joinedGame!="gta6"||!guestLaunchHint.IsVisible;
        joinProgress.IsVisible=joinedGame!="gta6"||readGtaPhase?.Invoke()!=GtaSessionPhase.WindowConfirmed;
    }
    readonly TextBlock connectionPasswordLabel=Hint(""),joinConsent=Hint(""),joinProgress=Hint("");
    Button playHost=null!;
    readonly StackPanel onlineFriends=new(){Spacing=6};
    Control BuildRooms(){
        filters=NeonUi.AdaptiveGrid(150,search,filter,access);
        Avalonia.Automation.AutomationProperties.SetName(filter,"Игра");
        Avalonia.Automation.AutomationProperties.SetName(access,"Доступ к комнате");
        worldButton=Button("Найти мир Minecraft Java",FindMinecraftWorld);
        worldEmptyButton=Button("Найти мир Minecraft Java",FindMinecraftWorld);
        roomsEmpty=Empty("browse","В клубе пока нет комнат","Создайте первую комнату и пригласите друзей.",NewRoom(),worldEmptyButton);
        roomsFiltered=Empty("browse","Ничего не найдено","Попробуйте другую игру или название.",Local("Сбросить фильтры",ResetFilters));
        rooms.Background=invitations.Background=Surface;
        rooms.CornerRadius=invitations.CornerRadius=new CornerRadius(12);
        joinAction=Button("Играть",Join);manageAction=Local("Управление комнатой",()=>Navigate(Hosting));
        var controls=Stack(8,joinPassword,joinConsent,Actions(joinAction,manageAction));
        joinPanel=Card(NeonUi.AdaptiveGrid(220,memberInfo,controls));joinPanel.IsVisible=false;
        var decisions=Actions(Button("Принять и играть",()=>Decide(true,true)),Button("Отклонить",()=>Decide(false)));
        decisions.IsVisible=false;
        invitationPanel=Card(Stack(10,Heading("Приглашения"),invitations,Hint("«Принять и играть» откроет клиент, если игра поддерживается. Для закрытых комнат может понадобиться пароль."),decisions));invitationPanel.IsVisible=false;
        invitations.SelectionChanged+=(_,_)=>decisions.IsVisible=invitations.SelectedIndex>=0;
        launchButton=Button("Играть",LaunchJoin);launchButton.IsVisible=false;
        markEntered=Button("Я в матче",()=>ReportAttendance(true));
        ToolTip.SetTip(markEntered,"Отметить вход вручную, когда вы уже в игре");
        var leave=Button("Покинуть комнату",()=>ReportAttendance(false));
        leave.Background=Brushes.Transparent;
        leave.Foreground=Muted;
        leave.Padding=new Thickness(5,3);
        leave.FontSize=13;
        ToolTip.SetTip(leave,"Выйти из комнаты F5. Игра продолжит работать.");
        attendanceActions=Actions(leave);
        copyJoin=Button("Копировать адрес",async()=>{
            if(!await FreshCopyJoin()){ClearJoin();status.Text="Комната недоступна. Получите доступ снова.";return;}
            if(Clipboard is {} clipboard){
                var receipt=attendanceReceipt;
                await clipboard.SetTextAsync(copyValue!);
                if(receipt!=attendanceReceipt||closed)return;
                copiedJoin=true;
                status.Text="Скопировано · Ctrl+V в игре";
            }
        });
        var copyGuestPassword=Button("Копировать пароль",async()=>{
            if(!await FreshCopyJoin()){ClearJoin();status.Text="Комната недоступна. Получите доступ снова.";return;}
            if(Clipboard is {} clipboard&&HasGtaRoom()&&friendCode.Text is {Length:>0} secret){
                await clipboard.SetTextAsync(secret);
                status.Text="Пароль скопирован. Вставьте его в поле Password в Vice Link.";
            }
        });
        friendAccess=Stack(7,connectionPasswordLabel,friendCode,copyGuestPassword);
        friendAccess.IsVisible=false;
        playGuest=GtaLaunchButton(false);
        playGuest.IsVisible=false;
        launchButton.MinWidth=playGuest.MinWidth=110;
        var title=NeonUi.AdaptiveGrid(170,Stack(4,joinTitle,joinProgress),attendanceActions);
        attendanceActions.HorizontalAlignment=HorizontalAlignment.Right;
        guidePanel=Card(Stack(12,title,Actions(launchButton,playGuest,copyJoin,markEntered),guide,friendAccess,guestLaunchHint));
        guidePanel.IsVisible=false;
        results=Stack(14,guidePanel,filters,invitationPanel,rooms,roomsFiltered,joinPanel,Actions(NewRoom(),worldButton));
        search.TextChanged+=(_,_)=>FilterRooms();
        filter.SelectionChanged+=(_,_)=>FilterRooms();
        access.SelectionChanged+=(_,_)=>FilterRooms();
        rooms.SelectionChanged+=(_,_)=>ShowMembers();
        ShowRoomResults();
        return Fill(results,roomsEmpty);
    }
    readonly TextBox hostCode=new(){IsReadOnly=true,IsUndoEnabled=false};
    Control hostConnection=null!;
    Control BuildHosting(){
        var copyPassword=Button("Копировать пароль",async()=>{
            if(Clipboard is {} clipboard&&viceLink.Password is {} code){
                await clipboard.SetTextAsync(code);
                status.Text="Пароль скопирован. Передайте его только участникам комнаты.";
            }
        });
        var copyHost=Button("Копировать адрес",async()=>{
            if(Clipboard is {} clipboard&&viceLink.Active){
                await clipboard.SetTextAsync(GuestLanGames.ViceLinkLocalAddress);
                status.Text="Скопирован адрес для этого ПК. Друзьям отправьте приглашение через F5.";
            }
        });
        playHost=GtaLaunchButton(true);
        hostConnection=Stack(8,Heading("Ваш вход в GTA 6",16),playHost,hostLaunchHint,
            Hint("Скопируйте адрес и пароль для входа в свою комнату. Подключение выполняется вручную в игре."),
            copyHost,Hint("Пароль для всех участников"),hostCode,copyPassword,
            Hint("Друзья получат адрес через F5. Закрытие комнаты остановит сервер."));
        hostConnection.IsVisible=false;
        inviteButton=Button("Пригласить друзей",Invite);inviteButton.IsEnabled=false;
        peerSearch.TextChanged+=(_,_)=>RenderPeers();
        extendDuration.SelectedIndex=2;
        hostingEmpty=Empty("host","У вас пока нет комнаты","Создайте свою игру или присоединитесь к друзьям.",NewRoom(),FindRooms());
        var details=Card(Stack(14,Heading("Комната открыта"),ownRoom,hostConnection,Hint("Продление, мин"),Row("*,Auto",extendDuration,Button("Продлить",Extend)),
            Button("Закрыть комнату",CloseRoom),Heading("Приглашения",16),outgoingPanel));
        friendInvites=Stack(8,Heading("Друзья в GTA 6",16),
            Hint("Друг получит пароль Vice Link, когда примет приглашение. Остальным игрокам передайте пароль лично."),
            new ScrollViewer{Content=onlineFriends,MaxHeight=180},Local("Мои друзья",()=>Navigate(Friends)));
        friendInvites.IsVisible=false;
        var invite=Card(Stack(12,friendInvites,Heading("Пригласить по ПК"),peerSearch,new ScrollViewer{Content=peerList,MaxHeight=280},Row("*,Auto",selectedCount,inviteButton)));
        hostingPanel=NeonUi.AdaptiveGrid(340,details,invite);
        return Fill(hostingPanel,hostingEmpty);
    }
    Control BuildChat(){
        chatScroll.Content=chatFeed;chatSendButton=Button("Отправить",SendChat);chatSendButton.IsEnabled=false;
        chatPicker.SelectionChanged+=(_,_)=>{if(switchingChat)return;ClearChat();RefreshPeerSelection();if(!busy)_=RefreshLive();};
        chatInput.TextChanged+=(_,_)=>RefreshPeerSelection();
        chatEmpty=Empty("Комнаты","Чат откроется в комнате","Присоединитесь к игре или пригласите друзей в свою комнату.",FindRooms(),NewRoom());
        GuestConversation.Configure(chatScroll,chatFeed,chatInput,"Чат комнаты");
        Avalonia.Automation.AutomationProperties.SetName(chatPicker,"Выбрать комнату");
        chatWelcome.IsVisible=false;
        var messages=new Grid{Children={chatScroll,chatWelcome}};
        var composer=Row("*,Auto",chatInput,chatSendButton);
        var grid=new Grid{RowDefinitions=new RowDefinitions("Auto,*,Auto"),RowSpacing=8};
        grid.Children.Add(Row("*,*",chatPicker,chatHint));Grid.SetRow(messages,1);grid.Children.Add(messages);
        Grid.SetRow(composer,2);grid.Children.Add(composer);
        var frame=NeonUi.Panel(grid,padding:12);
        chatPanel=frame;
        viewport.SizeChanged+=(_,_)=>{
            bool tight=viewport.Bounds.Height<180;
            frame.Padding=tight?new(4,1):new(12);
            grid.RowSpacing=tight?2:8;
            chatHint.FontSize=tight?11:13;
            chatSendButton.Padding=tight?new(8,4):new(15,9);
        };
        return Fill(chatPanel,chatEmpty);
    }
    Control BuildFriends(){
        var form=Card(Stack(8,Row("*,Auto",friendNick,Button("Добавить в друзья",RequestFriend)),friendStatus));
        var panel=Stack(12,form,friendCards);
        panel.MaxWidth=780;
        return panel;
    }
    Control BuildCreate(){
        foreach(var key in Games){
            var b=Local(GuestLanGames.Label(key),()=>game.SelectedItem=key);
            b.HorizontalAlignment=HorizontalAlignment.Stretch;
            gameCards[key]=b;
        }
        duration.SelectedIndex=2;
        password.IsVisible=false;
        var passwordHint=Hint("Пароль F5 закрывает доступ к адресу. Пароль самой игры задаётся в игре.");
        passwordHint.IsVisible=false;
        locked.IsCheckedChanged+=(_,_)=>{
            password.IsVisible=passwordHint.IsVisible=locked.IsChecked==true&&Selected(game)!="gta6";
            if(!password.IsVisible)password.Text="";
        };
        cs.Children.Add(Field("Режим CS2",csMode,"Cs2Mode"));cs.Children.Add(Hint("Карты"));
        var mapGrid=new WrapPanel();
        foreach(var map in GuestGamePresets.Maps()){
            var check=new CheckBox{Content=map.Replace("de_",""),Margin=new Thickness(0,0,12,6)};
            mapChecks[map]=check;mapGrid.Children.Add(check);
            check.IsCheckedChanged+=(_,_)=>{
                if(syncingMaps)return;
                maps.Text=string.Join(", ",mapChecks.Where(x=>x.Value.IsChecked==true).Select(x=>x.Key));confirmHost.IsChecked=false;
            };
        }
        cs.Children.Add(mapGrid);maps.TextChanged+=(_,_)=>SyncMapChoices();SyncMapChoices();
        cs.Children.Add(NeonUi.AdaptiveGrid(130,Field("Раунды",rounds),Field("Деньги",money),Field("Боты",bots)));
        cs.Children.Add(Field("Броня · 0 нет, 1 жилет, 2 со шлемом",armor));cs.Children.Add(restart);cs.Children.Add(rotate);
        mc.Children.Add(Field("Название мира",world,"MinecraftWorld"));mc.Children.Add(worldError);mc.Children.Add(Field("Режим",mcMode));mc.Children.Add(Field("Генерация",worldType));
        mc.Children.Add(Field("Сложность",difficulty));mc.Children.Add(cheats);difficulty.SelectedIndex=2;
        dota.Children.Add(Field("Название лобби",dotaLobby,"DotaLobby"));dota.Children.Add(lobbyError);dota.Children.Add(Field("Режим",dotaMode));dota.Children.Add(dotaBots);
        dota.Children.Add(Field("Сложность ботов",dotaDifficulty));dotaDifficulty.SelectedIndex=2;
        dota.Children.Add(Hint("Войдите в Steam и выберите Local Host, если он доступен."));
        var advanced=new Expander{Header="Подробные настройки игры",Content=Stack(10,cs,mc,dota),HorizontalAlignment=HorizontalAlignment.Stretch};
        var openHint=Hint("Если включить: любой активный гость клуба получит пароль Vice Link после входа в F5 и сможет передать его другим.");
        var privateField=Field("Пароль закрытой комнаты GTA 6",gtaPrivatePassword);
        var gtaAccess=Stack(7,openGta,openHint,privateField);
        gtaAccess.IsVisible=false;
        openGta.IsCheckedChanged+=(_,_)=>{privateField.IsVisible=gtaPrivatePassword.IsEnabled=openGta.IsChecked!=true;if(openGta.IsChecked==true)gtaPrivatePassword.Text="";};
        var versions=Stack(6,Field("Версия Minecraft Java",mcVersion,"MinecraftVersion"),versionInput,versionNote);
        var defaults=Card(Stack(10,Heading("Параметры комнаты"),Field("Название",name,"RoomName"),nameError,
            Field("Длительность, мин",duration,"RoomDuration"),gtaAccess,locked,password,passwordHint,
            Heading("Готовые режимы",16),quickPresets,versions,advanced));
        var help=Button("Показать настройки",()=>{
            hostGuide.Text=GuestGamePresets.Guide(Selected(game),Preset());
            status.Text="Примените настройки в игре, затем опубликуйте комнату.";return Task.CompletedTask;
        });
        var steam=Button("Запустить CS2 и создать комнату",StartCs2Room);
        var launcher=Button("Открыть TLauncher",OpenMinecraftHost);
        var copy=Button("Копировать команды",async()=>{
            if(Selected(game)!="cs2")return;
            var settings=string.Join("; ",GuestGamePresets.Cs2Settings(Preset().Cs2!));hostGuide.Text=settings;
            if(Clipboard is {} clipboard)await clipboard.SetTextAsync(settings);
            status.Text="Вставьте команды в консоль хоста после загрузки карты.";
        });
        hostGuide.IsVisible=false;hostGuide.TextChanged+=(_,_)=>hostGuide.IsVisible=!string.IsNullOrEmpty(hostGuide.Text);
        mc.IsVisible=false;dota.IsVisible=false;
        var exchange=Stack(8,Hint("Без адреса и пароля"),presetText,Actions(Button("Экспорт пресета",ExportPreset),Button("Импорт пресета",ImportPreset)));
        var sharing=new Expander{Header="Поделиться настройками",Content=exchange,HorizontalAlignment=HorizontalAlignment.Stretch};
        var publish=Button("Создать комнату",Open);
        var startGta=Button("Создать комнату GTA 6",Open);
        startGta.IsVisible=false;
        startGta.HorizontalAlignment=HorizontalAlignment.Stretch;
        var passwordInfo=Hint("Вход по паролю требуется даже в открытой комнате. Для закрытой сообщите его только приглашённым.");
        passwordInfo.IsVisible=false;
        BindPresetEditor();
        void ChangeGame(){
            var id=Selected(game);
            if(!Games.Contains(id))return;
            cs.IsVisible=steam.IsVisible=copy.IsVisible=id=="cs2";
            launcher.IsVisible=versions.IsVisible=mc.IsVisible=id=="minecraft";
            dota.IsVisible=id=="dota2";
            gtaAccess.IsVisible=startGta.IsVisible=passwordInfo.IsVisible=id=="gta6";
            sharing.IsVisible=advanced.IsVisible=help.IsVisible=locked.IsVisible=confirmHost.IsVisible=publish.IsVisible=id!="gta6";
            advanced.IsExpanded=sharing.IsExpanded=false;
            password.IsVisible=passwordHint.IsVisible=false;
            confirmHost.Content=id switch{
                "cs2"=>"Карта уже открыта, настройки проверены",
                "minecraft"=>"Мир открыт для локальной сети",
                _=>"Матч начат на локальном сервере"};
            ResetEditor(id);
        }
        game.SelectionChanged+=(_,_)=>ChangeGame();
        ChangeGame();
        publish.HorizontalAlignment=steam.HorizontalAlignment=launcher.HorizontalAlignment=HorizontalAlignment.Stretch;
        var start=Card(Stack(12,Heading("Создание комнаты"),nextStep,steam,launcher,Actions(help,copy),hostGuide,passwordInfo,
            confirmHost,publish,startGta,sharing));
        defaults.VerticalAlignment=start.VerticalAlignment=VerticalAlignment.Top;
        return Stack(16,NeonUi.AdaptiveGrid(170,gameCards.Values.ToArray()),NeonUi.AdaptiveGrid(360,defaults,start));
    }
}
