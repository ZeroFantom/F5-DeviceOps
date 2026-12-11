using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using F5.Shared;

/// <summary>Первый read-only адаптер: документированный hostsOverview. Не интерпретирует online/in_service как занятость.</summary>
internal sealed class SmartShellIntegration : IClubIntegration {
    internal const string Query="query hosts { hostsOverview { id alias } }";
    static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(15),MaxResponseContentBufferSize=1024*1024};
    readonly SemaphoreSlim gate=new(1,1);
    DateTimeOffset retryAfter;
    object? cached;
    public string ProviderKey=>"smartshell";
    public ClubIntegrationCapabilities Capabilities=>ClubIntegrationCapabilities.Stations;
    internal static bool AllowedEndpoint(Uri? uri)=>uri!=null&&uri.IsAbsoluteUri&&uri.Scheme=="https"&&uri.IsDefaultPort&&uri.UserInfo.Length==0&&
        uri.Host.EndsWith(".smartshell.gg",StringComparison.OrdinalIgnoreCase)&&uri.AbsolutePath=="/api/graphql"&&uri.Query.Length==0&&uri.Fragment.Length==0;
    internal static ClubIntegrationPage<ClubStationReference> Parse(string json,DateTimeOffset at){
        using var doc=JsonDocument.Parse(json);
        var root=doc.RootElement;
        if(root.TryGetProperty("errors",out var errors)&&(errors.ValueKind!=JsonValueKind.Array||errors.GetArrayLength()!=0))throw new InvalidDataException("SmartShell GraphQL error");
        if(!root.TryGetProperty("data",out var data)||data.ValueKind!=JsonValueKind.Object||!data.TryGetProperty("hostsOverview",out var rows)||rows.ValueKind!=JsonValueKind.Array||rows.GetArrayLength()>2000)throw new InvalidDataException("SmartShell hosts unavailable");
        var result=new List<ClubStationReference>();
        var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var row in rows.EnumerateArray()){
            if(!row.TryGetProperty("id",out var id)||id.ValueKind!=JsonValueKind.Number||!id.TryGetInt64(out var number)||number<=0||
                !row.TryGetProperty("alias",out var alias)||alias.ValueKind!=JsonValueKind.String)throw new InvalidDataException("Invalid SmartShell host");
            var key=number.ToString(CultureInfo.InvariantCulture);var name=alias.GetString();
            if(string.IsNullOrWhiteSpace(name)||name.Length>128||name.Any(char.IsControl)||!ids.Add(key))throw new InvalidDataException("Invalid SmartShell host");
            result.Add(new(key,null,name));
        }
        return new(result,null,at);
    }
    public async Task<ClubIntegrationPage<ClubStationReference>> ReadStationsAsync(string? cursor,CancellationToken ct){
        if(cursor!=null)throw new ArgumentException("hostsOverview is not paginated");
        var token=Environment.GetEnvironmentVariable("F5_SMARTSHELL_TOKEN");
        if(string.IsNullOrWhiteSpace(token)||!Uri.TryCreate(Environment.GetEnvironmentVariable("F5_SMARTSHELL_URL"),UriKind.Absolute,out var uri)||!AllowedEndpoint(uri))
            throw new InvalidOperationException("SmartShell configuration missing");
        using var request=new HttpRequestMessage(HttpMethod.Post,uri){Content=JsonContent.Create(new{query=Query})};
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        using var response=await Http.SendAsync(request,ct);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(ct),DateTimeOffset.UtcNow);
    }
    public Task<ClubIntegrationPage<ClubSessionObservation>> ReadSessionsAsync(string? cursor,CancellationToken ct)=>throw new NotSupportedException();
    public Task<ClubIntegrationPage<ClubAdministrativeEvent>> ReadAdministrativeEventsAsync(string? cursor,CancellationToken ct)=>throw new NotSupportedException();
    /// <summary>Явная проверка из защищённого admin API, максимум один запрос в минуту на процесс сервера.</summary>
    internal async Task<IResult> Probe(CancellationToken ct){
        await gate.WaitAsync(ct);
        try{
            var now=DateTimeOffset.UtcNow;
            if(now<retryAfter&&cached!=null)return Results.Ok(cached);
            retryAfter=now.AddMinutes(1);
            if(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("F5_SMARTSHELL_TOKEN"))||
               !Uri.TryCreate(Environment.GetEnvironmentVariable("F5_SMARTSHELL_URL"),UriKind.Absolute,out var uri)||!AllowedEndpoint(uri)){
                cached=new{state="not-configured",at=now};return Results.Ok(cached);
            }
            try{
                var page=await ReadStationsAsync(null,ct);
                cached=new{state="read-ok",at=page.ObservedAt,stations=page.Items};return Results.Ok(cached);
            }catch(OperationCanceledException) when(ct.IsCancellationRequested){cached=null;retryAfter=default;throw;}
            catch(Exception e) when(e is HttpRequestException or JsonException or InvalidDataException or InvalidOperationException or FormatException or OperationCanceledException){
                cached=new{state="unavailable",at=now};return Results.Ok(cached);
            }
        }finally{gate.Release();}
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        var page=Parse("""{"data":{"hostsOverview":[{"id":42,"alias":"VIP-01"}]}}""",now);
        if(page.Items.Count!=1||page.Items[0].ExternalId!="42"||page.Items[0].HostName!=null||page.Items[0].DisplayName!="VIP-01"||
            !AllowedEndpoint(new Uri("https://owner.smartshell.gg/api/graphql"))||AllowedEndpoint(new Uri("https://owner.smartshell.gg.example.com/api/graphql"))||
            AllowedEndpoint(new Uri("http://owner.smartshell.gg/api/graphql")))throw new Exception("SmartShell contract");
        try{Parse("""{"data":{"hostsOverview":[]},"errors":[{"message":"fixture"}]}""",now);throw new Exception("Partial GraphQL response accepted");}catch(InvalidDataException){}
    }
}
