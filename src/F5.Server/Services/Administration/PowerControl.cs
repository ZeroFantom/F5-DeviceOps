using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using F5.Shared;

internal sealed class PowerControl {
    internal record Target(string? Mac=null,string? Broadcast=null,string? PiKvmUrl=null,string? User=null,string? PasswordEnv=null);
    internal record Request(string RequestId,string Action,string Reason,bool Confirmed);
    internal record Operation(string Id,DateTimeOffset At,string Action,string Origin,string Actor,string Reason,string State);
    internal record View(bool WolConfigured,bool WolReady,bool AtxConfigured,string AtxState,bool WindowsOnline,Operation[] History,bool AmtConfigured=false,string AmtState="not-configured",string[]? AmtActions=null,bool DashConfigured=false,string DashState="not-configured",string[]? DashActions=null,bool RedfishConfigured=false,string RedfishState="not-configured",string[]? RedfishActions=null,bool IpmiConfigured=false,string IpmiState="not-configured",string[]? IpmiActions=null,string? ConsoleUrl=null,bool FirmwareReady=false,bool AutomaticConsole=false);
    readonly Database db;
    readonly AmtReadOnly amt;
    readonly AmtReadOnly dash;
    readonly RedfishReadOnly redfish;
    readonly IpmiReadOnly ipmi;
    readonly Dictionary<string,Target> targets;
    readonly Dictionary<string,Target> byName;
    readonly Func<string,string,bool>? uniqueStation;
    readonly SemaphoreSlim operations=new(1,1);
    static readonly JsonSerializerOptions ConfigJson=new(JsonSerializerDefaults.Web){UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow};
    public PowerControl(Database db,ILogger log,Func<string,string,bool>? uniqueStation=null){
        this.uniqueStation=uniqueStation;
        this.db=db;amt=new AmtReadOnly(log);dash=new AmtReadOnly(log,true);redfish=new RedfishReadOnly(log);ipmi=new IpmiReadOnly(log);
        try{targets=Parse(Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.PowerTargets));}
        catch(Exception e) when(e is JsonException or InvalidDataException){targets=new(StringComparer.Ordinal);log.LogWarning("Invalid F5_POWER_TARGETS; hardware power control disabled.");}
        try{
            byName=Parse(Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.PikvmByStation),true);
            var explicitUrls=targets.Values.Where(t=>t.PiKvmUrl!=null).Select(t=>new Uri(t.PiKvmUrl!)).ToHashSet();
            if(byName.Values.Any(t=>explicitUrls.Contains(new Uri(t.PiKvmUrl!))))throw new InvalidDataException("Duplicate console");
        }catch(Exception e) when(e is JsonException or InvalidDataException){
            byName=new();log.LogWarning("Invalid F5_PIKVM_BY_STATION; automatic PiKVM association disabled.");
        }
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
    internal static Dictionary<string,Target> Parse(string? json,bool byName=false){
        var map=new Dictionary<string,Target>(byName?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
        if(string.IsNullOrWhiteSpace(json))return map;
        if(json.Length>256*1024)throw new InvalidDataException("Power target limit");
        using var doc=JsonDocument.Parse(json);
        if(doc.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Power targets must be an object");
        var macs=new HashSet<string>(StringComparer.Ordinal);var atx=new HashSet<string>(StringComparer.Ordinal);
        foreach(var p in doc.RootElement.EnumerateObject()){
            var validName=byName?System.Text.RegularExpressions.Regex.IsMatch(p.Name,@"\A[a-zA-Z0-9][a-zA-Z0-9-]{0,62}\z"):
                Guid.TryParseExact(p.Name,"N",out var id)&&p.Name==id.ToString("N");
            if(!validName||p.Value.ValueKind!=JsonValueKind.Object||
                p.Value.EnumerateObject().Select(x=>x.Name.ToLowerInvariant()).Distinct().Count()!=p.Value.EnumerateObject().Count())throw new InvalidDataException("Invalid station");
            var t=p.Value.Deserialize<Target>(ConfigJson)??throw new InvalidDataException("Invalid target");
            bool wol=t.Mac!=null||t.Broadcast!=null,pi=t.PiKvmUrl!=null||t.User!=null||t.PasswordEnv!=null;
            if(byName&&wol||!wol&&!pi||wol&&(Mac(t.Mac) is not {} m||!Address(t.Broadcast,out _)||!macs.Add(Convert.ToHexString(m)))||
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
        // A name can bind only a console preview. Execute still requires an explicit station ID for hard power actions.
        var automatic=false;
        if(t?.PiKvmUrl==null&&byName.TryGetValue(a.Name,out var console)&&uniqueStation?.Invoke(a.Id,a.Name)==true){
            t=console with{Mac=t?.Mac,Broadcast=t?.Broadcast};automatic=true;
        }
        var atxTask=Probe(t,ct);var amtTask=amt.Read(a.Id,ct);var dashTask=dash.Read(a.Id,ct);var redfishTask=redfish.Read(a.Id,ct);var ipmiTask=ipmi.Read(a.Id,ct);
        var snapshot=await amtTask;var dashSnapshot=await dashTask;var redfishSnapshot=await redfishTask;var ipmiSnapshot=await ipmiTask;
        var atxState=await atxTask;
        return new(t?.Mac!=null,t?.Mac!=null&&Source(t.Broadcast)!=null,t?.PiKvmUrl!=null,atxState,a.Online||a.ServiceOnline,History(a.Id),amt.Configured(a.Id),snapshot.State,snapshot.Actions,dash.Configured(a.Id),dashSnapshot.State,dashSnapshot.Actions,redfish.Configured(a.Id),redfishSnapshot.State,redfishSnapshot.Actions,ipmi.Configured(a.Id),ipmiSnapshot.State,ipmiSnapshot.Actions,
            atxState is "on" or "off"&&Root(t?.PiKvmUrl,out var root)?root.AbsoluteUri:null,a.ServiceOnline&&a.FirmwareRestartReady,automatic);
    }
    static bool Valid(Request r)=>r.Confirmed&&Guid.TryParseExact(r.RequestId,"N",out var id)&&r.RequestId==id.ToString("N")&&
        r.Action is ("wake" or "atx-on" or "atx-off-hard" or "atx-reset" or "amt-on" or "amt-off" or "amt-reset" or "dash-on" or "dash-off" or "dash-reset" or "redfish-on" or "redfish-off" or "redfish-reset" or "ipmi-on" or "ipmi-off" or "ipmi-reset")&&r.Reason is {Length:>=1 and <=200}&&!string.IsNullOrWhiteSpace(r.Reason)&&!r.Reason.Any(char.IsControl);
    bool Save(string id,Operation operation,bool replace){
        using var c=db.Open();using var t=c.BeginTransaction();
        using(var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",id)))if(check.ExecuteScalar()==null)return false;
        var history=EquipmentHistory.Read<Operation[]>(c,t,Key(id))??[];
        if(replace&&!history.Any(x=>x.Id==operation.Id))return false;
        var next=history.Where(x=>x.Id!=operation.Id).Append(operation).TakeLast(100).ToArray();
        Database.Put(c,t,"settings",Key(id),Database.Json(next));t.Commit();return true;
    }
    internal bool WakeReady(string id)=>targets.TryGetValue(id,out var target)&&Mac(target.Mac)!=null&&Source(target.Broadcast)!=null;
    internal static bool TelegramWakeOnly(string origin,string action,bool hasGuard)=>origin!="telegram-chat"||action=="wake"&&hasGuard;
    internal async Task<IResult> Execute(string id,Request req,string origin,string actor,CancellationToken ct,Func<bool>? dispatchAllowed=null){
        if(!TelegramWakeOnly(origin,req.Action,dispatchAllowed!=null))return Results.StatusCode(403);
        if(!Valid(req))return Results.BadRequest(new{error="Выберите действие, подтвердите и укажите причину (1–200 символов)."});
        bool isAmt=req.Action.StartsWith("amt-",StringComparison.Ordinal),isDash=req.Action.StartsWith("dash-",StringComparison.Ordinal),isRedfish=req.Action.StartsWith("redfish-",StringComparison.Ordinal),isIpmi=req.Action.StartsWith("ipmi-",StringComparison.Ordinal);
        if((isAmt||isDash||isRedfish||isIpmi)&&origin!=F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin)return Results.StatusCode(403);
        if(!await operations.WaitAsync(0,ct))return Results.Conflict(new{error="Выполняется другая аппаратная операция."});
        try{
            var history=History(id);
            if(history.FirstOrDefault(x=>x.Id==req.RequestId) is {} prior)return prior.Action==req.Action&&prior.Origin==origin&&prior.Actor==actor&&prior.Reason==req.Reason.Trim()?Results.Ok(prior):Results.Conflict(new{error="ID операции уже использован."});
            if(history.LastOrDefault() is {} last&&DateTimeOffset.UtcNow-last.At<TimeSpan.FromSeconds(30))return Results.Conflict(new{error="Проверьте результат предыдущей команды; интервал не менее 30 секунд."});
            if(isAmt||isDash||isRedfish||isIpmi){
                var op=new Operation(req.RequestId,DateTimeOffset.UtcNow,req.Action,origin,actor,req.Reason.Trim(),"dispatching");
                bool Persist(){op=op with{At=DateTimeOffset.UtcNow};return Save(id,op,false);}
                var outcome=isIpmi?await ipmi.Change(id,req.Action,Persist,ct):isRedfish?await redfish.Change(id,req.Action,Persist,ct):await (isDash?dash:amt).Change(id,req.Action,Persist,ct);
                if(outcome==null)return Results.Conflict(new{error="Аппаратная команда не разрешена настройкой или свежим состоянием контроллера."});
                op=op with{State=outcome};Save(id,op,true);return Results.Ok(op);
            }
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
            if(dispatchAllowed!=null&&!dispatchAllowed())return Results.StatusCode(403);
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
        if(!TelegramWakeOnly("telegram-chat","wake",true)||TelegramWakeOnly("telegram-chat","wake",false)||TelegramWakeOnly("telegram-chat","atx-reset",true)||!TelegramWakeOnly(F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,"atx-reset",false))throw new Exception("Telegram wake-only policy");
        var mac=Mac("00:11:22:33:44:55")!;var packet=Magic(mac);
        if(packet.Length!=102||packet.Take(6).Any(x=>x!=255)||Enumerable.Range(0,16).Any(i=>!packet.Skip(6+i*6).Take(6).SequenceEqual(mac))||Mac("FF:FF:FF:FF:FF:FF")!=null||Mac("01:00:00:00:00:00")!=null)throw new Exception("WOL packet");
        var id=new string('a',32);
        var config=JsonSerializer.Serialize(new Dictionary<string,Target>{{id,new("00:11:22:33:44:55","192.168.10.255","https://192.168.10.2/","operator","F5_PIKVM_PASS_A")}});
        if(Parse(config).Count!=1||Parse(null).Count!=0||Root("https://127.0.0.1/",out _)||Root("https://192.168.1.1/api/",out _)||Root("http://192.168.1.1/",out _))throw new Exception("Power config");
        var named=JsonSerializer.Serialize(new{PC01=new Target(null,null,"https://192.168.10.2/","operator","F5_PIKVM_PASS_A")});
        if(!Parse(named,true).ContainsKey("pc01"))throw new Exception("Named PiKVM");
        try{Parse(config,true);throw new Exception("Named WOL accepted");}catch(InvalidDataException){}
        bool rejected=false;try{Parse(config.Replace("192.168.10.255","8.8.8.8"));}catch(InvalidDataException){rejected=true;}if(!rejected)throw new Exception("Public WOL target");
        using var state=JsonDocument.Parse("""{"ok":true,"result":{"busy":false,"enabled":true,"leds":{"power":true}}}""");
        if(DecodeAtx(state.RootElement)!="on"||!Valid(new(id,"atx-off-hard","Boot hung",true))||Valid(new(id,"atx-off-hard","",true))||Valid(new(id,"wake","test",false)))throw new Exception("ATX validation");
        static bool Broadcast(string ip,string mask,string dest)=>IsDirectedBroadcast(IPAddress.Parse(ip),IPAddress.Parse(mask),IPAddress.Parse(dest));
        if(!Broadcast("192.168.10.2","255.255.255.0","192.168.10.255")||
            !Broadcast("10.0.0.5","255.255.255.252","10.0.0.7")||
            Broadcast("192.168.10.2","255.255.255.254","192.168.10.3")||
            Broadcast("192.168.10.2","255.255.255.255","192.168.10.2")||
            Broadcast("10.1.2.3","255.0.255.0","10.255.2.255")||
            Broadcast("192.168.10.0","255.255.255.0","192.168.10.255")||
            Broadcast("192.168.10.255","255.255.255.0","192.168.10.255")||
            Broadcast("192.168.10.2","255.255.255.0","192.168.11.255")||
            Broadcast("10.0.0.2","0.0.0.0","255.255.255.255")||
            Broadcast("2001:db8::1","255.255.255.0","192.168.10.255"))throw new Exception("WOL directed broadcast");
        AmtReadOnly.SelfTest();RedfishReadOnly.SelfTest();IpmiReadOnly.SelfTest();
        Console.WriteLine("PASS: WOL magic packet, directed broadcast, bounded configured targets, ATX state and explicit requests (no network)");
    }
}


// Explicit per-target opt-in. Only Enumerate, Pull and three fixed immediate power transitions.
// No provisioning, discovery scan, arbitrary resource URI or user-supplied target.
internal sealed class AmtReadOnly {
    internal record Target(string Url,string User,string PasswordEnv,bool AllowPower=false,string? ManagedName=null,string? ServiceName=null,string? ServiceSystemName=null);
    internal record Snapshot(string State,string[] Actions);
    static readonly XNamespace S="http://www.w3.org/2003/05/soap-envelope";
    static readonly XNamespace A="http://schemas.xmlsoap.org/ws/2004/08/addressing";
    static readonly XNamespace W="http://schemas.dmtf.org/wbem/wsman/1/wsman.xsd";
    static readonly XNamespace N="http://schemas.xmlsoap.org/ws/2004/09/enumeration";
    const string Cim="http://schemas.dmtf.org/wbem/wscim/1/cim-schema/2/";
    const string Resource=Cim+"CIM_AssociatedPowerManagementService";
    static readonly XNamespace P=Resource;
    const string Service=Cim+"CIM_PowerManagementService";
    const string Method="RequestPowerStateChange";
    static readonly XNamespace M=Service;
    static readonly JsonSerializerOptions Config=new(JsonSerializerDefaults.Web){UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow};
    readonly Dictionary<string,Target> targets;
    readonly SemaphoreSlim probes=new(1,1);
    readonly bool dash;
    internal AmtReadOnly(ILogger log,bool dash=false){
        this.dash=dash;
        var variable=dash?"F5_DASH_TARGETS":"F5_AMT_TARGETS";
        try{targets=Parse(Environment.GetEnvironmentVariable(variable),dash);}
        catch(Exception e) when(e is JsonException or InvalidDataException){targets=new(StringComparer.Ordinal);log.LogWarning("Invalid {Variable}; controller disabled.",variable);}
    }
    internal static bool Endpoint(string? input,out Uri uri,bool dash=false){
        uri=null!;
        if(!Uri.TryCreate(input,UriKind.Absolute,out var p)||p.Scheme!="https"||p.Port!=(dash?664:16993)||p.AbsolutePath!="/wsman"||
           p.UserInfo!=""||p.Query!=""||p.Fragment!=""||!IPAddress.TryParse(p.Host,out var ip)||ip.AddressFamily!=AddressFamily.InterNetwork||p.Host!=ip.ToString())return false;
        var b=ip.GetAddressBytes();
        if(!(b[0]==10||b[0]==172&&b[1] is >=16 and <=31||b[0]==192&&b[1]==168))return false;
        uri=p;return true;
    }
    internal static Dictionary<string,Target> Parse(string? json,bool dash=false){
        var map=new Dictionary<string,Target>(StringComparer.Ordinal);
        if(string.IsNullOrWhiteSpace(json))return map;
        if(json.Length>256*1024)throw new InvalidDataException("AMT configuration limit");
        using var doc=JsonDocument.Parse(json);
        if(doc.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("AMT targets object required");
        var endpoints=new HashSet<string>(StringComparer.Ordinal);
        foreach(var entry in doc.RootElement.EnumerateObject()){
            if(!Guid.TryParseExact(entry.Name,"N",out var id)||entry.Name!=id.ToString("N")||entry.Value.ValueKind!=JsonValueKind.Object||
               entry.Value.EnumerateObject().Select(x=>x.Name.ToLowerInvariant()).Distinct().Count()!=entry.Value.EnumerateObject().Count())throw new InvalidDataException("Invalid AMT station");
            var t=entry.Value.Deserialize<Target>(Config);
            if(t==null||!Endpoint(t.Url,out var u,dash)||!endpoints.Add(u.AbsoluteUri)||t.User is not {Length:>=1 and <=64}||t.User.Any(c=>char.IsControl(c)||c==':')||
               t.PasswordEnv is not {Length:>=13 and <=96}||!t.PasswordEnv.StartsWith(dash?"F5_DASH_PASS_":"F5_AMT_PASS_",StringComparison.Ordinal)||
               (dash?(!Identity(t.ManagedName)||(t.AllowPower?(!Identity(t.ServiceName)||!Identity(t.ServiceSystemName)):t.ServiceName!=null||t.ServiceSystemName!=null)):(t.ManagedName!=null||t.ServiceName!=null||t.ServiceSystemName!=null))||
               !t.PasswordEnv.All(c=>c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')||!map.TryAdd(entry.Name,t)||map.Count>5000)
                throw new InvalidDataException("Invalid or duplicate AMT target");
        }
        return map;
    }
    internal bool Configured(string id)=>targets.ContainsKey(id);
    static bool Identity(string? s)=>!string.IsNullOrWhiteSpace(s)&&s.Length<=128&&!s.Any(char.IsControl);
    static XElement Envelope(Uri uri,string operation,XElement body,XElement? serviceSelectors=null)=>new(S+"Envelope",
        new XAttribute(XNamespace.Xmlns+"s",S.NamespaceName),new XAttribute(XNamespace.Xmlns+"a",A.NamespaceName),
        new XAttribute(XNamespace.Xmlns+"w",W.NamespaceName),new XAttribute(XNamespace.Xmlns+"n",N.NamespaceName),
        new XElement(S+"Header",new XElement(A+"To",uri.AbsoluteUri),
            new XElement(A+"ReplyTo",new XElement(A+"Address",A.NamespaceName+"/role/anonymous")),
            new XElement(A+"Action",new XAttribute(S+"mustUnderstand","true"),(operation==Method?Service:N.NamespaceName)+"/"+operation),
            new XElement(A+"MessageID","uuid:"+Guid.NewGuid()),
            new XElement(W+"ResourceURI",new XAttribute(S+"mustUnderstand","true"),operation==Method?Service:Resource),
            operation==Method?(serviceSelectors??Selectors(("Name","Intel(r) AMT Power Management Service"),("CreationClassName","CIM_PowerManagementService"),("SystemName","Intel(r) AMT"),("SystemCreationClassName","CIM_ComputerSystem"))):null,
            new XElement(W+"MaxEnvelopeSize",16384),new XElement(W+"OperationTimeout","PT4S")),
        new XElement(S+"Body",body));
    static XElement Selectors(params (string Name,string Value)[] keys)=>new(W+"SelectorSet",keys.Select(k=>new XElement(W+"Selector",new XAttribute("Name",k.Name),k.Value)));
    static XElement Input(int code,string managedName="ManagedSystem")=>new(M+(Method+"_INPUT"),new XElement(M+"PowerState",code),
        new XElement(M+"ManagedElement",new XElement(A+"Address",A.NamespaceName+"/role/anonymous"),
            new XElement(A+"ReferenceParameters",new XElement(W+"ResourceURI",Cim+"CIM_ComputerSystem"),
                Selectors(("Name",managedName),("CreationClassName","CIM_ComputerSystem")))));
    static async Task<XElement?> Call(HttpClient client,Uri uri,string operation,XElement body,CancellationToken ct,XElement? serviceSelectors=null){
        using var req=new HttpRequestMessage(HttpMethod.Post,uri){Content=new StringContent(Envelope(uri,operation,body,serviceSelectors).ToString(SaveOptions.DisableFormatting),Encoding.UTF8,"application/soap+xml")};
        using var response=await client.SendAsync(req,ct);
        if(!response.IsSuccessStatusCode)return null;
        var bytes=await response.Content.ReadAsByteArrayAsync(ct);
        if(bytes.Length>65536)return null;
        using var stream=new MemoryStream(bytes);
        using var reader=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=65536});
        var xml=XDocument.Load(reader);
        if(xml.Root?.Name!=S+"Envelope"||xml.Root.Element(S+"Header")?.Element(A+"Action")?.Value!=(operation==Method?Service:N.NamespaceName)+"/"+operation+"Response")return null;
        var bodies=xml.Root.Elements(S+"Body").ToArray();
        if(bodies.Length!=1)return null;
        var elements=bodies[0].Elements().ToArray();
        return elements.Length==1&&elements[0].Name==(operation==Method?M+(Method+"_OUTPUT"):N+(operation+"Response"))?elements[0]:null;
    }
    // Require the actual managed host association, not a similarly named resource or an AMT controller.
    static bool RefersTo(XElement? reference,string resource,bool managed,string managedName="ManagedSystem"){
        var parameters=reference?.Element(A+"ReferenceParameters")??reference?.Element(A+"EndpointReference")?.Element(A+"ReferenceParameters");
        if(parameters?.Element(W+"ResourceURI")?.Value!=Cim+resource)return false;
        if(!managed)return true;
        var names=parameters.Element(W+"SelectorSet")?.Elements(W+"Selector").Where(x=>(string?)x.Attribute("Name")=="Name").ToArray();
        return names is {Length:1}&&!names[0].HasElements&&names[0].Value==managedName;
    }
    static XElement? ManagedRow(XElement? pull,string managedName="ManagedSystem"){
        if(pull?.Name!=N+"PullResponse"||pull.Elements(N+"EndOfSequence").Count()!=1||pull.Elements(N+"Items").Count()!=1)return null;
        var items=pull.Element(N+"Items")!.Elements().ToArray();
        if(items.Length>8)return null;
        var matches=items.Where(x=>x.Name==P+"CIM_AssociatedPowerManagementService"&&
            RefersTo(x.Element(P+"UserOfService"),"CIM_ComputerSystem",true,managedName)&&
            RefersTo(x.Element(P+"ServiceProvided"),"CIM_PowerManagementService",false)).ToArray();
        return matches.Length==1?matches[0]:null;
    }
    internal static string Decode(XElement? pull,string managedName="ManagedSystem"){
        var states=ManagedRow(pull,managedName)?.Elements(P+"PowerState").ToArray();
        if(states==null)return "unknown";
        if(states.Length!=1||states[0].HasElements)return "unknown";
        return states[0].Value.Trim() switch{"2"=>"on","3" or "4"=>"sleep","6"=>"off-hard","7"=>"hibernate","8"=>"off-soft",_=>"unknown"};
    }
    static int Code(string action)=>action switch{"amt-on" or "dash-on"=>2,"amt-off" or "dash-off"=>8,"amt-reset" or "dash-reset"=>10,_=>0};
    internal static Snapshot Inspect(XElement? pull,bool allowPower){
        var state=Decode(pull);var row=ManagedRow(pull);
        if(!allowPower||row==null)return new(state,[]);
        // Require the documented service identity before any write, not just its class.
        var reference=row.Element(P+"ServiceProvided");
        var parameters=reference?.Element(A+"ReferenceParameters")??reference?.Element(A+"EndpointReference")?.Element(A+"ReferenceParameters");
        var names=parameters?.Element(W+"SelectorSet")?.Elements(W+"Selector").Where(x=>(string?)x.Attribute("Name")=="Name").ToArray();
        if(names is not {Length:1}||names[0].Value!="Intel(r) AMT Power Management Service")return new(state,[]);
        var available=row.Elements(P+"AvailableRequestedPowerStates").ToArray();
        if(available.Length>20||available.Any(x=>x.HasElements||!ushort.TryParse(x.Value.Trim(),out _)))return new(state,[]);
        var codes=available.Select(x=>ushort.Parse(x.Value.Trim())).ToHashSet();
        string[] actions=state switch{"on"=>["amt-off","amt-reset"],"off-soft" or "off-hard" or "sleep" or "hibernate"=>["amt-on"],_=>[]};
        return new(state,actions.Where(x=>codes.Contains((ushort)Code(x))).ToArray());
    }
    // DASH uses the exact standard CIM keys returned by the provisioned controller.
    // No Intel service names or arbitrary method/selector injection are permitted.
    static XElement DashService(Target t)=>Selectors(("Name",t.ServiceName!),("CreationClassName","CIM_PowerManagementService"),
        ("SystemName",t.ServiceSystemName!),("SystemCreationClassName","CIM_ComputerSystem"));
    static bool ExactKeys(XElement? reference,string resource,XElement expected){
        var parameters=reference?.Element(A+"ReferenceParameters")??reference?.Element(A+"EndpointReference")?.Element(A+"ReferenceParameters");
        if(parameters==null||parameters.Elements(W+"ResourceURI").Count()!=1||parameters.Element(W+"ResourceURI")!.Value!=Cim+resource||
            parameters.Elements(W+"SelectorSet").Count()!=1)return false;
        var set=parameters.Element(W+"SelectorSet")!;
        var keys=set.Elements().ToArray();var wanted=expected.Elements(W+"Selector").ToArray();
        return keys.Length==wanted.Length&&keys.All(k=>k.Name==W+"Selector"&&!k.HasElements&&k.Attributes().Count()==1)&&
            wanted.All(w=>keys.Count(k=>(string?)k.Attribute("Name")== (string?)w.Attribute("Name")&&k.Value==w.Value)==1);
    }
    internal static Snapshot InspectDash(XElement? pull,Target t){
        var name=t.ManagedName!;
        var state=Decode(pull,name);var row=ManagedRow(pull,name);
        if(!t.AllowPower||row==null||!Identity(name)||!Identity(t.ServiceName)||!Identity(t.ServiceSystemName))return new(state,[]);
        if(row.Elements(P+"UserOfService").Count()!=1||row.Elements(P+"ServiceProvided").Count()!=1||
           !ExactKeys(row.Element(P+"UserOfService"),"CIM_ComputerSystem",Selectors(("Name",name),("CreationClassName","CIM_ComputerSystem")))||
           !ExactKeys(row.Element(P+"ServiceProvided"),"CIM_PowerManagementService",DashService(t)))return new(state,[]);
        var available=row.Elements(P+"AvailableRequestedPowerStates").ToArray();
        if(available.Length>20||available.Any(x=>x.HasElements||!ushort.TryParse(x.Value.Trim(),out _)))return new(state,[]);
        var codes=available.Select(x=>ushort.Parse(x.Value.Trim())).ToHashSet();
        string[] actions=state switch{"on"=>["dash-off","dash-reset"],"off-soft" or "off-hard" or "sleep" or "hibernate"=>["dash-on"],_=>[]};
        return new(state,actions.Where(x=>codes.Contains((ushort)Code(x))).ToArray());
    }
    bool Connect(Target t,out Uri uri,out string password){
        password=Environment.GetEnvironmentVariable(t.PasswordEnv)??"";
        return Endpoint(t.Url,out uri,dash)&&password.Length is >=8 and <=256&&!password.Any(char.IsControl);
    }
    static HttpClient Client(Target t,Uri uri,string password){
        var credentials=new CredentialCache();credentials.Add(uri,"Digest",new NetworkCredential(t.User,password));
        return new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false,UseCookies=false,Credentials=credentials,PreAuthenticate=true}){Timeout=TimeSpan.FromSeconds(5),MaxResponseContentBufferSize=65536};
    }
    static async Task<Snapshot> Query(HttpClient client,Uri uri,bool allowPower,CancellationToken ct,Target? dashTarget=null){
        var start=await Call(client,uri,"Enumerate",new XElement(N+"Enumerate"),ct);
        var contexts=start?.Elements(N+"EnumerationContext").ToArray();
        if(contexts is not {Length:1}||contexts[0].HasElements||contexts[0].Value.Length is <1 or >1024)return new("unknown",[]);
        var pull=await Call(client,uri,"Pull",new XElement(N+"Pull",new XElement(N+"EnumerationContext",contexts[0].Value),new XElement(N+"MaxElements",8)),ct);
        return pull==null?new("unavailable",[]):dashTarget!=null?InspectDash(pull,dashTarget):Inspect(pull,allowPower);
    }
    internal async Task<Snapshot> Read(string id,CancellationToken ct){
        if(!targets.TryGetValue(id,out var t))return new("not-configured",[]);
        if(!Connect(t,out var uri,out var password))return new("unavailable",[]);
        if(!await probes.WaitAsync(0,ct))return new("busy",[]);
        try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(9));
            using var client=Client(t,uri,password);
            return await Query(client,uri,t.AllowPower,timeout.Token,dash?t:null);
        }catch(Exception e) when(e is HttpRequestException or OperationCanceledException or XmlException or IOException or InvalidOperationException){return new("unavailable",[]);}
        finally{probes.Release();}
    }
    internal static bool Acknowledged(XElement? output){
        if(output?.Name!=M+(Method+"_OUTPUT"))return false;
        var values=output.Elements(M+"ReturnValue").ToArray();
        return values.Length==1&&!values[0].HasElements&&values[0].Value.Trim()=="0";
    }
    // A single logical invocation after durable journal write. No application-level retry.
    internal async Task<string?> Change(string id,string action,Func<bool> persist,CancellationToken ct){
        if(!(dash?action.StartsWith("dash-",StringComparison.Ordinal):action.StartsWith("amt-",StringComparison.Ordinal))||Code(action)==0||!targets.TryGetValue(id,out var t)||!t.AllowPower||!Connect(t,out var uri,out var password))return null;
        if(!await probes.WaitAsync(0,ct))return null;
        bool dispatched=false;
        try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(9));
            using var client=Client(t,uri,password);
            var snapshot=await Query(client,uri,true,timeout.Token,dash?t:null);
            if(!snapshot.Actions.Contains(action,StringComparer.Ordinal))return null;
            timeout.Token.ThrowIfCancellationRequested();
            if(!persist())return null;
            dispatched=true;
            var result=await Call(client,uri,Method,Input(Code(action),dash?t.ManagedName!:"ManagedSystem"),CancellationToken.None,dash?DashService(t):null);
            return Acknowledged(result)?"controller-acknowledged":"uncertain";
        }catch(Exception e) when(e is HttpRequestException or OperationCanceledException or XmlException or IOException or InvalidOperationException){return dispatched?"uncertain":null;}
        finally{probes.Release();}
    }
    internal static void SelfTest(){
        var id=new string('a',32);
        var config=JsonSerializer.Serialize(new Dictionary<string,Target>{{id,new("https://192.168.10.3:16993/wsman","reader","F5_AMT_PASS_A")}});
        if(Parse(config).Count!=1||Parse(null).Count!=0||Endpoint("http://192.168.10.3:16992/wsman",out _)||Endpoint("https://8.8.8.8:16993/wsman",out _)||
            Endpoint("https://192.168.10.3:16993/wsman?x=1",out _)||Endpoint("https://localhost:16993/wsman",out _))throw new Exception("AMT endpoint policy");
        XElement Reference(string name,string kind,bool host)=>new(P+name,new XElement(A+"ReferenceParameters",
            new XElement(W+"ResourceURI",Cim+kind),new XElement(W+"SelectorSet",new XElement(W+"Selector",new XAttribute("Name","Name"),host?"ManagedSystem":"Intel(r) AMT Power Management Service"))));
        XElement Row(string state,bool host=true)=>new(P+"CIM_AssociatedPowerManagementService",Reference("UserOfService","CIM_ComputerSystem",host),
            Reference("ServiceProvided","CIM_PowerManagementService",false),new XElement(P+"PowerState",state));
        XElement Pull(params XElement[] rows)=>new(N+"PullResponse",new XElement(N+"Items",rows),new XElement(N+"EndOfSequence"));
        if(Decode(Pull(Row("2")))!="on"||Decode(Pull(Row("6")))!="off-hard"||Decode(Pull(Row("8")))!="off-soft"||
            Decode(Pull(Row("4")))!="sleep"||Decode(Pull(Row("7")))!="hibernate"||Decode(Pull(Row("99")))!="unknown"||
            Decode(Pull(Row("2",false)))!="unknown"||Decode(Pull(Row("2"),Row("8")))!="unknown"||
            Decode(new XElement(N+"PullResponse",new XElement(N+"Items",Row("2"))))!="unknown")throw new Exception("AMT power state decoding");
        XElement Offered(string state,params int[] codes){var row=Row(state);row.Add(codes.Select(x=>new XElement(P+"AvailableRequestedPowerStates",x)));return Pull(row);}
        if(Parse(config)[id].AllowPower||Inspect(Offered("2",8,10),false).Actions.Length!=0||
           !Inspect(Offered("2",2,8,10),true).Actions.SequenceEqual(new[]{"amt-off","amt-reset"})||
           !Inspect(Offered("8",2,10),true).Actions.SequenceEqual(new[]{"amt-on"})||
           Inspect(Offered("99",2,8,10),true).Actions.Length!=0||Inspect(Pull(Row("2")),true).Actions.Length!=0||
           !Acknowledged(new XElement(M+(Method+"_OUTPUT"),new XElement(M+"ReturnValue",0)))||
           Acknowledged(new XElement(M+(Method+"_OUTPUT"),new XElement(M+"ReturnValue",4096)))||
           Input(8).Element(M+"PowerState")?.Value!="8"||Code("amt-reset")!=10)throw new Exception("AMT power transition policy");
        var dashConfig=JsonSerializer.Serialize(new Dictionary<string,Target>{{id,new("https://192.168.10.4:664/wsman","reader","F5_DASH_PASS_A",false,"OEM-host")}});
        if(Parse(dashConfig,true)[id].ManagedName!="OEM-host"||!Endpoint("https://192.168.10.4:664/wsman",out _,true)||
           Endpoint("https://192.168.10.4:664/wsman",out _)||Endpoint("https://192.168.10.4:16993/wsman",out _,true)||
           Endpoint("http://192.168.10.4:623/wsman",out _,true)||Endpoint("https://8.8.8.8:664/wsman",out _,true))throw new Exception("DASH endpoint policy");
        bool RejectDash(string json){try{Parse(json,true);return false;}catch(InvalidDataException){return true;}}
        if(!RejectDash(dashConfig.Replace("false","true"))||!RejectDash(dashConfig.Replace("OEM-host",""))||
           !RejectDash(dashConfig.Replace("F5_DASH_PASS_A","F5_AMT_PASS_A")))throw new Exception("DASH read-only configuration");
        var dashRow=Row("2");
        dashRow.Element(P+"UserOfService")!.Descendants(W+"Selector").Single().Value="OEM-host";
        if(Decode(Pull(dashRow),"OEM-host")!="on"||Decode(Pull(dashRow))!="unknown"||
           Decode(Pull(dashRow),"Other-host")!="unknown")throw new Exception("DASH host identity");
        var active=new Target("https://192.168.10.4:664/wsman","reader","F5_DASH_PASS_A",true,"OEM-host","OEM-power","OEM-controller");
        var activeConfig=JsonSerializer.Serialize(new Dictionary<string,Target>{{id,active}});
        if(!Parse(activeConfig,true)[id].AllowPower||InspectDash(Pull(dashRow),active).Actions.Length!=0)throw new Exception("DASH opt-in policy");
        var hostKeys=dashRow.Element(P+"UserOfService")!.Descendants(W+"SelectorSet").Single();
        hostKeys.Add(new XElement(W+"Selector",new XAttribute("Name","CreationClassName"),"CIM_ComputerSystem"));
        var serviceKeys=dashRow.Element(P+"ServiceProvided")!.Descendants(W+"SelectorSet").Single();
        serviceKeys.ReplaceWith(DashService(active));
        dashRow.Add(new XElement(P+"AvailableRequestedPowerStates",8),new XElement(P+"AvailableRequestedPowerStates",10));
        if(!InspectDash(Pull(dashRow),active).Actions.SequenceEqual(new[]{"dash-off","dash-reset"})||
           InspectDash(Pull(dashRow),active with{ServiceName="wrong"}).Actions.Length!=0||
           InspectDash(Pull(dashRow),active with{AllowPower=false}).Actions.Length!=0||
           Input(8,"OEM-host").Descendants(W+"Selector").First().Value!="OEM-host")throw new Exception("DASH exact transition policy");
        Console.WriteLine("PASS: AMT/DASH endpoint, managed host state and opt-in transition policy (no network)");
    }
}


