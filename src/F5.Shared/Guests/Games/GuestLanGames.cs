using System.Text.Json.Serialization;
using System.Net;
using System.Net.Sockets;
namespace F5.Shared;
/// <summary>Согласует допустимые адреса, порты и инструкции подключения между сервером клуба и гостевым агентом.</summary>
public static class GuestLanGames {
    /// <summary>Фиксированный порт комнаты GTA 6 для Vice Link.</summary>
    public const int ViceLinkPort=27460;
    // Loopback is only for a host joining its own dedicated process. Guest
    // endpoints still have to pass PrivateIPv4 and the fixed port check.
    /// <summary>Локальный адрес для подключения ведущего к серверу на своём ПК.</summary>
    public const string ViceLinkLocalAddress="127.0.0.1:27460";
    /// <summary>Подсказка ведущему для входа в собственную комнату GTA 6.</summary>
    public static string ViceLinkHostInstruction=>ViceLinkJoin(ViceLinkLocalAddress);
    /// <summary>Показывается после подтверждения запуска и повторной проверки комнаты, без адреса и пароля.</summary>
    public static string ViceLinkGuidance => ViceLinkJoin(null);

    /// <summary>Названия пунктов совпадают с меню клиента. Для клубного адреса используется прямой вход вручную.</summary>
    static string ViceLinkJoin(string? endpoint){
        var nickname=ViceLinkEdition.Russian?"Настройки → Имя игрока":"Settings → Player Name";
        var intro=endpoint==null?"В игре нажмите F11.":$"В GTA 6 нажмите F11 и укажите ник в {nickname}.";
        var address=endpoint??"адрес комнаты";
        var manual=ViceLinkEdition.Russian
            ?$"«Войти по ссылке» (Online → Join by Link). Вставьте {address} в «Ссылка или адрес» (Ctrl+V), введите пароль и нажмите «Подключиться» (Connect)."
            :$"Online → Join by Link. Вставьте {address} в Link or Address (Ctrl+V), введите пароль в Password и нажмите Connect.";
        return $"{intro} Откройте {ViceLinkBrowser}, выберите сервер F5 Club и введите пароль. Если сервер не виден, попробуйте другой способ входа (не проверен) — {manual}";
    }

    static string ViceLinkBrowser => ViceLinkEdition.Russian
        ?"«Сетевая игра» → «Список серверов» → «В моей сети» (Online → Server Browser → On my network)"
        :"Online → Server Browser → On my network";

    /// <summary>Открытый каталог GTA не снимает защиту транспорта: нужен явный современный признак и точный экземпляр комнаты.</summary>
    public static bool OpenGtaRoom(GuestLanRoomView room)=>room.Game=="gta6"&&room.Locked&&room.OpenToClub&&Guid.TryParseExact(room.RoomInstance,"N",out var instance)&&instance!=Guid.Empty;
    /// <summary>Разделяет видимость комнаты для гостей клуба и пароль транспорта Vice Link.</summary>
    public static bool OpenAdmission(GuestLanRoomView room)=>room.Game=="gta6"?OpenGtaRoom(room):!room.Locked;

