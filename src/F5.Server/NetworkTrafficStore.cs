using System.Net;
using System.Text.Json;
using F5.Shared;
sealed partial class NetworkTrafficStore(ClubAnalytics analytics) {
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
    public record Entry(DateTimeOffset At,string? ObservedIp,NetworkSample Sample);
    public record Station(string Id,string Name,bool Fresh,Entry? Latest,Point[] History,string? Country,string? Region);
    static bool Speed(double? n)=>n==null||double.IsFinite(n.Value)&&n>=0&&n<=1_000_000;
    static bool Ip(string? s)=>s!=null&&s.Length<=64&&IPAddress.TryParse(s,out _);
    static bool Public(string? s){if(!IPAddress.TryParse(s,out var a)||IPAddress.IsLoopback(a))return false;var b=a.GetAddressBytes();return a.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork?b[0]!=0&&b[0]!=10&&b[0]!=127&&b[0]<224&&!(b[0]==169&&b[1]==254)&&!(b[0]==172&&b[1]>=16&&b[1]<=31)&&!(b[0]==192&&b[1]==168)&&!(b[0]==100&&b[1]>=64&&b[1]<=127):!a.IsIPv6LinkLocal&&!a.IsIPv6SiteLocal&&!a.IsIPv6Multicast&&!a.IsIPv4MappedToIPv6&&(b[0]&0xe0)==0x20;}
    static bool Label(string? s)=>s==null||s.Length<=100&&!s.Any(char.IsControl);
    static bool BytesValid(NetworkSample s)=>s.DownloadBytes==null&&s.UploadBytes==null&&s.IntervalSeconds==null||s.DownloadBytes is >=0 and <=15000000000000&&s.UploadBytes is >=0 and <=15000000000000&&s.IntervalSeconds is {} seconds&&double.IsFinite(seconds)&&seconds>=1&&seconds<=120&&s.DownloadMbps is {} rx&&s.UploadMbps is {} tx&&Math.Abs(rx-s.DownloadBytes.Value*8d/seconds/1000000)<.01&&Math.Abs(tx-s.UploadBytes.Value*8d/seconds/1000000)<.01;
    public static bool Valid(NetworkSample s)=>(s.StationNetwork?.Valid()??true)&&s.TraceState is (null or "starting" or "denied" or "busy" or "failed" or "active")&&BytesValid(s)&&s.LocalIps is {Length:<=16}&&s.LocalIps.All(Ip)&&s.Applications is {Length:<=30}&&s.Applications.All(a=>a!=null&&a.Name is {Length:>0 and <=80}&&!a.Name.Any(char.IsControl)&&Speed(a.DownloadMbps)&&Speed(a.UploadMbps))&&Speed(s.DownloadMbps)&&Speed(s.UploadMbps)&&s.ApplicationState is "estimated" or "unavailable"&&(s.PublicIp==null||Public(s.PublicIp));
    public bool Append(string id,IPAddress? source,NetworkSample sample){
        var now=DateTimeOffset.UtcNow;
        lock(gate){
            if(latest.TryGetValue(id,out var before)&&now-before.At<TimeSpan.FromSeconds(5))return false;
            analytics.Network(id,sample,new(now,sample.DownloadMbps,sample.UploadMbps));
            latest[id]=new(now,source is {IsIPv4MappedToIPv6:true}?source.MapToIPv4().ToString():source?.ToString(),sample with{Applications=sample.Applications.Select(a=>a with{Routing=NetworkRouting.IsTool(a.Name)}).ToArray()});
            if(sample.PublicIp is {} ip&&!string.Equals(Environment.GetEnvironmentVariable("F5_NETWORK_GEO"),"false",StringComparison.OrdinalIgnoreCase)&&(!geo.TryGetValue(ip,out var g)||!g.Fresh(now))&&resolving.Count<8&&resolving.Add(ip))_ = Resolve(ip);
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
    internal bool ZapretAllowed(string id){
        lock(gate){
            var now=DateTimeOffset.UtcNow;
            return latest.TryGetValue(id,out var e)&&e.At<=now&&now-e.At<=SampleLifetime&&
                e.Sample.PublicIp is {} ip&&Public(ip)&&geo.TryGetValue(ip,out var location)&&location.Fresh(now)&&location.Code=="RU";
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
            }
        }
    }
    internal Dictionary<string,LanLabels.Station> StationNames((string Id,string Name)[] stations){
        lock(gate)return LanLabels.Match(stations.Select(s=>(s.Id,s.Name,latest.GetValueOrDefault(s.Id))),DateTimeOffset.UtcNow);
    }
    public Station Read(AgentView a,bool detailed){
        lock(gate){latest.TryGetValue(a.Id,out var e);var now=DateTimeOffset.UtcNow;var g=e?.Sample.PublicIp is {} ip&&geo.TryGetValue(ip,out var v)&&v.Fresh(now)?v:null;
            var fresh=e!=null&&now-e.At<=SampleLifetime;
            // The fleet picker needs each station's own adapter IDs. Keep application
            // and history data on the detail route, and never offer stale inventory.
            if(!detailed&&e!=null)e=e with{Sample=e.Sample with{Applications=[],StationNetwork=fresh?e.Sample.StationNetwork:null}};
            return new(a.Id,a.Name,fresh,e,detailed?analytics.History(a.Id,now):[],g?.Country,g?.Region);
        }
    }
    internal string? Target(string id,AgentView[] all){lock(gate){var now=DateTimeOffset.UtcNow;if(!latest.TryGetValue(id,out var e)||now-e.At>SampleLifetime||!IPAddress.TryParse(e.ObservedIp,out var ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||!e.Sample.LocalIps.Contains(ip.ToString()))return null;var b=ip.GetAddressBytes();if(!(b[0]==10||b[0]==192&&b[1]==168||b[0]==172&&b[1]>=16&&b[1]<=31))return null;if(all.Any(a=>a.Id!=id&&latest.TryGetValue(a.Id,out var other)&&now-other.At<=SampleLifetime&&other.ObservedIp==e.ObservedIp))return null;return ip.ToString();}}
    public void Remove(string id){lock(gate){latest.Remove(id);pending.Remove(id);}}
    internal static void SelfTest(){var s=new NetworkSample(["192.168.1.2"],125,25,[new("steam",100,5,false)],"estimated");if(!Valid(s)||Valid(s with{DownloadMbps=-1})||Valid(s with{LocalIps=["not-ip"]})||Valid(s with{PublicIp="192.168.1.1"}))throw new InvalidOperationException("Network contract");ZapretRegionSelfTest();}
}
