using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using F5.Shared;

// Fixed, read-only Source server query. No arbitrary payload, address or remote console.
internal static class Cs2RoomProbe {
    static readonly byte[] Request=[255,255,255,255,0x54,..Encoding.ASCII.GetBytes("Source Engine Query\0")];
    static bool Header(ReadOnlySpan<byte> b,byte type)=>b.Length>=5&&b[..4].SequenceEqual(new byte[]{255,255,255,255})&&b[4]==type;
    internal static bool Matches(ReadOnlySpan<byte> data,string map){
        if(!Header(data,0x49)||data.Length<20||data.Length>4096)return false;
        int offset=6;string[] fields=new string[4];
        for(int i=0;i<fields.Length;i++){
            int length=data[offset..].IndexOf((byte)0);
            if(length<0||length>512)return false;
            fields[i]=Encoding.UTF8.GetString(data.Slice(offset,length));offset+=length+1;
        }
        // App ID, players, maximum players, bots, server type, environment, visibility and VAC.
        if(data.Length-offset<9||BinaryPrimitives.ReadUInt16LittleEndian(data[offset..])!=730||
            !fields[1].Equals(map,StringComparison.OrdinalIgnoreCase)||data[offset+3]==0||
            data[offset+7]!=0)return false;
        // A2S_INFO verifies game, map and a non-password-protected response only.
        return true;
    }
    internal static async Task<bool> Check(string address,int port,string map,CancellationToken ct){
        if(!GuestLanGames.PrivateIPv4(address)||!GuestLanGames.Valid("cs2",port)||!GuestGamePresets.Maps().Contains(map))return false;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromSeconds(2));
        using var udp=new UdpClient(AddressFamily.InterNetwork);
        try{
            udp.Connect(IPAddress.Parse(address),port);
            await udp.SendAsync(Request.AsMemory(),limit.Token);
            var first=(await udp.ReceiveAsync(limit.Token)).Buffer;
            if(Header(first,0x41)&&first.Length==9){
                var challenge=new byte[Request.Length+4];Request.CopyTo(challenge,0);Array.Copy(first,5,challenge,Request.Length,4);
                await udp.SendAsync(challenge.AsMemory(),limit.Token);
                first=(await udp.ReceiveAsync(limit.Token)).Buffer;
            }
            return Matches(first,map);
        }catch(SocketException){return false;}catch(OperationCanceledException) when(!ct.IsCancellationRequested){return false;}
    }
    internal static void SelfTest(){
        byte[] response=[255,255,255,255,0x49,17,..Encoding.ASCII.GetBytes("Fixture\0de_mirage\0csgo\0Counter-Strike 2\0"),0xda,0x02,0,10,0,(byte)'l',(byte)'w',0,1,(byte)'1',0];
        if(!Matches(response,"de_mirage")||Matches(response,"de_dust2")||Matches(response[..8],"de_mirage")||
            Matches([255,255,255,255,0x41,0,0,0,0],"de_mirage")||Matches(response[..^5],"de_mirage"))
            throw new InvalidOperationException("CS2 query parser contract failed");
        var wrong=(byte[])response.Clone();wrong[^4]=1;
        if(Matches(wrong,"de_mirage"))throw new InvalidOperationException("Password protected response accepted");
        Console.WriteLine("PASS: bounded CS2 A2S_INFO parser, map, game and visibility checks");
    }
}
