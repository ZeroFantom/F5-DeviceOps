using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

static class SetupNetwork {
    internal sealed record Adapter(string Name,string Address);
    internal static (Adapter[] Interfaces,bool Complete) ReadInterfaces(Func<NetworkInterface[]> enumerate){
        var addresses=new List<Adapter>();bool complete=true;
        try{
            foreach(var nic in enumerate()){
                try{
                    if(nic.OperationalStatus!=OperationalStatus.Up||nic.NetworkInterfaceType==NetworkInterfaceType.Loopback)continue;
                    foreach(var entry in nic.GetIPProperties().UnicastAddresses)
                        if(entry.Address.AddressFamily==AddressFamily.InterNetwork&&!IPAddress.IsLoopback(entry.Address))
                            addresses.Add(new(nic.Name,entry.Address.ToString()));
                }catch(Exception e) when(e is NetworkInformationException or PlatformNotSupportedException or UnauthorizedAccessException){complete=false;}
            }
        }catch(Exception e) when(e is NetworkInformationException or PlatformNotSupportedException or UnauthorizedAccessException){complete=false;}
        var rows=addresses.DistinctBy(n=>n.Address).OrderBy(n=>n.Address,StringComparer.Ordinal).Take(65).ToArray();
        return (rows.Take(64).ToArray(),complete&&rows.Length<=64);
    }
    internal static object Read(HttpContext ctx,IServer server,string? advertised){
        var (interfaces,interfacesComplete)=ReadInterfaces(NetworkInterface.GetAllNetworkInterfaces);
        var listeners=server.Features.Get<IServerAddressesFeature>()?.Addresses.ToArray()??[];
        var origin=F5.Shared.BootstrapPairing.Origin(advertised)?.GetLeftPart(UriPartial.Authority);
        return new {interfaces,interfacesComplete,listeners,advertisedOrigin=origin,requestHttps=ctx.Request.IsHttps,loopback=ctx.Connection.LocalIpAddress is {} ip&&IPAddress.IsLoopback(ip),version=F5.Shared.ReleaseVersion.Current};
    }
}
