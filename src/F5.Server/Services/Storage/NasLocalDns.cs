using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

// Query only DNS servers configured on directly attached private LANs, without VPN DNS or SMB credentials.
// A DNS answer is discovery, not cryptographic identity. Only the configured host is queried.
static class NasLocalDns {
    static bool Private(IPAddress ip){
        var b=ip.GetAddressBytes();return b.Length==4&&(b[0]==10||(b[0]==172&&b[1]>=16&&b[1]<=31)||(b[0]==192&&b[1]==168));
    }
    static bool SameSubnet(IPAddress a,IPAddress b,IPAddress mask){
        if(!Private(a)||!Private(b))return false;
        var aa=a.GetAddressBytes();var bb=b.GetAddressBytes();var mm=mask.GetAddressBytes();
        return mm.Length==4&&mm.Any(x=>x!=0)&&Enumerable.Range(0,4).All(i=>(aa[i]&mm[i])==(bb[i]&mm[i]));
    }
    static bool Lan(NetworkInterface nic)=>nic.OperationalStatus==OperationalStatus.Up&&nic.NetworkInterfaceType is
        (NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.Wireless80211)
        &&!new[]{"fixnet","tunnel","vpn","wireguard","wintun","tap-","virtual","hyper-v","vethernet","loopback"}.Any(s=>(nic.Name+" "+nic.Description).Contains(s,StringComparison.OrdinalIgnoreCase));
    static ushort U16(byte[] b,int at)=>BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(at,2));
    static byte[] Query(string name,ushort id){
        using var s=new MemoryStream();var header=new byte[12];BinaryPrimitives.WriteUInt16BigEndian(header,id);header[2]=1;header[5]=1;s.Write(header);
        foreach(var label in name.Split('.')){var bytes=Encoding.ASCII.GetBytes(label);s.WriteByte((byte)bytes.Length);s.Write(bytes);}
        s.Write(new byte[]{0,0,1,0,1});return s.ToArray();
    }
    static string? ReadName(byte[] b,ref int pos){
        var labels=new List<string>();int at=pos;bool jumped=false;
        for(int hops=0;hops<128;hops++){
            if(at>=b.Length)return null;int n=b[at++];
            if(n==0){if(!jumped)pos=at;return string.Join('.',labels);}
            if((n&0xc0)==0xc0){if(at>=b.Length)return null;int next=((n&0x3f)<<8)|b[at++];if(next>=at-2)return null;if(!jumped){pos=at;jumped=true;}at=next;continue;}
            if(n>63||at+n>b.Length)return null;labels.Add(Encoding.ASCII.GetString(b,at,n));at+=n;
        }return null;
    }
    internal static IPAddress[] Parse(byte[] b,ushort id,string name){
        if(b.Length<12||U16(b,0)!=id||(U16(b,2)&0xfA0f)!=0x8000||U16(b,4)!=1||U16(b,6)>64)return [];
        int p=12;var question=ReadName(b,ref p);
        if(!string.Equals(question,name,StringComparison.OrdinalIgnoreCase)||p+4>b.Length||U16(b,p)!=1||U16(b,p+2)!=1)return [];p+=4;
        var result=new List<IPAddress>();
        for(int i=0;i<U16(b,6);i++){
            var owner=ReadName(b,ref p);if(owner==null||p+10>b.Length)return [];
            int type=U16(b,p),cls=U16(b,p+2),len=U16(b,p+8);p+=10;if(p+len>b.Length)return [];
            if(type==1&&cls==1&&len==4&&string.Equals(owner,name,StringComparison.OrdinalIgnoreCase))result.Add(new IPAddress(b.AsSpan(p,4)));p+=len;
        }return result.Distinct().ToArray();
    }
    static async Task<IPAddress[]> Ask(IPAddress source,IPAddress server,string name,CancellationToken ct){
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(900);
        try{
            using var udp=new UdpClient(new IPEndPoint(source,0));udp.Connect(server,53);
            ushort id=(ushort)RandomNumberGenerator.GetInt32(1,65536);var q=Query(name,id);
            await udp.SendAsync(q.AsMemory(),timeout.Token);var response=await udp.ReceiveAsync(timeout.Token);
            return Parse(response.Buffer,id,name);
        }catch(SocketException){return [];}catch(OperationCanceledException) when(!ct.IsCancellationRequested){return [];}
    }
    sealed record LanAddress(IPAddress Source,IPAddress Mask);
    static LanAddress[] Sources()=>NetworkInterface.GetAllNetworkInterfaces().Where(Lan)
        .SelectMany(n=>n.GetIPProperties().UnicastAddresses.Where(u=>Private(u.Address)&&u.IPv4Mask!=null)
        .Select(u=>new LanAddress(u.Address,u.IPv4Mask))).Distinct().ToArray();
    internal static bool IsLocal(string address)=>IPAddress.TryParse(address,out var ip)&&
        Sources().Any(s=>!s.Source.Equals(ip)&&SameSubnet(s.Source,ip,s.Mask));

    // Bind the reachability probe to the same LAN source as the DNS lookup.
    static async Task<bool> SmbOpen(IPAddress ip,IPAddress source,CancellationToken ct){
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(850);
        try{
            using var client=new TcpClient(new IPEndPoint(source,0));
            await client.ConnectAsync(ip,445,timeout.Token);return true;
        }catch(SocketException){return false;}catch(OperationCanceledException) when(!ct.IsCancellationRequested){return false;}
    }
    static async Task<bool> Reachable(IPAddress ip,LanAddress[] sources,CancellationToken ct){
        var tasks=sources.Where(s=>!s.Source.Equals(ip)&&SameSubnet(s.Source,ip,s.Mask))
            .Select(s=>SmbOpen(ip,s.Source,ct)).ToArray();
        return (await Task.WhenAll(tasks)).Any(x=>x);
    }
    internal static async Task<string?> Resolve(string host,CancellationToken ct){
        var sources=Sources();
        if(IPAddress.TryParse(host,out var literal))
            return Private(literal)&&await Reachable(literal,sources,ct)?literal.ToString():null;
        if(!LanIdentity.ValidName(host))return null;
        var queries=new List<(IPAddress Source,IPAddress Mask,IPAddress Server,string Name)>();
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces().Where(Lan)){
            var p=nic.GetIPProperties();
            var names=new[]{host,host.Contains('.')||string.IsNullOrWhiteSpace(p.DnsSuffix)?host:host+"."+p.DnsSuffix.TrimEnd('.')}.Distinct(StringComparer.OrdinalIgnoreCase).Where(LanIdentity.ValidName);
            foreach(var u in p.UnicastAddresses.Where(x=>Private(x.Address)&&x.IPv4Mask!=null))
                foreach(var dns in p.DnsAddresses.Where(d=>SameSubnet(u.Address,d,u.IPv4Mask)))
                    foreach(var name in names)queries.Add((u.Address,u.IPv4Mask,dns,name));
        }
        var tasks=queries.Distinct().Take(16).Select(async q=>(await Ask(q.Source,q.Server,q.Name,ct)).Where(ip=>!ip.Equals(q.Source)&&SameSubnet(q.Source,ip,q.Mask)).ToArray());
        var ips=(await Task.WhenAll(tasks)).SelectMany(x=>x).Distinct().ToArray();
        if(ips.Length!=1)return null;
        return await Reachable(ips[0],sources,ct)?ips[0].ToString():null;
    }

    // Only on-demand, only directly attached private addresses, bounded to 254 targets.
    // NBNS is unauthenticated: return hints for confirmation, never a credential target.
    internal static async Task<string[]> FindCandidates(string host,CancellationToken ct){
        if(!LanIdentity.ValidName(host)||host.Contains('.')||host.Length>15)return [];
        var targets=Sources().SelectMany(s=>LanDiscovery.LocalRange(s.Source,s.Mask)
            .Select(n=>(Ip:new IPAddress(new byte[]{(byte)(n>>24),(byte)(n>>16),(byte)(n>>8),(byte)n}),Source:s.Source)))
            .DistinctBy(t=>t.Ip).Take(254).ToArray();
        var found=new System.Collections.Concurrent.ConcurrentBag<string>();
        await Parallel.ForEachAsync(targets,new ParallelOptions{MaxDegreeOfParallelism=32,CancellationToken=ct},async(t,stop)=>{
            var name=await LanIdentity.NodeName(t.Ip,stop,t.Source);
            if(string.Equals(name,host,StringComparison.OrdinalIgnoreCase)&&await SmbOpen(t.Ip,t.Source,stop))
                found.Add(t.Ip.ToString());
        });
        return found.Distinct().Order().Take(8).ToArray();
    }
    internal static void SelfTest(){
        var q=Query("truenas",0x1234);q[2]=0x81;q[3]=0x80;q[7]=1;
        var answer=q.Concat(new byte[]{0xc0,0x0c,0,1,0,1,0,0,0,60,0,4,192,168,9,252}).ToArray();
        if(Parse(answer,0x1234,"truenas").Single().ToString()!="192.168.9.252"||Parse(answer,0x1235,"truenas").Length!=0||
           Parse(answer,0x1234,"other").Length!=0||Parse(answer[..^1],0x1234,"truenas").Length!=0)throw new Exception("NAS LAN DNS parser");
        answer[2]|=2;if(Parse(answer,0x1234,"truenas").Length!=0)throw new Exception("Truncated NAS DNS answer");
        Console.WriteLine("PASS: NAS LAN DNS response validation");
    }
}
