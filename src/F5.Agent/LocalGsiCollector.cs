using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using F5.Shared;

// Opt-in, local-only GSI receiver. No player identifiers, scores or raw payloads are retained.
sealed class LocalGsiCollector<T>(string prefix,string tokenFile,Func<ReadOnlyMemory<byte>,string,T?> parse) where T:class {
    const int MaxBody=32768;
    sealed record Reading(long Tick,T Map);
    Reading? latest;
    Task? listener;
    long lastStart=long.MinValue;
    internal void Reset()=>Interlocked.Exchange(ref latest,null);
    internal T? Poll(){
        var now=Environment.TickCount64;
        if((listener==null||listener.IsCompleted)&&(lastStart==long.MinValue||now-lastStart>=60000)){
            lastStart=now;listener=Task.Run(Listen);
        }
        var value=Volatile.Read(ref latest);
        return value!=null&&now-value.Tick is >=0 and <=25000?value.Map:null;
    }
    string? Token(){
        var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps","agent",tokenFile);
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
            http.Prefixes.Add(prefix);http.Start();
            while(http.IsListening){
                var context=await http.GetContextAsync();
                try{
                    var request=context.Request;
                    if(request.RemoteEndPoint==null||!IPAddress.IsLoopback(request.RemoteEndPoint.Address)||request.HttpMethod!="POST"||
                        request.Url?.AbsolutePath!=new Uri(prefix).AbsolutePath||request.ContentLength64>MaxBody){
                        context.Response.StatusCode=400;continue;
                    }
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    using var body=new MemoryStream();var buffer=new byte[4096];
                    while(true){
                        var n=await request.InputStream.ReadAsync(buffer.AsMemory(),timeout.Token);
                        if(n==0)break;if(body.Length+n>MaxBody){body.SetLength(MaxBody+1);break;}body.Write(buffer,0,n);
                        if(body.Length==MaxBody){if(await request.InputStream.ReadAsync(buffer.AsMemory(0,1),timeout.Token)!=0){body.WriteByte(0);break;}break;}
                    }
                    // If the final read would exceed the limit, reject rather than parse a truncated prefix.
                    if(body.Length>MaxBody||request.ContentLength64>=0&&body.Length!=request.ContentLength64){
                        context.Response.StatusCode=413;continue;
                    }
                    var map=parse(body.ToArray(),token);
                    if(map==null){context.Response.StatusCode=400;continue;}
                    Volatile.Write(ref latest,new Reading(Environment.TickCount64,map));
                    context.Response.StatusCode=204;
                }catch{try{context.Response.StatusCode=400;}catch{}}
                finally{try{context.Response.Close();}catch{}}
            }
        }catch{/* Disabled, port occupied, or URL ACL unavailable: analytics remain optional. */}
        finally{Reset();}
    }
}
