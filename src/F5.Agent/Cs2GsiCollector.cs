using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using F5.Shared;

// Opt-in, local-only GSI receiver. No player identifiers, scores or raw payloads are retained.
sealed class Cs2GsiCollector {
    const int MaxBody=32768;
    internal const string Prefix="http://localhost:5279/f5-cs2/";
    sealed record Reading(long Tick,Cs2MapSample Map);
    Reading? latest;
    Task? listener;
    long lastStart=long.MinValue;
    internal void Reset()=>Interlocked.Exchange(ref latest,null);
    internal Cs2MapSample? Poll(){
        var now=Environment.TickCount64;
        if((listener==null||listener.IsCompleted)&&(lastStart==long.MinValue||now-lastStart>=60000)){
            lastStart=now;listener=Task.Run(Listen);
        }
        var value=Volatile.Read(ref latest);
        return value!=null&&now-value.Tick is >=0 and <=25000?value.Map:null;
    }
    static string? Field(JsonElement obj,string key)=>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    internal static Cs2MapSample? Parse(ReadOnlyMemory<byte> bytes,string token){
        if(bytes.Length<1||bytes.Length>MaxBody)return null;
        try{
            using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=12});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("auth",out var auth)||!root.TryGetProperty("map",out var map))return null;
            var provided=Field(auth,"token");
            if(provided==null||provided.Length!=64||!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(provided),Encoding.UTF8.GetBytes(token)))return null;
            var value=new Cs2MapSample(Field(map,"name")??"",Field(map,"mode")??"",Field(map,"phase")??"");
            return UsageCatalog.ValidCs2Map(value)?value:null;
        }catch(JsonException){return null;}
    }
    static string? Token(){
        var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps","agent","cs2-gsi.token");
        if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return null;
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length is <64 or >128)return null;
        using var reader=new StreamReader(stream);var token=reader.ReadToEnd().Trim();
        return token.Length==64&&token.All(Uri.IsHexDigit)?token:null;
    }
    async Task Listen(){
        try{
            var token=Token();if(token==null)return;
            using var http=new HttpListener();
            http.Prefixes.Add(Prefix);http.Start();
            while(http.IsListening){
                var context=await http.GetContextAsync();
                try{
                    var request=context.Request;
                    if(request.RemoteEndPoint==null||!IPAddress.IsLoopback(request.RemoteEndPoint.Address)||request.HttpMethod!="POST"||
                        request.Url?.AbsolutePath!="/f5-cs2/"||request.ContentLength64>MaxBody){
                        context.Response.StatusCode=400;continue;
                    }
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    using var body=new MemoryStream();var buffer=new byte[4096];
                    while(true){
                        var n=await request.InputStream.ReadAsync(buffer.AsMemory(),timeout.Token);
                        if(n==0)break;if(body.Length+n>MaxBody){body.WriteByte(0);while(body.Length<=MaxBody)body.WriteByte(0);break;}body.Write(buffer,0,n);
                        if(body.Length==MaxBody){if(await request.InputStream.ReadAsync(buffer.AsMemory(0,1),timeout.Token)!=0){body.WriteByte(0);break;}break;}
                    }
                    // If the final read would exceed the limit, reject rather than parse a truncated prefix.
                    if(body.Length>MaxBody||request.ContentLength64>=0&&body.Length!=request.ContentLength64){
                        context.Response.StatusCode=413;continue;
                    }
                    var map=Parse(body.ToArray(),token);
                    if(map==null){context.Response.StatusCode=400;continue;}
                    Volatile.Write(ref latest,new Reading(Environment.TickCount64,map));
                    context.Response.StatusCode=204;
                }catch{try{context.Response.StatusCode=400;}catch{}}
                finally{try{context.Response.Close();}catch{}}
            }
        }catch{/* Disabled, port occupied, or URL ACL unavailable: analytics remain optional. */}
        finally{Reset();}
    }
    internal static void SelfTest(){
        var token=new string('a',64);
        var bytes=Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{auth=new{token},map=new{name="de_mirage",mode="competitive",phase="live"},player=new{steamid="synthetic"}}));
        if(Parse(bytes,token)!=new Cs2MapSample("de_mirage","competitive","live")||Parse(bytes,new string('b',64))!=null||
            Parse(new byte[MaxBody+1],token)!=null||Parse(Encoding.UTF8.GetBytes("{"),token)!=null||
            UsageCatalog.ValidCs2Map(new("../map","competitive","live"))||UsageCatalog.ValidCs2Map(new("de_mirage","competitive","unknown")))
            throw new Exception("CS2 GSI parser contract");
    }
}
