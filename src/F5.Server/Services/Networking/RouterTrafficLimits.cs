using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using F5.Shared;

sealed record TrafficLimitRequest(int Mbps,bool Confirm);
sealed record TrafficLimitView(bool Available,string State,int? Mbps,string? Target,string Detail);
sealed class RouterTrafficLimits{
    const string Prefix="F5-DeviceOps-";
    readonly Uri? root;
    readonly HttpClient http=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(8)};
    readonly SemaphoreSlim gate=new(1,1);
    internal RouterTrafficLimits(){
        var url=Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.RouterosUrl);var user=Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.RouterosUser);var password=Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.RouterosPassword);
        if(Uri.TryCreate(url,UriKind.Absolute,out var uri)&&uri.Scheme=="https"&&uri.UserInfo.Length==0&&uri.AbsolutePath=="/"&&uri.Query.Length==0&&uri.Fragment.Length==0&&!string.IsNullOrWhiteSpace(user)&&!string.IsNullOrEmpty(password)){
            root=uri;http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes(user+":"+password)));
        }
    }
    static string Name(string id)=>Prefix+id;
    static string? Value(JsonElement obj,string key)=>obj.TryGetProperty(key,out var v)?v.ValueKind==JsonValueKind.String?v.GetString():v.GetRawText():null;
    static bool Yes(JsonElement obj,string key)=>Value(obj,key) is "true" or "yes";
    static bool Off(JsonElement obj)=>Yes(obj,"disabled");
    static bool Owned(JsonElement obj,string id)=>Value(obj,"name")==Name(id)&&Value(obj,"comment")==Name(id)&&!Yes(obj,"dynamic");
    static int? Rate(string? raw){
        if(raw==null)return null;var parts=raw.Split('/');if(parts.Length!=2||parts[0]!=parts[1])return null;
        var s=parts[0];long bits;
        if(s.EndsWith('M')&&long.TryParse(s[..^1],out var m)&&m is >=1 and <=10000)bits=m*1_000_000;
        else if(!long.TryParse(s,out bits))return null;
        return bits>=1_000_000&&bits<=10_000_000_000&&bits%1_000_000==0?(int)(bits/1_000_000):null;
    }
    static bool Overlap(string? targets,string address){
        if(!IPAddress.TryParse(address,out var a))return true;
        if(string.IsNullOrWhiteSpace(targets))return true;
        foreach(var target in targets.Split(',')){
            var p=target.Trim().Split('/');if(!IPAddress.TryParse(p[0],out var b))return true;
            if(b.AddressFamily!=a.AddressFamily)continue;
            if(p.Length>2||p.Length==2&&(!int.TryParse(p[1],out var n)||n<0||n>32))return true;
            var bits=p.Length==1?32:int.Parse(p[1]);var x=a.GetAddressBytes();var y=b.GetAddressBytes();
            if(Enumerable.Range(0,bits).All(i=>(x[i/8]&(1<<(7-i%8)))==(y[i/8]&(1<<(7-i%8)))))return true;
        }
        return false;
    }
    async Task<JsonElement> Get(string path,CancellationToken ct){
        using var r=await http.GetAsync(new Uri(root!,"rest/"+path),ct);r.EnsureSuccessStatusCode();using var j=JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));return j.RootElement.Clone();
    }
    async Task Send(HttpMethod method,string path,object? body,CancellationToken ct){
        using var q=new HttpRequestMessage(method,new Uri(root!,"rest/"+path));if(body!=null)q.Content=JsonContent.Create(body);
        using var r=await http.SendAsync(q,ct);r.EnsureSuccessStatusCode();
    }
    async Task<JsonElement[]> Queues(CancellationToken ct)=>(await Get("queue/simple",ct)).EnumerateArray().ToArray();
    TrafficLimitView Unavailable()=>new(false,"unavailable",null,null,"Требуется настроенный RouterOS REST HTTPS (MikroTik). Windows QoS не ограничивает входящий поток.");
    static TrafficLimitView View(JsonElement[] queues,string id){
        var named=queues.Where(q=>Value(q,"name")==Name(id)).ToArray();
        if(named.Length==0)return new(true,"none",null,null,"Ограничение F5 не задано.");
        if(named.Length!=1||!Owned(named[0],id))return new(true,"conflict",null,null,"Имя занято чужой очередью; F5 её не изменяет.");
        var q=named[0];var rate=Rate(Value(q,"max-limit"));return new(true,Off(q)?"disabled":rate==null?"conflict":"configured",rate,Value(q,"target"),"Настройка очереди прочитана. Фактический предел необходимо проверить нагрузкой; FastTrack и IPv6 могут обходить очередь.");
    }
    internal async Task<TrafficLimitView> Read(string id,CancellationToken ct){
        if(root==null)return Unavailable();
        try{return View(await Queues(ct),id);}catch(Exception) when(!ct.IsCancellationRequested){return new(true,"error",null,null,"Не удалось прочитать очередь RouterOS. Проверьте подключение и разрешения.");}
    }
    internal async Task<IResult> Change(string id,string? ip,TrafficLimitRequest req,CancellationToken ct){
        if(!req.Confirm||req.Mbps<0||req.Mbps>10000)return Results.BadRequest(new{error="Подтвердите изменение и укажите 1–10000 Мбит/с (0 — снять ограничение)."});
        if(root==null)return Results.Conflict(new{error=Unavailable().Detail});
        await gate.WaitAsync(ct);
        try{
            var queues=await Queues(ct);var named=queues.Where(q=>Value(q,"name")==Name(id)).ToArray();
            if(named.Length>1||named.Any(q=>!Owned(q,id)))return Results.Conflict(new{error="Обнаружена чужая очередь с таким именем."});
            var old=named.Length==1?named[0]:(JsonElement?)null;
            var qid=old is {} existing?Value(existing,".id"):null;
            if(old!=null&&(qid==null||!qid.StartsWith('*')||qid.Length>32||!qid[1..].All(Uri.IsHexDigit)))return Results.Conflict(new{error="Идентификатор очереди не подтверждён."});
            if(req.Mbps==0){
                if(qid!=null)await Send(HttpMethod.Delete,"queue/simple/"+Uri.EscapeDataString(qid),null,ct);
                var cleared=View(await Queues(ct),id);return cleared.State=="none"?Results.Ok(cleared):Results.Conflict(new{error="Снятие ограничения не подтверждено."});
            }
            if(ip==null)return Results.Conflict(new{error="Нет свежего уникального локального IPv4 станции. Сначала подтвердите связь службы."});
            if(old is {} owned&&Value(owned,"target")!=ip+"/32"&&Value(owned,"target")!=ip)return Results.Conflict(new{error="IP станции изменился. Сначала снимите прежнее ограничение."});
            var leases=(await Get("ip/dhcp-server/lease",ct)).EnumerateArray().Where(l=>Value(l,"address")==ip&&Value(l,"active-address")==ip&&!Yes(l,"dynamic")&&Value(l,"status")=="bound").ToArray();
            if(leases.Length!=1)return Results.Conflict(new{error="Для ограничения требуется подтверждённая статическая DHCP-привязка этого IPv4 на RouterOS."});
            if((await Get("ip/firewall/filter",ct)).EnumerateArray().Any(q=>!Off(q)&&Value(q,"action")=="fasttrack-connection"))return Results.Conflict(new{error="FastTrack может обходить очередь. F5 не меняет правила маршрутизатора автоматически; нужен сетевой администратор."});
            if(queues.Any(q=>!Owned(q,id)&&!Off(q)&&Overlap(Value(q,"target"),ip)))return Results.Conflict(new{error="Пересекающаяся очередь RouterOS уже существует. F5 не изменяет чужие ограничения."});
            var value=new Dictionary<string,string>{{"name",Name(id)},{"comment",Name(id)},{"target",ip+"/32"},{"max-limit",req.Mbps+"M/"+req.Mbps+"M"},{"disabled","false"}};
            await Send(qid==null?HttpMethod.Put:HttpMethod.Patch,qid==null?"queue/simple":"queue/simple/"+Uri.EscapeDataString(qid),value,ct);
            var view=View(await Queues(ct),id);return view.State=="configured"&&view.Mbps==req.Mbps&&(view.Target==ip+"/32"||view.Target==ip)?Results.Ok(view):Results.Conflict(new{error="Маршрутизатор не подтвердил обе скорости. Обновите состояние."});
        }catch(Exception) when(!ct.IsCancellationRequested){return Results.Conflict(new{error="Операция RouterOS не подтверждена. Обновите состояние перед повтором."});}
        finally{gate.Release();}
    }
    internal static void SelfTest(){if(Rate("100M/100M")!=100||Rate("100000000/100000000")!=100||Rate("100M/20M")!=null||!Overlap("192.168.1.0/24","192.168.1.4")||Overlap("192.168.2.0/24","192.168.1.4"))throw new InvalidOperationException("Traffic limits");}
}
