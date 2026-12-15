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
    Button joinAction=null!,manageAction=null!;
    static Grid Fill(Control content,Control empty){
        content.IsVisible=false;
        return new Grid{Children={content,empty}};
    }
    static Control RoomRow(string name,string game,string host,DateTimeOffset until,bool locked){
        var summary=Stack(4,Heading(name,15),Hint(GuestLanGames.Label(game)+" · "+host));
        var state=Hint(locked?"По паролю":"Открыта");
        if(!locked)state.Foreground=Brush.Parse("#79DBB8");
        var row=Row("*,Auto,Auto",summary,state,Hint("до "+until.ToLocalTime().ToString("HH:mm")));
        row.Margin=new Thickness(0,6);return row;
    }
    void ResetFilters(){search.Text="";filter.SelectedIndex=0;publicOnly.IsChecked=false;FilterRooms();}
    void ShowRoomResults(){
        filters.IsVisible=allRooms.Length>0;
        rooms.IsVisible=roomRows.Length>0;
        roomsFiltered.IsVisible=filters.IsVisible&&!rooms.IsVisible;
        roomsEmpty.IsVisible=allRooms.Length==0&&inviteRows.Length==0&&string.IsNullOrEmpty(guide.Text);
        results.IsVisible=!roomsEmpty.IsVisible;
    }
    Control BuildRooms(){
        filters=Row("*,168,Auto",search,filter,publicOnly);
        var worldButton=Button("Найти мир Minecraft Java",FindMinecraftWorld);
        roomsEmpty=Empty("browse","В клубе пока нет комнат","Создайте первую комнату и пригласите друзей.",NewRoom(),Button("Найти мир Minecraft Java",FindMinecraftWorld));
        roomsFiltered=Empty("browse","Ничего не найдено","Попробуйте другую игру или название.",Local("Сбросить фильтры",ResetFilters));
        rooms.Background=invitations.Background=Surface;
        rooms.CornerRadius=invitations.CornerRadius=new CornerRadius(12);
        joinAction=Button("Подключиться",Join);manageAction=Local("Управление комнатой",()=>Navigate(Hosting));
        var controls=Stack(8,joinPassword,Actions(joinAction,manageAction));
        joinPanel=Card(NeonUi.AdaptiveGrid(220,memberInfo,controls));joinPanel.IsVisible=false;
        var decisions=Actions(Button("Принять",()=>Decide(true)),Button("Отклонить",()=>Decide(false)));
        decisions.IsVisible=false;
        invitationPanel=Card(Stack(10,Heading("Приглашения"),invitations,decisions));invitationPanel.IsVisible=false;
        invitations.SelectionChanged+=(_,_)=>decisions.IsVisible=invitations.SelectedIndex>=0;
        launchButton=Button("Запустить CS2 и подключиться",LaunchJoin);launchButton.IsVisible=false;
        attendanceActions=Actions(Button("Я вошёл в матч",()=>ReportAttendance(true)),Button("Я вышел из комнаты",()=>ReportAttendance(false)));
        var copy=Button("Копировать адрес",async()=>{
            if(Clipboard is {} clipboard&&copyValue!=null){await clipboard.SetTextAsync(copyValue);status.Text="Адрес скопирован.";}
        });
        guidePanel=Card(Stack(10,Heading("Подключение"),guide,Actions(copy,launchButton),attendanceActions));
        guidePanel.IsVisible=false;
        guide.TextChanged+=(_,_)=>{guidePanel.IsVisible=!string.IsNullOrEmpty(guide.Text);ShowRoomResults();};
        results=Stack(14,filters,invitationPanel,rooms,roomsFiltered,joinPanel,guidePanel,Actions(NewRoom(),worldButton));
        search.TextChanged+=(_,_)=>FilterRooms();
        filter.SelectionChanged+=(_,_)=>FilterRooms();
        publicOnly.IsCheckedChanged+=(_,_)=>FilterRooms();
        rooms.SelectionChanged+=(_,_)=>ShowMembers();
        ShowRoomResults();
        return Fill(results,roomsEmpty);
    }
    Control BuildHosting(){
        inviteButton=Button("Пригласить друзей",Invite);inviteButton.IsEnabled=false;
        peerSearch.TextChanged+=(_,_)=>RenderPeers();
        extendDuration.SelectedIndex=2;
        hostingEmpty=Empty("host","У вас пока нет комнаты","Создайте свою игру или присоединитесь к друзьям.",NewRoom(),FindRooms());
        var details=Card(Stack(14,Heading("Комната открыта"),ownRoom,Hint("Продление, мин"),Row("*,Auto",extendDuration,Button("Продлить",Extend)),
            Button("Закрыть комнату",CloseRoom),Heading("Приглашения",16),outgoingPanel));
        var invite=Card(Stack(12,Heading("Пригласить игроков"),peerSearch,new ScrollViewer{Content=peerList,MaxHeight=280},Row("*,Auto",selectedCount,inviteButton)));
        hostingPanel=NeonUi.AdaptiveGrid(340,details,invite);
        return Fill(hostingPanel,hostingEmpty);
    }
    Control BuildChat(){
        chatScroll.Content=chatFeed;chatSendButton=Button("Отправить",SendChat);chatSendButton.IsEnabled=false;
        chatPicker.SelectionChanged+=(_,_)=>{if(switchingChat)return;ClearChat();RefreshPeerSelection();if(!busy)_=RefreshLive();};
        chatInput.TextChanged+=(_,_)=>RefreshPeerSelection();
        chatEmpty=Empty("Комнаты","Чат откроется в комнате","Присоединитесь к игре или пригласите друзей в свою комнату.",FindRooms(),NewRoom());
        chatScroll.MinHeight=120;chatScroll.MaxHeight=double.PositiveInfinity;
        var composer=Row("*,Auto",chatInput,chatSendButton);
        var grid=new Grid{RowDefinitions=new RowDefinitions("Auto,*,Auto"),RowSpacing=14};
        grid.Children.Add(Row("*,*",chatPicker,chatHint));Grid.SetRow(chatScroll,1);grid.Children.Add(chatScroll);
        Grid.SetRow(composer,2);grid.Children.Add(composer);
        chatPanel=Card(grid);
        viewport.SizeChanged+=(_,_)=>chatScroll.MaxHeight=Math.Max(120,viewport.Bounds.Height-142);
        return Fill(chatPanel,chatEmpty);
    }
    Control BuildFriends(){
        var form=Card(Stack(8,Row("*,Auto",friendNick,Button("Добавить в друзья",RequestFriend)),friendStatus));
        var panel=Stack(12,form,friendCards);
        panel.MaxWidth=780;
        return panel;
    }
    static StackPanel Field(string title,Control control)=>Stack(5,Hint(title),control);
    Control BuildCreate(){
        foreach(var key in new[]{"cs2","minecraft","dota2"}){
            var b=Local(GuestLanGames.Label(key),()=>game.SelectedItem=key);
            b.HorizontalAlignment=HorizontalAlignment.Stretch;
            gameCards[key]=b;
        }
        duration.SelectedIndex=2;
        password.IsVisible=false;
        var passwordHint=Hint("Пароль F5 закрывает доступ к адресу. Пароль самой игры задаётся в игре.");
        passwordHint.IsVisible=false;
        locked.IsCheckedChanged+=(_,_)=>{
            password.IsVisible=passwordHint.IsVisible=locked.IsChecked==true;
            if(!password.IsVisible)password.Text="";
        };
        cs.Children.Add(Field("Режим CS2",csMode));cs.Children.Add(Hint("Карты"));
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
        mc.Children.Add(Field("Название мира",world));mc.Children.Add(Field("Режим",mcMode));mc.Children.Add(Field("Генерация",worldType));
        mc.Children.Add(Field("Сложность",difficulty));mc.Children.Add(cheats);difficulty.SelectedIndex=2;
        dota.Children.Add(Field("Название лобби",dotaLobby));dota.Children.Add(Field("Режим",dotaMode));dota.Children.Add(dotaBots);
        dota.Children.Add(Field("Сложность ботов",dotaDifficulty));dotaDifficulty.SelectedIndex=2;
        dota.Children.Add(Hint("Войдите в Steam и выберите Local Host, если он доступен."));
        var advanced=new Expander{Header="Параметры игры",Content=Stack(10,cs,mc,dota),HorizontalAlignment=HorizontalAlignment.Stretch};
        var defaults=Card(Stack(14,Heading("Параметры комнаты"),Field("Название",name),
            Row("*,*",Field("Порт",port),Field("Длительность, мин",duration)),locked,password,passwordHint,
            Heading("Готовые режимы",16),quickPresets,advanced));
        var help=Button("Показать настройки",()=>{
            hostGuide.Text=GuestGamePresets.Guide(Selected(game),Preset());
            status.Text="Примените настройки в игре, затем опубликуйте комнату.";return Task.CompletedTask;
        });
        var steam=Button("Запустить CS2 в Steam",LaunchHost);
        var copy=Button("Копировать команды",async()=>{
            if(Selected(game)!="cs2")return;
            var settings=string.Join("; ",GuestGamePresets.Cs2Settings(Preset().Cs2!));hostGuide.Text=settings;
            if(Clipboard is {} clipboard)await clipboard.SetTextAsync(settings);
            status.Text="Вставьте команды в консоль хоста после загрузки карты.";
        });
        hostGuide.IsVisible=false;hostGuide.TextChanged+=(_,_)=>hostGuide.IsVisible=!string.IsNullOrEmpty(hostGuide.Text);
        mc.IsVisible=false;dota.IsVisible=false;
        game.SelectionChanged+=(_,_)=>{
            cs.IsVisible=steam.IsVisible=copy.IsVisible=Selected(game)=="cs2";
            mc.IsVisible=Selected(game)=="minecraft";dota.IsVisible=Selected(game)=="dota2";
            port.Text=mc.IsVisible?"":"27015";confirmHost.IsChecked=false;hostGuide.Text="";RenderGamePresets();
        };
        RenderGamePresets();
        var exchange=Stack(8,Hint("Без адреса и пароля"),presetText,Actions(Button("Экспорт пресета",ExportPreset),Button("Импорт пресета",ImportPreset)));
        var publish=Button("Опубликовать комнату",Open);
        publish.HorizontalAlignment=HorizontalAlignment.Stretch;
        steam.HorizontalAlignment=HorizontalAlignment.Stretch;
        var start=Card(Stack(14,Heading("Запуск игры"),steam,Actions(help,copy),hostGuide,confirmHost,publish,
            new Expander{Header="Поделиться настройками",Content=exchange,HorizontalAlignment=HorizontalAlignment.Stretch}));
        defaults.VerticalAlignment=start.VerticalAlignment=VerticalAlignment.Top;
        return Stack(16,Row("*,*,*",gameCards.Values.ToArray()),NeonUi.AdaptiveGrid(360,defaults,start));
    }
}
