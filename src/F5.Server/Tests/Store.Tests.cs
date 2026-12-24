using System.Security.Cryptography;
using F5.Shared;

sealed partial class Store {

    /// <summary>Проверяет контроль согласия оператора с условиями NVIDIA App.</summary>
    internal static void NvidiaAppTermsSelfTest(){
        var root=Directory.CreateTempSubdirectory("f5-nv-app-");
        try{
            var store=new Store(new Database(root.FullName));store.ConfigureClub("TEST");
            var id=store.CreateBatch([new("PC-01","PC-01","TEST")])[0].Id;
            var ready=new ServiceHeartbeat(ReleaseVersion.Current,AutomationReady:true);
            var old=ready with{Version="1.1.0"};
            var pc=new Snapshot("PC-01","Windows",[],null,ReleaseVersion.Current);
            var req=new BatchJob([id],"update-nvidia-app",ConfirmInstallation:true,ConfirmNvidiaAppTerms:true);
            var manual=req with{ConfirmNvidiaAppTerms=false};
            var json=System.Text.Json.JsonSerializerOptions.Web;
            string Wire(object payload)=>System.Text.Json.JsonSerializer.Serialize(payload,json);
            if(!MaintenanceJobs.ConfirmedNvidiaAppTerms(req)||Wire(manual).Contains("confirmNvidiaAppTerms")||
                !Wire(req).Contains("\"confirmNvidiaAppTerms\":true"))throw new Exception("App terms wire format");
            void Send(BatchJob input,string origin=F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin)=>store.Batch(input,origin,"fixture");
            store.Poll(id,null,true,ready);
            Send(req);
            store.Poll(id,pc with{AgentVersion="1.1.0"},false);
            Send(req);
            store.Poll(id,pc,false);
            store.Poll(id,null,true,old);
            Send(req);
            store.Poll(id,null,true,ready);
            Send(req,"local-service");Send(req,"telegram");
            foreach(var bad in new[]{req with{AgentIds=[id,id]},req with{Kind="update-nvidia-driver"},
                req with{ConfirmInstallation=false},req with{ConfirmNvidiaBundle=true},req with{ConfirmGHubBeforeMouse=true},
                req with{ConfirmRestart=true},req with{ConfirmNetwork=true},req with{ConfirmServicing=true},
                req with{UrgentRestart=true},req with{SilentRestart=true},req with{RestartReason="x"},req with{BrowserChanges=[]},
                req with{Color="#123456"},req with{Extra=new(){{"unrecognized",default}}}}){
                if(MaintenanceJobs.ConfirmedNvidiaAppTerms(bad))throw new Exception("App terms invalid combination");
                Send(bad);
            }
            if(store.Views().Single().Jobs.Length!=0)throw new Exception("App terms accepted without current endpoints or confirmation");
            Send(req);
            store.Poll(id,pc with{AgentVersion="1.1.0"},false);
            if(store.Poll(id,null,true,ready)!=null||store.Views().Single().Jobs.Single().State!="declined")
                throw new Exception("App terms survived Agent downgrade");
            store.Poll(id,pc,false);
            Send(req);
            if(store.Poll(id,null,true,old)!=null||store.Views().Single().Jobs.Any(j=>j.State!="declined"))
                throw new Exception("App terms survived Service downgrade");
            store.Poll(id,null,true,ready);
            Send(req);
            var job=store.Poll(id,null,true,ready);
            if(job is not {State:"delivered",Actor:"fixture",ConfirmNvidiaAppTerms:true,ConfirmNvidiaBundle:false}||
               !MaintenanceJobs.AuthorizedNvidiaAppTerms(job)||System.Text.Json.JsonSerializer.Deserialize<Job>(Wire(job),json)!=job||
               MaintenanceJobs.AuthorizedNvidiaAppTerms(job with{Origin=null})||
               MaintenanceJobs.AuthorizedNvidiaAppTerms(job with{ConfirmNvidiaBundle=true})||
               MaintenanceJobs.AuthorizedNvidiaAppTerms(job with{Kind="update-nvidia-driver"})||
               !store.Complete(id,job.Id,new("completed","Fixture"),true))throw new Exception("App terms delivery");
            Send(manual);
            if(store.Poll(id,null,true,ready) is not {ConfirmNvidiaAppTerms:false,ConfirmNvidiaBundle:false} ordinary||
               Wire(ordinary).Contains("confirmNvidiaAppTerms"))throw new Exception("App manual installation changed");
            Console.WriteLine("PASS: NVIDIA App terms, single admin request, current Agent and Service, manual default");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();root.Delete(true);}
    }