    /// <summary>Проверяет длину пароля Vice Link, допустимые символы и наличие трёх групп символов.</summary>
    public static bool ValidGtaPassword(string? password){
        if(password is not {Length:>=12 and <=32}||password.Trim()!=password||
           password.Any(c=>c is <' ' or >'~' or ';'))return false;
        int groups=(password.Any(char.IsAsciiLetterUpper)?1:0)+(password.Any(char.IsAsciiLetterLower)?1:0)+
            (password.Any(char.IsAsciiDigit)?1:0)+(password.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!=' ')?1:0);
        return groups>=3;
    }
    /// <summary>Принимает каноническую запись частного IPv4 с последним октетом от 1 до 254.</summary>
    public static bool PrivateIPv4(string? value)=>IPAddress.TryParse(value,out var a)&&a.AddressFamily==AddressFamily.InterNetwork&&a.ToString()==value&&a.GetAddressBytes() is [var first,var second,_,var last]&&last is >0 and <255&&(first==10||first==172&&second is >=16 and <=31||first==192&&second==168);
    /// <summary>Проверяет порт по диапазону выбранной игры. Для GTA 6 допустим только порт Vice Link.</summary>
    public static bool Valid(string? game,int port)=>game switch{"cs2" or "dota2"=>port is >=27015 and <=27050,"minecraft"=>port is >=1024 and <=65535,"gta6"=>port==ViceLinkPort,_=>false};
    /// <summary>Возвращает название игры для списка комнат и приглашений.</summary>
    public static string Label(string game)=>game switch{"cs2"=>"Counter-Strike 2","dota2"=>"Dota 2","minecraft"=>"Minecraft Java","gta6"=>"GTA 6 · Vice Link",_=>"Неизвестная игра"};
    /// <summary>Проверяет, входит ли длительность комнаты в список разрешённых интервалов.</summary>
    public static bool ValidDuration(int minutes)=>minutes is 15 or 30 or 60 or 120;
    /// <summary>Готовит команду консоли или адрес для копирования. Возвращает null при недопустимом адресе или порте.</summary>
    public static string? ConnectText(string game,string address,int port)=>!PrivateIPv4(address)||!Valid(game,port)?null:game is "cs2" or "dota2"?"connect "+address+":"+port:address+":"+port;
    /// <summary>Подсказывает шаги гостю без показа адреса. Реквизиты копируются отдельно после разрешённого подключения.</summary>
    public static string? PlayerSteps(string game)=>game switch{
        "cs2"=>"Если CS2 уже открыта или Steam не подключил вас, скопируйте команду и вставьте её в консоль CS2 (Ctrl+V). Проверьте карту и игроков в игре.",
        "minecraft"=>"Откройте Minecraft Java в своей версии. Выберите «Сетевая игра» → «Прямое подключение». Скопируйте адрес и вставьте его (Ctrl+V). Версии игры и моды должны совпадать.",
        "dota2"=>"Откройте Dota 2 через Steam. До начала матча примите приглашение в лобби Dota 2. Пароль F5 защищает только адрес в каталоге. Только если хост создал локальный сервер с прямым входом, скопируйте команду в консоль.",
        "gta6"=>$"Для игры по сети клуб должен включить Vice Link. Запустите GTA 6. {ViceLinkGuidance} Если F11 не открыл меню, Vice Link не готов.",
        _=>null};

    /// <summary>Выбирает инструкцию для конкретной игры после проверки адреса и порта ведущего.</summary>
    public static string? Instruction(string game,string address,int port){
        if(!PrivateIPv4(address)||!Valid(game,port))return null;
        if(game=="gta6")return ViceLinkJoin(address+":"+port);
        return game=="dota2"?"В Dota 2 войдите в Steam, откройте консоль и, если локальный сервер допускает прямое подключение, введите: connect "+address+":"+port+". Если не получается, присоединитесь через лобби игры. Версии игры должны совпадать.":game=="cs2"?"Откройте консоль CS2 и введите: connect "+address+":"+port:"В Minecraft Java откройте «Сетевая игра» → «Прямое подключение» и введите "+address+":"+port+". Версия игры и моды должны совпадать.";
    }
    /// <summary>Проверяет фильтр частных адресов, ограничения портов, пароли и подсказки для входа в комнату.</summary>
    public static void SelfTest(){
        if(!ValidGtaPassword("FixtUre-7426")||ValidGtaPassword(null)||ValidGtaPassword("Fixture-12")||
           ValidGtaPassword("Fixture;7426")||ValidGtaPassword("aaaaaaaaaaaaa")||ValidGtaPassword("пароль-ABC-98765"))
            throw new InvalidOperationException("Vice Link password contract");
        if(!Valid("gta6",27460)||Valid("gta6",27015)||ConnectText("gta6","192.168.1.20",27460)!="192.168.1.20:27460"||
           Instruction("gta6","127.0.0.1",27460)!=null||Instruction("gta6","8.8.8.8",27460)!=null||
           Instruction("gta6","192.168.1.20",27460)?.Contains("Online → Join by Link")!=true||
           !ViceLinkGuidance.Contains("F11")||!ViceLinkBrowser.Contains("Server Browser")||
           ViceLinkGuidance.Contains("Войти по ссылке")!=ViceLinkEdition.Russian||
           ViceLinkBrowser.Contains("Список серверов")!=ViceLinkEdition.Russian||
           !ViceLinkHostInstruction.Contains(ViceLinkLocalAddress))throw new InvalidOperationException("Vice Link endpoint contract");
        if(!PrivateIPv4("192.168.1.20")||PrivateIPv4("127.0.0.1")||PrivateIPv4("8.8.8.8")||PrivateIPv4("192.168.1.1;quit")||Instruction("cs2","192.168.1.20",27015)!="Откройте консоль CS2 и введите: connect 192.168.1.20:27015"||Instruction("minecraft","192.168.1.20",22)!=null||ConnectText("dota2","192.168.1.20",27015)!="connect 192.168.1.20:27015"||ConnectText("dota2","8.8.8.8",27015)!=null||ValidDuration(121))throw new InvalidOperationException("Guest LAN address contract failed");
    }
}
/// <summary>Запрос ведущего на открытие комнаты; явный OpenToClub для GTA сохраняет пароль транспорта и разрешает активным гостям клуба запросить его.</summary>
public sealed record GuestLanOpen(string Game,int Port,string[] LocalAddresses,bool Confirmed,string? Name=null,string? Password=null,GuestGamePreset? Preset=null,int DurationMinutes=15,string? PlanId=null,bool VerifyServer=false,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool OpenToClub=false);
/// <summary>Запрос на отправку приглашений выбранным участникам от имени ведущего комнаты.</summary>
public sealed record GuestLanInviteRequest(string HostId,string[] TargetIds,bool Confirmed);
/// <summary>Список имён для адресации приглашений с признаком подтверждения отправки.</summary>
public sealed record GuestLanNames(string[] Names,bool Confirmed);
/// <summary>Ответ гостя на приглашение с отдельным признаком подтверждения решения.</summary>
public sealed record GuestLanDecision(bool Accept,bool Confirmed);
/// <summary>Карточка комнаты без адресов и паролей; Locked описывает защиту, OpenToClub — явный допуск, RoomInstance — непрозрачный идентификатор объявления.</summary>
public sealed record GuestLanRoomView(string HostId,string HostName,string Game,DateTimeOffset Expires,string Name="",bool Locked=false,GuestGamePreset? Preset=null,GuestLanMember[]? Members=null,GuestLanTeamView[]? Teams=null,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool OpenToClub=false,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? RoomInstance=null);
/// <summary>Отображаемое имя станции и её статус участия в комнате.</summary>
public sealed record GuestLanMember(string Station,string State);
/// <summary>Подтверждение входа или выхода гостя по квитанции подключения.</summary>
public sealed record GuestLanAttendanceUpdate(string Receipt,bool Joined,bool Confirmed);
/// <summary>Приглашение с именем ведущего, сроком действия и сведениями о назначенной команде.</summary>
public sealed record GuestLanInvitation(string Id,string HostName,string Game,DateTimeOffset Expires,string? HostId=null,string? RoomName=null,bool Locked=false,string? Team=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool ViceLinkFriend=false);
/// <summary>Станция, которую гость может выбрать для приглашения в локальную игру.</summary>
public sealed record GuestLanPeer(string Id,string Station);
/// <summary>Снимок игрового лобби конкретного гостя с комнатами, приглашениями и планом подготовки.</summary>
public sealed record GuestLanLobby(string SelfId,GuestLanRoomView[] Rooms,GuestLanInvitation[] Invitations,GuestLanPeer[] Peers,GuestLanChatRoom[]? ChatRooms=null,GuestLanInviteStatus[]? Outgoing=null,GuestLanHostPlan? Preparation=null,bool? ViceLinkEnabled=null);
/// <summary>Состояние исходящего приглашения для одной станции.</summary>
public sealed record GuestLanInviteStatus(string TargetId,string Station,string State,DateTimeOffset? Expires=null);
/// <summary>Комната чата, связанная с ведущим локальной игры.</summary>
public sealed record GuestLanChatRoom(string HostId,string Name);
/// <summary>Сообщение чата комнаты с идентификатором, станцией отправителя и временем отправки.</summary>
public sealed record GuestLanChatMessage(string Id,string Station,string Text,DateTimeOffset At){
    /// <summary>Сервер сопоставил отправителя с запрашивающей станцией. Старые серверы не подтверждают авторство.</summary>
    public bool FromThisStation {get;init;}
}
/// <summary>Текст, который участник отправляет в чат своей комнаты.</summary>
public sealed record GuestLanChatSend(string Text);
/// <summary>Подтверждённый выбор адресатов приглашения в игровую комнату.</summary>
public sealed record GuestLanPeerInvite(string[] TargetIds,bool Confirmed);
/// <summary>Реквизиты только допущенному гостю; личный пароль приглашения и пароль открытого GTA с экземпляром комнаты — разные необязательные ответы, не записывать в журнал.</summary>
public sealed record GuestLanJoin(string Game,string Address,int Port,string? Receipt=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ViceLinkPassword=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? OpenTransportPassword=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? RoomInstance=null);

