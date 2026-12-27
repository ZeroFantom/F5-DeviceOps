using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using F5.Shared;
namespace F5.AgentInternal;
internal static partial class OpenRgbSdk {
    const uint Protocol=4;
    static readonly byte[] SessionKey=RandomNumberGenerator.GetBytes(32);
    internal static string Target(string identity)=>Convert.ToHexString(HMACSHA256.HashData(SessionKey,Encoding.UTF8.GetBytes(identity)));
    internal sealed record Device(int Index,string Identity,OpenRgbDevice Public,uint[] Colors,string? Firmware=null,string? SerialCandidate=null,bool CanSelectDirect=false);
    static string Safe(string s)=>new string(s.Where(c=>!char.IsControl(c)).Take(160).ToArray());
    static uint U32(byte[] a,int i=0)=>BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(i,4));
    static byte[] Word(uint n){var b=new byte[4];BinaryPrimitives.WriteUInt32LittleEndian(b,n);return b;}
    static async Task Send(Stream stream,uint device,uint packet,byte[] body,CancellationToken ct){
        var h=new byte[16];"ORGB"u8.CopyTo(h);BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(4),device);BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(8),packet);BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(12),(uint)body.Length);
        await stream.WriteAsync(h,ct);await stream.WriteAsync(body,ct);
    }
    static async Task<byte[]> Query(Stream stream,uint device,uint packet,byte[] request,CancellationToken ct){
        await Send(stream,device,packet,request,ct);
        var h=new byte[16];await stream.ReadExactlyAsync(h,ct);
        if(!h.AsSpan(0,4).SequenceEqual("ORGB"u8)||U32(h,4)!=device||U32(h,8)!=packet||U32(h,12)>1048576)throw new InvalidDataException("OpenRGB: неожиданный ответ или изменение списка устройств");
        var data=new byte[(int)U32(h,12)];await stream.ReadExactlyAsync(data,ct);return data;
    }
    static async Task Init(Stream s,CancellationToken ct){
        var version=await Query(s,0,40,Word(Protocol),ct);
        if(version.Length!=4||U32(version)<Protocol||U32(version)>6)throw new InvalidDataException("OpenRGB: неподдерживаемая версия SDK");
        await Send(s,0,50,Encoding.UTF8.GetBytes("F5 DeviceOps\0"),ct);
    }
    static async Task<Device[]> Enumerate(Stream s,CancellationToken ct){
        var count=await Query(s,0,0,[],ct);if(count.Length!=4||U32(count)>32)throw new InvalidDataException("OpenRGB: лимит устройств");
        var list=new List<Device>();for(uint i=0;i<U32(count);i++)list.Add(Parse((int)i,await Query(s,i,1,Word(Protocol),ct)));return list.ToArray();
    }
    static void Skip(BinaryReader r,int n){if(n<0||n>r.BaseStream.Length-r.BaseStream.Position)throw new InvalidDataException("OpenRGB: повреждённое описание");r.BaseStream.Position+=n;}
    static string Str(BinaryReader r){int n=r.ReadUInt16();if(n is <1 or >4096)throw new InvalidDataException("OpenRGB: длина строки");var b=r.ReadBytes(n);if(b.Length!=n||b[^1]!=0)throw new InvalidDataException("OpenRGB: строка");return Encoding.UTF8.GetString(b,0,n-1);}
    static int Count(BinaryReader r,int max){int n=r.ReadUInt16();if(n>max)throw new InvalidDataException("OpenRGB: лимит элементов");return n;}
    internal static Device Parse(int index,byte[] data){
        using var r=new BinaryReader(new MemoryStream(data));
        if(r.ReadUInt32()!=data.Length)throw new InvalidDataException("OpenRGB: размер описания");
        int type=r.ReadInt32();string name=Str(r),vendor=Str(r);_=Str(r);string firmware=Str(r);string serial=Str(r),location=Str(r);
        int modes=Count(r,128),active=r.ReadInt32();string mode="";bool direct=false;int directModes=0;bool selectable=false;
        for(int i=0;i<modes;i++){
            string m=Str(r);_=r.ReadUInt32();uint flags=r.ReadUInt32();Skip(r,36);uint colorMode=r.ReadUInt32();Skip(r,4*Count(r,4096));
            bool isDirect=m.Equals("Direct",StringComparison.OrdinalIgnoreCase);
            bool supported=isDirect&&(flags&((1u<<5)|(1u<<9)))==(1u<<5)&&colorMode==1;
            if(isDirect)directModes++;
            if(supported)selectable=true;
            if(i==active){mode=m;direct=supported;}
        }
        int zones=Count(r,64);var zoneNames=new string[zones];for(int i=0;i<zones;i++){zoneNames[i]=Safe(Str(r));Skip(r,16);Skip(r,r.ReadUInt16());int segments=Count(r,256);for(int j=0;j<segments;j++){_=Str(r);Skip(r,12);}}
        int leds=Count(r,4096);for(int i=0;i<leds;i++){_=Str(r);Skip(r,4);}
        int colors=Count(r,4096);var values=new uint[colors];for(int i=0;i<colors;i++)values[i]=r.ReadUInt32();
        if(r.BaseStream.Position!=r.BaseStream.Length)throw new InvalidDataException("OpenRGB: неожиданный формат описания");
        // Identity is local only; include stable SDK identifiers but never send them to F5 Server.
        var id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new{type,name,vendor,serial,location,leds}))));
        return new(index,id,new(Safe(name),Safe(vendor),type,leds,Safe(mode),zoneNames,direct&&leds>0&&leds==colors),values,Safe(firmware),PeripheralDescriptorProbe.Fingerprint("openrgb",vendor,name,serial),
            selectable&&directModes==1&&active>=0&&active<modes&&leds>0&&leds==colors);
    }
    internal static async Task<string> ApplyRemote(string? payload,Func<bool> permitted){
        if(!OpenRgbCommand.Decode(payload,out var target,out var color)||!permitted()||!RgbLocal.OpenRgbExclusive())throw new InvalidOperationException("OpenRGB: требуется актуальное разрешение и отсутствие конфликтов");
        var matches=(await List()).Where(d=>Target(d.Identity)==target).ToArray();
        if(matches.Length!=1||!matches[0].Public.Direct||!permitted())throw new InvalidOperationException("OpenRGB: выбранное устройство больше не подтверждено; обновите список");
        return await Apply(matches[0],color,permitted);
    }
    internal static async Task<Device[]> List(CancellationToken cancellation=default){
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);timeout.CancelAfter(TimeSpan.FromSeconds(4));using var tcp=new TcpClient(AddressFamily.InterNetwork);await tcp.ConnectAsync(IPAddress.Loopback,6742,timeout.Token);
        using var s=tcp.GetStream();await Init(s,timeout.Token);return await Enumerate(s,timeout.Token);
    }
    static byte[] ColorPacket(int leds,uint rgb){
        if(leds is <1 or >4096)throw new InvalidDataException("OpenRGB: число LED");
        var b=new byte[6+4*leds];BinaryPrimitives.WriteUInt32LittleEndian(b,(uint)b.Length);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4),(ushort)leds);for(int i=0;i<leds;i++)BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(6+4*i),rgb);return b;
    }
    internal static async Task<string> Apply(Device chosen,string hex,Func<bool> permitted){
        if(!System.Text.RegularExpressions.Regex.IsMatch(hex,@"\A#[0-9a-fA-F]{6}\z")||!chosen.Public.Direct||OpenRgbProfile.Owned()&&!PcTarget(chosen,"all")||!permitted()||!RgbLocal.OpenRgbExclusive())throw new InvalidOperationException("OpenRGB: требуется Direct Mode, PIN и отсутствие других контроллеров");
        uint x=Convert.ToUInt32(hex[1..],16);uint rgb=((x>>16)&255)|(x&0xff00)|((x&255)<<16);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(8));var ct=timeout.Token;using var tcp=new TcpClient(AddressFamily.InterNetwork);await tcp.ConnectAsync(IPAddress.Loopback,6742,ct);using var s=tcp.GetStream();await Init(s,ct);
        return await WriteAndVerify(s,chosen,rgb,hex,()=>permitted()&&RgbLocal.OpenRgbExclusive()&&tcp.Available==0,ct);
    }
    static async Task<string> WriteAndVerify(Stream s,Device chosen,uint rgb,string hex,Func<bool> permitted,CancellationToken ct,Action? writing=null){
        var matches=(await Enumerate(s,ct)).Where(d=>d.Identity==chosen.Identity).ToArray();
        if(matches.Length!=1||!matches[0].Public.Direct||!permitted())
            throw new InvalidOperationException("OpenRGB: устройство или режим изменились");
        var target=matches[0];
        var confirmed=Parse(target.Index,await Query(s,(uint)target.Index,1,Word(Protocol),ct));
        if(confirmed.Identity!=target.Identity||!confirmed.Public.Direct||confirmed.Public.Leds!=target.Public.Leds||!permitted())
            throw new InvalidOperationException("OpenRGB: состояние изменилось перед записью");
        var packet=ColorPacket(target.Public.Leds,rgb);
        ct.ThrowIfCancellationRequested();
        writing?.Invoke();
        await Send(s,(uint)target.Index,1050,packet,ct);
        // Some controllers update their SDK cache asynchronously. Never repeat the write.
        for(int attempt=0;;attempt++){
            var read=Parse(target.Index,await Query(s,(uint)target.Index,1,Word(Protocol),ct));
            if(!permitted()||read.Identity!=target.Identity||!read.Public.Direct||read.Colors.Length!=target.Public.Leds)
                throw new IOException("OpenRGB: состояние изменилось до подтверждения цвета");
            if(read.Colors.All(v=>(v&0xffffff)==rgb))break;
            if(attempt==2)throw new IOException("OpenRGB: цвет не подтверждён SDK; проверьте визуально");
            await Task.Delay(100,ct);
        }
        return "OpenRGB: SDK подтвердил цвет "+hex+" · "+target.Public.Name+". Проверьте физическую подсветку.";
    }
    static async Task WireSelfTest(byte[] descriptor,Device target){
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct=limit.Token;
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        using var client=new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port,ct);
        using var peer=await listener.AcceptTcpClientAsync(ct);
        int descriptors=0;
        async Task Serve(){
            var remote=peer.GetStream();
            uint requested=0x00563412;
            foreach(uint packet in new uint[]{40,50,0,1,1,1050,1,1}){
                var header=new byte[16];await remote.ReadExactlyAsync(header,ct);
                if(!header.AsSpan(0,4).SequenceEqual("ORGB"u8)||U32(header,4)!=0||U32(header,8)!=packet||U32(header,12)>128)
                    throw new InvalidDataException("OpenRGB fixture: unexpected wire header");
                var body=new byte[U32(header,12)];await remote.ReadExactlyAsync(body,ct);
                if(packet==50){if(Encoding.UTF8.GetString(body)!="F5 DeviceOps\0")throw new Exception("Client name");continue;}
                if(packet==1050){
                    if(!body.SequenceEqual(ColorPacket(1,requested)))throw new Exception("OpenRGB LED write");
                    continue;
                }
                if((packet==1||packet==40)&&!body.SequenceEqual(Word(4)))throw new Exception("Protocol negotiation");
                var payload=packet switch{40=>Word(4),0=>Word(1),_=>descriptor};
                await Send(remote,0,packet,payload,ct);
                // The first read after the write still reports the old value.
                if(packet==1&&++descriptors==3)
                    BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(descriptor.Length-4),requested);
            }
        }
        var server=Serve();
        using var stream=client.GetStream();
        await Init(stream,ct);
        await WriteAndVerify(stream,target,0x00563412,"#123456",()=>true,ct);
        await server;
    }
    internal static void SelfTest(){
        using var m=new MemoryStream();using var w=new BinaryWriter(m);
        void S(string v){var b=Encoding.UTF8.GetBytes(v+"\0");w.Write((ushort)b.Length);w.Write(b);}
        w.Write(0u);w.Write(6);S("Test mouse");S("Vendor");S("");S("");S("private");S("usb");w.Write((ushort)1);w.Write(0);S("Direct");w.Write(0u);w.Write(32u);for(int i=0;i<9;i++)w.Write(0u);w.Write(1u);w.Write((ushort)0);
        w.Write((ushort)1);S("Zone");for(int i=0;i<4;i++)w.Write(0u);w.Write((ushort)0);w.Write((ushort)0);
        w.Write((ushort)1);S("LED");w.Write(0u);w.Write((ushort)1);w.Write(0x00332211u);w.Flush();
        var data=m.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(data,(uint)data.Length);var d=Parse(0,data);var p=ColorPacket(1,0x00332211u);
        if(!d.Public.Direct||d.Public.Zones.Single()!="Zone"||d.Colors.Single()!=0x00332211u||U32(p)!=10||U32(p,6)!=0x00332211u||d.Public.Name!="Test mouse")throw new Exception("OpenRGB packet fixture");
        bool rejected=false;try{Parse(0,data[..^1]);}catch(InvalidDataException){rejected=true;}if(!rejected)throw new Exception("OpenRGB truncated packet accepted");
        var token=Target(d.Identity);if(!OpenRgbCommand.Decode(token+":#112233",out var key,out var color)||key!=token||color!="#112233"||Target("different")==token||OpenRgbCommand.Decode(token+":#123",out _,out _))throw new Exception("OpenRGB target contract");
        PeripheralColorSelfTest(d);
        WireSelfTest(data,d).GetAwaiter().GetResult();
        PcSelfTest(data,d).GetAwaiter().GetResult();
        Console.WriteLine("PASS: OpenRGB protocol 4 descriptor, color packet and opaque target");
    }
}
