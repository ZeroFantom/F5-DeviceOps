using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using F5.Shared;

sealed class NetworkMonitor {
    readonly object gate=new();
    Dictionary<int,(long Rx,long Tx)> appBytes=new();
    Dictionary<string,(long Rx,long Tx)> previous=new();
    long last=Stopwatch.GetTimestamp(),appLast=Stopwatch.GetTimestamp();
    string traceState="starting";
    bool traceReady;long traceStarted;
    string? publicIp;
    readonly AddressCheck addressCheck=new();

    // Change detection stays on the PC. Never send adapter IDs, tunnel addresses or
    // gateways to the public address provider.
    internal bool NetworkChanged {get;private set;}
    sealed class AddressCheck {
        HashSet<string>? previous;
        DateTimeOffset due=DateTimeOffset.MinValue,earliest=DateTimeOffset.MinValue;
        internal bool ShouldQuery(HashSet<string> current,DateTimeOffset now,out bool changed){
            changed=previous!=null&&!previous.SetEquals(current);
            previous=current;
            if(changed)due=earliest;
            if(now<due)return false;
            earliest=now.AddSeconds(5);
            due=now.AddSeconds(60);
            return true;
        }
        internal void Failed(DateTimeOffset now)=>due=now.AddSeconds(10);
    }
    static HashSet<string> RouteSignature(NetworkInterface[] interfaces){
        var state=new HashSet<string>(StringComparer.Ordinal);
        foreach(var n in interfaces.Where(i=>i.OperationalStatus==OperationalStatus.Up&&i.NetworkInterfaceType!=NetworkInterfaceType.Loopback)){
            state.Add(n.Id);
            try{
                var info=n.GetIPProperties();
                foreach(var a in info.UnicastAddresses)state.Add(n.Id+"/ip/"+a.Address);
                foreach(var a in info.GatewayAddresses)state.Add(n.Id+"/gw/"+a.Address);
            }catch(NetworkInformationException){}
        }
        return state;
    }
    internal static void AddressCheckSelfTest(){
        var check=new AddressCheck();var t=DateTimeOffset.UnixEpoch;
        if(!check.ShouldQuery(["lan/ip/1"],t,out _)||
            check.ShouldQuery(["lan/ip/2"],t.AddSeconds(1),out var changed)||!changed||
            !check.ShouldQuery(["lan/ip/2"],t.AddSeconds(5),out _)||
            !check.ShouldQuery(["lan/ip/2","vpn"],t.AddSeconds(10),out changed)||!changed||
            check.ShouldQuery(["vpn","lan/ip/2"],t.AddSeconds(69),out changed)||changed||
            !check.ShouldQuery(["vpn","lan/ip/2"],t.AddSeconds(70),out _))
            throw new Exception("Address change, throttling or public refresh");
        check.Failed(t.AddSeconds(71));
        if(check.ShouldQuery(["vpn","lan/ip/2"],t.AddSeconds(80),out _)||
            !check.ShouldQuery(["vpn","lan/ip/2"],t.AddSeconds(81),out _))throw new Exception("IP lookup retry");
        Console.WriteLine("PASS: DHCP renewal, tunnel change, public address refresh and retry");
    }
    static NetworkTools? RunningTools(NetworkInterface[] interfaces){
        if(!OperatingSystem.IsWindows())return null;
        try{
            bool zapret=false,warp=false,fixnet=false;
            foreach(var process in Process.GetProcesses()){
                using(process){
                    try{
                        var name=process.ProcessName.ToLowerInvariant();
                        zapret|=name is "winws" or "winws2" or "nfqws" or "zapret" or "zapret-service";
                        warp|=name is "warp-svc" or "cloudflare warp" or "cloudflare-warp" or "warp";
                        fixnet|=name.StartsWith("fixnet",StringComparison.Ordinal);
                    }catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception){ }
                }
            }
            // Use this sample's interfaces so a disconnect clears the badge before the inventory cache expires.
            var tunnel=warp&&interfaces.Any(n=>n.OperationalStatus==OperationalStatus.Up&&NetworkRouting.WarpAdapter(n.Name,n.Description));
            return new(zapret,tunnel,fixnet);
        }catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception){return null;}
    }
    public static bool Routing(string name)=>NetworkRouting.IsTool(name);
    static double Rate(long bytes,double seconds)=>Math.Round(Math.Max(0,bytes)*8d/Math.Max(.001,seconds)/1_000_000,3);
    void Count(int pid,int size,bool rx){
        if(size<=0)return;
        lock(gate){if(!appBytes.ContainsKey(pid)&&appBytes.Count>=4096)pid=-1;var a=appBytes.GetValueOrDefault(pid);appBytes[pid]=rx?(a.Rx+size,a.Tx):(a.Rx,a.Tx+size);}
    }
    public async Task Trace(CancellationToken ct){
        if(!OperatingSystem.IsWindows()||ct.IsCancellationRequested)return;
        var delay=30;
        while(!ct.IsCancellationRequested){
            var began=Stopwatch.GetTimestamp();
            await Task.Run(()=>TraceOnce(ct),CancellationToken.None);
            if(ct.IsCancellationRequested)break;
            if(Stopwatch.GetElapsedTime(began)>TimeSpan.FromMinutes(10))delay=30;
            try{await Task.Delay(TimeSpan.FromSeconds(delay+Random.Shared.Next(0,11)),ct);}catch(OperationCanceledException){break;}
            delay=Math.Min(delay*2,300);
        }
    }
    void TraceOnce(CancellationToken ct){
        try{
            try{RunSession(false,ct);}
            catch(Exception) when(!ct.IsCancellationRequested){
                // A competing kernel session can exhaust the system logger slots.
                // Use a separate manifest session, never count both sources together.
                RunSession(true,ct);
            }
        }catch(Exception e){
            lock(gate)traceState=(e.HResult&65535) switch{5 or 1314=>"denied",183 or 1450=>"busy",_=>"failed"};
        }
    }
    void RunSession(bool manifest,CancellationToken ct){
        using var session=new TraceEventSession("F5-DeviceOps-Network-"+Environment.ProcessId+(manifest?"-manifest":""));
        session.StopOnDispose=true;
        if(manifest){
            var provider=new Guid("7dd42a49-5329-4832-8dfd-43d979153a88"); // Microsoft-Windows-Kernel-Network
            session.EnableProvider(provider,Microsoft.Diagnostics.Tracing.TraceEventLevel.Informational);
            session.Source.Dynamic.All+=e=>{
                if(e.ProviderGuid!=provider)return;
                int id=(int)e.ID;
                if(id is not (10 or 11 or 26 or 27 or 42 or 43 or 58 or 59))return;
                if(int.TryParse(e.PayloadByName("size")?.ToString(),out var bytes)&&
                   int.TryParse(e.PayloadByName("PID")?.ToString(),out var pid))Count(pid,bytes,(id&1)==1);
            };
        }else{
            session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);
            var k=session.Source.Kernel;
            k.TcpIpSend+=e=>Count(e.ProcessID,e.size,false);k.TcpIpRecv+=e=>Count(e.ProcessID,e.size,true);
            k.UdpIpSend+=e=>Count(e.ProcessID,e.size,false);k.UdpIpRecv+=e=>Count(e.ProcessID,e.size,true);
            k.TcpIpSendIPV6+=e=>Count(e.ProcessID,e.size,false);k.TcpIpRecvIPV6+=e=>Count(e.ProcessID,e.size,true);
            k.UdpIpSendIPV6+=e=>Count(e.ProcessID,e.size,false);k.UdpIpRecvIPV6+=e=>Count(e.ProcessID,e.size,true);
        }
        try{
            using var stop=ct.Register(()=>{try{session.Stop();}catch{}});
            lock(gate){traceState="active";appBytes.Clear();appLast=traceStarted=Stopwatch.GetTimestamp();traceReady=true;}
            session.Source.Process();
        }finally{lock(gate){traceState="starting";traceReady=false;appBytes.Clear();appLast=Stopwatch.GetTimestamp();}}
    }
    static bool Physical(NetworkInterface n){
        if(n.OperationalStatus!=OperationalStatus.Up||n.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.Wireless80211))return false;
        var name=(n.Name+" "+n.Description).ToLowerInvariant();
        return !new[]{"virtual","hyper-v","vpn","warp","wintun","wireguard","tap-","tunnel","loopback","vmware","virtualbox","vethernet"}.Any(name.Contains);
    }
    static string AppName(int pid){if(pid<=0)return "Не определено";try{using var p=Process.GetProcessById(pid);var n=p.ProcessName;return n.Length>80?n[..80]:n;}catch{return "Не определено";}}
    public async Task<NetworkSample> Collect(HttpClient publicHttp,CancellationToken ct){
        var now=Stopwatch.GetTimestamp();var seconds=Stopwatch.GetElapsedTime(last,now).TotalSeconds;last=now;
        var flows=new List<AdapterFlow>();var next=new Dictionary<string,(long Rx,long Tx)>();var ips=new HashSet<string>();long rx=0,tx=0;int matched=0;
        var interfaces=NetworkInterface.GetAllNetworkInterfaces();
        foreach(var n in interfaces.Where(Physical)){
            try{
                var info=n.GetIPProperties();
                var addresses=info.UnicastAddresses.Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork&&!IPAddress.IsLoopback(a.Address)).ToArray();
                foreach(var a in addresses)ips.Add(a.Address.ToString());
                var s=n.GetIPStatistics();next[n.Id]=(s.BytesReceived,s.BytesSent);
                double? down=null,up=null;
                if(previous.TryGetValue(n.Id,out var old)&&s.BytesReceived>=old.Rx&&s.BytesSent>=old.Tx){
                    long received=s.BytesReceived-old.Rx,sent=s.BytesSent-old.Tx;
                    rx+=received;tx+=sent;matched++;
                    if(seconds is >=1 and <=120){down=Rate(received,seconds);up=Rate(sent,seconds);}
                }
                if(addresses.Length!=1||flows.Count>=16||string.IsNullOrWhiteSpace(n.Name)||n.Name.Length>100||n.Name.Any(char.IsControl))continue;
                var gateways=info.GatewayAddresses.Where(g=>g.Address.AddressFamily==AddressFamily.InterNetwork&&!g.Address.Equals(IPAddress.Any)).ToArray();
                var link=n.Speed/1_000_000;
                var address=addresses[0];
                flows.Add(new(n.Name,address.Address.ToString(),address.PrefixLength,gateways.Length==1?gateways[0].Address.ToString():null,
                    link is >0 and <=1_000_000?link:null,down,up));
            }catch(NetworkInformationException){}
        }
        var valid=matched>0&&matched==next.Count&&matched==previous.Count&&seconds>=1&&seconds<=120;previous=next;
        Dictionary<int,(long Rx,long Tx)> counts;double elapsed;bool applicationMeasured;
        lock(gate){var sampled=Stopwatch.GetTimestamp();counts=appBytes;appBytes=new();elapsed=Stopwatch.GetElapsedTime(appLast,sampled).TotalSeconds;applicationMeasured=traceReady&&appLast>=traceStarted&&elapsed>=1&&elapsed<=120;appLast=sampled;}
        var apps=applicationMeasured?counts.GroupBy(x=>AppName(x.Key),StringComparer.OrdinalIgnoreCase).Select(g=>new NetworkApplication(g.Key,Rate(g.Sum(x=>x.Value.Rx),elapsed),Rate(g.Sum(x=>x.Value.Tx),elapsed),Routing(g.Key))).OrderByDescending(a=>a.DownloadMbps+a.UploadMbps).Take(30).ToArray():[];
        bool query=addressCheck.ShouldQuery(RouteSignature(interfaces),DateTimeOffset.UtcNow,out var changed);
        NetworkChanged=changed;
        bool enabled=!string.Equals(Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.NetworkPublicIp),"false",StringComparison.OrdinalIgnoreCase);
        if(changed||query||!enabled)publicIp=null;
        if(query&&enabled){
            try{
                using var response=await publicHttp.GetAsync("https://api64.ipify.org?format=json",ct);
                if(response.IsSuccessStatusCode){
                    var value=await response.Content.ReadFromJsonAsync<PublicResult>(cancellationToken:ct);
                    if(IPAddress.TryParse(value?.ip,out var ip)&&!IPAddress.IsLoopback(ip))publicIp=ip.ToString();
                }
            }catch(Exception) when(!ct.IsCancellationRequested){}
            if(publicIp==null)addressCheck.Failed(DateTimeOffset.UtcNow);
        }
        var local=ips.Order().Take(16).ToArray();
        return new(local,valid?Rate(rx,seconds):null,valid?Rate(tx,seconds):null,apps,applicationMeasured?"estimated":"unavailable",publicIp,valid?rx:null,valid?tx:null,valid?seconds:null,TraceState:traceState,Tools:RunningTools(interfaces),Flows:flows.Where(f=>local.Contains(f.LocalIp)).ToArray());
    }
    sealed record PublicResult(string ip);
    internal static void SelfTest(){if(Rate(125000,1)!=1||!Routing("warp-svc")||!Routing("winws")||!Routing("Fixnet.Client.exe")||!Routing("Cloudflare WARP")||Routing("steam"))throw new InvalidOperationException("Network rates");}
}
