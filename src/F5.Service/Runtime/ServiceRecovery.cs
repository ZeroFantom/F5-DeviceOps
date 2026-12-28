using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using F5.Shared;

/// <summary>Повторное обнаружение ранее доверенного сервера; не выдаёт новые полномочия.</summary>
internal static partial class ServiceRecovery {
    static readonly byte[] Query=Encoding.ASCII.GetBytes(BootstrapPairing.RecoveryQuery);

    // UDP is untrusted. Without a previously pinned certificate, do not switch authority.
    internal static Uri? Candidate(ServiceSettings cfg,Uri current,byte[] packet){
        if(cfg.TlsPin==null||!LocalTls.ValidPin(cfg.TlsPin)||current.Scheme!="https"||
            packet.Length is <1 or >512||packet.Any(b=>b<33||b>126))return null;
        var origin=BootstrapPairing.Origin(Encoding.ASCII.GetString(packet));
        if(origin==null||origin==current)return null;
        return origin;
    }

    /// <summary>Ищет не более четырёх кандидатов в LAN и проверяет TLS и действующий токен Service.</summary>
    internal static async Task<ServiceSettings?> Find(ServiceSettings cfg,Uri current,CancellationToken stop){
        if(cfg.TlsPin==null||current.Scheme!="https"||current.IsLoopback)return null;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        var ct=timeout.Token;
        try{
            using var udp=new UdpClient(AddressFamily.InterNetwork){EnableBroadcast=true};
            await udp.SendAsync(Query,new IPEndPoint(IPAddress.Broadcast,BootstrapPairing.Port),ct);
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<16&&seen.Count<4;i++){
                var reply=await udp.ReceiveAsync(ct);
                if(!SshManagement.OnLink(reply.RemoteEndPoint.Address.ToString()))continue;
                var origin=Candidate(cfg,current,reply.Buffer);
                if(origin==null||!seen.Add(origin.AbsoluteUri))continue;
                // Existing Discover binds the TCP connection to an on-link address,
                // verifies the pinned TLS certificate AND the service credential.
                var confirmed=await SshManagement.Discover(origin,cfg.Id,cfg.Token,ct,cfg.TlsPin);
                if(confirmed==reply.RemoteEndPoint.Address.ToString())return cfg with{Server=origin.AbsoluteUri};
            }
        }catch(OperationCanceledException) when(!stop.IsCancellationRequested){}
        catch(SocketException){}
        catch(HttpRequestException){}
        return null;
    }

    /// <summary>Проверяет неизменность регистрации перед передачей результата и перед сохранением адреса.</summary>
    internal static Uri ValidateChange(string path,ServiceSettings before,ServiceSettings after){
        if(before with{Server=after.Server}!=after||before.TlsPin==null)
            throw new InvalidDataException("Recovery may only change a pinned server address");
        var origin=ServiceTransport.Validate(after);
        if(ServiceTransport.Load(path).Settings!=before)
            throw new IOException("Service settings changed during recovery");
        return origin;
    }

    /// <summary>Сохраняет только адрес, не меняет идентификатор, токен и остальные поля регистрации.</summary>
    internal static void Persist(string path,ServiceSettings before,ServiceSettings after){
        ValidateChange(path,before,after);
        var node=JsonNode.Parse(File.ReadAllText(path)) as JsonObject??throw new InvalidDataException("Invalid service settings");
        var keys=node.Select(pair=>pair.Key).Where(k=>k.Equals("server",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(keys.Length!=1)throw new InvalidDataException("Ambiguous server setting");
        node[keys[0]]=after.Server;
        InstallerProtocol.Write(path,node);
    }

    /// <summary>Завершает фоновые задачи старого сеанса. Штатная отмена при смене адреса не прерывает переподключение.</summary>
    internal static async Task Drain(CancellationToken session, params Task[] tasks)
    {
        var all = Task.WhenAll(tasks);
        try { await all; }
        catch (OperationCanceledException) when (session.IsCancellationRequested && all.IsCanceled) { }
    }

    internal static void SelfTest(){
        var cfg=new ServiceSettings("https://old.example/",Guid.NewGuid().ToString("N"),new string('A',64),TlsPin:new string('B',64));
        var origin=new Uri(cfg.Server);
        static byte[] Packet(string s)=>Encoding.ASCII.GetBytes(s);
        if(Candidate(cfg,origin,Packet("https://new.example:5275/"))?.Host!="new.example"||
            Candidate(cfg with{TlsPin=null},origin,Packet("https://new.example/"))!=null)
            throw new InvalidOperationException("Recovery discovery trust contract");
        foreach(var bad in new[]{"http://new.example/","https://127.0.0.1/","https://user@new.example/","https://new.example/path","https://new.example/?a=b",cfg.Server,"https://new.example/\n"})
            if(Candidate(cfg,origin,Packet(bad))!=null)throw new InvalidOperationException("Invalid recovery origin");
        var dir=Path.Combine(Path.GetTempPath(),"f5-recovery-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try{
            var path=Path.Combine(dir,"settings.json");
            var obj=System.Text.Json.JsonSerializer.SerializeToNode(cfg)!.AsObject();obj["futureField"]="preserve";
            InstallerProtocol.Write(path,obj);
            var next=cfg with{Server="https://new.example:5275/"};
            DeliverySelfTest(dir,cfg,next).GetAwaiter().GetResult();
            Persist(path,cfg,next);
            if(ServiceTransport.Load(path).Settings!=next||JsonNode.Parse(File.ReadAllText(path))!["futureField"]!.GetValue<string>()!="preserve")
                throw new InvalidOperationException("Recovery settings roundtrip");
            try{Persist(path,next,cfg with{Token=new string('C',64)});throw new InvalidOperationException("Recovery changed credential");}
            catch(InvalidDataException){}
        }finally{Directory.Delete(dir,true);}
        Console.WriteLine("PASS: recovery candidate policy, pinned authority, credential preservation and settings roundtrip");
    }
}
