using Avalonia.Controls;
using Avalonia.Media;
using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Сверяет исходную комнату с новым ответом каталога. Не подтверждает подключение игрока.</summary>
internal static class GuestGtaRoomLaunch {
    internal static bool Matches(GuestLanRoomView? expected,GuestLanRoomView? fresh,DateTimeOffset now)=>
        expected is {Game:"gta6",Locked:true}&&fresh is {Game:"gta6",Locked:true}&&
        fresh.Expires>now&&fresh.HostId==expected.HostId&&fresh.RoomInstance==expected.RoomInstance&&
        fresh.OpenToClub==expected.OpenToClub&&
        (fresh.RoomInstance!=null||fresh.Name==expected.Name&&fresh.Expires==expected.Expires);

    internal static string? Guidance(bool started,bool currentRoom)=>started&&currentRoom
        ?GuestLanGames.PlayerSteps("gta6")
        :null;

    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        var room=new GuestLanRoomView("host","test","gta6",now.AddMinutes(10),"room",true,RoomInstance:Guid.NewGuid().ToString("N"));
        if(!Matches(room,room with{Expires=now.AddMinutes(30)},now)||
           Matches(room,null,now)||Matches(room,room with{RoomInstance=Guid.NewGuid().ToString("N")},now)||
           Matches(room,room with{HostId="other"},now)||Matches(room,room with{Expires=now},now)||
           Matches(room,room with{OpenToClub=true},now)||Matches(room,room with{Locked=false},now)||
           Guidance(false,true)!=null||Guidance(true,false)!=null||Guidance(true,true)?.Contains("F11")!=true)
            throw new InvalidOperationException("GTA room changed, expired or unconfirmed launch offered join instructions");
    }
}

internal sealed partial class GuestLanWindow {
    readonly Func<GtaSessionPhase>? readGtaPhase;
    GuestLanRoomView? gameRoom;
    bool GtaFree=>(readGtaPhase?.Invoke()??GtaSessionPhase.Free)==GtaSessionPhase.Free;

    /// <summary>Сохраняет инструкцию после обновлений только у запущенной игры и прежней комнаты.</summary>
    void RefreshGtaState()
    {
        if(readGtaPhase==null||closed||busy||!lobbyFresh)return;
        var phase=readGtaPhase();
        if(phase==GtaSessionPhase.Free)
        {
            if(gameRoom!=null)
            {
                ClearLaunchHint(gameRoom.HostId==selfId?hostLaunchHint:guestLaunchHint);
                gameRoom=null;
            }
            return;
        }
        var host=hostConnection.IsVisible;
        if(!host&&!playGuest.IsVisible)return;
        var room=allRooms.FirstOrDefault(x=>x.HostId==(host?selfId:gtaHost));
        bool same=GuestGtaRoomLaunch.Matches(gameRoom,room,DateTimeOffset.UtcNow);
        var text=phase==GtaSessionPhase.WindowConfirmed&&same?GuestGtaRoomLaunch.Guidance(true,true):GuestGtaLaunch.SessionHint(phase);
        if(text==null)return;
        var hint=host?hostLaunchHint:guestLaunchHint;
        hint.Text=text;hint.Foreground=Ink;hint.IsVisible=true;
    }

    readonly TextBlock guestLaunchHint=Hint(""),hostLaunchHint=Hint("");

    static void ClearLaunchHint(TextBlock hint){
        hint.Text="";
        hint.IsVisible=false;
    }

    void HideHostConnection(){
        ClearLaunchHint(hostLaunchHint);
        hostCode.Text="";
        friendListLoaded=friendInvites.IsVisible=hostConnection.IsVisible=false;
    }

    string GtaRoomUnavailable(bool host){
        if(!lobbyFresh)return "Не удалось обновить комнату. Дождитесь связи с клубом и откройте комнату снова.";
        if(!gtaLanAllowed)return "Мультиплеер GTA 6 не подтверждён клубом. Обратитесь к администратору.";
        return host
            ?"Комната закрыта или сервер Vice Link недоступен. Проверьте «Моя комната» и создайте комнату заново."
            :"Комната изменилась, закрылась или истёк доступ. Выберите комнату в каталоге и подключитесь снова.";
    }

    Button GtaLaunchButton(bool host){
        var hint=host?hostLaunchHint:guestLaunchHint;
        ClearLaunchHint(hint);
        return Button("Играть",()=>PlayViceLink(host),message=>ShowLaunchHint(host,message));
    }

    void ShowLaunchHint(bool host,string message,bool warning=true){
        if(closed)return;
        if(!(host?hostConnection.IsVisible:playGuest.IsVisible)){
            status.Text=message;
            return;
        }
        status.Text="";
        var hint=host?hostLaunchHint:guestLaunchHint;
        hint.Text=message;
        hint.Foreground=warning?Brush.Parse("#FFC387"):Ink;
        hint.IsVisible=true;
    }

    /// <summary>Проверяет доступ до запуска и повторно перед показом инструкции после возможного прогрева.</summary>
    async Task PlayViceLink(bool host){
        GuestLanRoomView? Room()=>allRooms.FirstOrDefault(r=>r.HostId==(host?selfId:gtaHost)&&r.Game=="gta6");
        var expected=Room();
        async Task<bool> RefreshRoom(){
            if(!allowed())return false;
            try{await Refresh();}
            catch(Exception e) when(e is not OutOfMemoryException){
                if(!closed)MarkLobbyStale();
                return false;
            }
            return allowed()&&lobbyFresh&&gtaLanAllowed&&GuestGtaRoomLaunch.Matches(expected,Room(),DateTimeOffset.UtcNow)&&
                (host?viceLink.ReadyToPlay:HasGtaRoom()&&CanCopyJoin());
        }
        if(!GtaFree){RefreshGtaState();return;}
        ShowLaunchHint(host,"Проверяем комнату…",false);
        if(!await RefreshRoom()){
            if(closed)return;
            if(!host)ClearJoin();
            ShowLaunchHint(host,GtaRoomUnavailable(host));
            return;
        }
        if(!GtaFree||!IsEffectivelyVisible||current!=(host?Hosting:Rooms))return;
        ShowLaunchHint(host,"Запускаем GTA 6…",false);
        var result=await playGta();
        if(closed)return;
        if(!result.Started){
            ShowLaunchHint(host,result.Message);
            return;
        }
        var guidance=GuestGtaRoomLaunch.Guidance(result.Started,await RefreshRoom());
        if(closed)return;
        if(guidance==null){
            if(!host)ClearJoin();
            ShowLaunchHint(host,"Игра запущена. "+GtaRoomUnavailable(host));
            return;
        }
        gameRoom=expected;
        if(!host)joinProgress.Text=expected!.Name+" · окно GTA 6 подтверждено. Вход в комнату выполните в игре.";
        ShowLaunchHint(host,guidance,false);
    }
}