    /// <summary>Проверяет условия выдачи команд обслуживания лаунчера.</summary>
    internal static void LauncherWorkflowSelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-launcher-workflow-"+Guid.NewGuid().ToString("N"));
        try{
            var store=new Store(new Database(root));store.ConfigureClub("TEST");
            var station=store.CreateBatch([new("PC-01","PC-01","TEST")])[0];
            bool allow=true;
            store.LauncherClientPilotReady=(id,kind)=>allow&&id==station.Id&&kind=="update-launcher-epic";
            var old=new ServiceHeartbeat("1.1.0",AutomationReady:true);
            var ready=old with{LauncherWorkflowReady=true};
            store.Poll(station.Id,null,true,old);
            if(store.Queue(station.Id,"update-launcher-epic",origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin)?.State!="not-ready")throw new Exception("Legacy service accepted launcher job");
            store.Poll(station.Id,null,true,ready);
            if(store.Queue(station.Id,"update-launcher-epic",origin:"local-service")?.State!="not-ready"||
                store.Queue(station.Id,"update-launcher-steam",origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin)?.State!="not-ready")throw new Exception("Launcher pilot scope");
            var job=store.Queue(station.Id,"update-launcher-epic",origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,actor:"fixture");
            if(job?.State!="queued"||job.Origin!=F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin||job.Actor!="fixture")throw new Exception("Launcher queue/actor");
            allow=false;
            if(store.Poll(station.Id,null,true,ready)!=null||store.Views().Single().Jobs.Single().State!="declined")throw new Exception("Revoked launcher job dispatched");
            allow=true;
            var next=store.Queue(station.Id,"update-launcher-epic",origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,actor:"fixture");
            if(next?.State!="queued"||store.Poll(station.Id,null,true,ready)?.Id!=next.Id||
                !store.Complete(station.Id,next.Id,new("completed","Fixture only"),true))throw new Exception("Launcher job dispatch/result");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    /// <summary>Проверяет одноразовый допуск к обновлению выбранной игры.</summary>
    internal static void TargetGameUpdateSelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-target-update-"+Guid.NewGuid().ToString("N"));
        try{
            var store=new Store(new Database(root));store.ConfigureClub("TEST");
            var station=store.CreateBatch([new("PC-01","PC-01","TEST")])[0];
            var other=store.CreateBatch([new("PC-02","PC-02","TEST")])[0];
            store.SetClubPin("222222");
            var session=(store.VerifyPin(station.Id,"222222") as IValueHttpResult)?.Value is AdminPinGrant grant?grant.Session:throw new Exception("Missing fixture PIN grant");
            var snapshot=new Snapshot("PC-01","Windows",[],null,"1.1.0",GameRecoveryReady:true);
            bool allow=true;store.GameMaintenanceWindow=_=>"fixture-window";
            store.TargetGameUpdateAllowed=(id,kind)=>allow&&id==station.Id&&GameRecovery.UpdateAppId(kind)=="578080";
            store.Poll(station.Id,snapshot,false,adminSession:session,pinProtection:true);
            if(store.Queue(station.Id,"game-update-pubg",origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin)?.State!="not-ready")throw new Exception("Legacy agent accepted update");
            snapshot=snapshot with{TargetGameUpdateReady=true};
            store.Poll(station.Id,snapshot,false,adminSession:session,pinProtection:true);
            if(store.Queue(station.Id,"game-update-pubg")?.State!="not-ready"||
                store.Queue(station.Id,"game-update-phasmophobia",origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin)?.State!="not-ready")throw new Exception("Wrong update scope");
            var job=store.Queue(station.Id,"game-update-pubg",origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,actor:"fixture");
            if(job?.State!="queued"||store.ConsumeGameUpdatePermit(station.Id,job.Id,session))throw new Exception("Permit before delivery");
            if(store.Poll(station.Id,snapshot,false,adminSession:session,pinProtection:true)?.Id!=job.Id)throw new Exception("Update delivery");
            allow=false;
            if(store.ConsumeGameUpdatePermit(station.Id,job.Id,session))throw new Exception("Revoked permit accepted");
            allow=true;
            if(store.ConsumeGameUpdatePermit(other.Id,job.Id,session)||store.ConsumeGameUpdatePermit(station.Id,job.Id,"wrong")||
                !store.ConsumeGameUpdatePermit(station.Id,job.Id,session)||store.ConsumeGameUpdatePermit(station.Id,job.Id,session))throw new Exception("Permit identity or replay");
            var reopened=new Store(new Database(root));reopened.GameMaintenanceWindow=_=>"fixture-window";reopened.TargetGameUpdateAllowed=(_,_)=>true;
            var newSession=(reopened.VerifyPin(station.Id,"222222") as IValueHttpResult)?.Value is AdminPinGrant g?g.Session:throw new Exception("Missing PIN grant");
            if(reopened.ConsumeGameUpdatePermit(station.Id,job.Id,newSession)||reopened.GameRecoveryJobs(station.Id)?.Single().GameUpdatePermitAt==null||
                !reopened.Complete(station.Id,job.Id,new("completed","Fixture invocation only"),false)||!reopened.GameReviewPending(station.Id))
                throw new Exception("Permit persistence or review required");
            reopened.Poll(other.Id,snapshot,false,remoteCommands:true);
            var remoteJob=reopened.Queue(other.Id,"game-update-pubg",origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,actor:"fixture");
            if(remoteJob?.State!="queued"||reopened.ConsumeGameUpdatePermit(other.Id,remoteJob.Id,null,true)||
                reopened.Poll(other.Id,null,false,remoteCommands:true)?.Id!=remoteJob.Id||
                reopened.ConsumeGameUpdatePermit(station.Id,remoteJob.Id,null,true)||
                !reopened.ConsumeGameUpdatePermit(other.Id,remoteJob.Id,null,true)||
                reopened.ConsumeGameUpdatePermit(other.Id,remoteJob.Id,null,true))throw new Exception("Remote update permit scope");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    /// <summary>Проверяет запись результата восстановления и защиту от повторного подтверждения.</summary>
    internal static void GameRecoveryReviewSelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-game-review-"+Guid.NewGuid().ToString("N"));
        try{
            var store=new Store(new Database(root));store.ConfigureClub("TEST");
            var station=store.CreateBatch([new("PC-01","PC-01","TEST")])[0];
            var other=store.CreateBatch([new("PC-02","PC-02","TEST")])[0];
            store.SetClubPin("222222");
            var session=(store.VerifyPin(station.Id,"222222") as IValueHttpResult)?.Value is AdminPinGrant grant?grant.Session:throw new Exception("Missing fixture PIN grant");
            var snapshot=new Snapshot("PC-01","Windows",[],null,"1.1.0",GameRecoveryReady:true);
            store.GameMaintenanceWindow=_=>"fixture-window";
            store.Poll(station.Id,snapshot,false,adminSession:session,pinProtection:true);
            var job=store.Queue(station.Id,"game-recovery-pubg")??throw new Exception("Missing fixture job");
            var delivered=store.Poll(station.Id,snapshot,false,adminSession:session,pinProtection:true);
            var review=new GameRecoveryReviewRequest("verified-working","Checked launcher and game start",true);
            if(job.State!="queued"||delivered?.Id!=job.Id||delivered.GameDeliveredAt==null||!store.GameReviewPending(station.Id)||store.ReviewGameRecovery(station.Id,job.Id,review,"fixture")!=null)
                throw new Exception("Recovery dispatch evidence");
            if(store.Poll(station.Id,snapshot,false,adminSession:session,pinProtection:true)!=null)throw new Exception("Recovery dispatched twice");
            var duringDelivery=new Store(new Database(root));duringDelivery.GameMaintenanceWindow=_=>"fixture-window";
            var restartedSession=(duringDelivery.VerifyPin(station.Id,"222222") as IValueHttpResult)?.Value is AdminPinGrant restartedGrant?restartedGrant.Session:throw new Exception("Missing restart PIN grant");
            if(duringDelivery.Poll(station.Id,snapshot,false,adminSession:restartedSession,pinProtection:true)!=null)throw new Exception("Recovery redispatched after restart");
            if(!duringDelivery.Complete(station.Id,job.Id,new("completed","Command invoked; game not verified"),false))throw new Exception("Fixture command completion");
            var reopened=new Store(new Database(root));
            if(!reopened.GameReviewPending(station.Id)||reopened.Queue(station.Id,"game-recovery-phasmophobia")?.State!="review-required"||reopened.ReviewGameRecovery(other.Id,job.Id,review,"fixture")!=null)
                throw new Exception("Pending review not persisted or cross-station review");
            var pending=reopened.GameRecoveryJobs(station.Id)!.Single();
            var history=Enumerable.Range(0,100).Select(i=>new Job(i.ToString(),"inventory",DateTimeOffset.UtcNow,"completed")).ToList();
            history.Insert(0,pending);TrimJobs(history);
            if(history.Count!=100||!history.Contains(pending))throw new Exception("Unreviewed operation lost during history pruning");
            var result=reopened.ReviewGameRecovery(station.Id,job.Id,review,"fixture");
            if(result?.GameReview?.Outcome!="verified-working"||result.State!="completed"||reopened.GameReviewPending(station.Id)||reopened.ReviewGameRecovery(station.Id,job.Id,review,"fixture")!=null)
                throw new Exception("Recovery review terminal state or duplicate");
            if(new Store(new Database(root)).GameRecoveryJobs(station.Id)!.Single().GameReview?.Actor!="fixture")
                throw new Exception("Review not persisted");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    /// <summary>Проверяет переход на общий PIN и отзыв сессий после смены кода.</summary>
    internal static void ClubPinSelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-club-pin-"+Guid.NewGuid().ToString("N"));
        string? ledgerValue=null;var ledger=new StationRecoveryLedger(()=>ledgerValue,s=>ledgerValue=s);
        try{
            var store=new Store(new Database(root),ledger);store.ConfigureClub("TEST");
            var first=store.CreateBatch([new("PC-01","PC-01","TEST")])[0];
            if(!store.SetPins([first.Id],"111111"))throw new Exception("Legacy fixture PIN failed");
            store.SetClubPin("222222");
            var second=store.CreateBatch([new("PC-02","PC-02","TEST")])[0];
            static int Status(IResult r)=>(r as IStatusCodeHttpResult)?.StatusCode??0;
            static string Session(IResult r)=>(r as IValueHttpResult)?.Value is AdminPinGrant g?g.Session:throw new Exception("Missing PIN grant");
            if(!store.PinStatus(first.Id,null).Configured||!store.PinStatus(second.Id,null).Configured||
                store.SetPins([first.Id],"111111")||Status(store.VerifyPin(first.Id,"111111"))!=403)
                throw new Exception("Shared PIN migration or new-station policy failed");
            var s1=Session(store.VerifyPin(first.Id,"222222"));var s2=Session(store.VerifyPin(second.Id,"222222"));
            if(!store.PinStatus(first.Id,s1).SessionValid||!store.PinStatus(second.Id,s2).SessionValid||store.PinStatus(second.Id,s1).SessionValid)
                throw new Exception("PIN grant station binding failed");
            store.RevokePin(second.Id,s1);
            if(!store.PinStatus(second.Id,s2).SessionValid)throw new Exception("Cross-station PIN logout");
            store.RevokePin(first.Id,s1);
            if(store.PinStatus(first.Id,s1).SessionValid)throw new Exception("PIN logout did not revoke session");
            var replacement=Session(store.VerifyPin(first.Id,"222222"));
            store.RevokePin(first.Id,s1);
            if(!store.PinStatus(first.Id,replacement).SessionValid)throw new Exception("Late PIN logout revoked replacement");
            store.SetClubPin("333333");
            if(store.PinStatus(first.Id,replacement).SessionValid||store.PinStatus(second.Id,s2).SessionValid||Status(store.VerifyPin(first.Id,"222222"))!=403)
                throw new Exception("PIN rotation did not revoke grants");
            var reopened=new Store(new Database(root),ledger);
            if(!reopened.ClubPinConfigured||!reopened.PinStatus(second.Id,null).Configured||reopened.PinStatus(second.Id,s2).SessionValid)
                throw new Exception("Shared PIN persistence failed");
            for(int i=0;i<7;i++)if(Status(reopened.VerifyPin(first.Id,"999999"))!=403)throw new Exception("PIN station budget");
            _=Session(reopened.VerifyPin(first.Id,"333333"));
            _=Session(reopened.VerifyPin(second.Id,"333333"));
            if(ledger.Read()!.Stations.Any(a=>a.AdminPin!=null))throw new Exception("Legacy PIN leaked into recovery ledger");
            var recovered=new Store(new Database(Path.Combine(root,"recovered")),ledger);
            if(recovered.PinStatus(first.Id,null).Configured||Status(recovered.VerifyPin(first.Id,"111111"))!=403)
                throw new Exception("Lost database resurrected obsolete PIN");
            Console.WriteLine("PASS: shared club PIN migration, future stations, rotation, persistence, immediate retry and recovery");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
    }
}