/// <summary>Запрос гостя на вход в комнату конкретного ведущего с паролем для закрытой игры.</summary>
public sealed record GuestLanJoinRequest(string HostId,string? Password,bool Confirmed,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool OpenToClub=false,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? RoomInstance=null);

/// <summary>Запрос на продление времени доступности комнаты.</summary>
public sealed record GuestLanExtend(int DurationMinutes,bool Confirmed);

/// <summary>Параметры подготовки матча с выбранным ведущим, составом участников и режимом запуска.</summary>
public sealed record GuestLanPrepare(string HostId,string Game,string Name,int Port,int DurationMinutes,GuestGamePreset Preset,string[] TargetIds,bool Confirmed,bool AutoStart=false,GuestLanTeamAssignment[]? Teams=null,bool AutoPort=false);
/// <summary>План запуска игры, который станция ведущего может принять до истечения срока действия.</summary>
public sealed record GuestLanHostPlan(string Id,string HostId,string Game,string Name,int Port,int DurationMinutes,GuestGamePreset Preset,string[] TargetIds,DateTimeOffset Expires,bool AutoStart=false,GuestLanTeamAssignment[]? Teams=null,bool AutoPort=false);
/// <summary>Действие администратора над комнатой или конкретным планом подготовки.</summary>
public sealed record GuestLanAdminAction(string HostId,string Action,bool Confirmed,string? PlanId=null);

