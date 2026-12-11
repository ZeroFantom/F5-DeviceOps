using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using F5.Shared;

internal sealed class PowerControl {
    internal record Target(string? Mac=null,string? Broadcast=null,string? PiKvmUrl=null,string? User=null,string? PasswordEnv=null);
    internal record Request(string RequestId,string Action,string Reason,bool Confirmed);
    internal record Operation(string Id,DateTimeOffset At,string Action,string Origin,string Actor,string Reason,string State);
    internal record View(bool WolConfigured,bool WolReady,bool AtxConfigured,string AtxState,bool WindowsOnline,Operation[] History);
    readonly Database db;
    readonly Dictionary<string,Target> targets;
    readonly SemaphoreSlim operations=new(1,1);
    static readonly JsonSerializerOptions ConfigJson=new(JsonSerializerDefaults.Web){UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow};
    public PowerControl(Database db,ILogger log){
        this.db=db;
        try{targets=Parse(Environment.GetEnvironmentVariable("F5_POWER_TARGETS"));}
        catch(Exception e) when(e is JsonException or InvalidDataException){targets=new(StringComparer.Ordinal);log.LogWarning("Invalid F5_POWER_TARGETS; hardware power control disabled.");}
    }
    internal static string Key(string id)=>"power-history:"+id;
    internal static byte[]? Mac(string? value){
        if(value==null)return null;
        var raw=value.Replace(":","").Replace("-","");
        if(raw.Length!=12||!raw.All(Uri.IsHexDigit))return null;
        var bytes=Convert.FromHexString(raw);
        return (bytes[0]&1)!=0||bytes.All(b=>b==0)?null:bytes;
    }
    internal static byte[] Magic(byte[] mac){
        if(mac.Length!=6||(mac[0]&1)!=0||mac.All(b=>b==0))throw new ArgumentException("Invalid unicast MAC");
        var data=new byte[102];Array.Fill(data,(byte)255,0,6);
        for(int i=0;i<16;i++)mac.CopyTo(data,6+6*i);
        return data;
    }
    static bool Private(IPAddress ip){
        var b=ip.GetAddressBytes();
        return b.Length==4&&(b[0]==10||b[0]==172&&b[1] is >=16 and <=31||b[0]==192&&b[1]==168);
    }
    static bool Address(string? input,out IPAddress ip){
        ip=IPAddress.None;
        if(!IPAddress.TryParse(input,out var p)||!Private(p)||input!=p.ToString())return false;
        ip=p;return true;
    }
    static bool Root(string? value,out Uri uri){
        uri=null!;
        if(!Uri.TryCreate(value,UriKind.Absolute,out var p)||p.Scheme!="https"||p.UserInfo!=""||p.AbsolutePath!="/"||p.Query!=""||p.Fragment!=""||
            !Address(p.Host,out _)||p.Port!=443)return false;
        uri=p;return true;
    }
    internal static Dictionary<string,Target> Parse(string? json){
        var map=new Dictionary<string,Target>(StringComparer.Ordinal);
        if(string.IsNullOrWhiteSpace(json))return map;
        if(json.Length>256*1024)throw new InvalidDataException("Power target limit");
        using var doc=JsonDocument.Parse(json);
        if(doc.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Power targets must be an object");
        var macs=new HashSet<string>(StringComparer.Ordinal);var atx=new HashSet<string>(StringComparer.Ordinal);
        foreach(var p in doc.RootElement.EnumerateObject()){
            if(!Guid.TryParseExact(p.Name,"N",out var id)||p.Name!=id.ToString("N")||p.Value.ValueKind!=JsonValueKind.Object||
                p.Value.EnumerateObject().Select(x=>x.Name.ToLowerInvariant()).Distinct().Count()!=p.Value.EnumerateObject().Count())throw new InvalidDataException("Invalid station");
            var t=p.Value.Deserialize<Target>(ConfigJson)??throw new InvalidDataException("Invalid target");
            bool wol=t.Mac!=null||t.Broadcast!=null,pi=t.PiKvmUrl!=null||t.User!=null||t.PasswordEnv!=null;
            if(!wol&&!pi||wol&&(Mac(t.Mac) is not {} m||!Address(t.Broadcast,out _)||!macs.Add(Convert.ToHexString(m)))||
                pi&&(!Root(t.PiKvmUrl,out var u)||!atx.Add(u.AbsoluteUri)||t.User is not {Length:>=1 and <=64}||t.User.Any(c=>char.IsControl(c)||c==':')||
                t.PasswordEnv is not {Length:>=14 and <=96}||!t.PasswordEnv.StartsWith("F5_PIKVM_PASS_",StringComparison.Ordinal)||!t.PasswordEnv.All(c=>c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_'))||
                !map.TryAdd(p.Name,t)||map.Count>5000)throw new InvalidDataException("Invalid or duplicate target");
        }
        return map;
    }
    // RFC 3021 /31 and /32 have no usable directed broadcast. Reject malformed masks
    // and source addresses that are themselves network or broadcast addresses.
    internal static bool IsDirectedBroadcast(IPAddress source,IPAddress mask,IPAddress destination){
        if(!Private(source)||!Private(destination)||mask.AddressFamily!=AddressFamily.InterNetwork)return false;
        static uint Bits(IPAddress ip)=>System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
        uint address=Bits(source),hostMask=~Bits(mask),target=Bits(destination);
        if(hostMask<3||hostMask==uint.MaxValue||(hostMask&(hostMask+1))!=0)return false;
        uint host=address&hostMask;
        return host!=0&&host!=hostMask&&(address|hostMask)==target;
    }
    // Only a directed broadcast belonging to a directly attached, up IPv4 interface. No arbitrary remote IP/port.
    static IPAddress? Source(string? broadcast){
        if(!Address(broadcast,out var destination))return null;
        try{
            var matches=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up&&n.NetworkInterfaceType!=NetworkInterfaceType.Loopback)
                .SelectMany(n=>n.GetIPProperties().UnicastAddresses)
                .Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork&&a.IPv4Mask!=null&&IsDirectedBroadcast(a.Address,a.IPv4Mask,destination))
                .Select(a=>a.Address).ToArray();
            return matches.Length==1?matches[0]:null;
        }catch(NetworkInformationException){return null;}
    }
    static HttpClient Client(HttpMethod method)=>new(new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false,UseCookies=false}){Timeout=TimeSpan.FromSeconds(method==HttpMethod.Get?5:15),MaxResponseContentBufferSize=16384};
    static string? Password(Target t){
        if(t.PasswordEnv==null)return null;var password=Environment.GetEnvironmentVariable(t.PasswordEnv);
        return password is {Length:>=12 and <=256}&&!password.Any(char.IsControl)?password:null;
    }
    static async Task<JsonDocument?> Call(Target t,HttpMethod method,string path,CancellationToken ct){
        if(!Root(t.PiKvmUrl,out var root)||Password(t) is not {} password)return null;
        using var client=Client(method);using var req=new HttpRequestMessage(method,new Uri(root,path));
        req.Headers.ConnectionClose=true;
        req.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes(t.User+":"+password)));
        using var r=await client.SendAsync(req,ct);
        if(!r.IsSuccessStatusCode)return null;
        var data=await r.Content.ReadAsByteArrayAsync(ct);
        if(data.Length>16384)return null;
        var doc=JsonDocument.Parse(data);
        if(doc.RootElement.ValueKind==JsonValueKind.Object&&doc.RootElement.TryGetProperty("ok",out var ok)&&ok.ValueKind==JsonValueKind.True)return doc;
        doc.Dispose();return null;
    }
    internal static string DecodeAtx(JsonElement root){
        if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("ok",out var ok)||ok.ValueKind!=JsonValueKind.True||
            !root.TryGetProperty("result",out var r)||r.ValueKind!=JsonValueKind.Object||!r.TryGetProperty("enabled",out var enabled)||enabled.ValueKind!=JsonValueKind.True||
            !r.TryGetProperty("busy",out var busy)||busy.ValueKind is not (JsonValueKind.True or JsonValueKind.False))return "unavailable";
        if(busy.GetBoolean())return "busy";
        if(!r.TryGetProperty("leds",out var leds)||leds.ValueKind!=JsonValueKind.Object||!leds.TryGetProperty("power",out var power)||power.ValueKind is not (JsonValueKind.True or JsonValueKind.False))return "unavailable";
        return power.GetBoolean()?"on":"off";
    }
    static async Task<string> Probe(Target? t,CancellationToken ct){
        if(t?.PiKvmUrl==null)return "not-configured";
        try{using var doc=await Call(t,HttpMethod.Get,"api/atx",ct);return doc==null?"unavailable":DecodeAtx(doc.RootElement);}
        catch(Exception e) when(e is HttpRequestException or OperationCanceledException or JsonException or IOException){return "unavailable";}
    }
    Operation[] History(string id){
        using var c=db.Open();return EquipmentHistory.Read<Operation[]>(c,null,Key(id))??[];
    }
    internal async Task<View> Read(AgentView a,CancellationToken ct){
        targets.TryGetValue(a.Id,out var t);
        return new(t?.Mac!=null,t?.Mac!=null&&Source(t.Broadcast)!=null,t?.PiKvmUrl!=null,await Probe(t,ct),a.Online||a.ServiceOnline,History(a.Id));
    }
    static bool Valid(Request r)=>r.Confirmed&&Guid.TryParseExact(r.RequestId,"N",out var id)&&r.RequestId==id.ToString("N")&&
        r.Action is ("wake" or "atx-on" or "atx-off-hard" or "atx-reset")&&r.Reason is {Length:>=1 and <=200}&&!string.IsNullOrWhiteSpace(r.Reason)&&!r.Reason.Any(char.IsControl);
    bool Save(string id,Operation operation,bool replace){
        using var c=db.Open();using var t=c.BeginTransaction();
        using(var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",id)))if(check.ExecuteScalar()==null)return false;
        var history=EquipmentHistory.Read<Operation[]>(c,t,Key(id))??[];
        if(replace&&!history.Any(x=>x.Id==operation.Id))return false;
        var next=history.Where(x=>x.Id!=operation.Id).Append(operation).TakeLast(100).ToArray();
        Database.Put(c,t,"settings",Key(id),Database.Json(next));t.Commit();return true;
    }
    internal async Task<IResult> Execute(string id,Request req,string origin,string actor,CancellationToken ct){
        if(!Valid(req))return Results.BadRequest(new{error="Выберите действие, подтвердите и укажите причину (1–200 символов)."});
        if(!await operations.WaitAsync(0,ct))return Results.Conflict(new{error="Выполняется другая аппаратная операция."});
        try{
            var history=History(id);
            if(history.FirstOrDefault(x=>x.Id==req.RequestId) is {} prior)return prior.Action==req.Action&&prior.Origin==origin&&prior.Actor==actor&&prior.Reason==req.Reason.Trim()?Results.Ok(prior):Results.Conflict(new{error="ID операции уже использован."});
            if(history.LastOrDefault() is {} last&&DateTimeOffset.UtcNow-last.At<TimeSpan.FromSeconds(30))return Results.Conflict(new{error="Проверьте результат предыдущей команды; интервал не менее 30 секунд."});
            if(!targets.TryGetValue(id,out var target))return Results.Conflict(new{error="Аппаратная цель не настроена на сервере."});
            IPAddress? source=null;IPAddress? broadcast=null;
            string? action=null;
            if(req.Action=="wake"){
                if(Mac(target.Mac)==null||!Address(target.Broadcast,out broadcast)|| (source=Source(target.Broadcast))==null)
                    return Results.Conflict(new{error="Нет подтверждённого локального маршрута Wake-on-LAN."});
            }else{
                var state=await Probe(target,ct);
                if(state is not ("on" or "off"))return Results.Conflict(new{error="Контроллер недоступен или занят."});
                if(req.Action=="atx-on"&&state=="on"||req.Action!="atx-on"&&state=="off")return Results.Conflict(new{error="Индикатор питания контроллера уже в этом состоянии; проверьте подключение."});
                action=req.Action switch{"atx-on"=>"on","atx-off-hard"=>"off_hard","atx-reset"=>"reset_hard",_=>throw new InvalidOperationException()};
            }
            ct.ThrowIfCancellationRequested();
            var entry=new Operation(req.RequestId,DateTimeOffset.UtcNow,req.Action,origin,actor,req.Reason.Trim(),"dispatching");
            // Persist before the side effect. A crash leaves an explicitly uncertain dispatch, never replayed.
            if(!Save(id,entry,false))return Results.NotFound();
            try{
                if(req.Action=="wake"){
                    using var udp=new UdpClient(new IPEndPoint(source!,0));udp.EnableBroadcast=true;
                    await udp.SendAsync(Magic(Mac(target.Mac)!),new IPEndPoint(broadcast!,9),CancellationToken.None);
                    entry=entry with{State="packet-sent"};
                }else{
                    // One POST, no automatic application retry, no cancellation from the browser after dispatch.
                    using var doc=await Call(target,HttpMethod.Post,"api/atx/power?action="+action+"&wait=true",CancellationToken.None);
                    entry=entry with{State=doc!=null?"controller-acknowledged":"uncertain"};
                }
            }catch(Exception e) when(e is SocketException or HttpRequestException or OperationCanceledException or JsonException or IOException or InvalidOperationException){entry=entry with{State="uncertain"};}
            Save(id,entry,true);return Results.Ok(entry);
        }finally{operations.Release();}
    }
    internal static void SelfTest(){
        var mac=Mac("00:11:22:33:44:55")!;var packet=Magic(mac);
        if(packet.Length!=102||packet.Take(6).Any(x=>x!=255)||Enumerable.Range(0,16).Any(i=>!packet.Skip(6+i*6).Take(6).SequenceEqual(mac))||Mac("FF:FF:FF:FF:FF:FF")!=null||Mac("01:00:00:00:00:00")!=null)throw new Exception("WOL packet");
        var id=new string('a',32);
        var config=JsonSerializer.Serialize(new Dictionary<string,Target>{{id,new("00:11:22:33:44:55","192.168.10.255","https://192.168.10.2/","operator","F5_PIKVM_PASS_A")}});
        if(Parse(config).Count!=1||Parse(null).Count!=0||Root("https://127.0.0.1/",out _)||Root("https://192.168.1.1/api/",out _)||Root("http://192.168.1.1/",out _))throw new Exception("Power config");
        bool rejected=false;try{Parse(config.Replace("192.168.10.255","8.8.8.8"));}catch(InvalidDataException){rejected=true;}if(!rejected)throw new Exception("Public WOL target");
        using var state=JsonDocument.Parse("""{"ok":true,"result":{"busy":false,"enabled":true,"leds":{"power":true}}}""");
        if(DecodeAtx(state.RootElement)!="on"||!Valid(new(id,"atx-off-hard","Boot hung",true))||Valid(new(id,"atx-off-hard","",true))||Valid(new(id,"wake","test",false)))throw new Exception("ATX validation");
        static bool Broadcast(string ip,string mask,string dest)=>IsDirectedBroadcast(IPAddress.Parse(ip),IPAddress.Parse(mask),IPAddress.Parse(dest));
        if(!Broadcast("192.168.10.2","255.255.255.0","192.168.10.255")||
            !Broadcast("10.0.0.5","255.255.255.252","10.0.0.7")||
            Broadcast("192.168.10.2","255.255.255.254","192.168.10.3")||
            Broadcast("192.168.10.2","255.255.255.255","192.168.10.2")||
            Broadcast("192.168.10.2","255.0.255.0","192.255.10.255")||
            Broadcast("192.168.10.0","255.255.255.0","192.168.10.255")||
            Broadcast("192.168.10.255","255.255.255.0","192.168.10.255")||
            Broadcast("192.168.10.2","255.255.255.0","192.168.11.255")||
            Broadcast("10.0.0.2","0.0.0.0","255.255.255.255")||
            Broadcast("2001:db8::1","255.255.255.0","192.168.10.255"))throw new Exception("WOL directed broadcast");
        Console.WriteLine("PASS: WOL magic packet, directed broadcast, bounded configured targets, ATX state and explicit requests (no network)");
    }
}
