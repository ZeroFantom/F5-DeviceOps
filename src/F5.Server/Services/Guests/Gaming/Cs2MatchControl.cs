using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using F5.Shared;

internal sealed record Cs2MatchRequest(string HostId,string Instance,string Action,string? Map,int? Value,string Password,bool Confirmed);
internal sealed record Cs2MatchResult(string State,string Action,string Detail,string? Map=null,DateTimeOffset? At=null);

// Source RCON over TCP. Only typed match actions; credentials and raw replies are never returned or persisted.
internal static class Cs2MatchControl {
    internal static string? Command(Cs2MatchRequest r)=>r.Action switch{
        "map" when r.Value==null&&GuestGamePresets.Maps().Contains(r.Map)=>"changelevel "+r.Map,
        "restart" when r.Map==null&&r.Value==null=>"mp_restartgame 1",
        "bots" when r.Map==null&&r.Value is >=0 and <=10=>"bot_quota "+r.Value.Value,
        "rounds" when r.Map==null&&r.Value is >=2 and <=60=>"mp_maxrounds "+r.Value.Value,
        "money" when r.Map==null&&r.Value is >=0 and <=16000=>"mp_startmoney "+r.Value.Value,
        "armor" when r.Map==null&&r.Value is >=0 and <=2=>"mp_free_armor "+r.Value.Value,
        _=>null
    };
    internal static bool ValidPassword(string? p)=>p is {Length:>=1 and <=128}&&p.All(c=>c is >= ' ' and <= '~');
    static byte[] Packet(int id,int type,string value){
        var bytes=Encoding.UTF8.GetBytes(value);
        try{
            var b=new byte[14+bytes.Length];BinaryPrimitives.WriteInt32LittleEndian(b,b.Length-4);
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4),id);BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(8),type);
            bytes.CopyTo(b,12);return b;
        }finally{CryptographicOperations.ZeroMemory(bytes);}
    }
    static async Task<(int Id,int Type)> Read(Stream stream,CancellationToken ct){
        var size=new byte[4];await stream.ReadExactlyAsync(size,ct);int count=BinaryPrimitives.ReadInt32LittleEndian(size);
        if(count is <10 or >4096)throw new InvalidDataException("RCON packet size");
        var b=new byte[count];await stream.ReadExactlyAsync(b,ct);
        try{
            if(b[^1]!=0||b[^2]!=0)throw new InvalidDataException("RCON packet terminator");
            return (BinaryPrimitives.ReadInt32LittleEndian(b),BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(4)));
        }finally{CryptographicOperations.ZeroMemory(b);}
    }
    internal static async Task<Cs2MatchResult> Run(string address,int port,Cs2MatchRequest req,CancellationToken ct){
        var command=Command(req);
        if(command==null||!ValidPassword(req.Password)||!GuestLanGames.PrivateIPv4(address)||!GuestLanGames.Valid("cs2",port))
            return new("rejected",req.Action,"Недопустимая команда или адрес.");
        bool attempted=false;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromSeconds(6));
        using var tcp=new TcpClient(AddressFamily.InterNetwork);
        try{
            await tcp.ConnectAsync(IPAddress.Parse(address),port,limit.Token);
            using var stream=tcp.GetStream();
            var auth=Packet(11,3,req.Password);
            try{await stream.WriteAsync(auth,limit.Token);}finally{CryptographicOperations.ZeroMemory(auth);}
            bool authorized=false;
            for(int i=0;i<4;i++){
                var reply=await Read(stream,limit.Token);
                if(reply.Id==-1)return new("auth-failed",req.Action,"Игровой сервер отклонил RCON-пароль.");
                if(reply.Id==11&&reply.Type==2){authorized=true;break;}
                if(reply.Id!=11||reply.Type!=0)break;
            }
            if(!authorized)return new("unavailable",req.Action,"RCON не подтвердил авторизацию.");
            // Never resend an operation, even if the response is lost.
            attempted=true;await stream.WriteAsync(Packet(12,2,command),limit.Token);
            for(int i=0;i<4;i++){
                var reply=await Read(stream,limit.Token);
                if(reply.Id==12&&reply.Type==0)return new("sent",req.Action,"Ответ RCON получен; изменение параметра ещё не проверено.");
            }
            return new("uncertain",req.Action,"Команда могла выполниться; проверьте матч перед повтором.");
        }catch(Exception e) when(e is IOException or SocketException or OperationCanceledException or InvalidDataException){
            return attempted?new("uncertain",req.Action,"Связь прервалась после начала отправки. Не повторяйте без проверки."):new("unavailable",req.Action,"Не удалось подключиться к RCON. Проверьте настройки игрового сервера.");
        }
    }
    internal static void SelfTest(){
        var r=new Cs2MatchRequest("host","instance","map","de_mirage",null,"test",true);
        if(Command(r)!="changelevel de_mirage"||Command(r with{Map="de_mirage;quit"})!=null||
            Command(r with{Action="restart",Map=null})!="mp_restartgame 1"||
            Command(r with{Action="bots",Map=null,Value=11})!=null||
            Command(r with{Action="rounds",Map=null,Value=24})!="mp_maxrounds 24"||
            Command(r with{Action="quit",Map=null})!=null||ValidPassword("a\0b"))throw new InvalidOperationException("CS2 match commands");
        var packet=Packet(12,2,"mp_restartgame 1");
        if(BinaryPrimitives.ReadInt32LittleEndian(packet)!=packet.Length-4||
            BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(4))!=12||packet[^1]!=0||packet[^2]!=0)throw new InvalidOperationException("RCON frame");
        using var stream=new MemoryStream(packet);
        if(Read(stream,default).GetAwaiter().GetResult()!=(12,2))throw new InvalidOperationException("RCON frame read");
        Console.WriteLine("PASS: fixed CS2 match actions, RCON frames and rejection of arbitrary commands");
    }
}
