using F5.Shared;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

// Authorization code + PKCE, with a confidential client. No password collection,
// browser cookies or stored OAuth tokens. Identity comes from FACEIT UserInfo over TLS.
internal sealed class FaceitClient(string clientId,string secret,string redirect,string key,HttpClient http) {
    internal const string Issuer="https://api.faceit.com/auth";
    const string Data="https://open.faceit.com/data/v4/players/";
    internal static FaceitClient? FromEnvironment(){
        string? Read(string suffix)=>Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.Faceit+suffix)?.Trim();
        if(!Guid.TryParseExact(Read("CLIENT_ID"),"D",out var id)||
            Read("CLIENT_SECRET") is not {Length:>0 and <=1024} secret||secret.Any(char.IsControl)||
            Read("DATA_KEY") is not {Length:>0 and <=512} api||api.Any(char.IsWhiteSpace)||
            !Uri.TryCreate(Read("REDIRECT_URI"),UriKind.Absolute,out var uri)||uri.Scheme!="https"||
            uri.AbsolutePath!="/api/v1/faceit/callback"||uri.UserInfo!=""||uri.Query!=""||uri.Fragment!="")return null;
        return new(id.ToString(),secret,uri.AbsoluteUri,api,new HttpClient(new HttpClientHandler{UseCookies=false,AllowAutoRedirect=false}){
            Timeout=TimeSpan.FromSeconds(8),MaxResponseContentBufferSize=1024*1024});
    }
    internal static string Random()=>WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    internal string Authorize(string state,string verifier)=>QueryHelpers.AddQueryString("https://accounts.faceit.com/",new Dictionary<string,string?>{
        ["client_id"]=clientId,["redirect_uri"]=redirect,["response_type"]="code",["scope"]="openid profile",["state"]=state,
        ["code_challenge"]=WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),["code_challenge_method"]="S256"
    });
    async Task<JsonElement> Read(string url,string credential,CancellationToken ct,HttpContent? form=null){
        using var request=new HttpRequestMessage(form==null?HttpMethod.Get:HttpMethod.Post,url){Content=form};
        request.Headers.Authorization=new AuthenticationHeaderValue(form==null?"Bearer":"Basic",credential);
        request.Headers.Accept.Add(new("application/json"));
        using var response=await http.SendAsync(request,ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }
    static string? Value(JsonElement obj,string name)=>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(name,out var v)&&
        v.ValueKind is JsonValueKind.String or JsonValueKind.Number?v.ToString():null;
    internal async Task<Guid> Identity(string code,string verifier,CancellationToken ct){
        var basic=Convert.ToBase64String(Encoding.UTF8.GetBytes(clientId+":"+secret));
        var token=await Read(Issuer+"/v1/oauth/token",basic,ct,new FormUrlEncodedContent(new Dictionary<string,string>{
            ["grant_type"]="authorization_code",["code"]=code,["redirect_uri"]=redirect,["code_verifier"]=verifier}));
        if(Value(token,"access_token") is not {Length:>0 and <=16384} access||access.Any(char.IsControl))throw new InvalidDataException();
        var user=await Read(Issuer+"/v1/resources/userinfo",access,ct);
        if(!Guid.TryParse(Value(user,"sub")??Value(user,"guid"),out var player)||player==Guid.Empty)throw new InvalidDataException();
        return player;
    }
    internal async Task<FaceitStats> Fetch(Guid id,CancellationToken ct){
        var profile=await Read(Data+id,key,ct);
        JsonElement lifetime=default;
        if(profile.TryGetProperty("games",out var games)&&games.ValueKind==JsonValueKind.Object&&games.TryGetProperty("cs2",out _)){
            try{
                var statistics=await Read(Data+id+"/stats/cs2",key,ct);
                statistics.TryGetProperty("lifetime",out lifetime);
            }catch(HttpRequestException e) when(e.StatusCode==System.Net.HttpStatusCode.NotFound){
                // Players with a registered game may not have a match history yet.
            }
        }
        return Parse(id,profile,lifetime);
    }
    internal static FaceitStats Parse(Guid expected,JsonElement profile,JsonElement lifetime){
        if(!Guid.TryParse(Value(profile,"player_id"),out var actual)||actual!=expected||
           Value(profile,"nickname") is not {Length:>0 and <=48} nick||nick.Any(char.IsControl))throw new InvalidDataException();
        JsonElement cs=default;
        if(profile.TryGetProperty("games",out var g)&&g.ValueKind==JsonValueKind.Object)g.TryGetProperty("cs2",out cs);
        int? Number(JsonElement obj,string name,int min,int max)=>int.TryParse(Value(obj,name),NumberStyles.Integer,
            CultureInfo.InvariantCulture,out var number)&&number>=min&&number<=max?number:null;
        int? matches=Number(lifetime,"Matches",0,int.MaxValue),wins=Number(lifetime,"Wins",0,int.MaxValue);
        decimal? rate=null;
        if(matches>0&&wins!=null&&wins<=matches)rate=Math.Round(100m*wins.Value/matches.Value,1,MidpointRounding.AwayFromZero);
        else if(matches!=0&&decimal.TryParse(Value(lifetime,"Win Rate %")?.TrimEnd('%'),NumberStyles.Number&~NumberStyles.AllowThousands,
            CultureInfo.InvariantCulture,out var percent)&&percent is >=0 and <=100)rate=Math.Round(percent,1);
        return new(nick,Number(cs,"skill_level",1,10),Number(cs,"faceit_elo",0,100000),rate,DateTimeOffset.UtcNow);
    }
}
