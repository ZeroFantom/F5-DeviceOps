using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

// Read-only fingerprints. No device credentials, form submission, print jobs or control commands.
internal static class LanPeripheralIdentity {
    internal sealed record Identity(string Type,string Model,string Source);
    const int MaxBody=128*1024;
    static readonly HttpClient Http=new(new SocketsHttpHandler{
        UseProxy=false,AllowAutoRedirect=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.None,
        ConnectTimeout=TimeSpan.FromMilliseconds(700),MaxResponseHeadersLength=16,PooledConnectionLifetime=TimeSpan.FromSeconds(15)
    }){Timeout=Timeout.InfiniteTimeSpan};
    static bool Has(string text,string token)=>text.Contains(token,StringComparison.OrdinalIgnoreCase);
    static bool Private(IPAddress ip){
        if(ip.AddressFamily!=AddressFamily.InterNetwork)return false;
        var b=ip.GetAddressBytes();return b[0]==10||b[0]==172&&b[1]>=16&&b[1]<=31||b[0]==192&&b[1]==168;
    }
    static string Title(string html){
        var m=Regex.Match(html,@"<title\b[^>]{0,256}>\s*([^<]{1,160})</title\s*>",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        return m.Success?WebUtility.HtmlDecode(m.Groups[1].Value).Trim():"";
    }
    // Only classify brand labels already visible on the public landing page. Never
    // use exact IPs, fetch linked scripts or interpret the label as a host name.
    static Identity? Branding(string html,string title){
        bool Contains(string text,string pattern)=>Regex.IsMatch(text,pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(80));
        if(Has(html,"MikroTik")&&Has(html,"SwOS"))html=WebUtility.HtmlDecode(html);
        bool swos=Contains(title,@"\bMikroTik\s+SwOS\b")||Contains(html,@"<(?:h[1-3]|b|strong|div|span|td)\b[^>]{0,80}>\s*MikroTik\s+SwOS\b");
        if(swos)return new("switch","MikroTik SwOS","http-fingerprint");
        if(Has(html,"ASUS router account")||Contains(title,@"\bASUS\b.*\b(?:Router|RT-AX)\b")){
            var model=Regex.Match(html,@"\bRT-(?:AX|AC|BE)[0-9]{2,5}[A-Z0-9-]{0,8}\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(80));
            return new("network-device",model.Success?"ASUS "+model.Value.ToUpperInvariant():"ASUS Router","http-fingerprint");
        }
        string[] brands=["MikroTik","TP-Link","Hikvision","Tiandy","HiWatch"];
        bool Visible(string name){
            var brand=name=="TP-Link"?@"TP[- ]?LINK":name;
            if(Contains(title,@"\b"+brand+@"\b"))return true;
            if(name=="TP-Link"&&(Has(html,"普联技术有限公司")||Has(html,"普聯技術有限公司")))return true;
            if(name is "HiWatch" or "Tiandy"&&Contains(html,@"\b(?:class|id)\s*=\s*['""][^'""<>]{0,80}\b"+brand+@"(?:[-_]?logo)?\b"))return true;
            if(name=="Hikvision"&&Has(html,"Hikvision Digital Technology Co."))return true;
            if(!Has(html,name)&&!(name=="TP-Link"&&Has(html,"tplink")))return false;
            return Contains(html,"<(?:img|meta)\\b[^>]{0,400}(?:alt|src|content|title)\\s*=\\s*['\"][^'\"<>]{0,130}(?<![a-z0-9])"+brand+"(?![a-z0-9])")||
                Contains(html,@"(?:©|&copy;|copyright)\s*.{0,30}\b"+brand+@"\b")||
                Contains(html,@"<(?:h[1-3]|b|strong|div|span)\b[^>]{0,80}>\s*"+brand+@"\s*<");
        }
        var matched=brands.Where(Visible).ToArray();
        return matched.Length==1?new(matched[0] is "Tiandy" or "Hikvision" or "HiWatch"?"video-device":"network-device",matched[0],"http-fingerprint"):null;
    }
    static Identity? PublicLabel(string value){
        // Some switches put their name in the HTTP challenge, not the HTML.
        // Match only the fixed public product name. Discard the rest of the challenge.
        return value.Contains("MikroTik SwOS",StringComparison.OrdinalIgnoreCase)
            ?new("switch","MikroTik SwOS","http-fingerprint"):null;
    }
    internal static Identity? Html(string? html,bool statusPage){
        if(string.IsNullOrEmpty(html)||html.Length>MaxBody)return null;
        try{
            var title=Title(html);
            if(Has(title,"GT1001")&&Has(html,"GT1001 Ethernet to TTL")&&(Has(html,"GKIoT")||Has(html,"GINGKO Technology"))&&Regex.IsMatch(html,@"\baction\s*=\s*['""]?state(?:['""\s>])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
                return new("cabinet-relay-candidate","GKIoT GT1001 Ethernet to TTL","http-fingerprint");
            // Prefer a printer-specific title or multiple independent status indicators.
            // A vendor name alone or a generic login/status page does not identify a printer.
            var vendor=new[]{"Brother","HP","Canon","Epson","Kyocera","Ricoh","Lexmark","Xerox","Pantum","Samsung"}.FirstOrDefault(v=>Regex.IsMatch(title,@"\b"+Regex.Escape(v)+@"\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)));
            bool printerTitle=Regex.IsMatch(title,@"\b(?:printer|laserjet|officejet|deskjet|ecotank|print\s*status|HL-[A-Z0-9]+|DCP-[A-Z0-9]+|MFC-[A-Z0-9]+)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            int indicators=new[]{"toner","drum unit","paper tray","ink level","printer status","page count","состояние принтера","тонер","уровень чернил"}.Count(x=>Has(html,x));
            if(printerTitle&&indicators>=1||statusPage&&vendor!=null&&indicators>=1||indicators>=2&&(statusPage||vendor!=null)){
                var clean=new string(title.Where(c=>!char.IsControl(c)&&!char.IsSurrogate(c)&&char.GetUnicodeCategory(c)!=System.Globalization.UnicodeCategory.Format).Take(100).ToArray()).Trim();
                return new("printer",clean.Length>0?clean:vendor??"Сетевой принтер","http-fingerprint");
            }
            if(!statusPage)return Branding(html,title);
        }catch(RegexMatchTimeoutException){}
        return null;
    }
    internal static Identity? Ports(string? hostname,string[] ports,string baseType){
        if(baseType is "windows-candidate" or "windows-workstation" or "windows-server")return null;
        int count=new[]{"IPP","LPD","RAW 9100"}.Count(ports.Contains);
        var label=hostname?.Split('.')[0]??"";
        bool named=Regex.IsMatch(label,@"\A(?:printer|print|brother|laserjet|epson|canon|kyocera|ricoh|xerox|pantum)(?:[0-9_-]|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        return count>=2||count>=1&&named?new("printer-candidate","Сетевой принтер (предположительно)","print-ports"):null;
    }
    // A neighbor prefix can suggest a broad category, never an exact model or a PC.
    static Identity Neighbor(string brand,string baseType,bool web)=>
        new(web&&baseType=="unknown"?brand switch{
            "Tiandy" or "Hikvision"=>"video-device",
            "MikroTik" or "TP-Link"=>"network-device",
            _=>baseType
        }:baseType,brand,"neighbor");
    static string Decode(byte[] body,string? charset){
        if(charset?.Trim('"','\'').ToLowerInvariant() is "gb2312" or "gbk" or "gb18030"||
            body.AsSpan().IndexOf(Convert.FromHexString("C6D5C1AABCBCCAF5D3D0CFDEB9ABCBBE"))>=0)
            return CodePagesEncodingProvider.Instance.GetEncoding(936)!.GetString(body);
        return Encoding.UTF8.GetString(body);
    }
    // Only known landing pages on the original origin. Never forward a query or credentials.
    static string? Landing(Uri origin,string? value){
        if(!Uri.TryCreate(origin,value,out var target)||target.Scheme!=origin.Scheme||target.Host!=origin.Host||
            target.Port!=origin.Port||target.UserInfo.Length!=0)return null;
        if(target.AbsolutePath=="/doc/page/login.asp"&&(target.Query.Length==0||
            target.Query.Length is >2 and <=22&&target.Query.StartsWith("?_")&&target.Query.Skip(2).All(char.IsAsciiDigit)))
            return target.AbsolutePath;
        if(target.Query.Length!=0)return null;
        return target.AbsolutePath is "/index.html" or "/Main_Login.asp"?target.AbsolutePath:null;
    }
    static string? LandingFromHtml(Uri origin,string html){
        try{
            var match=Regex.Match(html,@"(?:\b(?:window\.|top\.)?location(?:\.href)?\s*=\s*['""]|\burl\s*=\s*['""]?)(/?(?:index\.html|Main_Login\.asp|doc/page/login\.asp(?:\?_)?))['""]",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(80));
            return match.Success?Landing(origin,match.Groups[1].Value.Split('?')[0]):null;
        }catch(RegexMatchTimeoutException){return null;}
    }
    static async Task<Identity?> Get(IPAddress ip,string path,CancellationToken stop){
        if(!Private(ip)||path is not ("/" or "/general/status.html" or "/doc/page/login.asp" or "/index.html" or "/Main_Login.asp"))return null;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);limit.CancelAfter(TimeSpan.FromMilliseconds(1300));
        try{
            using var request=new HttpRequestMessage(HttpMethod.Get,new UriBuilder("http",ip.ToString(),80,path).Uri);
            request.Headers.Accept.ParseAdd("text/html");request.Headers.ConnectionClose=true;
            using var response=await Http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token);
            var origin=request.RequestUri!;
            if(path=="/"&&(int)response.StatusCode is 301 or 302 or 303 or 307 or 308&&
                Landing(origin,response.Headers.Location?.OriginalString) is {} next)
                return await Get(ip,next,limit.Token);
            bool challenge=path!="/general/status.html"&&response.StatusCode==HttpStatusCode.Unauthorized;
            if(challenge&&response.Headers.TryGetValues("WWW-Authenticate",out var values)&&
                PublicLabel(string.Join(" ",values)) is {} product)return product;
            if(!response.IsSuccessStatusCode&&!challenge||response.Content.Headers.ContentLength>MaxBody)return null;
            var media=response.Content.Headers.ContentType?.MediaType;
            if(media!=null&&!string.Equals(media,"text/html",StringComparison.OrdinalIgnoreCase)&&!string.Equals(media,"application/xhtml+xml",StringComparison.OrdinalIgnoreCase))return null;
            await using var stream=await response.Content.ReadAsStreamAsync(limit.Token);
            using var buffer=new MemoryStream();var chunk=new byte[4096];int read;
            while((read=await stream.ReadAsync(chunk.AsMemory(),limit.Token))>0){if(buffer.Length+read>MaxBody)return null;buffer.Write(chunk,0,read);}
            var html=Decode(buffer.ToArray(),response.Content.Headers.ContentType?.CharSet);
            var identity=Html(html,path=="/general/status.html");
            if(identity==null&&path=="/"&&!challenge&&LandingFromHtml(origin,html) is {} landing)
                return await Get(ip,landing,limit.Token);
            return identity;
        }catch(OperationCanceledException) when(!stop.IsCancellationRequested){return null;}
        catch(HttpRequestException){return null;}catch(IOException){return null;}
    }
    internal static async Task<Identity?> Probe(IPAddress ip,string? hostname,string[] ports,string baseType,CancellationToken stop){
        if(!Private(ip))return null;
        if(ports.Contains("HTTP")){
            var primary=await Get(ip,"/",stop);if(primary!=null)return primary;
            if(baseType!="windows-candidate"||ports.Any(p=>p is "IPP" or "LPD" or "RAW 9100")){
                var status=await Get(ip,"/general/status.html",stop);if(status!=null)return status;
            }
        }
        var printer=Ports(hostname,ports,baseType);
        if(printer!=null||baseType is not ("unknown" or "infrastructure"))return printer;
        return LanVendor.CachedBrand(ip) is {} brand?Neighbor(brand,baseType,ports.Contains("HTTP")||ports.Contains("HTTPS")):null;
    }
    internal static void SelfTest(){
        // Sanitized signature from the supplied device page, no password or external links.
        const string relay="<html><head><title>GT1001 Login</title></head><body>GKIoT<h3>GT1001 Ethernet to TTL</h3><form method='post' action='state'><input type='password'></form></body></html>";
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("LAN peripheral identity contract failed");}
        Assert(Neighbor("Tiandy","unknown",true).Type=="video-device"&&Neighbor("MikroTik","unknown",true).Type=="network-device");
        Assert(Neighbor("Tiandy","unknown",false).Type=="unknown"&&Neighbor("TP-Link","infrastructure",true).Type=="infrastructure");
        var origin=new Uri("http://192.168.1.5/");
        Assert(Landing(origin,"index.html")=="/index.html"&&Landing(origin,"/Main_Login.asp")=="/Main_Login.asp");
        Assert(Landing(origin,"//example.org/index.html")==null&&Landing(origin,"http://192.168.1.5:81/index.html")==null&&
            Landing(origin,"/index.html?next=1")==null&&Landing(origin,"/other")==null&&Landing(origin,null)==null);
        Assert(LandingFromHtml(origin,"<script>top.location.href='/Main_Login.asp';</script>")=="/Main_Login.asp");
        Assert(Landing(origin,"/doc/page/login.asp?_123456")=="/doc/page/login.asp");
        Assert(LandingFromHtml(origin,"location.href='/doc/page/login.asp?_'+Date.now()")=="/doc/page/login.asp");
        Assert(Html("<img alt='HiWatch' src='logo.png'>",false) is {Type:"video-device",Model:"HiWatch"});
        Assert(Html("<div class='tiandy-logo'></div>",false)?.Model=="Tiandy");
        Assert(Html("<div>MikroTik&nbsp;SwOS</div>",false)?.Type=="switch");
        Assert(Html("<div>RT-AX82U</div>Sign in with your ASUS router account",false)?.Model=="ASUS RT-AX82U");
        Assert(Html("<title>Login</title>RT-AX82U",false)==null);
        Assert(Html(Decode(Convert.FromHexString("C6D5C1AABCBCCAF5D3D0CFDEB9ABCBBE"),null),false)?.Model=="TP-Link");
        Assert(Html("<title>MikroTik SwOS</title>",false)?.Type=="switch");
        Assert(PublicLabel("Basic realm=\"MikroTik SwOS\"")?.Model=="MikroTik SwOS"&&PublicLabel("Basic realm=\"Admin\"")==null);
        Assert(Html("<title>Login</title><div>©Hikvision Digital Technology Co., Ltd.</div>",false)?.Model=="Hikvision");
        Assert(Html("<img alt='Tiandy' src='logo.png'>",false)?.Model=="Tiandy");
        Assert(Html("<title>Login</title><img src='/tplink_logo.png'>",false)?.Model=="TP-Link");
        Assert(Html("<footer>Copyright © 2023 普联技术有限公司</footer>",false)?.Model=="TP-Link");
        Assert(Html("<title>Login</title>Try Hikvision or Tiandy",false)==null);
        Assert(Html("<title>Hikvision / Tiandy</title>",false)==null);
        Assert(Html("<title>Login</title> <form action='/login'></form>",false)==null);
        Assert(Html(relay,false) is {Type:"cabinet-relay-candidate",Source:"http-fingerprint"});
        var now=DateTimeOffset.UtcNow;
        var candidate=new LanHost("192.168.1.2",null,now,now,true,["HTTP"],"cabinet-relay-candidate",
            TypeVerifiedAt:now,DeviceModel:"GKIoT GT1001 Ethernet to TTL",TypeSource:"http-fingerprint");
        Assert(LanDiscovery.FreshRelay(candidate,now));
        Assert(!LanDiscovery.FreshRelay(candidate,now.AddSeconds(75)));
        Assert(!LanDiscovery.FreshRelay(candidate with{StationId="pc"},now));
        Assert(!LanDiscovery.FreshRelay(candidate with{Reachable=false},now));
        Assert(!LanDiscovery.FreshRelay(candidate with{TypeVerifiedAt=null},now));
        Assert(Html("<title>GT1001 Login</title>",false)==null);
        Assert(Html("<title>Brother printer status</title><p>Toner: OK</p>",true) is {Type:"printer"});
        Assert(Html("<title>Brother HL-L2350DW</title><p>Toner</p>",true) is {Type:"printer"});
        Assert(Html("<title>Brother</title><p>Login</p>",true)==null&&Html("<title>Status</title><p>OK</p>",true)==null);
        Assert(Ports(null,["RAW 9100"],"unknown")==null&&Ports(null,["IPP","RAW 9100"],"unknown") is {Type:"printer-candidate"});
        Assert(Ports("printer-01",["IPP"],"infrastructure") is {Type:"printer-candidate"}&&Ports("PC-01",["IPP","RAW 9100"],"windows-candidate")==null);
        Assert(!Private(IPAddress.Loopback)&&!Private(IPAddress.Parse("8.8.8.8"))&&Private(IPAddress.Parse("192.168.1.5")));
        Console.WriteLine("PASS: LAN relay fingerprint, printer status, print-port confidence and private scope");
    }
}
