using F5.Shared;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
sealed record VendorVersion(string Key,string Version,string Source,DateTimeOffset CheckedAt,string Note);
// Read-only metadata; fixed official sources, never takes URLs from clients.
sealed class VendorCatalog : BackgroundService {
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,VendorVersion> versions=new();
    readonly HttpClient http=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(20)};
    readonly InitializationGate? initializationGate;
    public VendorCatalog(InitializationGate? initializationGate=null){this.initializationGate=initializationGate;http.DefaultRequestHeaders.UserAgent.ParseAdd("F5-DeviceOps/"+ReleaseVersion.Current);}
    public VendorVersion[] View()=>versions.Values.Where(v=>DateTimeOffset.UtcNow-v.CheckedAt<TimeSpan.FromHours(12)).OrderBy(v=>v.Key).ToArray();
    async Task<string> Fetch(string url,CancellationToken stop){using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);timeout.CancelAfter(TimeSpan.FromSeconds(25));var ct=timeout.Token;using var response=await http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,ct);response.EnsureSuccessStatusCode();if(response.Content.Headers.ContentLength>2*1024*1024)throw new IOException("Metadata too large");using var stream=await response.Content.ReadAsStreamAsync(ct);using var memory=new MemoryStream();var buffer=new byte[16384];int n;while((n=await stream.ReadAsync(buffer,ct))>0){if(memory.Length+n>2*1024*1024)throw new IOException("Metadata too large");memory.Write(buffer,0,n);}return System.Text.Encoding.UTF8.GetString(memory.ToArray());}
    internal static string? LogitechFamily(string html)=>VendorReleases.Logitech(html)?.Version.ToString();
    async Task RefreshApps(CancellationToken ct){
        async Task Read(string key,string url,Func<string,VendorReleases.Release?> parse,string note){
            try{
                if(parse(await Fetch(url,ct)) is {} release)
                    versions[key]=new(key,release.Version.ToString(),url,DateTimeOffset.UtcNow,note);
                else versions.TryRemove(key,out _);
            }catch(Exception) when(!ct.IsCancellationRequested){/* Last good observation expires in View(). */}
        }
        await Task.WhenAll(
            Read("ghub",VendorReleases.GHubNotes,VendorReleases.Logitech,"Минимальная сборка последнего семейства G HUB"),
            Read("nvidia-app",VendorReleases.NvidiaPage,VendorReleases.Nvidia,"NVIDIA App для Windows x64"));
    }
    internal static string? WarpStable(string html){var plain=WebUtility.HtmlDecode(Regex.Replace(html,@"<[^>]+>"," ",RegexOptions.None,TimeSpan.FromSeconds(2)));return Regex.Matches(plain,@"Version:\s*Windows\s+(20\d{2}\.\d{1,2}\.\d{1,6}\.\d{1,3})\s+Date:\s*\d{4}-\d{2}-\d{2}",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(2)).Select(m=>Version.Parse(m.Groups[1].Value)).OrderByDescending(v=>v).FirstOrDefault()?.ToString();}
    protected override async Task ExecuteAsync(CancellationToken stoppingToken){if(initializationGate!=null)await initializationGate.WaitReady(stoppingToken);while(!stoppingToken.IsCancellationRequested){await RefreshApps(stoppingToken);try{const string url="https://api.github.com/repos/Flowseal/zapret-discord-youtube/releases/latest";using var j=JsonDocument.Parse(await Fetch(url,stoppingToken));var tag=j.RootElement.GetProperty("tag_name").GetString();if(tag!=null&&Regex.IsMatch(tag,@"\A[vV]?\d+(?:\.\d+){1,3}[a-zA-Z0-9.-]{0,12}\z"))versions["zapret"]=new("zapret",tag,"https://github.com/Flowseal/zapret-discord-youtube/releases",DateTimeOffset.UtcNow,"Только сборка Flowseal из старого Manager");}catch(Exception) when(!stoppingToken.IsCancellationRequested){}try{const string url="https://developers.cloudflare.com/cloudflare-one/team-and-resources/devices/cloudflare-one-client/download/";var v=WarpStable(await Fetch(url,stoppingToken));if(v!=null)versions["warp"]=new("warp",v,url,DateTimeOffset.UtcNow,"Последняя числовая версия Windows в стабильном каталоге Cloudflare; проверьте требования ОС и канал клиента");else versions.TryRemove("warp",out _);}catch(Exception) when(!stoppingToken.IsCancellationRequested){}foreach(var source in LauncherCatalog.Sources){try{var body=await Fetch(source.Url,stoppingToken);var version=LauncherCatalog.Parse(source.Key,body);versions[source.Key]=new(source.Key,version??"",source.Url,DateTimeOffset.UtcNow,source.Note);}catch(Exception) when(!stoppingToken.IsCancellationRequested){versions.TryRemove(source.Key,out _);}}try{await Task.Delay(TimeSpan.FromHours(6),stoppingToken);}catch(OperationCanceledException){break;}}}
    public override void Dispose(){http.Dispose();base.Dispose();}
}
