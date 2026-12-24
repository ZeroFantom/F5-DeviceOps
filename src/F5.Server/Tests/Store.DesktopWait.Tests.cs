using System.Text.Json;
using F5.Shared;

sealed partial class Store {
    internal static void DesktopWaitSelfTest(){
        var root=Directory.CreateTempSubdirectory("f5-after-game-");
        try{
            var db=new Database(root.FullName);
            var store=new Store(db);
            store.ConfigureClub("TEST");
            var id=store.CreateBatch([new("PC-01","PC-01","TEST")])[0].Id;
            var agent=new Snapshot("PC-01","Windows",[],null,ReleaseVersion.Current);
            var gaming=new ServiceHeartbeat(ReleaseVersion.Current,AutomationStatus:"occupied",AppsStatus:"shell");
            var ready=gaming with{AutomationStatus="on-demand",DesktopAppsReady=true,AppsStatus="ready"};
            var driver=new BatchJob([id],"update-nvidia-driver",ConfirmInstallation:true,ConfirmNvidiaBundle:true,WaitForDesktop:true);
            var hub=driver with{Kind="update-ghub",ConfirmNvidiaBundle=false};
            var app=hub with{Kind="update-nvidia-app",ConfirmNvidiaAppTerms=true};
            string Send(BatchJob request,string origin=F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin)=>JsonSerializer.SerializeToElement(
                store.Batch(request,origin,"fixture")[0]).GetProperty("status").GetString()!;
            void Agent(Snapshot? snapshot=null)=>store.Poll(id,snapshot??agent,false,remoteCommands:true);
            Job? Service(ServiceHeartbeat? status=null)=>store.Poll(id,null,true,status??ready);
            Job Queued()=>store.Views().Single().Jobs.Single(j=>j.State=="queued");
            string Wire(object payload)=>JsonSerializer.Serialize(payload,JsonSerializerOptions.Web);
            Agent();Service(gaming);
            if(Wire(hub with{WaitForDesktop=false}).Contains("waitForDesktop")||
                !Wire(driver).Contains("\"waitForDesktop\":true")||Send(hub with{WaitForDesktop=false})!="automation-not-ready"||
                Send(hub,"local-service")!="not-ready"||Send(hub,"telegram")!="not-ready")
                throw new Exception("Deferred update must be explicit and admin-only");
            foreach(var bad in new[]{hub with{AgentIds=[id,id]},hub with{Kind="update-nvidia-check"},
                hub with{Kind="restart-pc"},hub with{Kind="rgb-mouse",Color="#010203"},hub with{ConfirmGHubBeforeMouse=true},
                hub with{ConfirmNvidiaBundle=true},hub with{ConfirmNvidiaAppTerms=true},app with{ConfirmNvidiaBundle=true},
                driver with{ConfirmNvidiaAppTerms=true},hub with{ConfirmInstallation=false},hub with{BrowserChanges=[]},
                hub with{ConfirmNetwork=true},hub with{ConfirmServicing=true},hub with{UrgentRestart=true},
                hub with{SilentRestart=true},hub with{ConfirmRestart=true},hub with{RestartReason="why"},
                hub with{Extra=new(){{"unknown",default}}}})
                if(MaintenanceJobs.ConfirmedDesktopWait(bad)||Send(bad)=="queued")throw new Exception("Unexpected desktop wait request");
            Agent(agent with{AgentVersion="1.1.0"});
            if(Send(hub)!="old-agent")throw new Exception("Old Agent accepted desktop wait");
            Agent(agent with{Os="Linux"});
            if(Send(hub)!="not-ready")throw new Exception("Non-Windows desktop wait");
            Agent();Service(gaming with{Version="1.1.0"});
            if(Send(hub)!="old-service")throw new Exception("Old Service accepted desktop wait");
            Service(gaming with{AutomationStatus="claimed"});
            if(Send(hub)!="automation-not-ready")throw new Exception("Unfinished installer ignored");
            Service(gaming);
            if(Send(driver)!="queued"||Send(hub)!="busy"||Service(gaming)!=null||Service()!=null||
               store.ActiveServiceJob(id)!=null||Queued() is not {Progress:DesktopWaitProgress,WaitForDesktop:true} queued||
               !Wire(queued).Contains("\"waitForDesktop\":true")||!MaintenanceJobs.AuthorizedDesktopWait(queued)||
               MaintenanceJobs.AuthorizedDesktopWait(queued with{Origin=null})||
               MaintenanceJobs.AuthorizedDesktopWait(queued with{MouseAfterGHub=new(Guid.NewGuid().ToString("N"),"#123456")}))
                throw new Exception("Exposed a deferred request before fresh desktop evidence");
            var analytics=new ClubAnalytics(db);
            var run=Guid.NewGuid().ToString("N");
            var now=queued.Created;
            void Observe(long seq,bool free,params string[] running){
                now=queued.Created.AddSeconds((seq-1)*10);
                analytics.Observe(id,new(run,seq,running,null,false,GameRecoveryAvailable:free),now);
            }
            store.DesktopReadyAfter=(pc,created,_)=>analytics.DesktopReadyAfter(pc,created,now);
            Observe(1,true);
            if(Service()!=null)throw new Exception("Pre-queue desktop evidence accepted");
            Observe(2,true,"cs2");
            if(Service()!=null)throw new Exception("Game running");
            Observe(3,false);
            if(Service()!=null)throw new Exception("Locked desktop");
            now=queued.Created.AddSeconds(30);
            analytics.Observe(id,new(run,4,[],null,true,MaintenanceIdle:true),now);
            if(Service()!=null)throw new Exception("Idle keyboard without explicit desktop evidence");
            Observe(5,true);
            if(analytics.DesktopReadyAfter(id,queued.Created,now.AddSeconds(26))||Service(gaming)!=null||
               Service(ready with{AppsStatus="busy"})!=null||store.ActiveServiceJob(id)!=null)
                throw new Exception("Stale or busy desktop accepted");
            if(Service() is not {State:"delivered",Progress:null,ConfirmNvidiaBundle:true,WaitForDesktop:true} live||
               live.Id!=queued.Id||store.ActiveServiceJob(id)?.Id!=live.Id||Service(gaming)?.Id!=live.Id||
               !store.Complete(id,live.Id,new("completed","fixture"),true))
                throw new Exception("Delivered job identity or acknowledgement");
            if(Send(hub)!="queued"||store.CancelJob(id,Queued().Id,"fixture",false)?.State!="cancelled"||Service()!=null)
                throw new Exception("Deferred job cancellation");
            store.DesktopReadyAfter=(_,_,_)=>false;
            if(Send(app)!="queued"||Service()!=null)throw new Exception("Deferred NVIDIA App terms");
            Agent(agent with{AgentVersion="1.1.0"});
            if(Service()!=null||store.Views().Single().Jobs.Single(j=>j.Kind==app.Kind).State!="declined")
                throw new Exception("Deferred NVIDIA App survived Agent downgrade");
            Agent();Service();
            if(Send(app)!="queued")throw new Exception("Deferred App retry not queued");
            store.DesktopReadyAfter=(_,_,_)=>true;
            if(Service() is not {ConfirmNvidiaAppTerms:true,WaitForDesktop:true} installed||
               !MaintenanceJobs.AuthorizedNvidiaAppTerms(installed)||!store.Complete(id,installed.Id,new("completed","fixture"),true))
                throw new Exception("Lost deferred terms authorization");
            if(Send(hub)!="queued")throw new Exception("Deferred G HUB not queued");
            var pending=Queued();
            var expired=Copy(store.records.Single());
            var n=expired.Jobs.FindIndex(j=>j.Id==pending.Id);
            expired.Jobs[n]=pending with{Created=DateTimeOffset.UtcNow.AddMinutes(-31)};
            if(!Expire(expired)||expired.Jobs[n].State!="expired"||expired.Jobs[n].Progress!=null)
                throw new Exception("Desktop wait expiry");
            if(Service() is not {Kind:"update-ghub",Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,WaitForDesktop:true,State:"delivered"})
                throw new Exception("G HUB deferred delivery");
            Console.WriteLine("PASS: delayed desktop vendor updates, fresh game-free sample, cancellation, expiry, versions and approvals");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();root.Delete(true);}
    }
}
