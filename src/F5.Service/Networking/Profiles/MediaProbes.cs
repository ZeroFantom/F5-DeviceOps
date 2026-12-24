using F5.Shared;
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace F5.Network;

// Probe the public endpoints from this PC. No user session, browser, downloaded
// file or shared connection pool. A successful probe is not an application launch.
internal static class MediaProbes {
    const string Gateway="https://discord.com/api/v10/gateway";
    static readonly Uri GatewaySocket=new("wss://gateway.discord.gg/?v=10&encoding=json");
    const string Manifest="https://updates.discord.com/distributions/app/manifests/latest?channel=stable&platform=win&arch=x64";
    const string Distribution="https://stable.dl2.discordapp.net/distro/app/stable/win/x64/";
    const string Home="https://www.youtube.com/";
    const int Sample=256;

    internal static Task<bool> Reachable(string kind,CancellationToken ct)=>
        Probe(kind,new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false,MaxResponseDrainSize=0},ct);

    static async Task<bool> Probe(string kind,HttpMessageHandler handler,CancellationToken ct){
        using var http=new HttpClient(handler);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("F5-DeviceOps/1.0");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        var token=timeout.Token;
        try{
            ct.ThrowIfCancellationRequested();
            if(kind==DesktopApps.Youtube){
                var html=await Read(http,Home,"text/html",65536,token);
                return html.Contains("<html",StringComparison.OrdinalIgnoreCase)&&
                       html.Contains("youtube",StringComparison.OrdinalIgnoreCase)&&
                       (html.Contains("ytcfg.set(",StringComparison.Ordinal)||html.Contains("ytInitialData",StringComparison.Ordinal));
            }
            if(kind!=DesktopApps.Discord)return false;
            var checks=await Task.WhenAll(CheckGateway(http,token),CheckUpdate(http,token));
            return checks.All(x=>x);
        }catch(OperationCanceledException) when(!ct.IsCancellationRequested){return false;}
        catch(Exception e) when(e is HttpRequestException or IOException or JsonException or InvalidDataException){
            ct.ThrowIfCancellationRequested();
            return false;
        }
    }

    static async Task<string> Read(HttpClient http,string url,string type,int max,CancellationToken ct){
        using var response=await http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,ct);
        if(response.StatusCode!=HttpStatusCode.OK||response.Content.Headers.ContentType?.MediaType!=type)return "";
        await using var stream=await response.Content.ReadAsStreamAsync(ct);
        var buffer=new byte[max];
        int count=await stream.ReadAtLeastAsync(buffer,max,false,ct);
        return Encoding.UTF8.GetString(buffer,0,count);
    }
    static bool Field(JsonElement element,string field,out JsonElement value){
        value=default;
        return element.ValueKind==JsonValueKind.Object&&element.TryGetProperty(field,out value);
    }
    static async Task<bool> CheckGateway(HttpClient http,CancellationToken ct){
        using var json=JsonDocument.Parse(await Read(http,Gateway,"application/json",4096,ct));
        return Field(json.RootElement,"url",out var url)&&url.ValueKind==JsonValueKind.String&&
               url.GetString() is "wss://gateway.discord.gg" or "wss://gateway.discord.gg/";
    }

    // A working update CDN and an HTTPS URL for the Gateway do not imply
    // that the client can reach it. Read only the public, pre-login Hello.
    internal static async Task<bool> GatewayReady(CancellationToken ct){
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var http=new HttpMessageInvoker(new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false});
        using var socket=new ClientWebSocket();
        try{
            ct.ThrowIfCancellationRequested();
            await socket.ConnectAsync(GatewaySocket,http,timeout.Token);
            var ready=await ReadHello(socket,timeout.Token);
            if(socket.State==WebSocketState.Open)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,null,timeout.Token);
            return ready;
        }catch(OperationCanceledException) when(!ct.IsCancellationRequested){return false;}
        catch(Exception e) when(e is WebSocketException or HttpRequestException or IOException){
            ct.ThrowIfCancellationRequested();
            return false;
        }
    }

    static async Task<bool> ReadHello(WebSocket socket,CancellationToken ct){
        var buffer=new byte[16384];
        int used=0;
        while(used<buffer.Length){
            ct.ThrowIfCancellationRequested();
            var frame=await socket.ReceiveAsync(buffer.AsMemory(used),ct);
            if(frame.MessageType!=WebSocketMessageType.Text)return false;
            used+=frame.Count;
            if(!frame.EndOfMessage)continue;
            try{
                using var hello=JsonDocument.Parse(buffer.AsMemory(0,used));
                return Field(hello.RootElement,"op",out var op)&&op.ValueKind==JsonValueKind.Number&&
                    op.TryGetInt32(out var code)&&code==10&&Field(hello.RootElement,"d",out var data)&&
                    Field(data,"heartbeat_interval",out var interval)&&interval.ValueKind==JsonValueKind.Number&&
                    interval.TryGetInt32(out var ms)&&ms>0;
            }catch(JsonException){return false;}
        }
        return false;
    }
    static async Task<bool> CheckUpdate(HttpClient http,CancellationToken ct){
        using var json=JsonDocument.Parse(await Read(http,Manifest,"application/json",262144,ct));
        if(!Field(json.RootElement,"full",out var full)||!Field(full,"url",out var url)||url.ValueKind!=JsonValueKind.String||
           !Field(full,"host_version",out var versions)||versions.ValueKind!=JsonValueKind.Array||versions.GetArrayLength()!=3||
           !Field(full,"package_size",out var size)||size.ValueKind!=JsonValueKind.Number||!size.TryGetInt64(out var length)||length<Sample)return false;
        var numbers=new List<int>();
        foreach(var v in versions.EnumerateArray()){
            if(v.ValueKind!=JsonValueKind.Number||!v.TryGetInt32(out var n)||n<0)return false;
            numbers.Add(n);
        }
        // Never follow an arbitrary URL from a manifest. Probe only a tiny byte range
        // of the stable Windows package on the fixed Discord CDN.
        var expected=Distribution+string.Join(".",numbers)+"/full.distro";
        if(url.GetString()!=expected)return false;
        using var request=new HttpRequestMessage(HttpMethod.Get,expected);
        request.Headers.Range=new RangeHeaderValue(0,Sample-1);
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        if(response.StatusCode!=HttpStatusCode.PartialContent||
           response.Content.Headers.ContentType?.MediaType!="application/octet-stream"||
           response.Content.Headers.ContentRange is not {Unit:"bytes",From:0,To:Sample-1,Length:var total}||total!=length)return false;
        await using var stream=await response.Content.ReadAsStreamAsync(ct);
        return await stream.ReadAtLeastAsync(new byte[Sample],Sample,false,ct)==Sample;
    }

    sealed class Fixture(string fault):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            var url=request.RequestUri!.AbsoluteUri;
            HttpResponseMessage response=new(HttpStatusCode.OK);
            var package=Distribution+"1.2.3/full.distro";
            if(url==Home){
                string html=fault=="blocked"?"<html>YouTube blocked</html>":"<html>YouTube <script>ytcfg.set({})</script>";
                response.Content=new StringContent(html,Encoding.UTF8,"text/html");
            }else if(url==Gateway){
                var data=fault=="gateway"?"{\"error\":\"gateway.discord.gg\"}":"{\"url\":\"wss://gateway.discord.gg\"}";
                response.Content=new StringContent(data,Encoding.UTF8,"application/json");
            }else if(url==Manifest){
                var data=JsonSerializer.Serialize(new{full=new{host_version=new[]{1,2,3},package_size=9000,url=fault=="foreign"?"https://invalid.invalid/":package}});
                response.Content=new StringContent(fault=="invalid"?"[]":data,Encoding.UTF8,"application/json");
            }else if(url==package&&request.Headers.Range?.ToString()=="bytes=0-255"){
                response.StatusCode=fault=="redirect"?HttpStatusCode.Redirect:HttpStatusCode.PartialContent;
                response.Content=new ByteArrayContent(new byte[fault=="short"?12:Sample]);
                response.Content.Headers.ContentType=new MediaTypeHeaderValue("application/octet-stream");
                response.Content.Headers.ContentRange=new ContentRangeHeaderValue(0,Sample-1,fault=="wrong-size"?8000:9000);
            }else throw new Exception("Unexpected probe destination or range");
            return Task.FromResult(response);
        }
    }
    internal static async Task SelfTest(){
        Task<bool> Test(string kind,string fault="")=>Probe(kind,new Fixture(fault),CancellationToken.None);
        if(!await Test(DesktopApps.Youtube)||await Test(DesktopApps.Youtube,"blocked")||!await Test(DesktopApps.Discord))
            throw new Exception("Expected a real YouTube page and a usable Discord update source");
        foreach(var fault in new[]{"gateway","invalid","foreign","redirect","short","wrong-size"})
            if(await Test(DesktopApps.Discord,fault))throw new Exception("False Discord success: "+fault);
        try{await Probe(DesktopApps.Discord,new Fixture(""),new CancellationToken(true));throw new Exception("Cancellation lost");}
        catch(OperationCanceledException){}
        Console.WriteLine("PASS: YouTube page, Discord Gateway, manifest and bounded package probe");
        // Feed unmasked server frames to a real WebSocket reader without using a network.
        static async Task<bool> Receive(byte[] frames,CancellationToken ct=default){
            using var socket=WebSocket.CreateFromStream(new MemoryStream(frames),false,null,Timeout.InfiniteTimeSpan);
            return await ReadHello(socket,ct);
        }
        static byte[] Frame(byte opcode,string body){
            var data=Encoding.UTF8.GetBytes(body);
            return [opcode,checked((byte)data.Length),..data];
        }
        const string hello="""{"op":10,"d":{"heartbeat_interval":41250}}""";
        if(!await Receive(Frame(0x81,hello))||
           !await Receive([..Frame(0x01,hello[..8]),..Frame(0x80,hello[8..])])||
           await Receive(Frame(0x82,hello))||await Receive([0x88,0])||
           await Receive([0x81,126,0x40,0x01,..Encoding.UTF8.GetBytes(hello.PadRight(16385))]))
            throw new Exception("Discord Gateway framing or length limit");
        foreach(var data in new[]{"{}", "bad json", hello.Replace(":10",":0"),hello.Replace("41250","0"),
                                   hello.Replace("41250","null"),hello.Replace("heartbeat_interval","delay")})
            if(await Receive(Frame(0x81,data)))throw new Exception("Invalid Discord Hello accepted");
        try{await Receive(Frame(0x81,hello),new CancellationToken(true));throw new Exception("Gateway cancellation lost");}
        catch(OperationCanceledException){}
        Console.WriteLine("PASS: Discord Gateway WebSocket Hello, fragments, invalid/closed frames, size and cancellation");
    }
}