// Redfish: a preconfigured physical ComputerSystem and explicitly opted-in, fixed Reset transitions.
internal sealed class RedfishReadOnly {
    internal record Target(string Url,string SystemUuid,string User,string PasswordEnv,bool AllowPower=false);
    internal record Snapshot(string State,string[] Actions);
    static readonly JsonSerializerOptions Config=new(JsonSerializerDefaults.Web){UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow};
    readonly Dictionary<string,Target> targets;
    readonly SemaphoreSlim probes=new(1,1);
    internal RedfishReadOnly(ILogger log){
        try{targets=Parse(Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.RedfishTargets));}
        catch(Exception e) when(e is JsonException or InvalidDataException){targets=new(StringComparer.Ordinal);log.LogWarning("Invalid F5_REDFISH_TARGETS; Redfish disabled.");}
    }
    const string Prefix="/redfish/v1/Systems/";
    internal static bool Endpoint(string? input,out Uri uri){
        uri=null!;
        if(!Uri.TryCreate(input,UriKind.Absolute,out var p)||p.Scheme!="https"||p.Port!=443||p.UserInfo!=""||p.Query!=""||p.Fragment!=""||
            !IPAddress.TryParse(p.Host,out var ip)||ip.AddressFamily!=AddressFamily.InterNetwork||p.Host!=ip.ToString()||
            !p.AbsolutePath.StartsWith(Prefix,StringComparison.Ordinal))return false;
        var id=p.AbsolutePath[Prefix.Length..];
        if(id.Length is <1 or >128||id is "." or ".."||!id.All(ch=>ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.'))return false;
        var canonical="https://"+ip+Prefix+id;
        if(input!=canonical&&input!="https://"+ip+":443"+Prefix+id)return false;
        var b=ip.GetAddressBytes();
        if(!(b[0]==10||b[0]==172&&b[1] is >=16 and <=31||b[0]==192&&b[1]==168))return false;
        uri=p;return true;
    }
    internal static Dictionary<string,Target> Parse(string? json){
        var map=new Dictionary<string,Target>(StringComparer.Ordinal);
        if(string.IsNullOrWhiteSpace(json))return map;
        if(json.Length>256*1024)throw new InvalidDataException("Redfish configuration limit");
        using var doc=JsonDocument.Parse(json);
        if(doc.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Redfish targets object required");
        var endpoints=new HashSet<string>(StringComparer.Ordinal);var uuids=new HashSet<Guid>();
        foreach(var entry in doc.RootElement.EnumerateObject()){
            if(!Guid.TryParseExact(entry.Name,"N",out var id)||entry.Name!=id.ToString("N")||entry.Value.ValueKind!=JsonValueKind.Object||
               entry.Value.EnumerateObject().Select(x=>x.Name.ToLowerInvariant()).Distinct().Count()!=entry.Value.EnumerateObject().Count())throw new InvalidDataException("Invalid Redfish station");
            var t=entry.Value.Deserialize<Target>(Config);
            if(t==null||!Endpoint(t.Url,out var u)||!endpoints.Add(u.AbsoluteUri)||
               !Guid.TryParseExact(t.SystemUuid,"D",out var uuid)||uuid==Guid.Empty||!uuids.Add(uuid)||
               t.User is not {Length:>=1 and <=64}||t.User.Any(ch=>ch==':'||ch<33||ch>126)||
               t.PasswordEnv is not {Length:>=17 and <=96}||!t.PasswordEnv.StartsWith("F5_REDFISH_PASS_",StringComparison.Ordinal)||
               !t.PasswordEnv.All(ch=>ch is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')||!map.TryAdd(entry.Name,t)||map.Count>5000)
                throw new InvalidDataException("Invalid or duplicate Redfish target");
        }
        return map;
    }
    internal bool Configured(string id)=>targets.ContainsKey(id);
    static string? Field(JsonElement root,string key){
        if(root.ValueKind!=JsonValueKind.Object)return null;
        var matches=root.EnumerateObject().Where(x=>x.NameEquals(key)).Take(2).ToArray();
        return matches.Length==1&&matches[0].Value.ValueKind==JsonValueKind.String?matches[0].Value.GetString():null;
    }
    internal static string Decode(JsonElement root,Target target){
        if(!Endpoint(target.Url,out var uri)||!Guid.TryParseExact(target.SystemUuid,"D",out var expected)||expected==Guid.Empty)return "unknown";
        if(Field(root,"@odata.id")!=uri.AbsolutePath||Field(root,"Id")!=uri.AbsolutePath[Prefix.Length..]||
           Field(root,"SystemType")!="Physical"||!Guid.TryParseExact(Field(root,"UUID"),"D",out var uuid)||uuid!=expected)return "unknown";
        var type=Field(root,"@odata.type");
        if(type==null||!System.Text.RegularExpressions.Regex.IsMatch(type,@"\A#ComputerSystem\.v[0-9]{1,4}_[0-9]{1,4}_[0-9]{1,4}\.ComputerSystem\z"))return "unknown";
        return Field(root,"PowerState") switch{"On"=>"on","Off"=>"off","PoweringOn"=>"powering-on","PoweringOff"=>"powering-off",_=>"unknown"};
    }
    static JsonElement? Unique(JsonElement root,string key,JsonValueKind kind){
        if(root.ValueKind!=JsonValueKind.Object)return null;
        var matches=root.EnumerateObject().Where(x=>x.NameEquals(key)).Take(2).ToArray();
        return matches.Length==1&&matches[0].Value.ValueKind==kind?matches[0].Value:null;
    }
    const string ResetSuffix="/Actions/ComputerSystem.Reset";
    static string? ResetType(string action)=>action switch{"redfish-on"=>"On","redfish-off"=>"ForceOff","redfish-reset"=>"ForceRestart",_=>null};
    internal static Snapshot Inspect(JsonElement root,Target t){
        var state=Decode(root,t);
        if(!t.AllowPower||state is not ("on" or "off")||!Endpoint(t.Url,out var uri))return new(state,[]);
        var actions=Unique(root,"Actions",JsonValueKind.Object);
        if(actions==null)return new(state,[]);
        var reset=Unique(actions.Value,"#ComputerSystem.Reset",JsonValueKind.Object);
        if(reset==null||Field(reset.Value,"target")!=uri.AbsolutePath+ResetSuffix)return new(state,[]);
        // Deliberately require inline allowable values. Never follow ActionInfo or arbitrary controller URLs.
        var values=Unique(reset.Value,"ResetType@Redfish.AllowableValues",JsonValueKind.Array);
        if(values==null||values.Value.GetArrayLength()>32||values.Value.EnumerateArray().Any(v=>v.ValueKind!=JsonValueKind.String))return new(state,[]);
        var codes=values.Value.EnumerateArray().Select(v=>v.GetString()).ToHashSet(StringComparer.Ordinal);
        string[] candidates=state=="on"?["redfish-off","redfish-reset"]:["redfish-on"];
        return new(state,candidates.Where(a=>codes.Contains(ResetType(a))).ToArray());
    }
    static bool Connect(Target t,out Uri uri,out string password){
        password=Environment.GetEnvironmentVariable(t.PasswordEnv)??"";
        return Endpoint(t.Url,out uri)&&password.Length is >=12 and <=256&&!password.Any(ch=>ch<32||ch>126);
    }
    static HttpClient Client()=>new(new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false,UseCookies=false}){Timeout=TimeSpan.FromSeconds(6),MaxResponseContentBufferSize=131072};
    static HttpRequestMessage Request(HttpMethod method,Uri uri,Target t,string password){
        var req=new HttpRequestMessage(method,uri);
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes(t.User+":"+password)));
        req.Headers.CacheControl=new System.Net.Http.Headers.CacheControlHeaderValue{NoCache=true,NoStore=true};
        return req;
    }
    static async Task<Snapshot> Query(HttpClient client,Uri uri,Target t,string password,CancellationToken ct){
        using var req=Request(HttpMethod.Get,uri,t,password);
        using var response=await client.SendAsync(req,ct);
        if(response.StatusCode!=HttpStatusCode.OK||response.Content.Headers.ContentType?.MediaType!="application/json")return new("unavailable",[]);
        var bytes=await response.Content.ReadAsByteArrayAsync(ct);
        if(bytes.Length>131072)return new("unavailable",[]);
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=32});
        return Inspect(doc.RootElement,t);
    }
    internal async Task<Snapshot> Read(string id,CancellationToken ct){
        if(!targets.TryGetValue(id,out var t))return new("not-configured",[]);
        if(!Connect(t,out var uri,out var password))return new("unavailable",[]);
        if(!await probes.WaitAsync(0,ct))return new("busy",[]);
        try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(6));
            using var client=Client();
            return await Query(client,uri,t,password,timeout.Token);
        }catch(Exception e) when(e is HttpRequestException or OperationCanceledException or JsonException or IOException or InvalidOperationException){return new("unavailable",[]);}
        finally{probes.Release();}
    }
    internal static string Outcome(HttpStatusCode status)=>status==HttpStatusCode.NoContent?"controller-acknowledged":"uncertain";
    internal async Task<string?> Change(string id,string action,Func<bool> persist,CancellationToken ct){
        var reset=ResetType(action);
        if(reset==null||!targets.TryGetValue(id,out var t)||!t.AllowPower||!Connect(t,out var uri,out var password))return null;
        if(!await probes.WaitAsync(0,ct))return null;
        bool dispatched=false;
        try{
            using var client=Client();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(6));
            var snapshot=await Query(client,uri,t,password,timeout.Token);
            if(!snapshot.Actions.Contains(action,StringComparer.Ordinal))return null;
            timeout.Token.ThrowIfCancellationRequested();
            using var req=Request(HttpMethod.Post,new Uri(uri.GetLeftPart(UriPartial.Authority)+uri.AbsolutePath+ResetSuffix),t,password);
            req.Content=new StringContent(JsonSerializer.Serialize(new{ResetType=reset}),Encoding.UTF8,"application/json");
            if(!persist())return null;
            dispatched=true;
            // Do not follow a TaskMonitor on 202 and do not retry an uncertain operation.
            using var response=await client.SendAsync(req,CancellationToken.None);
            return Outcome(response.StatusCode);
        }catch(Exception e) when(e is HttpRequestException or OperationCanceledException or JsonException or IOException or InvalidOperationException){return dispatched?"uncertain":null;}
        finally{probes.Release();}
    }
    internal static void SelfTest(){
        var id=new string('a',32);
        var target=new Target("https://192.168.10.5/redfish/v1/Systems/1","12345678-1234-1234-1234-123456789abc","reader","F5_REDFISH_PASS_A");
        var config=JsonSerializer.Serialize(new Dictionary<string,Target>{{id,target}});
        if(Parse(config).Count!=1||Parse(null).Count!=0||Endpoint("http://192.168.10.5/redfish/v1/Systems/1",out _)||
           Endpoint("https://8.8.8.8/redfish/v1/Systems/1",out _)||Endpoint("https://192.168.10.5/redfish/v1/Systems/1?x=1",out _)||
           Endpoint("https://192.168.10.5/redfish/v1/Systems/1/Actions/ComputerSystem.Reset",out _)||
           Endpoint("https://192.168.10.5/redfish/v1/Systems/../Systems/1",out _)||Endpoint("https://192.168.10.5/redfish/v1/Systems/%31",out _))throw new Exception("Redfish endpoint policy");
        bool Reject(string json){try{Parse(json);return false;}catch(InvalidDataException){return true;}catch(JsonException){return true;}}
        if(!Reject(config.Replace(target.SystemUuid,Guid.Empty.ToString("D")))||
           !Reject(config.Replace("F5_REDFISH_PASS_A","F5_AMT_PASS_A"))||
           !Reject(JsonSerializer.Serialize(new Dictionary<string,Target>{{id,target},{new string('b',32),target with{Url="https://192.168.10.6/redfish/v1/Systems/1"}}})))throw new Exception("Redfish target identity");
        string sample="""{"@odata.id":"/redfish/v1/Systems/1","Id":"1","@odata.type":"#ComputerSystem.v1_20_0.ComputerSystem","SystemType":"Physical","UUID":"12345678-1234-1234-1234-123456789abc","PowerState":"On"}""";
        string Check(string json){using var doc=JsonDocument.Parse(json);return Decode(doc.RootElement,target);}
        if(Check(sample)!="on"||Check(sample.Replace("\"On\"","\"Off\""))!="off"||Check(sample.Replace("\"On\"","\"PoweringOn\""))!="powering-on"||
           Check(sample.Replace("\"On\"","\"PoweringOff\""))!="powering-off"||Check(sample.Replace("\"On\"","\"Other\""))!="unknown"||
           Check(sample.Replace("Physical","Virtual"))!="unknown"||Check(sample.Replace(target.SystemUuid,Guid.Empty.ToString("D")))!="unknown"||
           Check(sample.Replace("\"PowerState\":\"On\"","\"PowerState\":\"On\",\"PowerState\":\"Off\""))!="unknown"||
           Check(sample.Replace("#ComputerSystem.v1_20_0.ComputerSystem","#Manager.v1_20_0.Manager"))!="unknown")throw new Exception("Redfish state identity");
        string[] Actions(string json,Target t){using var doc=JsonDocument.Parse(json);return Inspect(doc.RootElement,t).Actions;}
        var advertised=sample[..^1]+""","Actions":{"#ComputerSystem.Reset":{"target":"/redfish/v1/Systems/1/Actions/ComputerSystem.Reset","ResetType@Redfish.AllowableValues":["On","ForceOff","ForceRestart","Nmi"]}}}""";
        var active=target with{AllowPower=true};
        if(Parse(config)[id].AllowPower||Actions(advertised,target).Length!=0||
           !Actions(advertised,active).SequenceEqual(new[]{"redfish-off","redfish-reset"})||
           !Actions(advertised.Replace("\"PowerState\":\"On\"","\"PowerState\":\"Off\""),active).SequenceEqual(new[]{"redfish-on"})||
           Actions(advertised.Replace("\"PowerState\":\"On\"","\"PowerState\":\"PoweringOff\""),active).Length!=0||
           Actions(advertised.Replace("/Actions/ComputerSystem.Reset","/Actions/Other"),active).Length!=0||
           Actions(advertised.Replace("\"ForceOff\",\"ForceRestart\"","\"GracefulShutdown\""),active).Length!=0||
           Actions(advertised.Replace(target.SystemUuid,Guid.Empty.ToString("D")),active).Length!=0||
           Actions(sample,active).Length!=0||Outcome(HttpStatusCode.Accepted)!="uncertain"||
           Outcome(HttpStatusCode.NoContent)!="controller-acknowledged")throw new Exception("Redfish opt-in reset policy");
        Console.WriteLine("PASS: Redfish endpoint, identity and opt-in transition policy (no network)");
    }
}


