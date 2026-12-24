using F5.Shared;
using System.IO.Compression;
using System.Text;

// Only matching public DNS names leave the loader. No station data is sent to GitHub.
sealed record WebsiteFeed(string Id,string[] Domains,DateTimeOffset? Updated,bool Failed);
static class WebsiteFeeds {
    const string Root="https://raw.githubusercontent.com/";
    const string Lists=Root+"blocklistproject/Lists/master/alt-version/";
    const string Ranking=Root+"zakird/crux-top-lists/main/data/global/current.csv.gz";
    static readonly HttpClient Client=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){
        Timeout=TimeSpan.FromMinutes(2),MaxResponseContentBufferSize=32*1024*1024
    };
    internal static Dictionary<string,int> Ranks(Stream gzip){
        using var data=new GZipStream(gzip,CompressionMode.Decompress);
        using var reader=new StreamReader(data,new UTF8Encoding(false,true));
        if(reader.ReadLine()!="origin,rank")throw new InvalidDataException();
        var result=new Dictionary<string,int>(StringComparer.Ordinal);
        // Keep only the most popular half. Bound decompression even for a malformed CSV without newlines.
        var line=new char[512];int length=0,rows=0;
        while(reader.Read() is int ch and >=0){
            if(ch!='\n'){
                if(length==line.Length)throw new InvalidDataException();
                line[length++]=(char)ch;continue;
            }
            if(++rows>550000)throw new InvalidDataException();
            var value=new string(line,0,length).TrimEnd('\r');length=0;
            var comma=value.LastIndexOf(',');
            if(comma<1||!int.TryParse(value.AsSpan(comma+1),out var rank)||rank<=0)throw new InvalidDataException();
            if(rank>500000)break;
            var host=value[..comma];
            if(host.StartsWith("https://",StringComparison.Ordinal))host=host[8..];
            else if(host.StartsWith("http://",StringComparison.Ordinal))host=host[7..];
            else continue;
            if(WebsiteDomains.Valid(host)){
                result.TryAdd(host,rows);
                if(host.StartsWith("www.",StringComparison.Ordinal))result.TryAdd(host[4..],rows);
            }
        }
        if(result.Count<10000)throw new InvalidDataException();
        return result;
    }
    internal static string[] Select(Stream list,Dictionary<string,int> rank){
        using var reader=new StreamReader(list,new UTF8Encoding(false,true));
        var selected=new HashSet<string>(StringComparer.Ordinal);
        int valid=0;
        while(reader.ReadLine() is {} line){
            if(line.Length>512)throw new InvalidDataException();
            var domain=line.Trim().ToLowerInvariant();
            if(domain.StartsWith('#')||!WebsiteDomains.Valid(domain))continue;
            valid++;
            if(rank.ContainsKey(domain))selected.Add(domain);
        }
        if(valid<10000||selected.Count<50)throw new InvalidDataException();
        return selected.OrderBy(d=>rank[d]).ThenBy(d=>d,StringComparer.Ordinal).Take(1200).ToArray();
    }
    internal static async Task<WebsiteFeed[]> Load(WebsiteFeed[] previous,ILogger logger,CancellationToken token){
        Dictionary<string,int>? ranks=null;
        try{
            using var gzip=new MemoryStream(await Client.GetByteArrayAsync(Ranking,token));
            ranks=Ranks(gzip);
        }catch(Exception e) when(!token.IsCancellationRequested){logger.LogWarning("Website ranking unavailable: {Type}",e.GetType().Name);}
        var result=new List<WebsiteFeed>();
        foreach(var (id,file) in new[]{("casino","gambling-nl.txt"),("adult","porn-nl.txt")}){
            token.ThrowIfCancellationRequested();
            var prior=previous.FirstOrDefault(x=>x.Id==id)??new WebsiteFeed(id,[],null,false);
            if(ranks!=null)try{
                using var list=new MemoryStream(await Client.GetByteArrayAsync(Lists+file,token));
                var domains=Select(list,ranks);
                if(domains.Length<prior.Domains.Length/2)throw new InvalidDataException("Unexpected shrink");
                result.Add(new(id,domains,DateTimeOffset.UtcNow,false));
                continue;
            }catch(Exception e) when(!token.IsCancellationRequested){logger.LogWarning("Website list {Id} unavailable: {Type}",id,e.GetType().Name);}
            result.Add(prior with{Failed=true});
        }
        return result.ToArray();
    }
}
