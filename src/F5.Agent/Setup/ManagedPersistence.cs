using System.Net.Http.Headers;
using System.Text.Json;
using F5.Shared;
namespace F5.AgentInternal.Setup;
sealed partial class SetupForm {
    // Recovery deliberately never needs a remote permit; a new handoff does.
    static async Task RequireManagedPersistence(string version){
        var station=JsonSerializer.Deserialize<RegisteredStation>(ReadMigrationText(Path.Combine(Root,AgentDefaults.Files.Settings),16384),Json);
        if(!ValidRegistration(station)||station==null)throw new IOException("Registration not confirmed");
        var origin=new Uri(station.Server);
        using var http=new HttpClient(LocalTls.Handler(origin,station.TlsPin)){
            BaseAddress=new Uri(origin.GetLeftPart(UriPartial.Authority)+"/api/v1/service/"+station.Id+"/release/")
        };
        http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",station.Token);
        if(!(await ReleaseSafetyClient.Check(http,"updater",version,null)).Allowed)throw new IOException("Persistence not confirmed");
    }
}
