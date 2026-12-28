using F5.Shared;
using System.Net.NetworkInformation;

namespace F5.AgentInternal;

/// <summary>Публикация комнаты с локальным определением игрового порта и проверкой карты CS2 сервером клуба.</summary>
internal sealed partial class GuestLanWindow
{
    Task Open()=>Publish(false);
    Task StartCs2Room()=>Publish(true);

    async Task Publish(bool startSteam)
    {
        if(!lobbyFresh||!allowed()){status.Text="Дождитесь обновления каталога.";return;}
        if(viceLink.Active||allRooms.Any(r=>r.HostId==selfId&&r.Expires>DateTimeOffset.UtcNow)){
            status.Text="У вас уже открыта комната. Закройте её в разделе «Моя комната».";return;
        }
        var type=Selected(game);
        if(startSteam&&(type!="cs2"||preparation!=null)){
            status.Text="Для задания администратора проверьте готовую карту и подтвердите настройки.";return;
        }
        if(!startSteam&&type!="gta6"&&confirmHost.IsChecked!=true){
            status.Text="Сначала запустите игровой сервер и подтвердите настройки.";return;
        }
        var preset=Preset();
        var title=RoomName(name,"Название комнаты");
        int minutes=int.Parse(Selected(duration));
        bool openToClub=type=="gta6"&&openGta.IsChecked==true;
        var secret=type=="gta6"?(openToClub||string.IsNullOrEmpty(gtaPrivatePassword.Text)?ViceLinkHost.NewPassword():gtaPrivatePassword.Text):
            locked.IsChecked==true?password.Text:null;
        if(type=="gta6"&&!GuestLanGames.ValidGtaPassword(secret)){
            status.Text="Пароль Vice Link должен содержать 12–32 символа из трёх групп. Можно оставить поле пустым.";
            gtaPrivatePassword.Focus();return;
        }
        if(type!="gta6"&&locked.IsChecked==true&&secret is not {Length:>=4 and <=64}){
            status.Text="Введите от 4 до 64 символов пароля.";password.Focus();return;
        }
        if(preparation is {} plan&&(plan.Expires<=DateTimeOffset.UtcNow||type!=plan.Game||title!=plan.Name||secret!=null||minutes!=plan.DurationMinutes)){
            status.Text="Задание администратора изменилось или истекло. Обновите комнату.";return;
        }
        var ips=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up)
            .SelectMany(n=>n.GetIPProperties().UnicastAddresses).Select(a=>a.Address.ToString())
            .Where(GuestLanGames.PrivateIPv4).Distinct().Take(16).ToArray();
        if(ips.Length==0){status.Text="Проверьте связь с локальной сетью клуба.";return;}
        bool Current()=>allowed()&&current==Create&&IsEffectivelyVisible&&
            (preparation==null||preparation.Expires>DateTimeOffset.UtcNow);
        bool verify=type=="cs2"&&preparation==null;
        bool published=false;
        var editor=pages[Create].Content;
        editor.IsEnabled=false;
        try
        {
            int? expected=preparation is { AutoPort:false, Game:"cs2" or "dota2" } fixedPlan?fixedPlan.Port:null;
            if(startSteam)
            {
                if(steamUntil>DateTimeOffset.UtcNow){status.Text="Запрос уже передан Steam. Дождитесь карты CS2.";return;}
                int port=GuestRoomPort.AvailableCs2Port();
                if(port==0){status.Text="Не найден свободный порт матча CS2.";return;}
                var result=GuestSteamLan.Host(preset,port,Current);
                if(!result.Ok){status.Text=result.Message;return;}
                steamUntil=DateTimeOffset.UtcNow.AddSeconds(30);
                expected=steamHostPort=port;
                status.Text="Запрос передан Steam. Ожидаем сервер CS2 и проверяем карту. Покиньте раздел, чтобы прекратить ожидание.";
            }
            else if(type=="cs2"&&expected==null)expected=steamHostPort;
            else if(type!="gta6")status.Text="Проверяем игровой порт на этом ПК…";
            var deadline=DateTimeOffset.UtcNow.AddSeconds(startSteam?100:0);
            while(Current())
            {
                var detected=await Task.Run(()=>GuestRoomPort.Find(type,expected));
                if(!Current())return;
                if(detected!=null)
                {
                    if(type=="minecraft")
                    {
                        preset=await Task.Run(()=>AlignWorld(preset,detected.Version));
                        if(!Current())return;
                    }
                    var request=new GuestLanOpen(type,detected.Port,ips,true,title,secret,preset,minutes,
                        preparation?.Id,VerifyServer:verify,OpenToClub:openToClub);
                    if(type=="gta6")
                    {
                        if(!gtaLanAllowed){status.Text="Клуб не подтвердил доступ к Vice Link. Обновите список.";return;}
                        status.Text="Проверяем установку и запускаем сервер Vice Link…";
                        await viceLink.Publish(request,allowed);
                        published=true;break;
                    }
                    using var response=await send(HttpMethod.Post,"game-rooms/open",request);
                    if(response.IsSuccessStatusCode){published=true;break;}
                    if(!verify||(int)response.StatusCode is not (425 or 429)){
                        status.Text="Публикация не подтверждена. Проверьте задание и обновите список комнат.";return;
                    }
                }
                if(DateTimeOffset.UtcNow>=deadline)
                {
                    status.Text=type switch{
                        "minecraft"=>"Не найден единственный доступный мир Java. Откройте его по LAN и закройте другие миры.",
                        "dota2"=>"Порт локального матча Dota 2 не подтверждён. Пригласите игроков в лобби и начните матч.",
                        _=>"Карта CS2 не подтверждена. Сверьте карту и настройки сервера, затем повторите создание без перезапуска."};
                    if(type=="cs2")steamHostPort=null;
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(4));
            }
        }
        finally{editor.IsEnabled=true;}
        if(!allowed()||!published)return;
        password.Text=gtaPrivatePassword.Text="";openGta.IsChecked=false;
        confirmHost.IsChecked=false;preparation=null;steamHostPort=null;
        await Refresh();
        if(!allowed())return;
        if(!allRooms.Any(r=>r.HostId==selfId&&r.Game==type&&r.Name==title)){
            status.Text="Комната отсутствует в каталоге. Проверьте состояние игры.";return;
        }
        if(current==Create)Navigate(Hosting);
        if(type=="gta6")await RefreshFriends();
        status.Text=type=="gta6"?(hostConnection.IsVisible?"Пригласите друзей и нажмите «Играть».":GtaRoomUnavailable(true)):
            verify?"Карта подтверждена сервером F5. Комната опубликована.":
            "Комната опубликована. Проверьте вход игроков в самой игре.";
    }

    /// <summary>Сверяет версию из ответа мира с выбором ведущего. Моды сверяются самими игроками.</summary>
    static GuestGamePreset AlignWorld(GuestGamePreset preset,string? actual)
    {
        var world=preset.Minecraft!;
        if(world.Version is {} wanted&&!MinecraftVersions.MatchesWorld(wanted,actual))
            throw new InvalidDataException("Версия открытого мира отличается от выбранной. Проверьте клиент и моды или выберите «Определить по миру LAN».");
        return world.Version==null&&GuestGamePresets.ValidMinecraftVersion(actual)
            ?preset with{Minecraft=world with{Version=actual}}:preset;
    }
}
