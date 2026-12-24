using System.Text.Json.Serialization;
using System.Net;
using System.Net.Sockets;
namespace F5.Shared;
public static class GuestLanGames {
    public const int ViceLinkPort=27460;
    // Loopback is only for a host joining its own dedicated process. Guest
    // endpoints still have to pass PrivateIPv4 and the fixed port check.
    public const string ViceLinkLocalAddress="127.0.0.1:27460";
    public static string ViceLinkHostInstruction=>ViceLinkJoin(ViceLinkLocalAddress);
    static string ViceLinkJoin(string endpoint)=>
        $"В GTA 6 нажмите F11 и укажите ник в Settings → Player Name.\nОткройте Online → Join by Link. Вставьте {endpoint} в Link or Address (Ctrl+V). Введите пароль комнаты в Password. Нажмите Connect.";

    public static bool ValidGtaPassword(string? password){
        if(password is not {Length:>=12 and <=32}||password.Trim()!=password||
           password.Any(c=>c is <' ' or >'~' or ';'))return false;
        int groups=(password.Any(char.IsAsciiLetterUpper)?1:0)+(password.Any(char.IsAsciiLetterLower)?1:0)+
            (password.Any(char.IsAsciiDigit)?1:0)+(password.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!=' ')?1:0);
        return groups>=3;
    }
    public static bool PrivateIPv4(string? value)=>IPAddress.TryParse(value,out var a)&&a.AddressFamily==AddressFamily.InterNetwork&&a.ToString()==value&&a.GetAddressBytes() is [var first,var second,_,var last]&&last is >0 and <255&&(first==10||first==172&&second is >=16 and <=31||first==192&&second==168);
    public static bool Valid(string? game,int port)=>game switch{"cs2" or "dota2"=>port is >=27015 and <=27050,"minecraft"=>port is >=1024 and <=65535,"gta6"=>port==ViceLinkPort,_=>false};
    public static string Label(string game)=>game switch{"cs2"=>"Counter-Strike 2","dota2"=>"Dota 2","minecraft"=>"Minecraft Java","gta6"=>"GTA 6 · Vice Link",_=>"Неизвестная игра"};
    public static bool ValidDuration(int minutes)=>minutes is 15 or 30 or 60 or 120;
    public static string? ConnectText(string game,string address,int port)=>!PrivateIPv4(address)||!Valid(game,port)?null:game is "cs2" or "dota2"?"connect "+address+":"+port:address+":"+port;
    public static string? Instruction(string game,string address,int port){
        if(!PrivateIPv4(address)||!Valid(game,port))return null;
        if(game=="gta6")return ViceLinkJoin(address+":"+port);
        return game=="dota2"?"В Dota 2 войдите в Steam, откройте консоль и, если локальный сервер допускает прямое подключение, введите: connect "+address+":"+port+". Если не получается, присоединитесь через лобби игры. Версии игры должны совпадать.":game=="cs2"?"Откройте консоль CS2 и введите: connect "+address+":"+port:"В Minecraft Java откройте «Сетевая игра» → «Прямое подключение» и введите "+address+":"+port+". Версия игры и моды должны совпадать.";
    }
    public static void SelfTest(){
        if(!ValidGtaPassword("FixtUre-7426")||ValidGtaPassword(null)||ValidGtaPassword("Fixture-12")||
           ValidGtaPassword("Fixture;7426")||ValidGtaPassword("aaaaaaaaaaaaa")||ValidGtaPassword("пароль-ABC-98765"))
            throw new InvalidOperationException("Vice Link password contract");
        if(!Valid("gta6",27460)||Valid("gta6",27015)||ConnectText("gta6","192.168.1.20",27460)!="192.168.1.20:27460"||
           Instruction("gta6","127.0.0.1",27460)!=null||Instruction("gta6","8.8.8.8",27460)!=null||
           Instruction("gta6","192.168.1.20",27460)?.Contains("Online → Join by Link")!=true||
           !ViceLinkHostInstruction.Contains(ViceLinkLocalAddress))throw new InvalidOperationException("Vice Link endpoint contract");
        if(!PrivateIPv4("192.168.1.20")||PrivateIPv4("127.0.0.1")||PrivateIPv4("8.8.8.8")||PrivateIPv4("192.168.1.1;quit")||Instruction("cs2","192.168.1.20",27015)!="Откройте консоль CS2 и введите: connect 192.168.1.20:27015"||Instruction("minecraft","192.168.1.20",22)!=null||ConnectText("dota2","192.168.1.20",27015)!="connect 192.168.1.20:27015"||ConnectText("dota2","8.8.8.8",27015)!=null||ValidDuration(121))throw new InvalidOperationException("Guest LAN address contract failed");
    }
}
public sealed record GuestLanOpen(string Game,int Port,string[] LocalAddresses,bool Confirmed,string? Name=null,string? Password=null,GuestGamePreset? Preset=null,int DurationMinutes=15,string? PlanId=null,bool VerifyServer=false);
public sealed record GuestLanInviteRequest(string HostId,string[] TargetIds,bool Confirmed);
public sealed record GuestLanNames(string[] Names,bool Confirmed);
public sealed record GuestLanDecision(bool Accept,bool Confirmed);
public sealed record GuestLanRoomView(string HostId,string HostName,string Game,DateTimeOffset Expires,string Name="",bool Locked=false,GuestGamePreset? Preset=null,GuestLanMember[]? Members=null,GuestLanTeamView[]? Teams=null);
public sealed record GuestLanMember(string Station,string State);
public sealed record GuestLanAttendanceUpdate(string Receipt,bool Joined,bool Confirmed);
public sealed record GuestLanInvitation(string Id,string HostName,string Game,DateTimeOffset Expires,string? HostId=null,string? RoomName=null,bool Locked=false,string? Team=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool ViceLinkFriend=false);
public sealed record GuestLanPeer(string Id,string Station);
public sealed record GuestLanLobby(string SelfId,GuestLanRoomView[] Rooms,GuestLanInvitation[] Invitations,GuestLanPeer[] Peers,GuestLanChatRoom[]? ChatRooms=null,GuestLanInviteStatus[]? Outgoing=null,GuestLanHostPlan? Preparation=null);
public sealed record GuestLanInviteStatus(string TargetId,string Station,string State,DateTimeOffset? Expires=null);
public sealed record GuestLanChatRoom(string HostId,string Name);
public sealed record GuestLanChatMessage(string Id,string Station,string Text,DateTimeOffset At);
public sealed record GuestLanChatSend(string Text);
public sealed record GuestLanPeerInvite(string[] TargetIds,bool Confirmed);
public sealed record GuestLanJoin(string Game,string Address,int Port,string? Receipt=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ViceLinkPassword=null);

