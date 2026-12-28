using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal;

internal static class MinecraftProbe {
    // Java Edition Server List Ping. Protocol -1 requests status without joining the world.
    static readonly byte[] StatusRequest=[19,0,255,255,255,255,15,9,108,111,99,97,108,104,111,115,116,99,221,1,1,0];
    internal static async Task<MinecraftStatus?> Observe(CancellationToken ct,int port=25565){
        if(!GuestLanGames.Valid("minecraft",port))return null;
        try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            using var socket=new TcpClient();
            await socket.ConnectAsync(IPAddress.Loopback,port,timeout.Token);
            using var stream=socket.GetStream();
            var request=StatusRequest.ToArray();
            request[^5]=(byte)(port>>8);
            request[^4]=(byte)port;
            await stream.WriteAsync(request,timeout.Token);
            return await ReadStatus(stream,timeout.Token);
        }catch(Exception) when(!ct.IsCancellationRequested){return null;}
    }
    internal static async Task SelfTest(){
        GuestRoomPort.SelfTest();
        var payload="""{"version":{"name":"1.21"},"players":{"online":2,"max":10}}"""u8.ToArray();
        using var packet=new MemoryStream([(byte)(payload.Length+2),0,(byte)payload.Length,..payload]);
        if(await ReadStatus(packet,CancellationToken.None)!=new MinecraftStatus("1.21",2,10))throw new InvalidDataException("Minecraft status fixture");
        packet.Position=1;packet.WriteByte(1);packet.Position=0;
        if(await ReadStatus(packet,CancellationToken.None)!=null)throw new InvalidDataException("Unexpected Minecraft packet accepted");
        if(StatusRequest[0]!=StatusRequest.Length-3||StatusRequest[^3]!=1||StatusRequest[^2]!=1||StatusRequest[^1]!=0)throw new InvalidDataException("Minecraft handshake fixture");
    }
    static async Task<int> ReadLength(Stream stream,CancellationToken ct){
        int value=0;
        var b=new byte[1];
        for(int shift=0;shift<=14;shift+=7){
            await stream.ReadExactlyAsync(b,ct);
            value|=(b[0]&127)<<shift;
            if((b[0]&128)==0)return value;
        }
        throw new InvalidDataException("Minecraft status length");
    }
    internal static async Task<MinecraftStatus?> ReadStatus(Stream stream,CancellationToken ct){
        int size=await ReadLength(stream,ct);
        if(size is <3 or >65536)return null;
        var packet=new byte[size];
        await stream.ReadExactlyAsync(packet,ct);
        using var body=new MemoryStream(packet,false);
        if(body.ReadByte()!=0)return null;
        int length=await ReadLength(body,ct);
        if(length!=body.Length-body.Position)return null;
        using var doc=JsonDocument.Parse(packet.AsMemory((int)body.Position,length),new JsonDocumentOptions{MaxDepth=20});
        var version=doc.RootElement.GetProperty("version").GetProperty("name").GetString();
        var players=doc.RootElement.GetProperty("players");
        int online=players.GetProperty("online").GetInt32(),max=players.GetProperty("max").GetInt32();
        return version is {Length:>0 and <=64}&&!version.Any(char.IsControl)&&max is >0 and <=10000&&online>=0&&online<=max?new(version,online,max):null;
    }
}
