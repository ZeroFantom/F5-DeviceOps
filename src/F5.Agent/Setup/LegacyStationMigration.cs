using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal.Setup;
sealed partial class SetupForm {
    sealed class ManagedLegacyRollbackException:IOException{}
    // This helper is launched only from the fixed SSH bridge after the old
    // station's installed release key verifies the signed full archive.
    internal static async Task<int> ManagedLegacyTransition(){
        try{
            RequireAdmin();RequireExternalKit();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var input=Console.OpenStandardInput();using var payload=new MemoryStream();var buffer=new byte[512];
            while(true){var n=await input.ReadAsync(buffer,timeout.Token);if(n==0)break;if(payload.Length+n>8192)throw new IOException("Invalid legacy permit size");payload.Write(buffer,0,n);}
            var permit=JsonSerializer.Deserialize<LegacyTransitionPermit>(payload.ToArray(),new JsonSerializerOptions(JsonSerializerDefaults.Web))??throw new InvalidDataException("Missing legacy permit");
            if(!permit.Valid(DateTimeOffset.UtcNow))throw new IOException("Expired or invalid legacy permit");
            var station=JsonSerializer.Deserialize<RegisteredStation>(ReadMigrationText(Path.Combine(Root,AgentDefaults.Files.Settings),16384),Json);
            if(!ValidRegistration(station)||station==null||station.Id!=permit.Station)throw new IOException("Registration mismatch");
            var parent=Path.GetDirectoryName(Kit)??throw new IOException("Migration kit parent");
            var programFiles=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if(!string.Equals(Path.GetDirectoryName(parent),programFiles,StringComparison.OrdinalIgnoreCase)||
               !Path.GetFileName(parent).Equals("F5-Legacy-Transition-"+permit.Attempt,StringComparison.OrdinalIgnoreCase)||
               !string.Equals(Path.GetFileName(Kit),"kit",StringComparison.OrdinalIgnoreCase))throw new IOException("Unexpected migration kit path");
            foreach(var path in new[]{programFiles,parent,Kit})NoLink(path);
            var key=ReadMigrationText(Path.Combine(UpdaterRoot,"release-public.xml"),16384);
            byte[] Bytes(string path,int max){
                NoLink(path);using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(file.Length is <=0||file.Length>max)throw new IOException("Migration metadata size");
                var b=new byte[(int)file.Length];file.ReadExactly(b);return b;
            }
            var manifest=UpdaterTransitionKit.VerifyMigrationManifest(Bytes(Path.Combine(parent,"transition.json"),16384),Bytes(Path.Combine(parent,"transition.sig"),1024),key,permit.Version);
            if(!string.Equals(manifest.Sha256,permit.KitSha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Migration manifest mismatch");
            var archivePath=Path.Combine(parent,"transition.zip");NoLink(archivePath);
            using var archive=new FileStream(archivePath,FileMode.Open,FileAccess.Read,FileShare.Read);
            UpdaterTransitionKit.VerifyMigrationExtracted(archive,manifest,Kit);
            if(UpdaterPathAbsent(Agent)||VersionAt(Agent)!=permit.Previous||VersionAt(Path.Combine(Root,"bin"))!=permit.Previous||
               ReadMigrationText(UpdaterVersion,256).Trim()!=permit.Previous||UpdaterBuild(Path.Combine(UpdaterRoot,"bin"))!=permit.PreviousUpdater||
               !VerifiedUpdaterTask()||TaskEnabled(AgentTask)!=true||Directory.Exists(Path.Combine(Root,"automation-bin")))
                throw new IOException("Existing healthy managed components not confirmed");
            var origin=new Uri(station.Server);
            using var http=new HttpClient(LocalTls.Handler(origin,station.TlsPin)){BaseAddress=new Uri(origin.GetLeftPart(UriPartial.Authority)+"/api/v1/service/"+station.Id+"/"),Timeout=TimeSpan.FromSeconds(15)};
            http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",station.Token);
            LegacyTransitionCheck Evidence(string phase){
                // Recheck the installed registration and exact old files under the
                // migration/run/operation locks too, not only before staging.
                var registered=JsonSerializer.Deserialize<RegisteredStation>(ReadMigrationText(Path.Combine(Root,AgentDefaults.Files.Settings),16384),Json);
                if(registered!=station||ReadMigrationText(Path.Combine(UpdaterRoot,"release-public.xml"),16384)!=key||
                   VersionAt(Agent)!=permit.Previous||VersionAt(Path.Combine(Root,"bin"))!=permit.Previous||
                   ReadMigrationText(UpdaterVersion,256).Trim()!=permit.Previous||UpdaterBuild(Path.Combine(UpdaterRoot,"bin"))!=permit.PreviousUpdater)
                    throw new IOException("Registered source changed before legacy migration");
                var context=UpdatePersistenceContext.Read();
                var history=UwfEventHistoryReader.Read(context);
                var noUser=UpdateSessionGuard.SessionEvidenceExitCode()==0&&!WorkerBusy();
                if(context!=null&&permit.Context.Matches(context)&&history?.Blocks()==true&&history.Valid(context,DateTimeOffset.UtcNow)){
                    try{using var denied=http.PostAsJsonAsync("legacy-transition/admission",
                        new LegacyTransitionCheck(permit.Attempt,"deny",permit.Previous,permit.PreviousUpdater,permit.Version,permit.KitSha256,context,history,noUser)).GetAwaiter().GetResult();}catch{}
                }
                if(!permit.Corroborates(context,history,noUser,DateTimeOffset.UtcNow)||context==null||history==null)throw new IOException("Legacy migration local evidence not confirmed");
                return new(permit.Attempt,phase,permit.Previous,permit.PreviousUpdater,permit.Version,permit.KitSha256,context,history,noUser);
            }
            async Task CheckServer(string phase){
                using var response=await http.PostAsJsonAsync("legacy-transition/admission",Evidence(phase));
                if(response.StatusCode!=System.Net.HttpStatusCode.NoContent)throw new IOException("Legacy migration authorization not confirmed");
                _=Evidence(phase);
            }
            // Independent local read before any migration lock/staging or stopping.
            await CheckServer("prepare");
            if(!await Upgrade(null,()=>_=Evidence("local"),()=>CheckServer("commit"),stage=>UpdaterTransitionKit.VerifyMigrationExtracted(archive,manifest,stage)))return 1;
            Console.WriteLine("F5:LEGACY-TRANSITION-COMMITTED|"+permit.Version);return 0;
        }catch(ManagedLegacyRollbackException){Console.WriteLine("F5:LEGACY-TRANSITION-ROLLED-BACK");return 4;}
        catch(Exception e){Console.Error.WriteLine("F5:LEGACY-TRANSITION-UNCONFIRMED|"+e.GetType().Name);return 1;}
    }
}
