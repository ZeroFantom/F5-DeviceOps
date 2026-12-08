using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

static class SetupNetwork {
    internal static object Read(HttpContext ctx,IServer server,string? advertised){
        var interfaces=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up&&n.NetworkInterfaceType!=NetworkInterfaceType.Loopback)
            .SelectMany(n=>n.GetIPProperties().UnicastAddresses.Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork&&!IPAddress.IsLoopback(a.Address)).Select(a=>new {name=n.Name,address=a.Address.ToString()}))
            .DistinctBy(n=>n.address).OrderBy(n=>n.address,StringComparer.Ordinal).Take(64).ToArray();
        var listeners=server.Features.Get<IServerAddressesFeature>()?.Addresses.ToArray()??[];
        var origin=F5.Shared.BootstrapPairing.Origin(advertised)?.GetLeftPart(UriPartial.Authority);
        return new {interfaces,listeners,advertisedOrigin=origin,requestHttps=ctx.Request.IsHttps,loopback=ctx.Connection.LocalIpAddress is {} ip&&IPAddress.IsLoopback(ip),version=F5.Shared.ReleaseVersion.Current};
    }
}
