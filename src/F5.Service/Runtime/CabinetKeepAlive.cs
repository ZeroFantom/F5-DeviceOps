using System.Net;
using System.Net.NetworkInformation;
using Microsoft.Extensions.Logging;

internal sealed class CabinetKeepAlive(Uri origin)
{
    sealed record Lease(long Until,IPAddress[] Targets);
    volatile Lease? lease;

    // Null disables the entire task. An empty list still checks the admin PC.
    internal void Update(string[]? relays)
    {
        var targets=Targets(origin,relays);
        lease=targets.Length==0?null:new(Environment.TickCount64+35000,targets);
    }

    internal static IPAddress[] Targets(Uri origin,string[]? relays)
    {
        if(origin.Scheme!="https" || relays is not {Length:<=32} ||
            !IPAddress.TryParse(origin.Host,out var server))return [];
        var net=server.GetAddressBytes();
        if(net.Length!=4 || net[3] is 0 or 255 ||
            net is not ([10,_,_,_] or [172,>=16 and <=31,_,_] or [192,168,_,_]))return [];
        var result=new HashSet<IPAddress>{server};
        foreach(var host in relays){
            if(!IPAddress.TryParse(host,out var ip)||ip.ToString()!=host)continue;
            var bytes=ip.GetAddressBytes();
            if(bytes.Length==4 && bytes[3] is >0 and <255 && bytes.AsSpan(0,3).SequenceEqual(net.AsSpan(0,3)))
                result.Add(ip);
        }
        return result.ToArray();
    }

    internal async Task Run(ILogger log,CancellationToken ct)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(20));
        var failed=new HashSet<IPAddress>();
        try{
            while(await timer.WaitForNextTickAsync(ct)){
                var current=lease;
                if(current==null || Environment.TickCount64>=current.Until){failed.Clear();continue;}
                failed.IntersectWith(current.Targets);
                await Task.WhenAll(current.Targets.Select(async ip=>{
                    bool ok;
                    try{
                        using var ping=new Ping();
                        var reply=await ping.SendPingAsync(ip,TimeSpan.FromMilliseconds(800),cancellationToken:ct);
                        ok=reply.Status==IPStatus.Success;
                    }catch(OperationCanceledException) when(ct.IsCancellationRequested){return;}
                    catch(Exception){ok=false;}
                    lock(failed){
                        if(!ok&&failed.Add(ip))log.LogWarning("Cabinet ICMP timeout or error {Address}",ip);
                        if(ok&&failed.Remove(ip))log.LogInformation("Cabinet ICMP restored {Address}",ip);
                    }
                }));
            }
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
    }

    internal static void SelfTest()
    {
        Uri server=new("https://192.168.1.5");
        if(Targets(server,null).Length!=0 || Targets(server,[]).Length!=1 ||
            Targets(server,["192.168.1.6","192.168.1.6","192.168.1.5","192.168.1.255","192.168.2.4",
                "127.0.0.1","::1","localhost","8.8.8.8"]).Length!=2 ||
            Targets(new("https://8.8.8.8"),[]).Length!=0 || Targets(server,new string[33]).Length!=0)
            throw new Exception("Invalid cabinet ping targets");
        Console.WriteLine("PASS: cabinet ICMP scope, opt-in, limit and deduplication");
    }
}
