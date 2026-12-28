using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Одно явное действие игрока. Выдача адреса, запрос к лаунчеру и вход в матч — разные состояния.</summary>
internal sealed partial class GuestLanWindow
{
    GuestLanRoomView? boundRoom;
    DateTimeOffset steamUntil,minecraftUntil;

    /// <summary>Старый каталог без идентификатора требует совпадения имени и срока публикации.</summary>
    static bool SameRoom(GuestLanRoomView? previous,GuestLanRoomView current)=>
        previous!=null&&previous.Game==current.Game&&previous.HostId==current.HostId&&
        previous.Locked==current.Locked&&previous.OpenToClub==current.OpenToClub&&current.Expires>DateTimeOffset.UtcNow&&
        previous.RoomInstance==current.RoomInstance&&
        (previous.RoomInstance!=null||previous.Name==current.Name&&previous.Expires==current.Expires);

    bool CanStart(string game)=>game switch{
        "cs2"=>steamUntil<=DateTimeOffset.UtcNow,
        "minecraft"=>minecraftUntil<=DateTimeOffset.UtcNow,
        "gta6"=>GtaFree,
        _=>true};

    void UpdatePlayControls()
    {
        if(launchButton==null||playHost==null)return;
        var ready=!busy&&!closed&&allowed()&&lobbyFresh;
        if(rooms.SelectedIndex>=0&&rooms.SelectedIndex<roomRows.Length)
            joinAction.IsEnabled=ready&&CanStart(roomRows[rooms.SelectedIndex].Game);
        launchButton.IsVisible=joinedGame is "cs2" or "minecraft"&&receivedJoin!=null&&DateTimeOffset.UtcNow<joinUntil;
        launchButton.IsEnabled=ready&&launchButton.IsVisible&&CanStart(joinedGame!);
        playHost.IsEnabled=playGuest.IsEnabled=ready&&gtaLanAllowed&&GtaFree;
        RefreshGtaState();
    }

    async Task Join()
    {
        if(rooms.SelectedIndex<0||rooms.SelectedIndex>=roomRows.Length){status.Text="Выберите комнату.";return;}
        var row=roomRows[rooms.SelectedIndex];
        if(row.HostId==selfId){status.Text="Это ваша комната. Откройте «Моя комната».";return;}
        if(!CanStart(row.Game)){status.Text="Запуск уже выполняется. Дождитесь готовности клиента.";return;}
        var secret=joinPassword.Text;joinPassword.Text="";
        await Refresh();
        if(!allowed()||!lobbyFresh||rooms.SelectedIndex<0||rooms.SelectedIndex>=roomRows.Length||
           !SameRoom(row,roomRows[rooms.SelectedIndex])||!IsEffectivelyVisible||current!=Rooms){
            status.Text="Выбор или комната изменились. Подтвердите вход заново.";return;
        }
        var open=GuestLanGames.OpenGtaRoom(row);var expected=open?row.RoomInstance:null;
        using var r=await send(HttpMethod.Post,"game-rooms/join",
            new GuestLanJoinRequest(row.HostId,GuestLanGames.OpenAdmission(row)?null:secret,true,open,expected));
        if(!r.IsSuccessStatusCode){
            status.Text=(int)r.StatusCode switch{403=>"Пароль или доступ не подтверждён.",429=>"Слишком много попыток.",_=>"Комната недоступна."};
            return;
        }
        await ShowJoin(r,row.HostId,false,expected);
        if(receivedJoin!=null&&boundRoom!=null&&SameRoom(row,boundRoom))await LaunchJoin();
    }

