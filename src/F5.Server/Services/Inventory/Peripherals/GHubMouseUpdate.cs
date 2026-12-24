using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;

sealed partial class Store {
    internal Func<string,bool>? GHubUpdateAvailable {get;set;}

    // Ordinary colour jobs, background restores, policies, Telegram and guest actions never
    // grant installation rights. This path is entered only by a confirmed web batch.
    static bool MouseAgentReady(AgentRecord a)=>!LinuxStation(a)&&a.RemoteCommands&&PolicyRgbReady(a)&&
        a.Snapshot?.AgentVersion==ReleaseVersion.Current&&a.LastSeen is {} seen&&DateTimeOffset.UtcNow-seen<TimeSpan.FromSeconds(45);
    // This operation uses the authenticated desktop client, never an elevated installer.
    // Missing Worker support is fine, but pending claims and occupied desktops are not.
    static bool MouseUpdateReady(AgentRecord a)=>MouseAgentReady(a)&&ServiceOnline(a)&&
        a.ServiceVersion==ReleaseVersion.Current&&a.AppsStatus=="ready"&&
        (CanAutomate(a)||a.AutomationStatus is "missing" or "stale");
    Job PrepareMouse(AgentRecord a,Job mouse){
        if(mouse is not {Kind:CommandId.RgbMouse,Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,Color:{} color}||!MouseUpdateReady(a))return mouse;
        try{
            if(GHubUpdateAvailable?.Invoke(a.Id)!=true)return mouse;
        }catch(Exception e) when(e is IOException or InvalidDataException or System.Text.Json.JsonException or Microsoft.Data.Sqlite.SqliteException){
            return mouse;
        }
        return new(Guid.NewGuid().ToString("N"),CommandId.UpdateGhub,mouse.Created,Origin:mouse.Origin,Actor:mouse.Actor,
            MouseAfterGHub:new(mouse.Id,color));
    }

    // Complete holds the station lock. Commit the two results together, then notify the Agent.
    // A duplicate service result is acknowledged before reaching this code.
    bool ContinueMouse(AgentRecord a,Job before,Job done){
        if(done.State!="completed"||!MouseContinuation.Authorized(done))return false;
        var next=done.MouseAfterGHub!;
        var now=DateTimeOffset.UtcNow;
        var mouse=new Job(next.JobId,CommandId.RgbMouse,now,Color:next.Color,Origin:done.Origin,Actor:done.Actor);
        if(before.CancelRequested)
            mouse=mouse with{State="cancelled",Updated=now,CancelledBy=before.CancelledBy,Result="После запроса отмены цвет мыши не менялся."};
        else if(!MouseAgentReady(a)||PendingConflict(a,mouse.Kind)||RecordingActive?.Invoke(a.Id)==true||
                a.Jobs.Any(j=>j.State is "queued" or "delivered"))
            mouse=mouse with{State="declined",Updated=now,Result="Цвет мыши не применён. Проверьте связь с агентом, доступ и активные задания."};
        a.Jobs.Add(mouse);
        TrimJobs(a.Jobs);
        return mouse.State=="queued";
    }

    internal static void MouseUpdateSelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-mouse-update-"+Guid.NewGuid().ToString("N"));
        try{
            var db=new Database(root);
            var store=new Store(db);
            store.ConfigureClub("TEST");
            var pc=store.CreateBatch([new("PC-01","PC-01","TEST")])[0].Id;
            var service=new ServiceHeartbeat(ReleaseVersion.Current,AutomationStatus:"missing",AppsStatus:"ready");
            var agent=new Snapshot("PC-01","Windows",[],null,ReleaseVersion.Current);
            var request=new BatchJob([pc],CommandId.RgbMouse,"#22AA11",ConfirmInstallation:true,ConfirmGHubBeforeMouse:true);
            Job? Desktop()=>store.Poll(pc,agent,false,remoteCommands:true);
            Job? Service()=>store.Poll(pc,null,true,service);
            void Request()=>store.Batch(request,F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,"test-operator");
            Desktop();Service();
            store.GHubUpdateAvailable=_=>true;
            store.Batch(request,"telegram","test-operator");
            store.Batch(request with{ConfirmInstallation=false},F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,"test-operator");
            store.Batch(request with{Kind=CommandId.RgbPc},F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,"test-operator");
            if(store.Views().Single().Jobs.Length!=0)throw new Exception("Mouse update authority");
            void Direct(){
                if(Service()!=null||Desktop() is not {Kind:CommandId.RgbMouse,MouseAfterGHub:null} direct||
                   !store.Complete(pc,direct.Id,new("completed","fixture"),false))
                    throw new Exception("Mouse colour blocked without an update");
            }
            store.Batch(request with{ConfirmGHubBeforeMouse=false},F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin);
            Direct();
            store.GHubUpdateAvailable=_=>false;
            Request();Direct();
            store.GHubUpdateAvailable=_=>true;
            store.Poll(pc,null,true,service with{AppsStatus="game"});
            Request();Direct();
            Request();
            if(store.Poll(pc,null,true,service with{Version="1.0.0"})!=null||store.Views().Single().Jobs.Last().State!="declined")
                throw new Exception("Legacy Service received a client-only update");
            Service();
            Request();
            if(Desktop()!=null||Service() is not {Kind:CommandId.UpdateGhub,Color:null,MouseAfterGHub:{} next} job||
               !MouseContinuation.Authorized(job)||next.Color!=request.Color||Desktop()!=null)
                throw new Exception("G HUB must run before colour delivery");
            store=new Store(db);
            var result=new JobResult("completed","fixture");
            if(!store.Complete(pc,job.Id,result,true)||!store.Complete(pc,job.Id,result,true)||
               store.Views().Single().Jobs.Count(j=>j.Id==next.JobId)!=1||
               Desktop() is not {Kind:CommandId.RgbMouse,Actor:"test-operator",Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin} mouse||
               mouse.Id!=next.JobId||mouse.Color!=next.Color||!store.Complete(pc,mouse.Id,result,false))
                throw new Exception("Mouse update continuation or result replay");
            store.GHubUpdateAvailable=_=>true;
            Request();
            var failed=Service()??throw new Exception("Missing G HUB preflight");
            if(!store.Complete(pc,failed.Id,new("failed","fixture"),true)||Desktop()!=null)
                throw new Exception("Mouse colour dispatched after uncertain installation");
            Request();
            var cancelled=Service()??throw new Exception("Missing cancelled G HUB preflight");
            if(store.CancelJob(pc,cancelled.Id,"operator",true)?.CancelRequested!=true||
               !store.Complete(pc,cancelled.Id,result,true)||Desktop()!=null||store.Views().Single().Jobs.Last().State!="cancelled")
                throw new Exception("Late G HUB success ignored cancellation");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
