using System.Text.Json;
using F5.Shared;

sealed partial class NetworkTrafficStore {
    // All public IPs and lookup responses in this test are synthetic. No network request.
    static void ZapretRegionSelfTest(){
        var root=Directory.CreateTempSubdirectory("f5-zapret-region-");
        try{
            var db=new Database(root.FullName);
            var traffic=new NetworkTrafficStore(new ClubAnalytics(db));
            var store=new Store(db){NetworkTraffic=traffic};
            store.ConfigureClub("LAB");
            var id=store.CreateBatch([new("PC-01","PC-01","LAB")])[0].Id;
            var ready=new ServiceHeartbeat(ReleaseVersion.Current,FixesReady:true,ApexNetworkReady:true,
                WarpFallbackReady:true,CombinedNetworkReady:true,DesktopAppsReady:true);
            var now=DateTimeOffset.UtcNow;
            const string address="203.0.113.1",other="203.0.113.2";
            var report=new Entry(now,"192.168.1.1",new([],1,2,[],"estimated",address));
            Location Geo(string? code="RU",string ip=address,bool error=false)=>ParseLocation(address,
                JsonSerializer.SerializeToElement(new{ip,country_code=code,country_name="Russia",region="RU",error}),now);
            Job? Poll()=>store.Poll(id,null,true,ready);
            string? Status(string kind,string origin="admin-api")=>JsonSerializer.SerializeToElement(
                store.Batch(new BatchJob([id],kind,ConfirmNetwork:true),origin).Single()).GetProperty("status").GetString();
            Poll();
            if(store.Views().Single().ZapretAllowed||store.ZapretAllowed("missing"))throw new Exception("Missing network report allowed");
            traffic.latest[id]=report;
            if(store.ZapretAllowed(id))throw new Exception("Missing location allowed");
            foreach(var bad in new[]{Geo(null),Geo("DE"),Geo("ru"),Geo("RU "),Geo(ip:other),Geo(error:true),
                Geo() with{At=now.AddHours(-13)},Geo() with{At=now.AddMinutes(2)}}){
                traffic.geo[address]=bad;
                if(store.ZapretAllowed(id))throw new Exception("Unconfirmed RU location allowed");
            }
            traffic.geo[address]=Geo();
            foreach(var bad in new[]{report with{At=now.AddSeconds(-46)},report with{At=now.AddMinutes(2)},
                report with{Sample=report.Sample with{PublicIp=null}},report with{Sample=report.Sample with{PublicIp=other}}}){
                traffic.latest[id]=bad;
                if(store.ZapretAllowed(id))throw new Exception("Stale or changed address allowed");
            }
            string[] starts=["fix-apex-network","fix-apex-network-restart","fix-apex-warp",DesktopApps.Discord,DesktopApps.Youtube];
            foreach(var kind in starts){
                if(Status(kind)!="region-blocked"||store.Queue(id,kind,origin:"admin-api")?.State!="region-blocked")
                    throw new Exception("Region gate missing for "+kind);
            }
            foreach(var origin in new[]{"telegram","local-service"})
                if(Status("fix-apex-network",origin)!="region-blocked")throw new Exception("Origin bypass");
            if(store.Views().Single().Jobs.Length!=0)throw new Exception("Blocked commands entered queue");
            if(Status(DesktopApps.Stop)!="queued"||Poll() is not {Kind:DesktopApps.Stop} stop||
                !store.Complete(id,stop.Id,new("completed","Fixture"),true))throw new Exception("Media stop denied");
            foreach(var kind in starts){
                traffic.latest[id]=report;
                if(!store.Views().Single().ZapretAllowed||Status(kind)!="queued")throw new Exception("Confirmed RU queue: "+kind);
                traffic.geo[address]=Geo("DE");
                if(Poll()!=null||store.Views().Single().Jobs.Last().State!="declined")throw new Exception("Region changed before dispatch");
                traffic.geo[address]=Geo();
                if(Status(kind)!="queued"||store.Poll(id,null,false)!=null)throw new Exception("Service role isolation");
                if(!DesktopApps.Media(kind)&&store.Poll(id,null,true,new(ReleaseVersion.Current,FixesReady:true))!=null)
                    throw new Exception("Stale service readiness");
                if(Poll() is not {} job||job.Kind!=kind)throw new Exception("Confirmed RU delivery: "+kind);
                if(store.ActiveNetworkJob(id,job.Id,"zapret")!=MaintenanceJobs.NetworkFix(kind))
                    throw new Exception("Invalid network installer scope");
                traffic.latest[id]=report with{At=now.AddMinutes(-2)};
                if(Poll()!=null||store.ActiveNetworkJob(id,job.Id,"zapret")||!store.Complete(id,job.Id,new("completed","Fixture"),true))
                    throw new Exception("Blocked redelivery or missing prior result");
            }
            Console.WriteLine("PASS: Zapret RU code, fresh IP, missing lookup, role isolation, pre-dispatch recheck and independent stop");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();root.Delete(true);}
    }
}
