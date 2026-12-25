using System.Net;
using System.Text.Json;
using F5.Shared;
sealed partial class NetworkTrafficStore(ClubAnalytics analytics) {
    internal Action? AddressesChanged {get;init;}
    internal DependencyDiagnostics? Diagnostics {get;set;}
    readonly object gate=new();
    readonly Dictionary<string,Entry> latest=new(StringComparer.Ordinal);
    static readonly TimeSpan SampleLifetime=TimeSpan.FromSeconds(45);
    static readonly TimeSpan GeoLifetime=TimeSpan.FromHours(12);
    sealed record Location(DateTimeOffset At,string? Country=null,string? Region=null,string? Code=null){
        // Retry transient lookup failures earlier. An uncertain country never authorizes a start.
        internal bool Fresh(DateTimeOffset now)=>At<=now&&now-At<(Code==null?TimeSpan.FromMinutes(5):GeoLifetime);
    }
    readonly Dictionary<string,Location> geo=new(StringComparer.Ordinal);
    readonly HashSet<string> resolving=new(StringComparer.Ordinal);
    readonly HttpClient client=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(5)};
    readonly Dictionary<string,NetworkCommand> pending=new();
    public IResult Schedule(string id,NetworkAction request){
        if(!request.Valid())return Results.BadRequest();
        lock(gate){
            var now=DateTimeOffset.UtcNow;
            if(!latest.TryGetValue(id,out var sample)||now-sample.At>SampleLifetime||sample.Sample.StationNetwork is not {} state)
                return Results.Conflict(new{error="Обновите Service и дождитесь свежего отчёта."});
            if(pending.TryGetValue(id,out var previous)&&previous.Expires>now)
                return Results.Conflict(new{error="Предыдущее действие ещё выполняется."});
            if(request.Action=="limit"&&state.UploadLimitMbps==null)
                return Results.Conflict(new{error="QoS недоступна на данном ПК."});
            if(request.Action=="link"&&!state.Adapters.Any(a=>a.Id==request.AdapterId&&a.LinkOptions?.Contains(request.Mbps)==true))
                return Results.Conflict(new{error="Режим Ethernet не поддерживается адаптером."});
            if(!state.Supports(request))
                return Results.Conflict(new{error="Адаптер недоступен или его состояние изменилось."});
            var cmd=new NetworkCommand(Guid.NewGuid(),request,now.AddSeconds(90));
            pending[id]=cmd;
            return Results.Ok(cmd);
        }
    }
    public IResult Receive(string id,IPAddress? source,NetworkSample sample){
        if(!Valid(sample))return Results.BadRequest();
        lock(gate){
            if(sample.StationNetwork is {Result:{Success:true} outcome} state){
                // A service acknowledgement and the reported configuration must agree.
                if(pending.TryGetValue(id,out var expected)&&expected.Id==outcome.Id&&!state.Confirms(expected.Request))
                    sample=sample with{StationNetwork=state with{Result=outcome with{Success=false,Message="Служба ответила, но новое состояние не подтверждено."}}};
                else if(latest.TryGetValue(id,out var prior)&&prior.Sample.StationNetwork?.Result is {Success:false} rejected&&rejected.Id==outcome.Id)
                    sample=sample with{StationNetwork=state with{Result=rejected}};
            }
            if(!Append(id,source,sample))return Results.StatusCode(429);
            if(!pending.TryGetValue(id,out var cmd))return Results.NoContent();
            if(cmd.Expires<=DateTimeOffset.UtcNow||sample.StationNetwork?.Result?.Id==cmd.Id){
                pending.Remove(id);
                return Results.NoContent();
            }
            return sample.StationNetwork?.Supports(cmd.Request)==true?Results.Ok(cmd):Results.NoContent();
        }
    }
    public record Point(DateTimeOffset At,double? DownloadMbps,double? UploadMbps);
    public record Entry(DateTimeOffset At,string? ObservedIp,NetworkSample Sample){
        // A station report is immutable. Scan its adapters once on receipt, not
        // on every fleet refresh or heartbeat. This field stays off the wire.
        internal bool? Vpn {get;}=VpnStatus(Sample.StationNetwork);
    }
    public record Station(string Id,string Name,bool Fresh,Entry? Latest,Point[] History,string? Country,string? Region,
        string? CountryCode=null,bool? Vpn=null);
    static bool Speed(double? n)=>n==null||double.IsFinite(n.Value)&&n>=0&&n<=1_000_000;
    static bool Ip(string? s)=>s!=null&&s.Length<=64&&IPAddress.TryParse(s,out _);
    static bool Public(string? s){if(!IPAddress.TryParse(s,out var a)||IPAddress.IsLoopback(a))return false;var b=a.GetAddressBytes();return a.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork?b[0]!=0&&b[0]!=10&&b[0]!=127&&b[0]<224&&!(b[0]==169&&b[1]==254)&&!(b[0]==172&&b[1]>=16&&b[1]<=31)&&!(b[0]==192&&b[1]==168)&&!(b[0]==100&&b[1]>=64&&b[1]<=127):!a.IsIPv6LinkLocal&&!a.IsIPv6SiteLocal&&!a.IsIPv6Multicast&&!a.IsIPv4MappedToIPv6&&(b[0]&0xe0)==0x20;}
    static bool Label(string? s)=>s==null||s.Length<=100&&!s.Any(char.IsControl);
    static bool BytesValid(NetworkSample s)=>s.DownloadBytes==null&&s.UploadBytes==null&&s.IntervalSeconds==null||s.DownloadBytes is >=0 and <=15000000000000&&s.UploadBytes is >=0 and <=15000000000000&&s.IntervalSeconds is {} seconds&&double.IsFinite(seconds)&&seconds>=1&&seconds<=120&&s.DownloadMbps is {} rx&&s.UploadMbps is {} tx&&Math.Abs(rx-s.DownloadBytes.Value*8d/seconds/1000000)<.01&&Math.Abs(tx-s.UploadBytes.Value*8d/seconds/1000000)<.01;
    static bool Ipv4(string? value)=>Ip(value)&&IPAddress.TryParse(value,out var a)&&
        a.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork&&!IPAddress.IsLoopback(a)&&
        a.GetAddressBytes()[0] is >0 and <224&&a.ToString()==value;
    static bool FlowsValid(NetworkSample s)=>s.Flows==null||s.Flows.Length<=16&&
        s.Flows.All(f=>f!=null&&f.Adapter is {Length:>0}&&Label(f.Adapter)&&Ipv4(f.LocalIp)&&s.LocalIps.Contains(f.LocalIp)&&
            f.Prefix is >=0 and <=32&&(f.Gateway==null||Ipv4(f.Gateway))&&(f.LinkMbps==null||f.LinkMbps is >0 and <=1_000_000)&&
            Speed(f.DownloadMbps)&&Speed(f.UploadMbps)&&(f.DownloadMbps==null)==(f.UploadMbps==null))&&
        s.Flows.Select(f=>f.Adapter).Distinct(StringComparer.OrdinalIgnoreCase).Count()==s.Flows.Length;
    public static bool Valid(NetworkSample s)=>(s.StationNetwork?.Valid()??true)&&s.TraceState is (null or "starting" or "denied" or "busy" or "failed" or "active")&&BytesValid(s)&&s.LocalIps is {Length:<=16}&&s.LocalIps.All(Ip)&&FlowsValid(s)&&s.Applications is {Length:<=30}&&s.Applications.All(a=>a!=null&&a.Name is {Length:>0 and <=80}&&!a.Name.Any(char.IsControl)&&Speed(a.DownloadMbps)&&Speed(a.UploadMbps))&&Speed(s.DownloadMbps)&&Speed(s.UploadMbps)&&s.ApplicationState is "estimated" or "unavailable"&&(s.PublicIp==null||Public(s.PublicIp));
    // Older services report a running process even with WARP disconnected.
    static NetworkSample ConfirmWarp(NetworkSample sample){
        if(sample.Tools is not {Warp:true} tools)return sample;
        var active=sample.StationNetwork?.Adapters.Any(a=>a.Enabled&&a.Connected&&NetworkRouting.WarpAdapter(a.Name,a.Description))==true;
        return active?sample:sample with{Tools=tools with{Warp=false}};
    }
    public bool Append(string id,IPAddress? source,NetworkSample sample){
        var now=DateTimeOffset.UtcNow;
        lock(gate){
            if(latest.TryGetValue(id,out var before)&&now-before.At<TimeSpan.FromSeconds(5))return false;
            sample=ConfirmWarp(sample);
            analytics.Network(id,sample,new(now,sample.DownloadMbps,sample.UploadMbps));
            latest[id]=new(now,source is {IsIPv4MappedToIPv6:true}?source.MapToIPv4().ToString():source?.ToString(),sample with{Applications=sample.Applications.Select(a=>a with{Routing=NetworkRouting.IsTool(a.Name)}).ToArray()});
            var current=latest[id];
            if(!Fresh(before,now)||before!.ObservedIp!=current.ObservedIp||before.Sample.PublicIp!=sample.PublicIp||
                !before.Sample.LocalIps.SequenceEqual(sample.LocalIps)||before.Vpn!=current.Vpn||before.Sample.Tools!=sample.Tools)
                AddressesChanged?.Invoke();
            if(sample.PublicIp is {} ip&&!string.Equals(Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.NetworkGeo),"false",StringComparison.OrdinalIgnoreCase)&&(!geo.TryGetValue(ip,out var g)||!g.Fresh(now))&&resolving.Count<8&&resolving.Add(ip))_ = Resolve(ip);
            return true;
        }
    }
    static Location ParseLocation(string ip,JsonElement json,DateTimeOffset now){
        string? Value(string field)=>json.TryGetProperty(field,out var v)&&v.ValueKind==JsonValueKind.String&&Label(v.GetString())?v.GetString():null;
        if(json.ValueKind!=JsonValueKind.Object||json.TryGetProperty("error",out var error)&&error.ValueKind!=JsonValueKind.False||
            !IPAddress.TryParse(Value("ip"),out var observed)||!IPAddress.TryParse(ip,out var expected)||!expected.Equals(observed))
            return new(now);
        var code=Value("country_code");
        return new(now,Value("country_name"),Value("region"),code is {Length:2}&&code.All(char.IsAsciiLetterUpper)?code:null);
    }
    // Neither a foreign IP nor a process name proves a VPN connection. Match
    // known tunnel drivers only. A generic TAP/Wintun device alone is ambiguous.
    static readonly string[] VpnDrivers=[
        "WireGuard Tunnel","OpenVPN Data Channel Offload","OpenVPN Connect",
        "Cisco AnyConnect Secure Mobility Client Virtual Miniport Adapter",
        "Cisco Secure Client Virtual Miniport Adapter","Fortinet SSL VPN Virtual Ethernet Adapter",
        "NordLynx Tunnel","ProtonVPN Tunnel","Mullvad Tunnel","AmneziaVPN Tunnel"
    ];
    static bool? VpnStatus(StationNetwork? state){
        if(state==null)return null;
        bool? result=null;
        foreach(var a in state.Adapters){
            const StringComparison cmp=StringComparison.OrdinalIgnoreCase;
            bool Has(string value)=>a.Name.Contains(value,cmp)||a.Description.Contains(value,cmp);
            if(Has("warp")||Has("cloudflare")||Has("hyper-v")||Has("vEthernet")||Has("fixnet"))continue;
            if(!VpnDrivers.Any(driver=>a.Description.StartsWith(driver,cmp))&&
                !(Has("OpenVPN")&&(a.Description.StartsWith("TAP-Windows Adapter",cmp)||a.Description.StartsWith("Wintun",cmp))))continue;
            if(a.Enabled&&a.Connected)return true;
            if(!a.Connected)result=false;
        }
        return result;
    }
    // The country and the command gate must always refer to the same fresh IP.
    Location? ConfirmedLocation(string? ip,DateTimeOffset now)=>
        ip!=null&&Public(ip)&&geo.TryGetValue(ip,out var v)&&v.Code!=null&&v.Fresh(now)?v:null;
    static bool Fresh(Entry? e,DateTimeOffset now)=>e!=null&&e.At<=now&&now-e.At<=SampleLifetime;
    NetworkBadges? Current(Entry? entry,DateTimeOffset now){
        if(!Fresh(entry,now))return null;
        var sample=entry!.Sample;
        var location=ConfirmedLocation(sample.PublicIp,now);
        var tools=sample.Tools;
        return new(sample.PublicIp,location?.Code,location?.Country,location?.Region,
            tools?.Zapret,tools?.Warp,tools?.Fixnet,entry.Vpn);
    }
    internal NetworkBadges? Badges(string id){
        lock(gate)return Current(latest.GetValueOrDefault(id),DateTimeOffset.UtcNow);
    }
    internal bool ZapretAllowed(string id){
        lock(gate){
            var now=DateTimeOffset.UtcNow;
            return latest.TryGetValue(id,out var e)&&Fresh(e,now)&&ConfirmedLocation(e.Sample.PublicIp,now)?.Code=="RU";
        }
    }
    async Task Resolve(string ip){
        Location? location=null;
        try{
            using var resp=await client.GetAsync("https://ipapi.co/"+Uri.EscapeDataString(ip)+"/json/");
            if(resp.IsSuccessStatusCode){
                using var json=JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                location=ParseLocation(ip,json.RootElement,DateTimeOffset.UtcNow);
            }
            if(location?.Code==null)Diagnostics?.Report(DependencyDiagnostics.Failure.GeoLookup);
        }catch(Exception e){Diagnostics?.Report(DependencyDiagnostics.Failure.GeoLookup,e);}
        finally{
            lock(gate){
                if(geo.Count>=1024&&!geo.ContainsKey(ip))geo.Remove(geo.OrderBy(x=>x.Value.At).First().Key);
                geo[ip]=location??new(DateTimeOffset.UtcNow);
                resolving.Remove(ip);
                if(location?.Code!=null)AddressesChanged?.Invoke();
            }
        }
    }
    internal Dictionary<string,LanLabels.Station> StationNames((string Id,string Name)[] stations){
        lock(gate)return LanLabels.Match(stations.Select(s=>(s.Id,s.Name,latest.GetValueOrDefault(s.Id))),DateTimeOffset.UtcNow);
    }
    public Station Read(AgentView a,bool detailed){
        lock(gate){latest.TryGetValue(a.Id,out var e);var now=DateTimeOffset.UtcNow;
            var badges=Current(e,now);
            var fresh=badges!=null;
            // The fleet picker needs each station's own adapter IDs. Keep application
            // and history data on the detail route, and never offer stale inventory.
            if(!detailed&&e!=null)e=e with{Sample=e.Sample with{Applications=[],StationNetwork=fresh?e.Sample.StationNetwork:null}};
            return new(a.Id,a.Name,fresh,e,detailed?analytics.History(a.Id,now):[],badges?.Country,badges?.Region,badges?.CountryCode,badges?.Vpn);
        }
    }
    internal string? Target(string id,AgentView[] all){lock(gate){var now=DateTimeOffset.UtcNow;if(!latest.TryGetValue(id,out var e)||now-e.At>SampleLifetime||!IPAddress.TryParse(e.ObservedIp,out var ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||!e.Sample.LocalIps.Contains(ip.ToString()))return null;var b=ip.GetAddressBytes();if(!(b[0]==10||b[0]==192&&b[1]==168||b[0]==172&&b[1]>=16&&b[1]<=31))return null;if(all.Any(a=>a.Id!=id&&latest.TryGetValue(a.Id,out var other)&&now-other.At<=SampleLifetime&&other.ObservedIp==e.ObservedIp))return null;return ip.ToString();}}
    public void Remove(string id){lock(gate){latest.Remove(id);pending.Remove(id);}}
    internal static void SelfTest(){var s=new NetworkSample(["192.168.1.2"],125,25,[new("steam",100,5,false)],"estimated");if(!Valid(s)||Valid(s with{DownloadMbps=-1})||Valid(s with{LocalIps=["not-ip"]})||Valid(s with{PublicIp="192.168.1.1"}))throw new InvalidOperationException("Network contract");NetworkOutcomeSelfTest();ZapretRegionSelfTest();}
}