// Optional IPMI 2.0 adapter. Linux package or explicitly hash-pinned local Windows runtime.
// No shell, arbitrary arguments, executable path, IPMI 1.5 fallback, discovery or installation.
internal sealed class IpmiReadOnly {
    internal record Target(string Host,string SystemGuid,string User,string PasswordEnv,bool AllowPower=false);
    internal record Snapshot(string State,string[] Actions);
    const string LinuxExecutable="/usr/bin/ipmitool";
    // Windows upstream builds use Cygwin. Do not fetch or trust a binary found on PATH.
    static string? WindowsRoot(){
        var programFiles=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return string.IsNullOrWhiteSpace(programFiles)?null:Path.Combine(programFiles,"F5-DeviceOps","ipmi");
    }
    internal static Dictionary<string,string> WindowsManifest(string? json){
        if(string.IsNullOrWhiteSpace(json)||json.Length>16384)throw new InvalidDataException("IPMI runtime manifest missing");
        using var doc=JsonDocument.Parse(json);
        if(doc.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("IPMI runtime manifest object");
        var map=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var item in doc.RootElement.EnumerateObject()){
            var name=item.Name;
            if(name.Length is <1 or >100||!name.All(ch=>ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.')||
               (!name.Equals("ipmitool.exe",StringComparison.OrdinalIgnoreCase)&&!name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase))||
               item.Value.ValueKind!=JsonValueKind.String||item.Value.GetString() is not {Length:64} hash||!hash.All(Uri.IsHexDigit)||
               !map.TryAdd(name,hash.ToUpperInvariant())||map.Count>32)throw new InvalidDataException("Invalid IPMI runtime manifest");
        }
        if(!map.ContainsKey("ipmitool.exe")||!map.ContainsKey("cygwin1.dll"))throw new InvalidDataException("IPMI runtime incomplete");
        return map;
    }
    static string? WindowsExecutable(){
        var root=WindowsRoot();
        if(root==null||!Directory.Exists(root))return null;
        try{
            // The administrator installs the pinned bundle under Program Files with its normal protected ACL.
            // Reject junctions and symlinks, extra files and unpinned DLLs. No user-supplied runtime path.
            for(string? dir=root;dir!=null;dir=Path.GetDirectoryName(dir))
                if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)return null;
            var expected=WindowsManifest(Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.IpmiWindowsSha256));
            var files=Directory.EnumerateFileSystemEntries(root).Take(33).ToArray();
            if(files.Length!=expected.Count)return null;
            long total=0;
            foreach(var file in files){
                var attributes=File.GetAttributes(file);
                if((attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0||
                   !expected.TryGetValue(Path.GetFileName(file),out var hash))return null;
                using var stream=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(stream.Length is <1 or >134217728||(total+=stream.Length)>268435456)return null;
                if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream))!=hash)return null;
            }
            return Path.Combine(root,"ipmitool.exe");
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or InvalidDataException){return null;}
    }
    static string? Runtime()=>OperatingSystem.IsLinux()&&File.Exists(LinuxExecutable)?LinuxExecutable:
        OperatingSystem.IsWindows()?WindowsExecutable():null;
    static readonly JsonSerializerOptions Config=new(JsonSerializerDefaults.Web){UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow};
    readonly Dictionary<string,Target> targets;
    readonly SemaphoreSlim probes=new(1,1);
    internal IpmiReadOnly(ILogger log){
        try{targets=Parse(Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.IpmiTargets));}
        catch(Exception e) when(e is JsonException or InvalidDataException){targets=new(StringComparer.Ordinal);log.LogWarning("Invalid F5_IPMI_TARGETS; IPMI disabled.");}
    }
    static bool Host(string? text){
        if(!IPAddress.TryParse(text,out var ip)||ip.AddressFamily!=AddressFamily.InterNetwork||text!=ip.ToString())return false;
        var b=ip.GetAddressBytes();
        return b[0]==10||b[0]==172&&b[1] is >=16 and <=31||b[0]==192&&b[1]==168;
    }
    static bool Identity(string? text,out Guid guid)=>Guid.TryParseExact(text,"D",out guid)&&guid!=Guid.Empty&&guid!=new Guid("ffffffff-ffff-ffff-ffff-ffffffffffff");
    internal static Dictionary<string,Target> Parse(string? json){
        var map=new Dictionary<string,Target>(StringComparer.Ordinal);
        if(string.IsNullOrWhiteSpace(json))return map;
        if(json.Length>256*1024)throw new InvalidDataException("IPMI configuration limit");
        using var doc=JsonDocument.Parse(json);
        if(doc.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("IPMI targets object required");
        var hosts=new HashSet<string>(StringComparer.Ordinal);var guids=new HashSet<Guid>();
        foreach(var entry in doc.RootElement.EnumerateObject()){
            if(!Guid.TryParseExact(entry.Name,"N",out var id)||entry.Name!=id.ToString("N")||entry.Value.ValueKind!=JsonValueKind.Object||
               entry.Value.EnumerateObject().Select(x=>x.Name.ToLowerInvariant()).Distinct().Count()!=entry.Value.EnumerateObject().Count())throw new InvalidDataException("Invalid IPMI station");
            var t=entry.Value.Deserialize<Target>(Config);
            if(t==null||!Host(t.Host)||!hosts.Add(t.Host)||!Identity(t.SystemGuid,out var guid)||!guids.Add(guid)||
               t.User is not {Length:>=1 and <=16}||!t.User.All(ch=>ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '.')||
               t.PasswordEnv is not {Length:>=14 and <=96}||!t.PasswordEnv.StartsWith("F5_IPMI_PASS_",StringComparison.Ordinal)||
               !t.PasswordEnv.All(ch=>ch is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')||!map.TryAdd(entry.Name,t)||map.Count>5000)
                throw new InvalidDataException("Invalid or duplicate IPMI target");
        }
        return map;
    }
    internal bool Configured(string id)=>targets.ContainsKey(id);
    internal static string[] Arguments(Target t,bool identity)=>Arguments(t,identity?"identity":"status",false);
    static string? ControlCode(string action)=>action switch{"ipmi-on"=>"0x01","ipmi-off"=>"0x00","ipmi-reset"=>"0x03",_=>null};
    internal static string[] Arguments(Target t,string command,bool operatorSession){
        var code=ControlCode(command);
        if(code!=null&&(!operatorSession||!t.AllowPower))throw new InvalidOperationException("IPMI operation not enabled");
        string[] tail=command switch{"identity"=>["mc","guid"],"status"=>["chassis","power","status"],_ when code!=null=>["raw","0x00","0x02",code],_=>throw new InvalidOperationException("Unknown IPMI operation")};
        return ["-I","lanplus","-C","17","-p","623","-H",t.Host,"-U",t.User,"-L",operatorSession?"OPERATOR":"USER","-E","-N","1","-R","1",..tail];
    }
    internal static Snapshot Inspect(string state,bool allowPower)=>new(state,allowPower?state switch{"on"=>["ipmi-off","ipmi-reset"],"off"=>["ipmi-on"],_=>[]}:[]);
    internal static string Outcome(string? output)=>output!=null&&string.IsNullOrWhiteSpace(output)?"controller-acknowledged":"uncertain";
    internal static bool MatchesGuid(string output,string expected){
        if(!Identity(expected,out var wanted))return false;
        var rows=output.Split('\n').Select(l=>l.Trim()).Where(l=>l.StartsWith("System GUID",StringComparison.Ordinal)).Take(2).ToArray();
        if(rows.Length!=1)return false;
        var fields=rows[0].Split(':',2,StringSplitOptions.TrimEntries);
        return fields.Length==2&&fields[0]=="System GUID"&&Identity(fields[1],out var actual)&&actual==wanted;
    }
    internal static string Decode(string output)=>output.Trim() switch{"Chassis Power is on"=>"on","Chassis Power is off"=>"off",_=>"unknown"};
    static async Task<string> Bounded(StreamReader reader,CancellationToken ct){
        var buffer=new char[1024];var text=new StringBuilder();
        while(true){
            var n=await reader.ReadAsync(buffer.AsMemory(),ct);
            if(n==0)return text.ToString();
            if(text.Length+n>8192)throw new InvalidDataException("IPMI output limit");
            text.Append(buffer,0,n);
        }
    }
    static async Task<string?> Run(Target t,string password,string command,bool operatorSession,CancellationToken ct){
        var executable=Runtime();
        if(executable==null)return null;
        var windows=OperatingSystem.IsWindows();
        var directory=Path.GetDirectoryName(executable)!;
        var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=windows?directory:"/"};
        foreach(var arg in Arguments(t,command,operatorSession))info.ArgumentList.Add(arg);
        // No inherited server credentials, user path, dynamic loader override or password in argv.
        info.Environment.Clear();
        if(windows){
            var system=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if(string.IsNullOrWhiteSpace(system))return null;
            info.Environment["SystemRoot"]=system;info.Environment["WINDIR"]=system;
            info.Environment["PATH"]=directory+";"+Path.Combine(system,"System32");
        }else info.Environment["PATH"]="/usr/bin:/bin";
        info.Environment["LC_ALL"]="C";info.Environment["IPMI_PASSWORD"]=password;
        using var p=new Process{StartInfo=info};
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(ControlCode(command)!=null?20:6));
        if(!p.Start())return null;
        try{
            p.StandardInput.Close();
            var stdout=Bounded(p.StandardOutput,timeout.Token);var stderr=Bounded(p.StandardError,timeout.Token);
            await Task.WhenAll(p.WaitForExitAsync(timeout.Token),stdout,stderr);
            return p.ExitCode==0&&string.IsNullOrWhiteSpace(await stderr)?await stdout:null;
        }finally{
            try{if(!p.HasExited)p.Kill(entireProcessTree:true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
        }
    }
    static bool Connect(Target t,out string password){
        password=Environment.GetEnvironmentVariable(t.PasswordEnv)??"";
        return password.Length is >=16 and <=20&&!password.Any(ch=>ch<33||ch>126)&&Runtime()!=null;
    }
    static async Task<Snapshot> Query(Target t,string password,bool operatorSession,CancellationToken ct){
        var identity=await Run(t,password,"identity",operatorSession,ct);
        if(identity==null)return new("unavailable",[]);
        if(!MatchesGuid(identity,t.SystemGuid))return new("unknown",[]);
        var state=await Run(t,password,"status",operatorSession,ct);
        return state==null?new("unavailable",[]):Inspect(Decode(state),t.AllowPower);
    }
    internal async Task<Snapshot> Read(string id,CancellationToken ct){
        if(!targets.TryGetValue(id,out var t))return new("not-configured",[]);
        if(!Connect(t,out var password))return new("unavailable",[]);
        if(!await probes.WaitAsync(0,ct))return new("busy",[]);
        try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(12));
            return await Query(t,password,t.AllowPower,timeout.Token);
        }catch(Exception e) when(e is IOException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or InvalidDataException){return new("unavailable",[]);}
        finally{probes.Release();}
    }
    internal async Task<string?> Change(string id,string action,Func<bool> persist,CancellationToken ct){
        if(ControlCode(action)==null||!targets.TryGetValue(id,out var t)||!t.AllowPower||!Connect(t,out var password))return null;
        if(!await probes.WaitAsync(0,ct))return null;
        bool dispatched=false;
        try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var snapshot=await Query(t,password,true,timeout.Token);
            if(!snapshot.Actions.Contains(action,StringComparer.Ordinal))return null;
            timeout.Token.ThrowIfCancellationRequested();
            if(!persist())return null;
            dispatched=true;
            // ipmitool raw has a documented single attempt. Fixed Chassis Control bytes only,
            // no arbitrary raw input and no application retry. Cancellation cannot undo dispatch.
            return Outcome(await Run(t,password,action,true,CancellationToken.None));
        }catch(Exception e) when(e is IOException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or InvalidDataException){return dispatched?"uncertain":null;}
        finally{probes.Release();}
    }
    internal static void SelfTest(){
        var id=new string('a',32);
        var target=new Target("192.168.10.6","12345678-1234-1234-1234-123456789abc","reader","F5_IPMI_PASS_A");
        var config=JsonSerializer.Serialize(new Dictionary<string,Target>{{id,target}});
        bool Reject(string json){try{Parse(json);return false;}catch(JsonException){return true;}catch(InvalidDataException){return true;}}
        if(Parse(config).Count!=1||Parse(null).Count!=0||!Reject(config.Replace(target.Host,"8.8.8.8"))||
           !Reject(config.Replace(target.Host,"localhost"))||!Reject(config.Replace(target.User,"-P"))||
           !Reject(config.Replace(target.SystemGuid,Guid.Empty.ToString("D")))||
           !Reject(JsonSerializer.Serialize(new Dictionary<string,Target>{{id,target},{new string('b',32),target with{Host="192.168.10.7"}}})))throw new Exception("IPMI target policy");
        if(!MatchesGuid("System GUID  : "+target.SystemGuid+"\n",target.SystemGuid)||
           MatchesGuid("System GUID  : "+target.SystemGuid+"\nSystem GUID : "+target.SystemGuid,target.SystemGuid)||
           MatchesGuid("System GUID : "+Guid.Empty.ToString("D"),target.SystemGuid)||
           Decode("Chassis Power is on\n")!="on"||Decode("Chassis Power is off")!="off"||Decode("Chassis Power is on\nChassis Power is off")!="unknown"||
           !Arguments(target,true).TakeLast(2).SequenceEqual(new[]{"mc","guid"})||
           !Arguments(target,false).TakeLast(3).SequenceEqual(new[]{"chassis","power","status"})||
           !Arguments(target,false).Contains("17")||Arguments(target,false).Contains("-P"))throw new Exception("IPMI read policy");
        var active=target with{AllowPower=true};
        bool Denied(Target t,string command,bool op){try{Arguments(t,command,op);return false;}catch(InvalidOperationException){return true;}}
        if(Parse(config)[id].AllowPower||Inspect("on",false).Actions.Length!=0||
           !Inspect("on",true).Actions.SequenceEqual(new[]{"ipmi-off","ipmi-reset"})||
           !Inspect("off",true).Actions.SequenceEqual(new[]{"ipmi-on"})||Inspect("unknown",true).Actions.Length!=0||
           !Arguments(active,"ipmi-on",true).TakeLast(4).SequenceEqual(new[]{"raw","0x00","0x02","0x01"})||
           !Arguments(active,"ipmi-off",true).TakeLast(4).SequenceEqual(new[]{"raw","0x00","0x02","0x00"})||
           !Arguments(active,"ipmi-reset",true).TakeLast(4).SequenceEqual(new[]{"raw","0x00","0x02","0x03"})||
           !Arguments(active,"ipmi-reset",true).Contains("OPERATOR")||
           !Denied(target,"ipmi-reset",true)||!Denied(active,"ipmi-reset",false)||!Denied(active,"raw",true)||
           Outcome(null)!="uncertain"||Outcome("unexpected")!="uncertain"||Outcome("\n")!="controller-acknowledged")throw new Exception("IPMI opt-in transition policy");
        var hash=new string('a',64);
        var manifest=JsonSerializer.Serialize(new Dictionary<string,string>{{"ipmitool.exe",hash},{"cygwin1.dll",hash}});
        bool DeniedManifest(string json){try{WindowsManifest(json);return false;}catch(JsonException){return true;}catch(InvalidDataException){return true;}}
        if(WindowsManifest(manifest).Count!=2||!DeniedManifest(manifest.Replace("cygwin1.dll","../cygwin1.dll"))||
           !DeniedManifest(manifest.Replace("cygwin1.dll","ipmitool.exe"))||
           !DeniedManifest(manifest.Replace(hash,"abc"))||!DeniedManifest("{}")||
           !DeniedManifest(manifest.Replace("cygwin1.dll","cygwin1.dll.exe")))throw new Exception("IPMI Windows runtime manifest");
        Console.WriteLine("PASS: IPMI target, fixed transitions and pinned Windows runtime manifest (no network)");
    }
}
