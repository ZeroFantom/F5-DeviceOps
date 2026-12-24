using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

// Only directly attached private IPv4 networks. No remote login, credentials, or execution.
sealed record LanHost(string Ip, string? Hostname, DateTimeOffset LastSeen, DateTimeOffset CheckedAt, bool Reachable, string[] Ports, string DeviceType="unknown", string NameSource="none", DateTimeOffset? TypeVerifiedAt=null, string? DeviceModel=null, string? TypeSource=null, string? Label=null, string? StationName=null, string? StationId=null);
sealed record DeploymentApproval(string Id, string Ip, string Machine, string Club, string Channel, DateTimeOffset ApprovedAt, DateTimeOffset ExpiresAt, string State, string? AgentId = null, string? Detail = null);
sealed record ApproveHost(string Ip,string Machine,string Club,string Channel);
sealed record ApproveHostBatch(ApproveHost[] Hosts,bool Confirmed);
sealed class LanDiscovery : BackgroundService {
    readonly ConcurrentDictionary<string,LanHost> hosts=new();
    readonly object gate=new(); readonly string approvalFile;
    readonly List<DeploymentApproval> approvals;
    readonly ConcurrentDictionary<string,SemaphoreSlim> probes=new();
    readonly bool enabled; readonly HashSet<string> excluded; readonly SemaphoreSlim scanRequest=new(0,1);
    internal bool RequestScan(){if(!enabled)return false;try{scanRequest.Release();}catch(SemaphoreFullException){}return true;}
    string[] networks=[]; DateTimeOffset? lastCycle; string state="Ожидание";
    static readonly (int Port,string Name)[] protocols=[(22,"SSH"),(135,"RPC / WMI"),(445,"SMB"),(5985,"WinRM HTTP"),(5986,"WinRM HTTPS"),(3389,"RDP"),(80,"HTTP"),(631,"IPP"),(515,"LPD"),(9100,"RAW 9100")];
    readonly InitializationGate? initializationGate;
    public LanDiscovery(string dir,bool enabled,InitializationGate? initializationGate=null){this.initializationGate=initializationGate;this.enabled=enabled;excluded=(Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.LanExcludeIps)??"").Split([',',';',' ','\r','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Where(s=>IPAddress.TryParse(s,out var a)&&a.AddressFamily==AddressFamily.InterNetwork).Select(s=>IPAddress.Parse(s).ToString()).ToHashSet(StringComparer.Ordinal);approvalFile=Path.Combine(dir,"lan-approvals.json");approvals=File.Exists(approvalFile)?JsonSerializer.Deserialize<List<DeploymentApproval>>(File.ReadAllText(approvalFile))??[]:[];for(int i=0;i<approvals.Count;i++)if(approvals[i].State=="running")approvals[i]=approvals[i] with{State="review",Detail="Сервер перезапущен во время установки; проверьте ПК."};if(File.Exists(approvalFile))Save();}
    static uint Number(IPAddress a){var b=a.GetAddressBytes();return ((uint)b[0]<<24)|((uint)b[1]<<16)|((uint)b[2]<<8)|b[3];}
    static IPAddress Address(uint n)=>new(new byte[]{(byte)(n>>24),(byte)(n>>16),(byte)(n>>8),(byte)n});
    static bool Private(uint n)=>(n>>24)==10||(n>>20)==0xAC1||(n>>16)==0xC0A8;
    internal static uint[] LocalRange(IPAddress ip,IPAddress mask){var n=Number(ip);var m=Number(mask);if(!Private(n)||m==0)return [];var inverse=~m;if((inverse&(inverse+1))!=0)return [];var first=n&m;var last=first|inverse;if(last-first<2)return [];if(last-first>255){first=n&0xFFFFFF00;last=first|255;}return Enumerable.Range(1,(int)(last-first-1)).Select(i=>first+(uint)i).Where(a=>a!=n&&Private(a)).ToArray();}
    (string[],IPAddress[]) Targets(){var addresses=new HashSet<uint>();var local=new HashSet<uint>();var nets=new HashSet<string>();foreach(var nic in NetworkInterface.GetAllNetworkInterfaces().OrderBy(x=>x.Id)){if(nic.OperationalStatus!=OperationalStatus.Up||nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT))continue;var properties=nic.GetIPProperties();foreach(var gateway in properties.GatewayAddresses)if(gateway.Address.AddressFamily==AddressFamily.InterNetwork)local.Add(Number(gateway.Address));foreach(var u in properties.UnicastAddresses){if(u.Address.AddressFamily!=AddressFamily.InterNetwork||u.IPv4Mask==null)continue;var n=Number(u.Address);local.Add(n);var range=LocalRange(u.Address,u.IPv4Mask);if(range.Length==0)continue;nets.Add(Address(range[0])+" – "+Address(range[^1]));foreach(var a in range)addresses.Add(a);}}return(nets.Order().ToArray(),addresses.Except(local).Order().Select(Address).Where(a=>!excluded.Contains(a.ToString())).Take(254).ToArray());}
    static async Task<bool> Open(IPAddress ip,int port,CancellationToken stop){using var client=new TcpClient(AddressFamily.InterNetwork);using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);timeout.CancelAfter(600);try{await client.ConnectAsync(ip,port,timeout.Token);return true;}catch(SocketException){return false;}catch(OperationCanceledException) when(!stop.IsCancellationRequested){return false;}}
    static async Task<bool> PingHost(IPAddress ip){try{using var p=new Ping();return (await p.SendPingAsync(ip,600)).Status==IPStatus.Success;}catch(PingException){return false;}catch(PlatformNotSupportedException){return false;}}
    async Task Probe(IPAddress ip,CancellationToken stop){
        var address=ip.ToString();var probeGate=probes.GetOrAdd(address,_=>new SemaphoreSlim(1,1));await probeGate.WaitAsync(stop);try{
        var ping=PingHost(ip);var tests=protocols.Select(async p=>(p.Name,Open:await Open(ip,p.Port,stop))).ToArray();
        var result=await Task.WhenAll(tests);bool reachable=await ping||result.Any(p=>p.Open);var now=DateTimeOffset.UtcNow;hosts.TryGetValue(address,out var previous);
        if(!reachable){if(previous!=null)hosts[address]=previous with{Reachable=false,CheckedAt=now,Ports=[]};return;}
        var ports=result.Where(p=>p.Open).Select(p=>p.Name).ToArray();
        string? dns=null;try{var entry=await Dns.GetHostEntryAsync(ip).WaitAsync(TimeSpan.FromMilliseconds(800),stop);if(LanIdentity.ValidName(entry.HostName)&&entry.AddressList.Contains(ip))dns=entry.HostName;}catch(SocketException){}catch(TimeoutException){}
        string? netbios=null;if(ports.Contains("RPC / WMI")||ports.Contains("SMB")||ports.Contains("RDP"))netbios=await LanIdentity.NodeName(ip,stop);
        var name=dns??netbios;var source=dns!=null?"dns":netbios!=null?"netbios":"none";
        var type=LanIdentity.Classify(name,ports,netbios!=null);
        var peripheral=await LanPeripheralIdentity.Probe(ip,name,ports,type,stop);
        var verified=previous?.TypeVerifiedAt;
        if(peripheral!=null){type=peripheral.Type;verified=peripheral.Source=="http-fingerprint"?DateTimeOffset.UtcNow:null;}
        else if(previous!=null&&verified.HasValue&&now-verified.Value<TimeSpan.FromMinutes(10)&&dns!=null&&string.Equals(previous.Hostname,dns,StringComparison.OrdinalIgnoreCase)&&ports.SequenceEqual(previous.Ports)&&previous.DeviceType is "windows-workstation" or "windows-server")type=previous.DeviceType;else verified=null;
        hosts[address]=new(address,name,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true,ports,type,source,verified,peripheral?.Model,peripheral?.Source);
        }finally{probeGate.Release();}
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken){if(initializationGate!=null)await initializationGate.WaitReady(stoppingToken);if(!enabled){lock(gate)state="Отключено";return;}while(!stoppingToken.IsCancellationRequested){try{var (nets,ips)=Targets();lock(gate){networks=nets;state=ips.Length==0?"Нет подходящей локальной сети":"Обновление";}var targets=ips.Select(x=>x.ToString()).ToHashSet();foreach(var k in hosts.Keys)if(!targets.Contains(k))hosts.TryRemove(k,out _);await Parallel.ForEachAsync(ips.OrderBy(ip=>hosts.TryGetValue(ip.ToString(),out var h)&&IsPc(h)&&h.Reachable?0:1).ThenBy(ip=>hosts.TryGetValue(ip.ToString(),out var h)?h.CheckedAt:DateTimeOffset.MinValue),new ParallelOptions{MaxDegreeOfParallelism=24,CancellationToken=stoppingToken},async (ip,ct)=>await Probe(ip,ct));foreach(var (k,v) in hosts)if(DateTimeOffset.UtcNow-v.LastSeen>TimeSpan.FromHours(24))hosts.TryRemove(k,out _);lock(gate){lastCycle=DateTimeOffset.UtcNow;state=ips.Length==0?"Нет подходящей локальной сети":"Наблюдение";}}catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}catch(Exception){lock(gate)state="Ошибка обнаружения; повтор в следующем цикле";}await scanRequest.WaitAsync(TimeSpan.FromSeconds(5),stoppingToken);}}
    static bool IsPc(LanHost h)=>h.DeviceType is "windows-candidate" or "windows-workstation";
    internal void RecordType(string ip,string hostname,string type){if(type is not ("windows-workstation" or "windows-server"))return;if(hosts.TryGetValue(ip,out var h)&&IsPc(h)&&h.Reachable&&h.NameSource=="dns"&&string.Equals(h.Hostname,hostname,StringComparison.OrdinalIgnoreCase)&&DateTimeOffset.UtcNow-h.CheckedAt<TimeSpan.FromMinutes(2))hosts.TryUpdate(ip,h with{DeviceType=type,TypeVerifiedAt=DateTimeOffset.UtcNow},h);}
    // Unauthenticated hints for the administrator, never automatic credential targets.
    internal string[] NasCandidates(string host)=>hosts.Values.Where(h=>h.Reachable&&DateTimeOffset.UtcNow-h.CheckedAt<TimeSpan.FromMinutes(2)&&h.Ports.Contains("SMB")&&h.Hostname!=null&&(string.Equals(h.Hostname,host,StringComparison.OrdinalIgnoreCase)||(!host.Contains('.')&&string.Equals(h.Hostname.Split('.')[0],host,StringComparison.OrdinalIgnoreCase)))).Select(h=>h.Ip).Distinct().Take(8).ToArray();
    static bool NameForChannel(LanHost h,string? channel)=>h.Hostname!=null&&(h.NameSource=="dns"||channel=="SSH"&&h.NameSource=="netbios");
    internal LanHost? FreshHost(string ip,string? channel=null)=>hosts.TryGetValue(ip,out var h)&&IsPc(h)&&NameForChannel(h,channel)&&h.Reachable&&DateTimeOffset.UtcNow-h.CheckedAt<TimeSpan.FromMinutes(2)?h:null;
    internal async Task<LanHost?> RefreshHost(string ip,string? channel,CancellationToken ct){
        if(!enabled||!SshManagement.PrivateIp(ip)||!SshManagement.OnLink(ip)||excluded.Contains(ip))return null;
        var (_,targets)=Targets();if(!targets.Any(a=>a.ToString()==ip))return null;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromSeconds(10));
        try{await Probe(IPAddress.Parse(ip),limit.Token);return FreshHost(ip,channel);}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){return null;}
    }
    internal string[] SshCandidates()=>hosts.Values.Where(h=>IsPc(h)&&h.Reachable&&DateTimeOffset.UtcNow-h.CheckedAt<TimeSpan.FromMinutes(2)&&h.Ports.Contains("SSH")).Select(h=>h.Ip).ToArray();
    internal bool Observed(string ip)=>enabled&&hosts.ContainsKey(ip);
    internal string[]? CabinetRelays(string id,Func<string,bool> isStation){
        if(!enabled || !string.Equals(id,Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.CabinetPingStationId),StringComparison.OrdinalIgnoreCase))return null;
        var now=DateTimeOffset.UtcNow;
        return hosts.Values.Where(h=>FreshRelay(h,now)&&!isStation(h.Ip))
            .Select(h=>h.Ip).Order(StringComparer.Ordinal).Take(32).ToArray();
    }
    internal static bool FreshRelay(LanHost h,DateTimeOffset now)=>
        h is {Reachable:true,DeviceType:"cabinet-relay-candidate",TypeSource:"http-fingerprint",
            DeviceModel:"GKIoT GT1001 Ethernet to TTL",StationId:null,TypeVerifiedAt:{} verified}
        &&verified<=now&&now-verified<TimeSpan.FromSeconds(75)
        &&h.CheckedAt<=now&&now-h.CheckedAt<TimeSpan.FromSeconds(75);
    public object View(Dictionary<string,string> labels,Dictionary<string,LanLabels.Station> stations){lock(gate){var now=DateTimeOffset.UtcNow;return new {enabled,state,networks,lastCycle,hosts=hosts.Values.OrderBy(x=>Number(IPAddress.Parse(x.Ip))).Select(x=>{
        bool live=x.Reachable&&now-x.CheckedAt<TimeSpan.FromMinutes(2);
        var station=live?stations.GetValueOrDefault(x.Ip):null;
        return x with{Reachable=live,Label=labels.GetValueOrDefault(x.Ip),StationName=station?.Name,StationId=station?.Id};
    }).ToArray(),approvals=approvals.Select(x=>x.State=="approved"&&x.ExpiresAt<=now?x with{State="expired"}:x).ToArray()};}}
    void Save(){var tmp=approvalFile+".tmp";File.WriteAllText(tmp,JsonSerializer.Serialize(approvals));File.Move(tmp,approvalFile,true);}
    public DeploymentApproval Approve(ApproveHost req)=>ApproveCore(req,true);
    DeploymentApproval ApproveCore(ApproveHost req,bool persist){lock(gate){var now=DateTimeOffset.UtcNow;if(req==null||req.Ip==null||!hosts.TryGetValue(req.Ip,out var h)||!h.Reachable||now-h.CheckedAt>TimeSpan.FromMinutes(2))throw new InvalidDataException("ПК не подтверждён свежим сетевым наблюдением.");if(!IsPc(h))throw new InvalidDataException("Устройство не распознано как кандидат Windows.");if(req.Machine==null||!Regex.IsMatch(req.Machine,@"\A[A-Za-z0-9][A-Za-z0-9-]{0,14}\z")||string.IsNullOrWhiteSpace(req.Club)||req.Club.Length>80||req.Channel is not ("WinRM HTTPS" or "SSH" or "SMB" or "GPO / MDM"))throw new InvalidDataException("Проверьте имя Windows, клуб и способ управления.");if(req.Channel!="GPO / MDM"&&!h.Ports.Contains(req.Channel))throw new InvalidDataException("Порт выбранного канала не обнаружен.");if(approvals.Any(x=>x.Ip==req.Ip&&(x.State=="running"||x.State=="review"||(x.State=="approved"&&x.ExpiresAt>now))))throw new InvalidDataException("Уже есть действующее одобрение.");approvals.RemoveAll(x=>x.State!="running"&&x.State!="review"&&x.ExpiresAt<now.AddDays(-30));if(approvals.Count>=1000)throw new InvalidDataException("Журнал одобрений заполнен.");var a=new DeploymentApproval(Guid.NewGuid().ToString("N"),req.Ip,req.Machine,req.Club.Trim(),req.Channel,now,now.AddHours(1),"approved");approvals.Add(a);if(persist){try{Save();}catch{approvals.Remove(a);throw;}}return a;}}
    public DeploymentApproval[] ApproveBatch(ApproveHostBatch req){
        if(!req.Confirmed||req.Hosts is not {Length:>=1 and <=30}||req.Hosts.Any(h=>h==null)||req.Hosts.Select(h=>h.Ip).Distinct(StringComparer.Ordinal).Count()!=req.Hosts.Length)throw new InvalidDataException("Выберите 1–30 разных ПК и подтвердите планы.");
        lock(gate){var before=approvals.ToArray();var result=new List<DeploymentApproval>();try{foreach(var h in req.Hosts)result.Add(ApproveCore(h,false));Save();return result.ToArray();}catch{approvals.Clear();approvals.AddRange(before);throw;}}
    }
    public DeploymentApproval Claim(string id){lock(gate){var i=approvals.FindIndex(a=>a.Id==id);if(i<0)throw new InvalidDataException("План не найден.");var a=approvals[i];var now=DateTimeOffset.UtcNow;if(a.State!="approved"||a.ExpiresAt<=now||a.Channel is not ("WinRM HTTPS" or "SSH"))throw new InvalidDataException("Требуется действующее одобрение WinRM HTTPS или SSH.");if(!hosts.TryGetValue(a.Ip,out var h)||!IsPc(h)||!NameForChannel(h,a.Channel)||!h.Reachable||now-h.CheckedAt>TimeSpan.FromMinutes(2)||!h.Ports.Contains(a.Channel))throw new InvalidDataException("Нет свежего подтверждения выбранного канала.");approvals[i]=a with{State="running",Detail="Начато"};try{Save();}catch{approvals[i]=a;throw;}return approvals[i];}}
    public void Associate(string id,string agentId){lock(gate){var i=approvals.FindIndex(a=>a.Id==id&&a.State=="running");if(i<0)throw new InvalidDataException("План больше не активен");approvals[i]=approvals[i] with{AgentId=agentId};Save();}}
    public void Finish(string id,string state,string detail){lock(gate){var i=approvals.FindIndex(a=>a.Id==id&&a.State=="running");if(i>=0){approvals[i]=approvals[i] with{State=state,Detail=detail};Save();}}}
    public DeploymentApproval? Find(string id){lock(gate)return approvals.Find(a=>a.Id==id);}
    public bool Acknowledge(string id){lock(gate){var i=approvals.FindIndex(a=>a.Id==id&&a.State=="review");if(i<0)return false;approvals[i]=approvals[i] with{State="reviewed",Detail="Администратор подтвердил ручную проверку результата"};Save();return true;}}
    public bool Revoke(string id){lock(gate){var i=approvals.FindIndex(x=>x.Id==id&&x.State=="approved");if(i<0)return false;var old=approvals[i];approvals[i]=old with{State="revoked"};try{Save();}catch{approvals[i]=old;throw;}return true;}}
}
