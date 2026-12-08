using System.Net;
using System.Net.Sockets;
namespace F5.Shared;
public static class GuestLanGames {
    public static bool PrivateIPv4(string? value)=>IPAddress.TryParse(value,out var a)&&a.AddressFamily==AddressFamily.InterNetwork&&a.ToString()==value&&a.GetAddressBytes() is [var first,var second,_,var last]&&last is >0 and <255&&(first==10||first==172&&second is >=16 and <=31||first==192&&second==168);
    public static bool Valid(string? game,int port)=>game switch{"cs2"=>port is >=27015 and <=27050,"minecraft"=>port is >=1024 and <=65535,_=>false};
    public static string Label(string game)=>game=="cs2"?"Counter-Strike 2":"Minecraft Java";
    public static string? Instruction(string game,string address,int port){
        if(!PrivateIPv4(address)||!Valid(game,port))return null;
        return game=="cs2"?"Откройте консоль CS2 и введите: connect "+address+":"+port:"В Minecraft Java откройте «Сетевая игра» → «Прямое подключение» и введите "+address+":"+port+". Версия игры и моды должны совпадать.";
    }
    public static void SelfTest(){
        if(!PrivateIPv4("192.168.1.20")||PrivateIPv4("127.0.0.1")||PrivateIPv4("8.8.8.8")||PrivateIPv4("192.168.1.1;quit")||Instruction("cs2","192.168.1.20",27015)!="Откройте консоль CS2 и введите: connect 192.168.1.20:27015"||Instruction("minecraft","192.168.1.20",22)!=null)throw new InvalidOperationException("Guest LAN address contract failed");
    }
}
public sealed record GuestLanOpen(string Game,int Port,string[] LocalAddresses,bool Confirmed,string? Name=null,string? Password=null,GuestGamePreset? Preset=null);
public sealed record GuestLanInviteRequest(string HostId,string[] TargetIds,bool Confirmed);
public sealed record GuestLanNames(string[] Names,bool Confirmed);
public sealed record GuestLanDecision(bool Accept,bool Confirmed);
public sealed record GuestLanRoomView(string HostId,string HostName,string Game,DateTimeOffset Expires,string Name="",bool Locked=false,GuestGamePreset? Preset=null);
public sealed record GuestLanInvitation(string Id,string HostName,string Game,DateTimeOffset Expires);
public sealed record GuestLanJoin(string Game,string Address,int Port);

public sealed record GuestLanJoinRequest(string HostId,string? Password,bool Confirmed);
