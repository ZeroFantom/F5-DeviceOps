using System.Net;
using System.Text;
using F5.Shared;
internal sealed record ModelCacheFillRequest(bool Confirm);
internal static class ModelCacheSource {
    const string Revision="bb5d59e06d9551d752d08b292a50eb208b07ab1f";
    static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false,UseCookies=false,UseDefaultCredentials=false,AutomaticDecompression=DecompressionMethods.None}){Timeout=Timeout.InfiniteTimeSpan};
    static Uri Source(string name)=>new("https://huggingface.co/"+AiModelFiles.Publisher+"/"+AiModelFiles.Repository+"/resolve/"+Revision+"/"+name);
    internal static bool Allowed(Uri u)=>u.IsAbsoluteUri&&u.Scheme=="https"&&u.IsDefaultPort&&u.UserInfo.Length==0&&u.Fragment.Length==0&&u.IdnHost is ("huggingface.co" or "cdn-lfs.huggingface.co" or "cdn-lfs-us-1.hf.co" or "cdn-lfs-eu-1.hf.co" or "cas-bridge.xethub.hf.co");
    static async Task<HttpResponseMessage> Open(string name,CancellationToken ct,long offset=0){
        var uri=Source(name);
        for(int i=0;i<5;i++){
            if(!Allowed(uri))throw new InvalidDataException("Model CDN not approved");
            using var req=new HttpRequestMessage(HttpMethod.Get,uri);
            if(offset>0)req.Headers.Range=new System.Net.Http.Headers.RangeHeaderValue(offset,null);
            var r=await Http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
            if((int)r.StatusCode is 301 or 302 or 303 or 307 or 308){
                using(r){var next=r.Headers.Location??throw new InvalidDataException("Missing redirect");uri=new Uri(uri,next);}continue;
            }
            if(r.StatusCode!=HttpStatusCode.OK&&!(offset>0&&r.StatusCode is (HttpStatusCode.PartialContent or HttpStatusCode.RequestedRangeNotSatisfiable))){r.Dispose();throw new IOException("Model source unavailable");}
            return r;
        }
        throw new IOException("Too many redirects");
    }
    internal static async Task<byte[]> License(CancellationToken ct){
        using var r=await Open("LICENSE",ct);await using var src=await r.Content.ReadAsStreamAsync(ct);using var dst=new MemoryStream();
        var buffer=new byte[4096];while(true){int n=await src.ReadAsync(buffer,ct);if(n==0)break;if(dst.Length+n>65536)throw new InvalidDataException("License size");await dst.WriteAsync(buffer.AsMemory(0,n),ct);}
        var bytes=dst.ToArray();var text=Encoding.UTF8.GetString(bytes);
        if(!text.Contains("Apache License",StringComparison.Ordinal)||!text.Contains("Version 2.0, January 2004",StringComparison.Ordinal))throw new InvalidDataException("License not recognized");
        return bytes;
    }
    internal static async Task Download(ModelCachePart part,Stream dst,Action<long,long> progress,CancellationToken ct){
        if(!AiModelFiles.Parts.Contains(part))throw new InvalidDataException("Model part not approved");
        if(!dst.CanSeek||!dst.CanWrite)throw new InvalidDataException("Model destination");
        long offset=dst.Length;
        if(offset<0||offset>=AiModelFiles.MaxPart){dst.SetLength(0);offset=0;}
        using var r=await Open(part.Name,ct,offset);
        if(r.StatusCode==HttpStatusCode.RequestedRangeNotSatisfiable){
            // A complete valid partial was checked before this method. A rejected offset must be discarded.
            dst.SetLength(0);dst.Position=0;throw new IOException("Resume range rejected; retry from start");
        }
        var (start,total)=TransferPlan(r,offset);
        if(start==0)dst.SetLength(0);
        dst.Position=start;
        await using var src=await r.Content.ReadAsStreamAsync(ct);await CopyExact(src,dst,total,progress,ct,start);
    }
    internal static (long Start,long Total) TransferPlan(HttpResponseMessage r,long offset){
        if(r.Content.Headers.ContentLength is not long length||length<=0||length>AiModelFiles.MaxPart)throw new InvalidDataException("Model source length");
        if(r.StatusCode==HttpStatusCode.OK&&length>4)return (0,length);
        var range=r.Content.Headers.ContentRange;
        if(r.StatusCode==HttpStatusCode.PartialContent&&offset>0&&range?.Unit=="bytes"&&range.From==offset&&range.To is long end&&range.Length is long total&&total>4&&total<=AiModelFiles.MaxPart&&offset<total&&end==total-1&&length==total-offset)return (offset,total);
        throw new InvalidDataException("Invalid model content range");
    }
    static async Task CopyExact(Stream src,Stream dst,long total,Action<long,long> progress,CancellationToken ct,long offset=0){
        if(total<=4||total>AiModelFiles.MaxPart)throw new InvalidDataException("GGUF size");
        var buffer=new byte[128*1024];long n=offset;int last=-1;
        while(true){var read=await src.ReadAsync(buffer,ct);if(read==0)break;n+=read;if(n>total)throw new InvalidDataException("Unexpected file length");await dst.WriteAsync(buffer.AsMemory(0,read),ct);int pct=(int)(n*100/total);if(pct!=last){last=pct;progress(n,total);}}
        if(n!=total)throw new EndOfStreamException();
    }
    internal static async Task SelfTest(){
        if(!Allowed(Source(AiModelFiles.Parts[0].Name))||!Allowed(new Uri("https://cas-bridge.xethub.hf.co/test?signature=x"))||new[]{"http://huggingface.co/a","https://huggingface.co.evil.example/a","https://user@huggingface.co/a","https://huggingface.co:444/a","https://127.0.0.1/a"}.Any(s=>Allowed(new Uri(s))))throw new Exception("Model source URL policy");
        var bytes="GGUFfixture"u8.ToArray();using var src=new MemoryStream(bytes);using var dst=new MemoryStream();await CopyExact(src,dst,bytes.Length,(_,_)=>{},CancellationToken.None);
        if(!bytes.SequenceEqual(dst.ToArray()))throw new Exception("Model source copy");
        foreach(var count in new[]{bytes.Length-1,bytes.Length+1}){using var input=new MemoryStream(bytes);using var output=new MemoryStream();bool rejected=false;try{await CopyExact(input,output,count,(_,_)=>{},CancellationToken.None);}catch(InvalidDataException){rejected=true;}catch(EndOfStreamException){rejected=true;}if(!rejected)throw new Exception("Model source length policy");}
        using var partial=new HttpResponseMessage(HttpStatusCode.PartialContent){Content=new ByteArrayContent(new byte[5])};partial.Content.Headers.ContentRange=new System.Net.Http.Headers.ContentRangeHeaderValue(5,9,10);
        if(TransferPlan(partial,5)!=(5L,10L))throw new Exception("Resume plan");
        bool bad=false;try{TransferPlan(partial,4);}catch(InvalidDataException){bad=true;}if(!bad)throw new Exception("Mismatched range accepted");
        using var full=new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(new byte[10])};if(TransferPlan(full,5)!=(0L,10L))throw new Exception("Ignored range fallback");
        using var suffix=new MemoryStream(bytes[5..]);using var resumed=new MemoryStream();await resumed.WriteAsync(bytes.AsMemory(0,5));await CopyExact(suffix,resumed,bytes.Length,(_,_)=>{},CancellationToken.None,5);if(!resumed.ToArray().SequenceEqual(bytes))throw new Exception("Resumed bytes");
        Console.WriteLine("PASS: pinned model source redirect, bounded stream and range policy");
    }
}
