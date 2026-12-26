using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// Public exact-monitor candidates only. No raw HTML, guest/station information,
// credentials, redirects or user-selected network destinations leave the server.
internal static class MonitorSources {
    internal const string EnergySource="https://data.energystar.gov/Active-Specifications/ENERGY-STAR-Certified-Displays/qbg3-d468";
    internal record Candidate(string Source,string Model,string? Brand,double? Diagonal,int? NativeWidth,int? NativeHeight,int? MaxHz,string? Curvature);
    internal record Lookup(string Source,DateTimeOffset CheckedAt,Candidate[] Candidates,bool Limited=false);
    internal record Request(string Model,string Code,string? SourceUrl=null,bool Refresh=false);
    static readonly HashSet<string> Hosts=new(StringComparer.OrdinalIgnoreCase){
        "www.asus.com","rog.asus.com","www.msi.com","www.aoc.com","aoc.com","www.samsung.com","www.lg.com","www.acer.com","www.benq.com","zowie.benq.com","www.dell.com","www.viewsonic.com","www.gigabyte.com"
    };
    internal static Uri? OfficialUri(string? text)=>text is {Length:>0 and <=1024}&&Uri.TryCreate(text,UriKind.Absolute,out var url)&&url.Scheme=="https"&&url.IsDefaultPort&&url.UserInfo.Length==0&&url.Query.Length==0&&url.Fragment.Length==0&&Hosts.Contains(url.IdnHost)&&url.AbsolutePath.Length>1?url:null;
    internal static bool ModelValid(string? text)=>text is {Length:>=2 and <=128}&&text==text.Trim()&&text.All(c=>char.IsAsciiLetterOrDigit(c)||c is ' ' or '-' or '_' or '.' or '(' or ')' or '/');
    static bool Exact(string? a,string b)=>a!=null&&!a.Contains('*')&&!a.Contains('#')&&string.Equals(a.Trim(),b.Trim(),StringComparison.OrdinalIgnoreCase);
    static bool Public(IPAddress a){
        if(a.IsIPv4MappedToIPv6)a=a.MapToIPv4();
        if(IPAddress.IsLoopback(a))return false;
        var b=a.GetAddressBytes();
        if(a.AddressFamily==AddressFamily.InterNetworkV6)return (b[0]&0xE0)==0x20&&!(b[0]==0x20&&b[1]==0x01&&b[2]==0x0d&&b[3]==0xb8);
        return a.AddressFamily==AddressFamily.InterNetwork&&b[0] is >0 and <224&&b[0]!=10&&b[0]!=127&&
            !(b[0]==100&&b[1] is >=64 and <=127)&&!(b[0]==169&&b[1]==254)&&!(b[0]==172&&b[1] is >=16 and <=31)&&!(b[0]==192&&b[1] is 0 or 168)&&!(b[0]==198&&b[1] is 18 or 19 or 51)&&!(b[0]==203&&b[1]==0&&b[2]==113);
    }
    static readonly HttpClient Client=new(new SocketsHttpHandler{
        AllowAutoRedirect=false,UseProxy=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate,
        ConnectCallback=async(ctx,ct)=>{
            if(ctx.DnsEndPoint.Port!=443||!Hosts.Contains(ctx.DnsEndPoint.Host)&&ctx.DnsEndPoint.Host!="data.energystar.gov")throw new HttpRequestException("Unapproved monitor source");
            var ips=await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host,ct);
            if(ips.Length==0||ips.Any(ip=>!Public(ip)))throw new HttpRequestException("Nonpublic monitor source");
            foreach(var ip in ips){
                var socket=new Socket(ip.AddressFamily,SocketType.Stream,ProtocolType.Tcp);
                try{await socket.ConnectAsync(new IPEndPoint(ip,443),ct);return new NetworkStream(socket,ownsSocket:true);}
                catch(SocketException){socket.Dispose();}
                catch{socket.Dispose();throw;}
            }
            throw new HttpRequestException("Public monitor source unavailable");
        }
    }){Timeout=TimeSpan.FromSeconds(10)};
    static readonly SemaphoreSlim Requests=new(2);
    static string? Text(JsonElement node,string field)=>node.ValueKind==JsonValueKind.Object&&node.TryGetProperty(field,out var value)&&value.ValueKind is JsonValueKind.String or JsonValueKind.Number?value.ToString():null;
    static double? Inches(string? value){
        if(value==null)return null;
        var m=Regex.Match(value.Trim(),@"^([0-9]{2}(?:\.[0-9]+)?)\s*(?:inches|inch|in|[""″])?$",RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(100));
        return m.Success&&double.TryParse(m.Groups[1].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var n)&&n is >=10 and <=65?n:null;
    }
    static (int?,int?) Resolution(string? text){
        if(text==null)return(null,null);
        var m=Regex.Match(text.Trim(),@"^(\d{3,5})\s*[x×]\s*(\d{3,5})$",RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(100));
        return m.Success&&int.TryParse(m.Groups[1].Value,out var w)&&int.TryParse(m.Groups[2].Value,out var h)&&w is >=640 and <=16384&&h is >=480 and <=16384?(w,h):(null,null);
    }
    static int? Hz(string? text){
        if(text==null)return null;
        var m=Regex.Match(text.Trim(),@"^(\d{2,4})\s*(?:Hz)?$",RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(100));
        return m.Success&&int.TryParse(m.Groups[1].Value,out var hz)&&hz is >=30 and <=1000?hz:null;
    }
    internal static Lookup ParseEnergy(string body,string model,DateTimeOffset now){
        using var doc=JsonDocument.Parse(body,new(){MaxDepth=20});
        if(doc.RootElement.ValueKind!=JsonValueKind.Array)throw new JsonException("Invalid monitor dataset");
        var results=new List<Candidate>();
        foreach(var row in doc.RootElement.EnumerateArray().Take(11)){
            var number=Text(row,"model_number");
            if(Text(row,"display_type")!="Computer Monitors"||!(string.IsNullOrWhiteSpace(number)?Exact(Text(row,"model_name"),model):Exact(number,model)))continue;
            var (w,h)=Resolution(Text(row,"native_resolution_pixels"));
            var size=Inches(Text(row,"screen_size_inches"));
            if(size==null&&w==null)continue;
            var brand=Text(row,"brand_name");if(brand is {Length:>100}||brand?.Any(char.IsControl)==true)brand=null;
            results.Add(new(EnergySource,model,brand,size,w,h,null,null));
        }
        // Different variants/brands remain separate, never auto-selected.
        return new(EnergySource,now,results.Distinct().Take(10).ToArray(),doc.RootElement.GetArrayLength()>=11);
    }
    internal static Lookup ParseOfficial(string body,string model,string source,DateTimeOffset now){
        var candidates=new List<Candidate>();
        void Visit(JsonElement node,int depth){
            if(depth>8||candidates.Count>=10)return;
            if(node.ValueKind==JsonValueKind.Array){foreach(var x in node.EnumerateArray().Take(30))Visit(x,depth+1);return;}
            if(node.ValueKind!=JsonValueKind.Object)return;
            if(node.TryGetProperty("@graph",out var graph))Visit(graph,depth+1);
            if(Text(node,"@type")!="Product"||!Exact(Text(node,"model"),model)&&!Exact(Text(node,"mpn"),model)&&!Exact(Text(node,"name"),model))return;
            if(!node.TryGetProperty("additionalProperty",out var props)||props.ValueKind!=JsonValueKind.Array)return;
            var values=new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase);
            foreach(var prop in props.EnumerateArray().Take(64)){
                var name=Text(prop,"name");var value=Text(prop,"value");
                if(name==null||value==null)continue;
                if(values.TryGetValue(name,out var old)&&old!=value)values[name]=null;else values.TryAdd(name,value);
            }
            string? Single(params string[] names){
                var good=names.Select(n=>values.GetValueOrDefault(n)).Where(x=>x!=null).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                return good.Length==1?good[0]:null;
            }
            var size=Inches(Single("Screen Size","Screen Size (inches)","Display Size","Diagonal"));
            var (w,h)=Resolution(Single("Native Resolution","Native Resolution (pixels)"));
            var max=Hz(Single("Maximum Refresh Rate","Max Refresh Rate"));
            var curvature=Single("Screen Curvature","Screen Shape")?.ToLowerInvariant() switch{"flat"=>"flat","curved"=>"curved",_=>null};
            if(size!=null||w!=null||max!=null||curvature!=null)candidates.Add(new(source,model,null,size,w,h,max,curvature));
        }
        // Only parse documented structured product metadata; HTML scripts are never executed.
        foreach(Match script in Regex.Matches(body,@"<script\b[^>]*\btype\s*=\s*[""']application/ld\+json[""'][^>]*>([\s\S]*?)</script\s*>",RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(500)).Cast<Match>().Take(20)){
            try{using var doc=JsonDocument.Parse(script.Groups[1].Value,new(){MaxDepth=24});Visit(doc.RootElement,0);}catch(JsonException){}
        }
        return new(source,now,candidates.Distinct().ToArray(),candidates.Count>=10);
    }
    internal static async Task<Lookup> Find(string model,Uri? official,CancellationToken cancel){
        if(!ModelValid(model))throw new InvalidDataException("Unusable public model");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));var ct=timeout.Token;
        if(!await Requests.WaitAsync(TimeSpan.FromSeconds(1),ct))throw new HttpRequestException("Monitor lookup busy");
        try{
            var match=model.ToUpperInvariant();
            var uri=official??new Uri("https://data.energystar.gov/resource/qbg3-d468.json?$select="+Uri.EscapeDataString("brand_name,model_name,model_number,screen_size_inches,native_resolution_pixels,display_type")+"&$limit=11&$where="+Uri.EscapeDataString("upper(model_number)='"+match+"' OR upper(model_name)='"+match+"'"));
            using var request=new HttpRequestMessage(HttpMethod.Get,uri);
            request.Headers.UserAgent.ParseAdd("F5-DeviceOps-MonitorCatalog/1.0");
            using var response=await Client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            response.EnsureSuccessStatusCode();
            const int limit=1024*1024;
            if(response.Content.Headers.ContentLength>limit)throw new InvalidDataException("Public source too large");
            using var stream=await response.Content.ReadAsStreamAsync(ct);using var buffer=new MemoryStream();
            var bytes=new byte[8192];int read;
            while((read=await stream.ReadAsync(bytes,ct))>0){if(buffer.Length+read>limit)throw new InvalidDataException("Public source too large");buffer.Write(bytes,0,read);}
            var body=Encoding.UTF8.GetString(buffer.ToArray());var now=DateTimeOffset.UtcNow;
            return official==null?ParseEnergy(body,model,now):ParseOfficial(body,model,official.AbsoluteUri,now);
        }finally{Requests.Release();}
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        var json="""[{"display_type":"Computer Monitors","model_number":"M-27","brand_name":"Example","native_resolution_pixels":"2560 x 1440","screen_size_inches":"27"},{"display_type":"Computer Monitors","model_number":"M-*","screen_size_inches":"32"}]""";
        var rows=ParseEnergy(json,"M-27",now).Candidates;
        if(rows.Length!=1||rows[0].Diagonal!=27||rows[0].NativeWidth!=2560||rows[0].MaxHz!=null)throw new Exception("Certified models");
        var html="""<script type="application/ld+json">{"@type":"Product","mpn":"M-27","additionalProperty":[{"name":"Screen Size","value":"27 inches"},{"name":"Native Resolution","value":"2560×1440"},{"name":"Maximum Refresh Rate","value":"240 Hz"},{"name":"Screen Shape","value":"Curved"}]}</script>""";
        var c=ParseOfficial(html,"M-27","https://www.asus.com/test",now).Candidates.Single();
        if(c.MaxHz!=240||c.Curvature!="curved"||c.Diagonal!=27||ParseOfficial(html,"M-28","https://www.asus.com/test",now).Candidates.Length!=0||OfficialUri("https://www.asus.com.evil.example/test")!=null||OfficialUri("https://www.asus.com/test?q=x")!=null||Public(IPAddress.Parse("127.0.0.1"))||Public(IPAddress.Parse("192.168.1.1")))throw new Exception("Monitor public source isolation");
        Console.WriteLine("PASS: exact monitor dataset, structured manufacturer data, unknown values and public-source constraints");
    }
}
