using System.Text.Json;
using F5.Shared;
using Microsoft.Data.Sqlite;

sealed partial class Store {
    internal static void GameTrustSelfTest(){
        var root=Directory.CreateTempSubdirectory("f5-game-trust-");
        try{
            var db=new Database(root.FullName);
            var store=new Store(db);
            store.ConfigureClub("TEST");
            var pcs=store.CreateBatch([new("PC01","PC01","TEST"),new("PC02","PC02","TEST")]);
            var source=pcs[0];var other=pcs[1];
            string a=new('A',64),b=new('B',64);
            static string Owner()=>"TEST";
            static void Check(bool ok,string reason){if(!ok)throw new InvalidOperationException("Game trust: "+reason);}
            static int? Code(IResult result)=>(result as IStatusCodeHttpResult)?.StatusCode;
            static GameTrustView View(IResult result)=>(result as IValueHttpResult)?.Value as GameTrustView??
                throw new InvalidOperationException("Expected game trust view.");
            string? Report(EnrollmentCreated pc,string? digest,string? agent=null,string? service=null){
                string? value=null;
                store.Poll(pc.Id,null,true,new ServiceHeartbeat(service??ReleaseVersion.Current,AppsStatus:"game"));
                Check(store.AgentWrite(pc.Id,pc.Token,()=>{
                    store.Poll(pc.Id,new Snapshot(pc.Machine,"Windows",[],null,agent??ReleaseVersion.Current),false);
                    value=store.ExchangeGameBuild(pc.Id,digest);
                }),"agent authorization");
                return value;
            }
            foreach(var invalid in new[]{"{}", """{"digest":null}""", """{"expected":null}""",
                """{"expected":null,"digest":null,"path":"argument"}"""}){
                try{JsonSerializer.Deserialize<GameTrustChange>(invalid,JsonSerializerOptions.Web);throw new Exception("Unexpected request accepted.");}
                catch(JsonException){}
            }
            Check(ValidGameDigest(a)&&ValidGameDigest(new string('5',64))&&!ValidGameDigest(new string('a',64))&&
                !ValidGameDigest(a+"0")&&!ValidGameDigest(null)&&!ValidGameDigest(a[1..])&&!ValidGameDigest(a[..63]+"!"),"input");
            Check(!store.AgentWrite(source.Id,other.Token,()=>store.ExchangeGameBuild(source.Id,a)),"wrong identity");
            Check(Report(source,a)==null&&Report(other,b)==null,"unconfigured");
            Check(Code(store.GameTrust(source.Id,()=>null,new(a,null)))==403&&
                Code(store.GameTrust(source.Id,()=>"OTHER",new(a,null)))==403,"owner scope");
            Check(Code(store.GameTrust(source.Id,Owner,new(b,null)))==409&&
                Code(store.GameTrust(source.Id,Owner,new("bad",null)))==400,"wrong build");
            var approved=View(store.GameTrust(source.Id,Owner,new(a,null)));
            Check(approved==new GameTrustView(true,a,a,source.Id,true,true),"approval");
            Check(View(store.GameTrust(source.Id,()=>null))==new GameTrustView(false,null,null,null,true,true),"non-owner redaction");
            Check(View(store.GameTrust(other.Id,Owner))==new GameTrustView(true,b,a,source.Id,true,false),"different build");
            Check(Code(store.GameTrust(other.Id,Owner,new(b,null)))==409&&
                Code(store.GameTrust(source.Id,Owner,new(null,b)))==409,"stale writes");
            Check(Report(other,null)==a&&View(store.GameTrust(other.Id,Owner)).Observed==null,"scan pending");
            Check(Report(other,b,agent:"1.0.0")==null&&Report(other,b,service:"1.0.0")==null&&
                Code(store.GameTrust(other.Id,Owner,new(b,a)))==409,"old versions");
            Check(Report(other,b)==a,"matching club");
            store.gameObservations[other.Id]=store.gameObservations[other.Id] with{At=DateTimeOffset.UtcNow.AddMinutes(-4)};
            Check(Code(store.GameTrust(other.Id,Owner,new(b,a)))==409,"expired observation");
            Report(other,b);
            store.Poll(other.Id,null,true,new ServiceHeartbeat("1.0.0"));
            Check(Code(store.GameTrust(other.Id,Owner,new(b,a)))==409,"service downgraded since report");
            Report(other,b);
            var n=store.records.FindIndex(x=>x.Id==other.Id);
            store.records[n]=store.records[n] with{LastSeen=DateTimeOffset.UtcNow.AddMinutes(-1)};
            Check(Code(store.GameTrust(other.Id,Owner,new(b,a)))==409,"offline station");
            Report(other,b);
            store.records[n]=store.records[n] with{Club="OTHER"};
            Check(Code(store.GameTrust(other.Id,Owner,new(b,a)))==409&&
                store.AgentWrite(other.Id,other.Token,()=>Check(store.ExchangeGameBuild(other.Id,b)==null,"cross-club distribution")),"club conflict");
            store=new Store(db);
            Check(View(store.GameTrust(source.Id,Owner))==new GameTrustView(true,null,a,source.Id,true,false),"restart persistence");
            Check(Report(other,b)==a&&View(store.GameTrust(other.Id,Owner,new(b,a))).Matched,"replace approved reference");
            Check(Code(store.GameTrust(source.Id,Owner,new(null,a)))==409,"stale revocation");
            Check(!View(store.GameTrust(source.Id,Owner,new(null,b))).Configured&&Report(other,b)==null,"revocation");
            store=new Store(db);
            Check(Report(other,b)==null&&store.records.All(x=>x.Jobs.Count==0),"durable revocation, no jobs");
            Console.WriteLine("PASS: club game trust, roles, freshness, compare-and-swap, version and club isolation, restart and revocation");
        }finally{SqliteConnection.ClearAllPools();root.Delete(true);}
    }
}
