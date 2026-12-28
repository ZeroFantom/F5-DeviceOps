using System.Text.Json;
using F5.Shared;

sealed partial class NetworkTrafficStore {
    static void NetworkOutcomeSelfTest(){
        var root=Directory.CreateTempSubdirectory("f5-network-outcome-");
        try{
            var traffic=new NetworkTrafficStore(new ClubAnalytics(new Database(root.FullName)));
            var adapter=new StationAdapter(Guid.NewGuid(),"Ethernet","Test",true,true,0,[0,100]);
            var state=new StationNetwork([adapter],0,null);
            var sample=new NetworkSample([],null,null,[],"unavailable",StationNetwork:state);
            var source=System.Net.IPAddress.Loopback;
            const string id="test";
            void Age(){traffic.latest[id]=traffic.latest[id] with{At=DateTimeOffset.UtcNow.AddSeconds(-6)};}
            if(!traffic.Append(id,source,sample))throw new Exception("Initial network sample");
            foreach(var request in new NetworkAction[]{new("limit",null,100,true),new("link",adapter.Id,100,true)}){
                if(traffic.Schedule(id,request) is not IValueHttpResult {Value:NetworkCommand cmd})throw new Exception("Queue network action");
                var claimed=sample with{StationNetwork=state with{Result=new(cmd.Id,true,"Applied")}};
                Age();traffic.Receive(id,source,claimed);
                if(traffic.latest[id].Sample.StationNetwork?.Result?.Success!=false)throw new Exception("Contradictory network acknowledgement accepted");
                Age();traffic.Receive(id,source,claimed);
                if(traffic.latest[id].Sample.StationNetwork?.Result?.Success!=false)throw new Exception("Repeated false success accepted");
                Age();traffic.Receive(id,source,sample);
            }
            if(traffic.Schedule(id,new("limit",null,100,true)) is not IValueHttpResult {Value:NetworkCommand valid})throw new Exception("Queue verified network action");
            Age();traffic.Receive(id,source,sample with{StationNetwork=state with{UploadLimitMbps=100,Result=new(valid.Id,true,"Applied")}});
            if(traffic.latest[id].Sample.StationNetwork?.Result?.Success!=true)throw new Exception("Verified network acknowledgement rejected");
            Console.WriteLine("PASS: network command acknowledgement requires matching observed state");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();root.Delete(true);}
    }
    // All public IPs and lookup responses in this test are synthetic. No network request.
    static void ZapretRegionSelfTest(){
        var root=Directory.CreateTempSubdirectory("f5-zapret-region-");
        try{
            var db=new Database(root.FullName);
            int refreshes=0;
            var traffic=new NetworkTrafficStore(new ClubAnalytics(db)){AddressesChanged=()=>refreshes++};
            var store=new Store(db){NetworkTraffic=traffic};
            store.ConfigureClub("LAB");
            var pc=store.CreateBatch([new("PC-01","PC-01","LAB")])[0];
            var id=pc.Id;
            var ready=new ServiceHeartbeat(ReleaseVersion.Current,FixesReady:true,ApexNetworkReady:true,
                WarpFallbackReady:true,CombinedNetworkReady:true,DesktopAppsReady:false,LauncherOpenReady:true,AppsStatus:"shell");
            var now=DateTimeOffset.UtcNow;
            const string address="203.0.113.1",other="203.0.113.2";
            var report=new Entry(now,"192.168.1.1",new([],1,2,[],"estimated",address));
            Location Geo(string? code="RU",string ip=address,bool error=false)=>ParseLocation(address,
                JsonSerializer.SerializeToElement(new{ip,country_code=code,country_name="Russia",region="RU",error}),now);
            Job? Poll()=>store.Poll(id,null,true,ready);
            string? Status(string kind,string origin=F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin)=>JsonSerializer.SerializeToElement(
                store.Batch(new BatchJob([id],kind,ConfirmNetwork:true),origin).Single()).GetProperty("status").GetString();
            Poll();
            if(store.Views().Single().ZapretAllowed||store.ZapretAllowed("missing"))throw new Exception("Missing network report allowed");
            if(store.Views().Single().NetworkBadges!=null)throw new Exception("Network badges without a report");
            traffic.latest[id]=report;
            if(store.ZapretAllowed(id))throw new Exception("Missing location allowed");
            if(traffic.Badges(id) is not {PublicIp:address,CountryCode:null,Warp:null,Vpn:null})throw new Exception("Missing evidence reported as known");
            var otherCountry=Geo("DE") with{Country="Germany",Region="Berlin"};
            traffic.geo[address]=otherCountry;
            var original=System.Net.IPAddress.Parse(report.ObservedIp!);
            traffic.latest[id]=report with{At=now.AddSeconds(-10)};
            if(!traffic.Append(id,original,report.Sample)||refreshes!=0)throw new Exception("Redundant network update");
            traffic.latest[id]=report with{At=now.AddSeconds(-10)};
            if(!traffic.Append(id,original,report.Sample with{LocalIps=["192.168.1.9"]})||refreshes!=1)
                throw new Exception("Local address change did not refresh the fleet");
            traffic.latest[id]=report;
            Console.WriteLine("PASS: live address refresh and unchanged network sample suppression");
            if(store.ZapretAllowed(id)||store.Views().Single() is not {ZapretAllowed:false,NetworkBadges:{PublicIp:address,CountryCode:"DE",Country:"Germany",Region:"Berlin",Vpn:null}})
                throw new Exception("Foreign country is not VPN evidence");
            StationAdapter Adapter(string name,string driver,bool connected=true)=>new(Guid.NewGuid(),name,driver,true,connected);
            var local=Adapter("Ethernet","Intel Ethernet Controller");
            var vpn=Adapter("Club","WireGuard Tunnel");
            StationNetwork Inventory(params StationAdapter[] adapters)=>new(adapters,null,null);
            var warp=Adapter("CloudflareWARP","WireGuard Tunnel");
            bool Marked(StationNetwork? network,bool process=true)=>
                ConfirmWarp(report.Sample with{StationNetwork=network,Tools=new(true,process,true)}).Tools?.Warp==true;
            if(Marked(null)||Marked(Inventory(local,vpn))||Marked(Inventory(warp with{Connected=false}))||
                Marked(Inventory(warp with{Enabled=false}))||Marked(Inventory(warp),false)||
                !Marked(Inventory(warp))||!Marked(Inventory(Adapter("Club","Cloudflare WARP Tunnel"))))
                throw new Exception("WARP requires an active Cloudflare tunnel");
            if(VpnStatus(Inventory(local,Adapter("VPN","Hyper-V Virtual Ethernet Adapter"),Adapter("CloudflareWARP","WireGuard Tunnel"),
                Adapter("fixnet-tun","WireGuard Tunnel"),Adapter("VPN","Wintun Userspace Tunnel"),Adapter("Ethernet","TAP-Windows Adapter V9")))!=null||
                VpnStatus(Inventory(vpn with{Connected=false}))!=false||
                VpnStatus(Inventory(vpn with{Enabled=false}))==true||
                VpnStatus(Inventory(local,vpn with{Connected=false},Adapter("OpenVPN","TAP-Windows Adapter V9")))!=true)
                throw new Exception("VPN adapter identification");
            traffic.latest[id]=new(now,report.ObservedIp,report.Sample with{StationNetwork=Inventory(local,vpn),Tools=new(true,false,true)});
            var station=store.Views().Single();
            if(station.NetworkBadges is not {Zapret:true,Warp:false,Fixnet:true,Vpn:true}||
                traffic.Read(station,false) is not {CountryCode:"DE",Region:"Berlin",Vpn:true}||
                traffic.Read(station,true) is not {CountryCode:"DE",Region:"Berlin",Vpn:true})
                throw new Exception("Inconsistent network badges");
            // The club uses the country of the exit IP as a heuristic, distinct from adapter evidence.
            bool? Estimate(NetworkBadges? badges){
                if(badges==null)return null;
                var json=JsonSerializer.SerializeToElement(badges,new JsonSerializerOptions(JsonSerializerDefaults.Web));
                if(!json.TryGetProperty("langameVpnByIp",out var value))throw new Exception("Missing LANGame VPN by-IP estimate");
                return value.ValueKind==JsonValueKind.Null?null:value.GetBoolean();
            }
            traffic.latest[id]=report with{Sample=report.Sample with{Tools=new(true,false,false)}};
            if(Estimate(traffic.Badges(id))!=true)throw new Exception("Foreign IP estimate");
            traffic.geo[address]=Geo();
            if(Estimate(traffic.Badges(id))!=false)throw new Exception("Domestic IP estimate");
            traffic.geo[address]=Geo("DE");
            foreach(var tools in new NetworkTools?[]{new(true,true,false),new(true,false,true),null}){
                traffic.latest[id]=report with{Sample=report.Sample with{Tools=tools}};
                if(Estimate(traffic.Badges(id))!=null)throw new Exception("Competing or missing route evidence guessed LANGame");
            }
            traffic.latest[id]=report with{At=now.AddSeconds(-46)};
            if(Estimate(traffic.Badges(id))!=null)throw new Exception("Stale VPN estimate");
            traffic.latest[id]=report;
            foreach(var bad in new[]{Geo(null),Geo("ru"),Geo("RU "),Geo(ip:other),Geo(error:true),
                Geo() with{At=now.AddHours(-13)},Geo() with{At=now.AddMinutes(2)}}){
                traffic.geo[address]=bad;
                if(traffic.Badges(id) is not {PublicIp:address,CountryCode:null,Country:null,Region:null}||
                    traffic.Read(station,false) is not {CountryCode:null,Country:null,Region:null})
                    throw new Exception("Untrusted or stale location displayed");
                if(store.ZapretAllowed(id))throw new Exception("Unconfirmed RU location allowed");
            }
            traffic.geo[address]=Geo();
            if(traffic.Badges(id)?.CountryCode!="RU")throw new Exception("Confirmed RU badge missing");
            foreach(var bad in new[]{report with{At=now.AddSeconds(-46)},report with{At=now.AddMinutes(2)},
                report with{Sample=report.Sample with{PublicIp=null}},report with{Sample=report.Sample with{PublicIp=other}}}){
                traffic.latest[id]=bad;
                if(store.ZapretAllowed(id))throw new Exception("Stale or changed address allowed");
                if(traffic.Badges(id)?.CountryCode!=null)throw new Exception("Stale or changed location displayed");
                if(bad.At!=now&&(traffic.Badges(id)!=null||traffic.Read(station,true) is not {Fresh:false,Vpn:null,CountryCode:null}))
                    throw new Exception("Stale network badges");
            }
            string[] starts=["fix-apex-network","fix-apex-network-restart","fix-apex-warp",DesktopApps.Discord,DesktopApps.Youtube];
            foreach(var kind in starts){
                if(Status(kind)!="region-blocked"||store.Queue(id,kind,origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin)?.State!="region-blocked")
                    throw new Exception("Region gate missing for "+kind);
            }
            if(Status("fix-apex-network","telegram")!="not-ready"||Status("fix-apex-network","local-service")!="region-blocked")
                throw new Exception("Origin bypass");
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
            traffic.latest[id]=report;
            // The standalone network command has no interactive desktop dependency.
            var playing=ready with{AppsStatus="game",LauncherOpenReady=false,DesktopAppsReady=false};
            store.Poll(id,null,true,playing);
            if(Status("fix-apex-network")!="queued"||store.Poll(id,null,true,playing) is not {Kind:"fix-apex-network"} active||
                !store.Complete(id,active.Id,new("completed","Fixture"),true))throw new Exception("Game blocked standalone Zapret");
            Poll();
            foreach(string goal in new[]{"zapret","discord","youtube","warp","zapret-warp"}){
                var access=new GuestNetworkAccess();
                if((access.Request(store,id,"login",new(goal)) as IValueHttpResult)?.Value is not GuestConnectionStatus queued||
                    access.Permit(id,"login",true)!=queued.JobId)throw new Exception("Guest connection request");
                if(store.Poll(id,null,true,ready,guestPermit:queued.JobId) is not {} guest||!GuestConnection.Valid(guest)||
                    guest.Actor!=goal||store.ActiveNetworkJob(id,guest.Id,"zapret")||store.ActiveNetworkJob(id,guest.Id,"warp"))
                    throw new Exception("Guest network operation or installer access");
                if(!store.Complete(id,guest.Id,new("completed","fixture"),true)||
                   (access.Request(store,id,"login",new(JobId:guest.Id)) as IValueHttpResult)?.Value is not GuestConnectionStatus {State:"completed"})
                    throw new Exception("Guest network result");
            }
            var invalidated=new GuestNetworkAccess();
            invalidated.Request(store,id,"first",new("discord"));
            if(invalidated.Permit(id,"second",true)!=null||Poll()!=null||store.Views().Single().Jobs.Last().State!="declined")
                throw new Exception("Guest network request survived logout");
            GuestConsoleNetworkTest(root.FullName,db,store,pc,ready);
            Console.WriteLine("PASS: guest profile network goals, session revocation, progress and package denial");
            Console.WriteLine("PASS: Zapret RU code, fresh IP, missing lookup, role isolation, pre-dispatch recheck and independent stop");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();root.Delete(true);}
    }
}