    async Task LaunchJoin()
    {
        var admission=receivedJoin;
        if(admission==null||!CanCopyJoin()||current!=Rooms||!IsEffectivelyVisible)return;
        if(!CanStart(admission.Game)){status.Text="Запуск уже выполняется. Проверьте окно игры.";return;}
        if(admission.Game=="gta6"){await PlayViceLink(false);return;}
        if(admission.Game=="dota2"){status.Text="Завершите вход через лобби Dota 2.";return;}
        if(!await FreshCopyJoin()||!ReferenceEquals(admission,receivedJoin)||DateTimeOffset.UtcNow>=joinUntil){
            ClearJoin();status.Text="Доступ устарел. Выберите комнату заново.";return;
        }
        bool Current()=>allowed()&&current==Rooms&&IsEffectivelyVisible&&ReferenceEquals(admission,receivedJoin)&&
            DateTimeOffset.UtcNow<joinUntil&&HasJoinedRoom()&&CanStart(admission.Game);
        if(!Current())return;
        GuestActionResult result;
        if(admission.Game=="minecraft")result=await OpenMinecraft(boundRoom?.Preset?.Minecraft?.Version,Current);
        else if(admission.Game=="cs2"){
            result=GuestSteamLan.Join(admission,Current);
            if(result.Ok)steamUntil=DateTimeOffset.UtcNow.AddSeconds(30);
        }else return;
        if(!allowed()||!ReferenceEquals(admission,receivedJoin))return;
        if(result.Ok)receivedJoin=null;
        joinProgress.Text=boundRoom?.Name+" · адрес получен. "+result.Message;
        status.Text="Проверьте вход в самой игре.";
    }

    string? ActiveMinecraftNick()
    {
        var nick=allowed()?accountLabel?.Invoke():null;
        return nick is { Length:>=3 and <=16 }&&nick.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_')?nick:null;
    }

    const string InvalidMinecraftNick="Для Minecraft нужен ник активного профиля F5 из 3–16 латинских букв, цифр или знаков _. Автозапуск недоступен.";
    string MinecraftSteps(string? version,string instruction)=>
        (ActiveMinecraftNick() is {} nick?"Ваш ник F5 · "+nick:InvalidMinecraftNick)+
        (GuestGamePresets.ValidMinecraftVersion(version)?"\nВыберите версию "+version+".":"\nУточните версию у ведущего.")+
        " Если клиент требует вход, авторизуйтесь самостоятельно.\n"+instruction;

    async Task OpenMinecraftHost()
    {
        if(Selected(game)!="minecraft")return;
        var version=WorldVersion();
        bool Current()=>allowed()&&IsEffectivelyVisible&&current==Create&&Selected(game)=="minecraft"&&WorldVersion()==version;
        var result=await OpenMinecraft(version,Current);
        if(Current())status.Text=result.Message;
    }

    /// <summary>Открывает проверенный лаунчер, не выбирая учётную запись и не меняя локальные профили.</summary>
    async Task<GuestActionResult> OpenMinecraft(string? version,Func<bool> current)
    {
        var nick=ActiveMinecraftNick();
        if(nick==null)return new(false,InvalidMinecraftNick);
        if(!CanStart("minecraft"))return new(false,"Дождитесь открытия окна TLauncher.");
        if(version!=null&&!GuestGamePresets.ValidMinecraftVersion(version))return new(false,"Уточните версию клиента Minecraft.");
        var installed=await Task.Run(MinecraftVersions.Installed);
        bool Live()=>current()&&ActiveMinecraftNick()==nick;
        bool Guard()
        {
            if(Dispatcher.UIThread.CheckAccess())return Live();
            try{return Dispatcher.UIThread.InvokeAsync(Live).GetTask().WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();}
            catch(TimeoutException){return false;}
        }
        if(!Live())return new(false,"Изменился профиль или комната. Войдите заново.");
        status.Text="Проверяем TLauncher…";
        var result=await GuestMinecraftLaunch.Open(Guard);
        if(!result.Ok||!Live())return result;
        minecraftUntil=DateTimeOffset.UtcNow.AddSeconds(30);
        string advice=version==null?"Согласуйте версию":installed.Contains(version,StringComparer.OrdinalIgnoreCase)?
            "Выберите "+version:"Версия "+version+" не найдена. Проверьте клиент";
        return new(true,$"Запрос передан TLauncher. {advice}, сверьте моды и ник {nick}. Вход выполняется вручную.");
    }
}
