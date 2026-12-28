using F5.Shared;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace F5.AgentInternal;

/// <summary>Определяет игровой порт только по слушателям текущего сеанса Windows. Не проверяет удалённые ПК.</summary>
internal static class GuestRoomPort
{
    const int FirstSourcePort=27015, SourceTvPort=27020, LastSourcePort=27050;
    const int IpV4=2,IpV6=23,OwnerPidListener=3,OwnerPidDatagram=1,MoreData=122;
    const int MaxTableSize=4*1024*1024;
    internal sealed record Detected(int Port,string? Version=null);

    /// <summary>Выбирает свободный порт до запуска Steam. Публикация независимо перепроверит его у процесса CS2.</summary>
    internal static int AvailableCs2Port()
    {
        var occupied=IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Select(x=>x.Port).ToHashSet();
        return Enumerable.Range(FirstSourcePort,LastSourcePort-FirstSourcePort+1)
            .FirstOrDefault(p=>p!=SourceTvPort&&!occupied.Contains(p));
    }

    /// <summary>Запрещает гадать между мирами, портом наблюдателей и портами других процессов.</summary>
    static int MatchSource(int[] ports,int? expected)
    {
        if(expected is {} fixedPort)return ports.Contains(fixedPort)?fixedPort:0;
        var candidates=ports.Where(p=>p!=SourceTvPort).Distinct().ToArray();
        return candidates.Contains(FirstSourcePort)?FirstSourcePort:candidates.Length==1?candidates[0]:0;
    }

    internal static async Task<Detected?> Find(string game,int? expected)
    {
        if(game=="gta6")return new(GuestLanGames.ViceLinkPort);
        if(!OperatingSystem.IsWindows()||game is not ("cs2" or "dota2" or "minecraft"))return null;
        var ports=Listeners(game);
        if(game!="minecraft")return MatchSource(ports,expected) is >0 and var port?new(port):null;
        // A Java process may listen for things other than a Minecraft world.
        // Query status on loopback only, and refuse multiple matching worlds.
        if(ports.Length is 0 or >4)return null;
        var worlds=await Task.WhenAll(ports.Select(async p=>(Port:p,Status:await MinecraftProbe.Observe(CancellationToken.None,p))));
        if(worlds.Where(w=>w.Status!=null).ToArray() is not [{Port:var found,Status:{} status}]||
           !Listeners(game).Contains(found))return null;
        return new(found,status.Version);
    }

    static int[] Listeners(string game)
    {
        using var self=Process.GetCurrentProcess();
        int session=self.SessionId;
        string[] names=game switch{"minecraft"=>["java","javaw"],"dota2"=>["dota2"],_=>["cs2"]};
        HashSet<int> owners=[];
        foreach(var name in names)
            foreach(var process in Process.GetProcessesByName(name))
                using(process)
                {
                    try{if(process.SessionId==session)owners.Add(process.Id);}
                    catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){ }
                }
        if(owners.Count==0)return [];
        var ports=ReadTable(game=="minecraft",IpV4,owners).Concat(ReadTable(game=="minecraft",IpV6,owners));
        return ports.Where(p=>GuestLanGames.Valid(game,p)).Distinct().ToArray();
    }

    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable([Out] byte[]? table,ref int length,bool sort,int family,int tableClass,uint reserved);
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedUdpTable([Out] byte[]? table,ref int length,bool sort,int family,int tableClass,uint reserved);

    static int[] ReadTable(bool tcp,int family,HashSet<int> owners)
    {
        int length=0;
        uint Query(byte[]? buffer)=>tcp?GetExtendedTcpTable(buffer,ref length,false,family,OwnerPidListener,0):
            GetExtendedUdpTable(buffer,ref length,false,family,OwnerPidDatagram,0);
        if(Query(null)!=MoreData||length is <4 or >MaxTableSize)return [];
        var data=new byte[length];
        if(Query(data)!=0||length<4||length>data.Length)return [];
        return ParseTable(data.AsSpan(0,length),tcp,family==IpV6,owners);
    }

    // MIB_TCP(6)ROW_OWNER_PID and MIB_UDP(6)ROW_OWNER_PID use network byte order for ports.
    static int[] ParseTable(ReadOnlySpan<byte> table,bool tcp,bool ipv6,HashSet<int> owners)
    {
        int stride=ipv6?(tcp?56:28):(tcp?24:12);
        int address=(!ipv6&&tcp)?4:0;
        int port=ipv6?20:address+4;
        if(table.Length<4)return [];
        int count=BitConverter.ToInt32(table);
        if(count<0||count>(table.Length-4)/stride)return [];
        var result=new List<int>();
        for(int i=0;i<count;i++)
        {
            var row=table.Slice(4+i*stride,stride);
            if(!owners.Contains(BitConverter.ToInt32(row[(stride-4)..])))continue;
            var ip=new IPAddress(row.Slice(address,ipv6?16:4));
            if(!ip.Equals(IPAddress.Any)&&!ip.Equals(IPAddress.IPv6Any)&&
               (tcp||ipv6||!GuestLanGames.PrivateIPv4(ip.ToString())))continue;
            result.Add((row[port]<<8)|row[port+1]);
        }
        return result.ToArray();
    }

    internal static void SelfTest()
    {
        foreach(var (tcp,v6,size,offset) in new[]{(true,false,24,8),(true,true,56,20),(false,false,12,4),(false,true,28,20)})
        {
            byte[] data=new byte[size+4];
            data[0]=1;data[4+offset]=0x69;data[5+offset]=0x87;data[size]=42;
            if(ParseTable(data,tcp,v6,[42]) is not [27015]||ParseTable(data,tcp,v6,[43]).Length!=0||
               ParseTable(data[..^1],tcp,v6,[42]).Length!=0)throw new InvalidDataException("Room port ownership");
            data[tcp&&!v6?8:4]=127;
            if(ParseTable(data,tcp,v6,[42]).Length!=0)throw new InvalidDataException("Local-only listener");
        }
        if(MatchSource([27020],null)!=0||MatchSource([27015,27020],null)!=27015||
            MatchSource([27016,27017],null)!=0||MatchSource([27015],27016)!=0||MatchSource([27016,27017],27016)!=27016)
            throw new InvalidDataException("Ambiguous room port");
    }
}