/// <summary>Сообщение станции о действии по запуску игры для указанного плана.</summary>
public sealed record GuestLanLaunchReport(string PlanId,string Action);

/// <summary>Назначение станции в одну из двух команд при подготовке матча.</summary>
public sealed record GuestLanTeamAssignment(string StationId,string Team);
/// <summary>Сведения о команде участника с отображаемым именем станции.</summary>
public sealed record GuestLanTeamView(string StationId,string Station,string Team);
/// <summary>Общие правила состава и названий команд в CS2 и Dota 2.</summary>
public static class GuestLanTeams {
    /// <summary>Проверяет, что команда указана только для ведущего или приглашённой станции и назначена не более одного раза.</summary>
    public static bool Valid(string game,string host,string[] targets,GuestLanTeamAssignment[]? teams){
        if(teams==null||teams.Length==0)return true;
        if(game is not ("cs2" or "dota2")||teams.Length>targets.Length+1)return false;
        var ids=targets.Append(host).ToHashSet(StringComparer.Ordinal);
        return teams.All(t=>t!=null&&ids.Contains(t.StationId)&&t.Team is "a" or "b")&&teams.Select(t=>t.StationId).Distinct(StringComparer.Ordinal).Count()==teams.Length;
    }
    /// <summary>Возвращает название стороны в выбранной игре или пустую строку для неназначенной команды.</summary>
    public static string Label(string game,string? team)=>team switch{"a"=>game=="cs2"?"T / Террористы":game=="dota2"?"Radiant":"Команда A","b"=>game=="cs2"?"CT / Спецназ":game=="dota2"?"Dire":"Команда B",_=>""};
    /// <summary>Проверяет допустимые стороны, принадлежность участников комнате и отказ при повторном назначении станции.</summary>
    public static void SelfTest(){
        if(!Valid("cs2","h",["p"],[new("h","a"),new("p","b")])||Valid("minecraft","h",[],[new("h","a")])||
            Valid("cs2","h",[],[new("x","a")])||Valid("cs2","h",["p"],[new("p","a"),new("p","b")])||Valid("cs2","h",[],[new("h","z")]))throw new InvalidOperationException("Team assignment contract");
    }
}