public sealed record GuestLanJoinRequest(string HostId,string? Password,bool Confirmed);

public sealed record GuestLanExtend(int DurationMinutes,bool Confirmed);

public sealed record GuestLanPrepare(string HostId,string Game,string Name,int Port,int DurationMinutes,GuestGamePreset Preset,string[] TargetIds,bool Confirmed,bool AutoStart=false,GuestLanTeamAssignment[]? Teams=null);
public sealed record GuestLanHostPlan(string Id,string HostId,string Game,string Name,int Port,int DurationMinutes,GuestGamePreset Preset,string[] TargetIds,DateTimeOffset Expires,bool AutoStart=false,GuestLanTeamAssignment[]? Teams=null);
public sealed record GuestLanAdminAction(string HostId,string Action,bool Confirmed,string? PlanId=null);

public sealed record GuestLanLaunchReport(string PlanId,string Action);

public sealed record GuestLanTeamAssignment(string StationId,string Team);
public sealed record GuestLanTeamView(string StationId,string Station,string Team);
public static class GuestLanTeams {
    public static bool Valid(string game,string host,string[] targets,GuestLanTeamAssignment[]? teams){
        if(teams==null||teams.Length==0)return true;
        if(game is not ("cs2" or "dota2")||teams.Length>targets.Length+1)return false;
        var ids=targets.Append(host).ToHashSet(StringComparer.Ordinal);
        return teams.All(t=>t!=null&&ids.Contains(t.StationId)&&t.Team is "a" or "b")&&teams.Select(t=>t.StationId).Distinct(StringComparer.Ordinal).Count()==teams.Length;
    }
    public static string Label(string game,string? team)=>team switch{"a"=>game=="cs2"?"T / Террористы":game=="dota2"?"Radiant":"Команда A","b"=>game=="cs2"?"CT / Спецназ":game=="dota2"?"Dire":"Команда B",_=>""};
    public static void SelfTest(){
        if(!Valid("cs2","h",["p"],[new("h","a"),new("p","b")])||Valid("minecraft","h",[],[new("h","a")])||
            Valid("cs2","h",[],[new("x","a")])||Valid("cs2","h",["p"],[new("p","a"),new("p","b")])||Valid("cs2","h",[],[new("h","z")]))throw new InvalidOperationException("Team assignment contract");
    }
}
