using System.Security.Cryptography;
using F5.Shared;

record AgentRecord(string Id, string Name, string Club, string TokenHash, DateTimeOffset? LastSeen, Snapshot? Snapshot, List<Job> Jobs, string? ServiceTokenHash = null, DateTimeOffset? ServiceLastSeen = null, string? ServiceVersion = null, bool AutomationReady = false, bool FirmwareRestartReady = false, bool FixesReady = false, bool ApexNetworkReady = false, bool ZapretStageReady = false, bool WarpFallbackReady = false, PinVerifier? AdminPin = null, bool PinProtection = false, bool StationTools = false, bool WindowsHealthReady = false, bool WindowsServicingReady = false, bool StorageHealthReady = false, bool BootHealthReady = false, bool GameNetworkReady = false,bool BrowserRollbackReady=false,bool RestartConsentReady=false,bool LauncherWorkflowReady=false,BrowserMode[]? BrowserModes=null,UpdaterObservation? Updater=null,RgbTargets? DesiredRgb=null,bool RemoteCommands=false,string? AutomationStatus=null,bool DesktopAppsReady=false,NetworkIssues? NetworkIssues=null,StationPolicyPlan? Policy=null,bool ServerHost=false,bool LauncherOpenReady=false,string? AppsStatus=null);
/// <summary>Хранилище зарегистрированных станций, их состояния, разрешений и очередей заданий.</summary>
/// <remarks>Сериализует изменения под локальной блокировкой; сохраняет записи через Database.
/// Не отвечает за HTTP-маршрутизацию, запуск фоновых задач или транспорт.</remarks>
sealed partial class Store {
    readonly object gate = new(); readonly Database database; readonly List<AgentRecord> records; readonly StationRecoveryLedger? recovery;
    // Configured once by the server before accepting requests. Missing policy fails closed.
    internal Func<string,string?>? GameMaintenanceWindow {get;set;}
    internal NetworkTrafficStore? NetworkTraffic {get;set;}
    internal bool ZapretAllowed(string id)=>NetworkTraffic?.ZapretAllowed(id)==true;
    internal Func<string,string,bool>? TargetGameUpdateAllowed {get;set;}
    bool UpdateAllowed(AgentRecord a,string kind)=>GameRecovery.UpdateGame(kind)==null||
        a.Snapshot?.TargetGameUpdateReady==true&&TargetGameUpdateAllowed?.Invoke(a.Id,kind)==true;
    internal bool ConsumeGameUpdatePermit(string id,string jobId,string? session,bool remote=false){
        lock(gate){
            var a=records.Find(x=>x.Id==id);if(a==null||(remote?!a.RemoteCommands:!PinStatus(id,session).SessionValid||!a.PinProtection))return false;
            a=ExpiredCopy(a);
            var n=a.Jobs.FindIndex(j=>j.Id==jobId);
            if(n<0)return false;var job=a.Jobs[n];
            if(GameRecovery.UpdateGame(job.Kind)==null||job.State!="delivered"||job.CancelRequested||job.Origin!="admin-api"||job.GameUpdatePermitAt!=null||
                !UpdateAllowed(a,job.Kind)||!GameWindowValid(id,job)||a.Jobs.Any(j=>j.Id!=job.Id&&j.State is ("queued" or "delivered")))return false;
            a=Copy(a);a.Jobs[n]=job with{GameUpdatePermitAt=DateTimeOffset.UtcNow};Save(a);Changed?.Invoke();return true;
        }
    }

    internal Func<string,string,bool>? LauncherClientPilotReady {get;set;}
    internal Func<string,bool>? RecordingActive;
    internal bool CanRecord(string id){
        lock(gate){
            var pc=records.Find(x=>x.Id==id);
            return pc!=null&&ServiceOnline(pc)&&pc.AutomationStatus=="on-demand"&&pc.LastSeen is {} t&&
                DateTimeOffset.UtcNow-t<TimeSpan.FromSeconds(45)&&!ExpiredCopy(pc).Jobs.Any(j=>j.State is "queued" or "delivered");
        }
    }
    static bool CanAutomate(AgentRecord a)=>a.AutomationReady||a.AutomationStatus=="on-demand";
    bool LauncherPilotAllowed(AgentRecord a,string kind)=>a.LauncherWorkflowReady&&CanAutomate(a)&&ServiceOnline(a)&&LauncherClientPilotReady?.Invoke(a.Id,kind)==true;
    bool GameWindowValid(string id,Job job)=>job.GameMaintenanceWindowId is {} window&&GameMaintenanceWindow?.Invoke(id)==window;
    internal bool GameReviewPending(string id){lock(gate){var a=records.Find(x=>x.Id==id);return a==null||ExpiredCopy(a).Jobs.Any(GameRecoveryEvidence.NeedsReview);}}
    internal Job[]? GameRecoveryJobs(string id){lock(gate){
        var a=records.Find(x=>x.Id==id);if(a==null)return null;
        return ExpiredCopy(a).Jobs.Where(j=>GameRecovery.Guide(j.Kind)!=null)
            .OrderByDescending(GameRecoveryEvidence.NeedsReview).ThenByDescending(j=>j.Created).Take(20).ToArray();
    }}
    internal Job? ReviewGameRecovery(string id,string jobId,GameRecoveryReviewRequest req,string actor){
        if(!GameRecoveryEvidence.Valid(req)||string.IsNullOrWhiteSpace(actor)||actor.Length>128)return null;
        lock(gate){
            var a=records.Find(x=>x.Id==id);if(a==null)return null;
            a=ExpiredCopy(a);var index=a.Jobs.FindIndex(j=>j.Id==jobId);
            if(index<0||!GameRecoveryEvidence.CanReview(a.Jobs[index]))return null;
            a=Copy(a);var j=a.Jobs[index] with{GameReview=new(req.Outcome,req.Note.Trim(),actor,DateTimeOffset.UtcNow)};
            a.Jobs[index]=j;Save(a);Changed?.Invoke();return j;
        }
    }
    static string? NvidiaAppTermsBlock(AgentRecord a){
        if(LinuxStation(a))return "not-ready";
        if(!ServiceOnline(a))return "service-offline";
        if(a.ServiceVersion!=ReleaseVersion.Current)return "old-service";
        if(a.LastSeen is not {} seen||DateTimeOffset.UtcNow-seen>=TimeSpan.FromSeconds(45))return "offline";
        return a.Snapshot?.AgentVersion==ReleaseVersion.Current?null:"old-agent";
    }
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
            void Send(BatchJob input,string origin="admin-api")=>store.Batch(input,origin,"fixture");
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
            if(store.Queue(station.Id,"update-launcher-epic",origin:"admin-api")?.State!="not-ready")throw new Exception("Legacy service accepted launcher job");
            store.Poll(station.Id,null,true,ready);
            if(store.Queue(station.Id,"update-launcher-epic",origin:"local-service")?.State!="not-ready"||
                store.Queue(station.Id,"update-launcher-steam",origin:"admin-api")?.State!="not-ready")throw new Exception("Launcher pilot scope");
            var job=store.Queue(station.Id,"update-launcher-epic",origin:"admin-api",actor:"fixture");
            if(job?.State!="queued"||job.Origin!="admin-api"||job.Actor!="fixture")throw new Exception("Launcher queue/actor");
            allow=false;
            if(store.Poll(station.Id,null,true,ready)!=null||store.Views().Single().Jobs.Single().State!="declined")throw new Exception("Revoked launcher job dispatched");
            allow=true;
            var next=store.Queue(station.Id,"update-launcher-epic",origin:"admin-api",actor:"fixture");
            if(next?.State!="queued"||store.Poll(station.Id,null,true,ready)?.Id!=next.Id||
                !store.Complete(station.Id,next.Id,new("completed","Fixture only"),true))throw new Exception("Launcher job dispatch/result");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    }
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
            if(store.Queue(station.Id,"game-update-pubg",origin:"admin-api")?.State!="not-ready")throw new Exception("Legacy agent accepted update");
            snapshot=snapshot with{TargetGameUpdateReady=true};
            store.Poll(station.Id,snapshot,false,adminSession:session,pinProtection:true);
            if(store.Queue(station.Id,"game-update-pubg")?.State!="not-ready"||
                store.Queue(station.Id,"game-update-phasmophobia",origin:"admin-api")?.State!="not-ready")throw new Exception("Wrong update scope");
            var job=store.Queue(station.Id,"game-update-pubg",origin:"admin-api",actor:"fixture");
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
            var remoteJob=reopened.Queue(other.Id,"game-update-pubg",origin:"admin-api",actor:"fixture");
            if(remoteJob?.State!="queued"||reopened.ConsumeGameUpdatePermit(other.Id,remoteJob.Id,null,true)||
                reopened.Poll(other.Id,null,false,remoteCommands:true)?.Id!=remoteJob.Id||
                reopened.ConsumeGameUpdatePermit(station.Id,remoteJob.Id,null,true)||
                !reopened.ConsumeGameUpdatePermit(other.Id,remoteJob.Id,null,true)||
                reopened.ConsumeGameUpdatePermit(other.Id,remoteJob.Id,null,true))throw new Exception("Remote update permit scope");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    }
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
    static void TrimJobs(List<Job> jobs){
        while(jobs.Count>100){
            var index=jobs.FindIndex(j=>j.State is not ("queued" or "delivered")&&!GameRecoveryEvidence.NeedsReview(j));
            if(index<0)break;
            jobs.RemoveAt(index);
        }
    }
    // UAC switches desktops and locks the Agent. Only this specific operation survives that transition.
    readonly Dictionary<string,(string Kind,string RequestId,DateTimeOffset Until)> localApprovals=new();
    internal bool ApproveLocal(string id,LocalApproval req){
        lock(gate){
            if(!PinStatus(id,req.Session).SessionValid||!Guid.TryParseExact(req.RequestId,"N",out _))return false;
            localApprovals[id]=(req.Kind,req.RequestId,DateTimeOffset.UtcNow.AddSeconds(60));
            return true;
        }
    }
    internal bool ConsumeLocal(string id,LocalJobRequest req){
        lock(gate){
            if(!localApprovals.TryGetValue(id,out var approval)||req.Kind!=approval.Kind||req.RequestId!=approval.RequestId)return false;
            localApprovals.Remove(id);
            return approval.Until>DateTimeOffset.UtcNow;
        }
    }
    readonly Dictionary<string,PinGrant> pinGrants=new(StringComparer.Ordinal);
    const string ClubPinKey="club-admin-pin:v1";
    sealed record ClubPinPolicy(string Club,PinVerifier Verifier,string Revision,DateTimeOffset Updated);
    ClubPinPolicy? clubPin;
    bool PinConfigured(AgentRecord a)=>clubPin==null?a.AdminPin!=null:clubPin.Club==a.Club;
    internal object ClubPinState(){lock(gate)return new{configured=clubPin!=null,revision=clubPin?.Revision,updated=clubPin?.Updated};}
    internal bool ClubPinConfigured{get{lock(gate)return clubPin!=null;}}
    internal string? InitializationPinRevision(string club){lock(gate)return clubPin?.Club==club?clubPin.Revision:null;}
    ClubPinPolicy? ReadClubPin(){
        using var c=database.Open();using var cmd=Database.Command(c,null,"SELECT payload FROM settings WHERE id=$id",("$id",ClubPinKey));
        if(cmd.ExecuteScalar() is not string json)return null;
        var p=Database.Decode<ClubPinPolicy>(json);
        if(string.IsNullOrWhiteSpace(p.Club)||p.Club.Length>80||p.Verifier==null||
            p.Verifier.Salt is not {Length:32}||!p.Verifier.Salt.All(Uri.IsHexDigit)||
            p.Verifier.Hash is not {Length:64}||!p.Verifier.Hash.All(Uri.IsHexDigit)||
            !Guid.TryParseExact(p.Revision,"N",out _)||p.Updated==default)
            throw new InvalidDataException("Invalid club PIN policy");
        return p;
    }
    /// <summary>Заменяет общеклубный PIN атомарно, удаляя индивидуальные верификаторы и старые разрешения.</summary>
    internal void SetClubPin(string pin){
        var verifier=AdminPins.Create(pin);
        lock(gate){
            var club=RequireClub();
            var next=new ClubPinPolicy(club,verifier,Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow);
            var updates=records.Select(a=>a with{AdminPin=null,Snapshot=a.Snapshot is {} s?s with{MaintenanceAllowed=false}:null}).ToArray();
            // Fence stale database copies even when no stations exist or their identities did not change.
            var generation=BeginRecovery();
            using(var c=database.Open())using(var t=c.BeginTransaction()){
                Database.Put(c,t,"settings",ClubPinKey,Database.Json(next));
                foreach(var a in updates)Database.Put(c,t,"agents",a.Id,Database.Json(a));
                if(generation!=null)PutIdentityGeneration(c,t,generation);
                t.Commit();
            }
            records.Clear();records.AddRange(updates);clubPin=next;
            pinGrants.Clear();localApprovals.Clear();
            FinishRecovery(records,generation);Changed?.Invoke();
        }
    }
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
    /// <summary>Сигнал об изменении состояния; подписчик не должен блокировать хранилище.</summary>
    public Action? Changed {get;set;}
    /// <summary>Сигнал нового задания: ID станции и признак привилегированной роли Service.</summary>
    public Action<string,bool>? Queued {get;set;}
    static bool SameSnapshot(Snapshot? a,Snapshot b)=>a!=null&&a.Machine==b.Machine&&a.Os==b.Os&&a.InventoryError==b.InventoryError&&a.AgentVersion==b.AgentVersion&&a.MaintenanceAllowed==b.MaintenanceAllowed&&a.Elevated==b.Elevated&&a.Devices.SequenceEqual(b.Devices)&&a.InventoryAt==b.InventoryAt&&a.GameRecoveryReady==b.GameRecoveryReady&&a.TargetGameUpdateReady==b.TargetGameUpdateReady&&a.LinuxLightingCommands==b.LinuxLightingCommands&&a.PeripheralHealthReady==b.PeripheralHealthReady&&a.Ai==b.Ai&&a.Rgb?.At==b.Rgb?.At&&a.Rgb?.GhubSettings==b.Rgb?.GhubSettings&&(a.Rgb?.Processes??[]).SequenceEqual(b.Rgb?.Processes??[])&&(a.Displays??[]).SequenceEqual(b.Displays??[]);
    public string OnlineSignature(){lock(gate){var now=DateTimeOffset.UtcNow;return string.Join(";",records.Select(a=>a.Id+":"+(a.LastSeen is {} t&&now-t<TimeSpan.FromSeconds(45)?"1":"0")+(ServiceOnline(a)?"1":"0")));}}
    /// <summary>Загружает зарегистрированные станции из SQLite до обслуживания запросов.</summary>
    /// <param name="database">Инициализированное хранилище сервера.</param>
    public Store(Database database,StationRecoveryLedger? recovery=null) {
        this.database=database;this.recovery=recovery;records=[];
        using(var c=database.Open())using(var cmd=Database.Command(c,null,"SELECT payload FROM agents ORDER BY rowid"))using(var r=cmd.ExecuteReader())
            while(r.Read())records.Add(Database.Decode<AgentRecord>(r.GetString(0)));
        clubPin=ReadClubPin();
        if(recovery==null)return;
        var saved=recovery.Read();
        var generation=ReadIdentityGeneration();
        var equal=saved!=null&&SameIdentities(saved.Stations,records);
        if(saved==null){
            identityGeneration=generation??Guid.NewGuid().ToString("N");
            WriteInitialGeneration(identityGeneration);
        }else if(database.FreshSchema&&records.Count==0&&ClubState().Name==null){
            if(saved.Pending)throw new InvalidDataException("Recovery ledger has an interrupted identity change; restore the original database.");
            // Restore only into a genuinely fresh schema. Legacy imported rows are never silently trusted.
            identityGeneration=saved.Generation??Guid.NewGuid().ToString("N");
            var restored=saved.Stations.Select(a=>a.Restore()).ToArray();
            using(var c=database.Open())using(var t=c.BeginTransaction()){
                foreach(var a in restored)Database.Put(c,t,"agents",a.Id,Database.Json(a));
                if(restored.Length>0)Database.Put(c,t,"settings",ClubSetting,Database.Json(new ServerClubSetting(restored[0].Club)));
                PutIdentityGeneration(c,t,identityGeneration);t.Commit();
            }
            records.AddRange(restored);
        }else if(saved.Generation==null){
            // One-time upgrade from RC7 ledger v1: only an identical identity set can be adopted.
            if(!equal)throw new InvalidDataException("Legacy station recovery ledger differs from SQLite; restore the matching database.");
            identityGeneration=generation??Guid.NewGuid().ToString("N");
            WriteInitialGeneration(identityGeneration);
        }else{
            // The generation is written in the SAME transaction as each identity change.
            // A pending marker allows only the exact old generation with matching identities,
            // or the exact new generation committed by that transaction.
            var committedPending=saved.Pending&&saved.NextGeneration!=null&&generation==saved.NextGeneration;
            if(!committedPending&&(generation!=saved.Generation||!equal))
                throw new InvalidDataException("Station identity generation mismatch; refusing stale or revoked registrations.");
            identityGeneration=generation!;
        }
        recovery.Complete(records,identityGeneration);
    }
    const string IdentityGenerationKey="station-identity-generation:v1";
    string identityGeneration="";
    static bool SameIdentities(StationIdentity[] saved,IEnumerable<AgentRecord> current)=>
        saved.OrderBy(a=>a.Id,StringComparer.Ordinal).SequenceEqual(current.Select(StationIdentity.From).OrderBy(a=>a.Id,StringComparer.Ordinal));
    string? ReadIdentityGeneration(){
        using var c=database.Open();using var cmd=Database.Command(c,null,"SELECT payload FROM settings WHERE id=$id",("$id",IdentityGenerationKey));
        if(cmd.ExecuteScalar() is not string json)return null;
        var value=Database.Decode<string>(json);
        return Guid.TryParseExact(value,"N",out _)?value:throw new InvalidDataException("Invalid SQLite identity generation");
    }
    static void PutIdentityGeneration(Microsoft.Data.Sqlite.SqliteConnection c,Microsoft.Data.Sqlite.SqliteTransaction t,string value)=>
        Database.Put(c,t,"settings",IdentityGenerationKey,Database.Json(value));
    void WriteInitialGeneration(string value){using var c=database.Open();using var t=c.BeginTransaction();PutIdentityGeneration(c,t,value);t.Commit();}
    string? BeginRecovery(){
        if(recovery==null)return null;
        var next=Guid.NewGuid().ToString("N");recovery.Begin(records,identityGeneration,next);return next;
    }
    // If finalizing the ledger fails, the transaction generation allows safe startup reconciliation.
    void FinishRecovery(IEnumerable<AgentRecord> next,string? generation){
        if(recovery==null||generation==null)return;
        identityGeneration=generation;
        try{recovery.Complete(next,generation);}catch(Exception e){Console.Error.WriteLine("Station identity ledger pending: "+e.GetType().Name);}
    }
    void Save(AgentRecord a){
        if(a.Policy is {} policy&&policy.Steps.Any(s=>s.JobId!=null&&s.State is "queued" or "delivered"))
            a=a with{Policy=policy with{Steps=policy.Status(a,DateTimeOffset.UtcNow)}};
        SaveMany([a]);var i=records.FindIndex(x=>x.Id==a.Id);if(i>=0)records[i]=a;}
    static AgentRecord Copy(AgentRecord a)=>a with{Jobs=new List<Job>(a.Jobs)};
    AgentRecord ExpiredCopy(AgentRecord a){if(!a.Jobs.Any(j=>j.State is "queued" or "delivered"))return a;var copy=Copy(a);if(Expire(copy)){Save(copy);return copy;}return a;}
    void SaveMany(IEnumerable<AgentRecord> changed){
        var updates=changed.ToArray();
        var identityChange=recovery!=null&&updates.Any(a=>records.Find(x=>x.Id==a.Id) is not {} old||StationIdentity.From(old)!=StationIdentity.From(a));
        var generation=identityChange?BeginRecovery():null;
        using(var c=database.Open())using(var t=c.BeginTransaction()){
            foreach(var a in updates)Database.Put(c,t,"agents",a.Id,Database.Json(a));
            if(generation!=null)PutIdentityGeneration(c,t,generation);t.Commit();
        }
        if(identityChange)FinishRecovery(records.Where(a=>!updates.Any(x=>x.Id==a.Id)).Concat(updates),generation);
    }
    /// <summary>Возвращает снимок списка станций с актуализацией истёкших заданий.</summary>
    /// <returns>Представления станций без хешей токенов регистрации.</returns>
    public RgbTargets? Colors(string id){
        lock(gate){var a=records.Find(x=>x.Id==id);return a is {RemoteCommands:true} or {Snapshot.MaintenanceAllowed:true}?a.DesiredRgb:null;}
    }
    public bool ClearColors(string id){
        lock(gate){
            var a=records.Find(x=>x.Id==id);
            if(a==null||PolicyPending(a,k=>k is "rgb-pc" or "rgb-mouse")||a.Jobs.Any(j=>j.Kind.StartsWith("rgb-")&&j.State is "queued" or "delivered"))return false;
            Save(a with{DesiredRgb=null});Changed?.Invoke();return true;
        }
    }
    internal bool UniqueStation(string id,string name){
        lock(gate)return records.Where(r=>string.Equals(r.Name,name,StringComparison.OrdinalIgnoreCase)).Select(r=>r.Id).SequenceEqual([id]);
    }
    internal bool StationMachine(string id,string machine){
        lock(gate){
            var record=records.Find(a=>a.Id==id);
            return record!=null&&string.Equals(record.Snapshot?.Machine??record.Name,machine,StringComparison.OrdinalIgnoreCase);
        }
    }
    // LAN refresh needs only names. Avoid collecting job histories or expiring jobs here.
    internal (string Id,string Name)[] LanStations(){lock(gate)return records.Select(a=>(a.Id,a.Name)).ToArray();}
    static bool ServerName(string name)=>string.Equals(name,BootstrapPairing.LocalStationName,StringComparison.OrdinalIgnoreCase);
    public AgentView[] Views() {
        lock(gate){
            for(var i=0;i<records.Count;i++)ExpiredCopy(records[i]);
            return records.Select(a=>{
                var badges=NetworkTraffic?.Badges(a.Id);
                var service=ServiceOnline(a);
                return new AgentView(a.Id,a.Name,a.Club,a.LastSeen,a.Snapshot,a.Jobs.ToArray(),
                    a.LastSeen is {} t && DateTimeOffset.UtcNow-t < TimeSpan.FromSeconds(45),service,a.ServiceLastSeen,
                    a.ServiceVersion,service&&a.AutomationReady,service&&a.FirmwareRestartReady,service&&a.FixesReady,
                    service&&a.ApexNetworkReady,service&&a.ZapretStageReady,service&&a.WarpFallbackReady,PinConfigured(a),
                    a.LastSeen is {} pinSeen&&DateTimeOffset.UtcNow-pinSeen<TimeSpan.FromSeconds(45)&&a.PinProtection,
                    a.LastSeen is {} toolSeen&&DateTimeOffset.UtcNow-toolSeen<TimeSpan.FromSeconds(45)&&a.StationTools,
                    service&&a.WindowsHealthReady,service&&a.WindowsServicingReady,service&&a.StorageHealthReady,
                    BootHealthReady:service&&a.BootHealthReady,GameNetworkReady:service&&a.GameNetworkReady,
                    BrowserRollbackReady:service&&a.BrowserRollbackReady,
                    LauncherWorkflowReady:service&&a.LauncherWorkflowReady,BrowserModes:service?a.BrowserModes:null,
                    Updater:service&&UpdaterObservation.Valid(a.Updater)?a.Updater:null,DesiredRgb:a.DesiredRgb,
                    RemoteCommands:a.RemoteCommands,AutomationStatus:service?a.AutomationStatus:null,
                    AppsStatus:service?a.AppsStatus:null,LauncherOpenReady:service&&a.LauncherOpenReady,DesktopAppsReady:service&&a.DesktopAppsReady,NetworkIssues:service?a.NetworkIssues:null,
                    ZapretAllowed:badges?.CountryCode=="RU",PolicyBrowsers:PolicyBrowserKeys(a),
                    PolicyRgbReady:PolicyRgbReady(a),NetworkBadges:badges,
                    ServerHost:a.ServerHost&&ServerName(a.Snapshot?.Machine??a.Name));
            }).ToArray();
        }
    }
    const string ClubSetting="server-club:v1";
    internal record ClubIdentity(string? Name,string[] ExistingClubs,bool Conflict);
    internal ClubIdentity ClubState(){lock(gate){
        var names=records.Select(a=>a.Club).Distinct(StringComparer.Ordinal).Order().ToArray();
        using var c=database.Open();var saved=EquipmentHistory.Read<ServerClubSetting>(c,null,ClubSetting);
        if(saved==null&&names.Length==1){using var t=c.BeginTransaction();saved=new(names[0]);Database.Put(c,t,"settings",ClubSetting,Database.Json(saved));t.Commit();}
        return new(saved?.Name,names,names.Length>1||(saved!=null&&names.Any(n=>n!=saved.Name)));
    }}
    sealed record ServerClubSetting(string Name);
    internal ClubIdentity ConfigureClub(string? name){lock(gate){
        if(string.IsNullOrWhiteSpace(name)||name.Trim().Length>80||name.Any(char.IsControl))throw new InvalidDataException("Укажите название клуба (1–80 символов).");
        name=name.Trim();var state=ClubState();
        if(state.Conflict||state.Name!=null&&state.Name!=name)throw new InvalidDataException("Клуб уже закреплён за сервером или есть конфликт старых регистраций. Используйте отдельный сервер для другого клуба.");
        if(state.Name==null){using var c=database.Open();using var t=c.BeginTransaction();Database.Put(c,t,"settings",ClubSetting,Database.Json(new ServerClubSetting(name)));t.Commit();}
        return ClubState();
    }}
    internal string RequireClub(string? supplied=null){lock(gate){var s=ClubState();if(s.Conflict||s.Name==null)throw new InvalidDataException("Сначала настройте единственный клуб сервера и устраните конфликт старых регистраций.");
        if(!string.IsNullOrWhiteSpace(supplied)&&!string.Equals(s.Name,supplied.Trim(),StringComparison.Ordinal))throw new InvalidDataException("Этот сервер обслуживает только клуб "+s.Name+".");
        return s.Name;
    }}
    public object Create(RegisterAgent r) { lock(gate) { r=r with{Club=RequireClub(r.Club)}; var id=Guid.NewGuid().ToString("N"); var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32)); var serviceToken=Convert.ToHexString(RandomNumberGenerator.GetBytes(32)); var created=new AgentRecord(id,r.Name.Trim(),r.Club.Trim(),Secrets.Hash(token),null,null,[],Secrets.Hash(serviceToken)); Save(created); records.Add(created); return new { id, token, serviceToken }; } }
    public EnrollmentCreated[] CreateBatch(EnrollmentRow[] rows,bool serverHost=false) { lock(gate) {
        // This flag is supplied only by the verified same-host enrollment endpoint, never a request field.
        if(serverHost&&(rows.Length!=1||!ServerName(rows[0].Machine)||!ServerName(rows[0].Name)))
            throw new InvalidDataException("Для локальной установки требуется имя ПК сервера.");
        rows=rows.Select(r=>r with{Club=RequireClub(r.Club)}).ToArray();
        var names=new HashSet<(string,string)>();
        foreach(var r in rows) {var pair=(r.Club.Trim().ToUpperInvariant(),r.Name.Trim().ToUpperInvariant());if(!names.Add(pair)||records.Any(a=>string.Equals(a.Name,r.Name.Trim(),StringComparison.OrdinalIgnoreCase)&&string.Equals(a.Club,r.Club.Trim(),StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException("Повторяющийся ПК: "+r.Club+" / "+r.Name);}
        var created=new List<AgentRecord>();var results=new List<EnrollmentCreated>();
        foreach(var r in rows){var id=Guid.NewGuid().ToString("N");var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));var serviceToken=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));created.Add(new(id,r.Name.Trim(),r.Club.Trim(),Secrets.Hash(token),null,null,[],Secrets.Hash(serviceToken),ServerHost:serverHost));results.Add(new(r.Machine,r.Name,r.Club,id,token,serviceToken));}
        SaveMany(created);records.AddRange(created);return results.ToArray();
    } }
    public string? ReissueInitialAgentToken(string id){lock(gate){var i=records.FindIndex(a=>a.Id==id&&a.LastSeen==null&&a.Snapshot==null);if(i<0)return null;var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));var old=records[i];Save(old with{TokenHash=Secrets.Hash(token)});return token;}}
    // Updater and deployment checks do not materialize the full fleet or copy its histories.
    public bool PcBusy(string id){lock(gate){var a=records.Find(x=>x.Id==id);return a==null||ExpiredCopy(a).Jobs.Any(j=>j.State is "queued" or "delivered");}}
    internal bool AutomaticUpdateCandidate(string id){
        lock(gate){
            var pc=records.Find(x=>x.Id==id);
            return pc!=null && ServiceOnline(pc) && ReleaseVersion.StableV1(pc.ServiceVersion)
                && Version.Parse(pc.ServiceVersion!)<Version.Parse(ReleaseVersion.Current)
                && (pc.Snapshot?.AgentVersion==null || pc.Snapshot.AgentVersion==pc.ServiceVersion);
        }
    }
    public bool PcServiceOnline(string id,string? version=null){lock(gate){var a=records.Find(x=>x.Id==id);return a!=null&&ServiceOnline(a)&&(version==null||a.ServiceVersion==version);}}
    // A queued after-game operation must not pause guest actions or open a progress sheet.
    public Job? ActiveServiceJob(string id){lock(gate){var a=records.Find(x=>x.Id==id);return a?.Jobs.FirstOrDefault(j=>MaintenanceJobs.Privileged(j.Kind)&&(j.State=="delivered"||j.State=="queued"&&!j.WaitForDesktop));}}
    // A quick Service scan may finish entirely between two Agent heartbeats.
    // Send one stable refresh ID, even when the job has already left the queue.
    internal string? RgbRefresh(string id){
        lock(gate){
            var since=DateTimeOffset.UtcNow.AddMinutes(-2);
            return records.Find(a=>a.Id==id)?.Jobs
                .Where(j=>j.Kind is "update-software-scan" or "update-rgb-sdk"&&
                    j.State=="completed"&&(j.Updated??j.Created)>=since)
                .MaxBy(j=>j.Updated??j.Created)?.Id;
        }
    }
    public bool HasSnapshot(string id){lock(gate)return records.Any(a=>a.Id==id&&a.Snapshot!=null);}
    public bool Exists(string id){lock(gate)return records.Any(a=>a.Id==id);}
    /// <summary>Проверяет отпечаток уже авторизованного соединения, не сохраняя исходный токен в реестре SignalR.</summary>
    internal bool AuthFingerprint(string id,string fingerprint,bool service){lock(gate)return records.Find(a=>a.Id==id) is {} a&&(service?a.ServiceTokenHash:a.TokenHash) is {} hash&&string.Equals(hash,fingerprint,StringComparison.Ordinal);}
    /// <summary>Проверяет токен выбранной роли зарегистрированной станции.</summary>
    /// <param name="id">ID станции.</param>
    /// <param name="token">Предъявленный секрет; не журналировать.</param>
    /// <param name="service">Истина для токена Service, иначе Agent.</param>
    /// <returns>Соответствие хеша токена выбранной роли.</returns>
    public bool Auth(string id,string token,bool service=false) { lock(gate) return records.Find(a=>a.Id==id) is {} a && (service?a.ServiceTokenHash:a.TokenHash) is {} hash && Secrets.Match(token,hash); }
    static bool AppReady(AgentRecord a,string kind)=>DesktopApps.LocalGame(kind)
        ?a.ServiceVersion==ReleaseVersion.Current&&a.Snapshot?.AgentVersion==ReleaseVersion.Current&&a.DesktopAppsReady
        :kind==DesktopApps.Stop
        ?a.AppsStatus!="paused"&&(a.ServiceVersion==ReleaseVersion.Current||a.DesktopAppsReady)
        :a.DesktopAppsReady||a.LauncherOpenReady&&DesktopApps.OpenOnly(kind);
    static bool ServiceOnline(AgentRecord a) => a.ServiceLastSeen is {} t && DateTimeOffset.UtcNow-t<TimeSpan.FromSeconds(45);
    public Job? JobStatus(string id,string job,string club){lock(gate){var a=records.Find(x=>x.Id==id&&string.Equals(x.Club,club,StringComparison.OrdinalIgnoreCase));return a==null?null:ExpiredCopy(a).Jobs.FirstOrDefault(j=>j.Id==job);}}
    /// <summary>Сохраняет независимые PIN-верификаторы и отзывает действующие локальные сеансы выбранных станций.</summary>
    /// <param name="ids">ID зарегистрированных станций.</param>
    /// <param name="pin">Проверенный PIN; не сохраняется в открытом виде.</param>
    /// <returns>Ложь, если хотя бы одна станция не существует.</returns>
    public bool SetPins(string[] ids,string pin){
        var unique=ids.Distinct(StringComparer.Ordinal).ToArray();
        // Independent random salts, even when administrators select a shared PIN for several PCs.
        lock(gate){if(clubPin!=null||unique.Any(id=>!records.Any(a=>a.Id==id)))return false;}
        var verifiers=unique.ToDictionary(id=>id,_=>AdminPins.Create(pin),StringComparer.Ordinal);
        lock(gate){if(clubPin!=null||unique.Any(id=>!records.Any(a=>a.Id==id)))return false;var updates=unique.Select(id=>records.First(a=>a.Id==id) with{AdminPin=verifiers[id],Snapshot=records.First(a=>a.Id==id).Snapshot is {} s?s with{MaintenanceAllowed=false}:null}).ToArray();SaveMany(updates);foreach(var a in updates){records[records.FindIndex(x=>x.Id==a.Id)]=a;pinGrants.Remove(a.Id);localApprovals.Remove(a.Id);}Changed?.Invoke();return true;}
    }
    /// <summary>Проверяет PIN без блокировки повторного ввода и выдаёт краткоживущий локальный сеанс.</summary>
    /// <param name="id">ID станции, токен Agent проверен вызывающим маршрутом.</param>
    /// <param name="pin">Введённый PIN, не включать в журнал.</param>
    /// <returns>200 с сеансом, 403 при отказе.</returns>
    public IResult VerifyPin(string id,string? pin){lock(gate){
        var a=records.Find(x=>x.Id==id);if(a==null||!PinConfigured(a))return Results.StatusCode(403);
        var now=DateTimeOffset.UtcNow;
        var verifier=clubPin?.Verifier??a.AdminPin;
        if(verifier==null||!AdminPins.Valid(pin)||!AdminPins.Verify(pin!,verifier))return Results.StatusCode(403);
        if(clubPin==null&&(verifier.Failures!=0||verifier.BlockedUntil!=null))
            Save(a with{AdminPin=verifier with{Failures=0,BlockedUntil=null}});
        var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));var expires=now.AddMinutes(5);pinGrants[id]=new(AdminPins.Hash(token),expires);return Results.Ok(new AdminPinGrant(token,expires));
    }}
    /// <summary>Проверяет наличие PIN и действительность выданного сеанса станции.</summary>
    /// <param name="id">ID станции.</param>
    /// <param name="token">Необязательный секрет локального сеанса.</param>
    /// <returns>Признаки настройки PIN и действующего разрешения.</returns>
    /// <summary>Отзывает только предъявленный сеанс; запоздалый выход не затрагивает новый PIN-сеанс.</summary>
    internal void RevokePin(string id,string? token){
        lock(gate){
            if(!PinStatus(id,token).SessionValid)return;
            pinGrants.Remove(id);
            if(records.Find(a=>a.Id==id) is {} station&&station.Snapshot is {MaintenanceAllowed:true} snapshot)
                Save(station with{Snapshot=snapshot with{MaintenanceAllowed=false}});
            Changed?.Invoke();
        }
    }
    public AdminPinStatus PinStatus(string id,string? token){lock(gate){var configured=records.Any(a=>a.Id==id&&PinConfigured(a));if(!configured||!AdminPins.ValidSession(token)||!pinGrants.TryGetValue(id,out var grant))return new(configured,false);if(grant.ExpiresAt<=DateTimeOffset.UtcNow){pinGrants.Remove(id);return new(configured,false);}return new(true,CryptographicOperations.FixedTimeEquals(Convert.FromHexString(grant.Hash),Convert.FromHexString(AdminPins.Hash(token!))));}}
    internal (string Id,string Name)[] ClubOnline(string club){
        lock(gate){
            var now=DateTimeOffset.UtcNow;
            return records.Where(a=>a.Club.Equals(club,StringComparison.OrdinalIgnoreCase)&&a.LastSeen is {} t&&now-t<TimeSpan.FromSeconds(45))
                .Select(a=>(a.Id,a.Name)).ToArray();
        }
    }
    internal HashSet<string> ClubStationIds(string club){lock(gate)return records.Where(a=>a.Club==club).Select(a=>a.Id).ToHashSet(StringComparer.Ordinal);}
    public string? ClubOf(string id){lock(gate)return records.Find(x=>x.Id==id)?.Club;}
    internal bool ActiveNetworkJob(string id,string jobId,string product){
        lock(gate){
            var station=records.Find(a=>a.Id==id);
            return station!=null&&ExpiredCopy(station).Jobs.Any(j=>j.Id==jobId&&j.State=="delivered"&&
                j.Origin!=GuestConnection.Origin&&NetworkInstaller.InScope(j.Kind,product)&&(!MaintenanceJobs.StartsZapret(j.Kind)||ZapretAllowed(id)));
        }
    }
    public string? ActiveInstall(string id,string jobId){lock(gate){var a=records.Find(x=>x.Id==id);return a?.Jobs.FirstOrDefault(j=>j.Id==jobId&&j.State=="delivered"&&CentralAssets.KindValid(j.Kind))?.Kind;}}
    internal Snapshot? RgbSnapshot(string id){lock(gate){var a=records.Find(x=>x.Id==id);return a?.LastSeen is {} t&&DateTimeOffset.UtcNow-t<TimeSpan.FromSeconds(45)?a.Snapshot:null;}}
    internal (StationInventory? Inventory,Job[] Jobs) HealthContext(string id){lock(gate){var a=records.Find(a=>a.Id==id);if(a==null)return (null,[]);var s=a.Snapshot;return (s==null?null:new(s.InventoryAt,s.Devices,s.Displays??[],a.LastSeen is {} t&&DateTimeOffset.UtcNow-t<TimeSpan.FromSeconds(45),s.InventoryError),a.Jobs.ToArray());}}
    /// <summary>Выполняет переданный обработчик под блокировкой только после проверки токена Agent.</summary>
    /// <param name="id">ID станции.</param>
    /// <param name="token">Токен Agent.</param>
    /// <param name="action">Доверенный серверный обработчик, а не пользовательская команда.</param>
    /// <returns>Ложь при отказе авторизации; исключение обработчика передаётся вызывающему коду.</returns>
    public bool AgentWrite(string id,string token,Action action){lock(gate){if(!Auth(id,token))return false;action();return true;}}
    /// <summary>Выполняет серверный обработчик при действующем токене Service.</summary>
    /// <param name="id">ID станции.</param>
    /// <param name="token">Токен Service.</param>
    /// <param name="action">Доверенный обработчик записи.</param>
    /// <returns>Результат обработчика или HTTP 401.</returns>
    public IResult ServiceWrite(string id,string token,Func<IResult> action){lock(gate){return Auth(id,token,true)?action():Results.Unauthorized();}}
    public bool Remove(string id,Action? removed=null) { lock(gate) { if(!records.Any(a=>a.Id==id))return false; var generation=BeginRecovery(); using(var c=database.Open())using(var t=c.BeginTransaction()){Database.Execute(c,t,"DELETE FROM agents WHERE id=$id",("$id",id));Database.Execute(c,t,"DELETE FROM hardware_latest WHERE id=$id",("$id",id));Database.Execute(c,t,"DELETE FROM hardware_points WHERE id=$id",("$id",id));Database.Execute(c,t,"DELETE FROM software WHERE id=$id",("$id",id));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id","peripheral-baseline:"+id));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id","component-baseline:"+id));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",EquipmentHistory.Key(id)));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",AutomaticPassport.Key(id)));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",PeripheralConfirmation.Key(id)));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",EquipmentRuntime.Key(id)));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",MaintenanceTrends.Key(id)));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",RestartEvidencePolicy.Key(id)));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id","smartshell-sessions:"+id));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",PeripheralPresenceStore.Key(id)));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",AudioStatusStore.Key(id)));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",PowerControl.Key(id)));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",StationSshTrust.Key(id)));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",AiTuning.Key(id)));Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",AiPerformance.Key(id)));if(generation!=null)PutIdentityGeneration(c,t,generation);t.Commit();}records.RemoveAll(a=>a.Id==id);FinishRecovery(records,generation);pinGrants.Remove(id);removed?.Invoke();return true; } }
    public object[] Batch(BatchJob req,string? origin=null,string? actor=null) { lock(gate) { return req.AgentIds.Distinct().Select(id => {
        var a=records.Find(x=>x.Id==id);
        object Status(string status)=>new {id,status,jobId=(string?)null};
        if(a==null)return Status("not-found");
        if(GameRecovery.Guide(req.Kind)!=null)return Status("not-ready");
        if(req.Kind=="update-steam")return Status("not-ready");
        if(req.WaitForDesktop){
            if(origin!="admin-api"||!MaintenanceJobs.ConfirmedDesktopWait(req))return Status("not-ready");
            if(DesktopWaitBlock(a) is {} block)return Status(block);
        }
        if(req.ConfirmNvidiaAppTerms&&(origin!="admin-api"||!MaintenanceJobs.ConfirmedNvidiaAppTerms(req)))return Status("not-ready");
        if(req.ConfirmNvidiaBundle&&(origin!="admin-api"||req.Kind!="update-nvidia-driver"||!req.ConfirmInstallation))return Status("not-ready");
        if(req.ConfirmGHubBeforeMouse&&(origin!="admin-api"||req.Kind!="rgb-mouse"||!req.ConfirmInstallation||
            !MaintenanceJobs.Valid(req.Kind,req.Color)))return Status("not-ready");
        var usb=MaintenanceJobs.UsbReconnect(req.Kind)||MaintenanceJobs.KeyboardSupport(req.Kind);
        if(MaintenanceJobs.KeyboardLight(req.Kind)&&(origin!="admin-api"||!MaintenanceJobs.KeyboardLightRequest(req)))return Status("not-ready");
        if(usb&&(origin!="admin-api"||!(MaintenanceJobs.ConfirmedUsbReconnect(req)||MaintenanceJobs.ConfirmedKeyboardSupport(req))))return Status("not-ready");
        if(MaintenanceJobs.NetworkStop(req.Kind)&&(!req.ConfirmNetwork||origin!="admin-api"))return Status("not-ready");
        if((req.Kind==RgbSdkProvisioning.Command||req.Kind==MaintenanceJobs.Faceit)&&(origin!="admin-api"||!req.ConfirmInstallation||req.AgentIds.Length!=1))return Status("not-ready");
        if(DesktopApps.Valid(req.Kind)&&(req.AgentIds.Length!=1||DesktopApps.Network(req.Kind)&&!req.ConfirmNetwork||DesktopApps.Upgrade(req.Kind)&&!req.ConfirmInstallation))return Status("not-ready");
        if(LauncherWorkflow.FromKind(req.Kind)!=null&&(origin!="admin-api"||!req.ConfirmInstallation||req.AgentIds.Length!=1||!LauncherPilotAllowed(a,req.Kind)))return Status("not-ready");
        a=ExpiredCopy(a);
        if(MaintenanceCommandCatalog.Find(req.Kind) is {} descriptor&&req.AgentIds.Length>descriptor.MaxTargets)return Status("not-ready");
        if(MaintenanceJobs.Servicing(req.Kind)&&(!req.ConfirmServicing||req.AgentIds.Length!=1))return Status("not-ready");
        if(a.Jobs.Any(j=>j.State is "queued" or "delivered"))return Status("busy");
        if(MaintenanceJobs.Privileged(req.Kind)) { if(!ServiceOnline(a))return Status("service-offline"); if(MaintenanceJobs.Fix(req.Kind)&&!a.FixesReady)return Status("old-service"); if(MaintenanceJobs.GameNetwork(req.Kind)&&!a.GameNetworkReady)return Status("old-service"); if(MaintenanceJobs.BootHealth(req.Kind)&&!a.BootHealthReady)return Status("old-service"); if(MaintenanceJobs.StorageHealth(req.Kind)&&!a.StorageHealthReady)return Status("old-service"); if(MaintenanceJobs.Servicing(req.Kind)&&!a.WindowsServicingReady)return Status("old-service"); if(MaintenanceJobs.WindowsHealth(req.Kind)&&!a.WindowsHealthReady)return Status("old-service"); if(MaintenanceJobs.PackageStage(req.Kind)&&!a.ZapretStageReady)return Status("old-service"); if(MaintenanceJobs.ZapretNetworkFix(req.Kind)&&!a.ApexNetworkReady)return Status("network-profile-not-ready"); if(MaintenanceJobs.WarpFix(req.Kind)&&!a.WarpFallbackReady)return Status("warp-profile-not-ready"); if(req.Kind=="update-steam"&&!MaintenanceJobs.SupportsSteamUpdate(a.ServiceVersion))return Status("old-service"); if(MaintenanceJobs.Restart(req.Kind)&&!MaintenanceJobs.SupportsRestart(a.ServiceVersion))return Status("old-service"); if(req.Kind=="restart-firmware"&&!a.FirmwareRestartReady)return Status("firmware-unavailable"); if(req.Kind=="update-software-scan"&&!MaintenanceJobs.SupportsSoftwareRefresh(a.ServiceVersion))return Status("old-service"); if(req.Kind.StartsWith("update-")&&!ReleaseVersion.ServiceCompatible(a.ServiceVersion))return Status("old-service"); if(MaintenanceJobs.NeedsAutomation(req.Kind)&&!CanAutomate(a)&&!(req.WaitForDesktop&&a.AutomationStatus=="occupied"))return Status("automation-not-ready"); }
        else {
            if(a.LastSeen is not {} t || DateTimeOffset.UtcNow-t>=TimeSpan.FromSeconds(45))return Status("offline");
            if(req.Kind.StartsWith("rgb-")) { if(a.Snapshot?.AgentVersion!="0.3.0"&&!DeviceTests.Supports(a.Snapshot?.AgentVersion))return Status("old-agent"); if(!PolicyRgbReady(a))return Status("not-ready"); }
        }
        var j=QueueCore(id,req.Kind,req.Color,origin,actor,req.UrgentRestart,req.RestartReason,req.SilentRestart,req.BrowserChanges,usb,req.ConfirmNvidiaBundle,req.ConfirmGHubBeforeMouse,req.ConfirmNvidiaAppTerms,req.WaitForDesktop); return (object)new {id,status=j?.State??"not-found",jobId=j?.State=="queued"?j.Id:null};
    }).ToArray(); } }
    internal Job? SoftwareScanJob(string id,string jobId){
        lock(gate){var a=records.Find(x=>x.Id==id);return a==null?null:ExpiredCopy(a).Jobs.FirstOrDefault(j=>j.Id==jobId&&j.Kind=="update-software-scan");}
    }
    internal Job? QueueSoftwareScan(string id){
        lock(gate){
            var a=records.Find(x=>x.Id==id);if(a==null)return null;
            if(!ServiceOnline(a)||!MaintenanceJobs.SupportsSoftwareRefresh(a.ServiceVersion)||!ReleaseVersion.ServiceCompatible(a.ServiceVersion))
                return new("","update-software-scan",DateTimeOffset.UtcNow,"old-service");
            return Queue(id,"update-software-scan");
        }
    }
    /// <summary>Проверяет последний успешный фикс браузера перед постановкой его отката.</summary>
    /// <param name="id">ID станции.</param>
    /// <param name="backup">ID задания, создавшего резервную копию.</param>
    /// <returns>Новое задание, отказ с пустым ID либо null для неизвестной станции.</returns>
    public Job? QueueBrowserRollback(string id,string backup){lock(gate){var a=records.Find(x=>x.Id==id);if(a==null)return null;a=ExpiredCopy(a);Job Reject(string state)=>new("",MaintenanceJobs.BrowserRollback,DateTimeOffset.UtcNow,state);if(PendingConflict(a,MaintenanceJobs.BrowserRollback)||a.Jobs.Any(j=>j.State is "queued" or "delivered"))return Reject("busy");if(!ServiceOnline(a)||!a.FixesReady||!a.BrowserRollbackReady)return Reject("old-service");var last=a.Jobs.LastOrDefault(j=>j.Kind=="fix-browser-privacy"||j.Kind==MaintenanceJobs.BrowserRollback||j.Kind.StartsWith("browser-",StringComparison.Ordinal));if(last?.Id!=backup||last.Kind!="fix-browser-privacy"||last.State!="completed")return Reject("not-ready");return Queue(id,MaintenanceJobs.BrowserRollback,backup);}}
    static bool SignalReady(Snapshot? s)=>s?.Rgb is {} w&&w.At<=DateTimeOffset.UtcNow.AddMinutes(1)&&DateTimeOffset.UtcNow-w.At<=TimeSpan.FromSeconds(90)&&RgbControllers.Valid(w,DateTimeOffset.UtcNow)&&w.Processes.All(p=>p.Key=="signalrgb"?p.State=="observed":p.State=="not-observed");
    /// <summary>Ставит разрешённое вызывающим кодом задание в очередь с проверками занятости и возможностей станции.</summary>
    /// <param name="id">ID станции.</param>
    /// <param name="kind">Проверенный вид задания; внешняя авторизация и валидация выполняются до вызова.</param>
    /// <param name="color">Дополнительный параметр поддерживаемой операции, в том числе цвет или ID резервной копии.</param>
    /// <returns>Новое задание, отказ с пустым ID либо null для неизвестной станции.</returns>
    public Job? Queue(string id,string kind,string? color=null,string? origin=null,string? actor=null,bool urgentRestart=false,string? restartReason=null,bool silentRestart=false,BrowserChange[]? browserChanges=null)=>
        QueueCore(id,kind,color,origin,actor,urgentRestart,restartReason,silentRestart,browserChanges,false);
    // Only Batch has the operator's confirmation and the complete target list.
    Job? QueueCore(string id,string kind,string? color,string? origin,string? actor,bool urgentRestart,string? restartReason,bool silentRestart,BrowserChange[]? browserChanges,bool usbConfirmed,bool confirmNvidiaBundle=false,bool confirmGHubBeforeMouse=false,bool confirmNvidiaAppTerms=false,bool waitForDesktop=false) { lock(gate) { var a=records.Find(a=>a.Id==id); if(a==null)return null; a=ExpiredCopy(a); if(PendingConflict(a,kind)||RecordingActive?.Invoke(id)==true)return new("",kind,DateTimeOffset.UtcNow,"busy"); if(kind==BrowserModes.OverrideCommand&&(origin!="admin-api"||!ServiceOnline(a)||!BrowserModes.CanOverride(a.BrowserModes,browserChanges)))return new("",kind,DateTimeOffset.UtcNow,"not-ready");
        if(confirmNvidiaAppTerms){
            if(kind!="update-nvidia-app"||origin!="admin-api"||color!=null||urgentRestart||silentRestart||
               restartReason!=null||browserChanges!=null||usbConfirmed||confirmNvidiaBundle||confirmGHubBeforeMouse)
                return new("",kind,DateTimeOffset.UtcNow,"not-ready");
            if(NvidiaAppTermsBlock(a) is {} block)return new("",kind,DateTimeOffset.UtcNow,block);
        }
        if(MaintenanceJobs.UsbReconnect(kind)||MaintenanceJobs.KeyboardSupport(kind)){
            if(!usbConfirmed||origin!="admin-api"||color!=null||browserChanges!=null||LinuxStation(a))return new("",kind,DateTimeOffset.UtcNow,"not-ready");
            if(!ServiceOnline(a))return new("",kind,DateTimeOffset.UtcNow,"service-offline");
            if(a.ServiceVersion!=ReleaseVersion.Current)return new("",kind,DateTimeOffset.UtcNow,"old-service");
            if(kind==MaintenanceJobs.KeyboardInstall&&(!UcalReady(a)||PolicyPending(a,k=>k==kind)))
                return new("",kind,DateTimeOffset.UtcNow,"not-ready");
        }
        if(origin==GuestConnection.Origin){
            if(GuestConnection.Command(actor)!=kind||color!=null||LinuxStation(a)||!ServiceOnline(a)||!a.FixesReady||
                a.ServiceVersion!=ReleaseVersion.Current||!a.ApexNetworkReady||actor=="warp"&&!a.WarpFallbackReady)
                return new("",kind,DateTimeOffset.UtcNow,"not-ready");
        }
        if(BrowserAutomation.Command(kind)){
            if(origin!="admin-api"||LinuxStation(a)||color!=null)return new("",kind,DateTimeOffset.UtcNow,"not-ready");
            if(a.Snapshot?.AgentVersion!=ReleaseVersion.Current||!a.RemoteCommands)return new("",kind,DateTimeOffset.UtcNow,"old-agent");
            if(a.LastSeen is not {} contact||DateTimeOffset.UtcNow-contact>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline");
        }
        if(OpenRgbMachine.ColorJob(kind)){
            if(origin is not ("admin-api" or "telegram")||LinuxStation(a)||!PolicyRgbReady(a)||!MaintenanceJobs.Valid(kind,color))
                return new("",kind,DateTimeOffset.UtcNow,"not-ready");
            if(a.Snapshot?.Rgb?.PcLighting==null)return new("",kind,DateTimeOffset.UtcNow,"old-agent");
            if(OpenRgbMachine.RequiresRam(kind)){
                if(a.Snapshot.AgentVersion!=ReleaseVersion.Current)return new("",kind,DateTimeOffset.UtcNow,"old-agent");
                if(origin!="admin-api"||a.Snapshot.Rgb.PcLighting.Package!="ready")return new("",kind,DateTimeOffset.UtcNow,"not-ready");
            }
            if(a.Snapshot.Rgb.PcLighting.Package is "preparing" or "failed")return new("",kind,DateTimeOffset.UtcNow,"not-ready");
            if(a.LastSeen is not {} seen||DateTimeOffset.UtcNow-seen>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline");
        }
        if(MaintenanceJobs.MsiColor(kind)){
            if(origin is not ("admin-api" or "telegram")||LinuxStation(a)||!PolicyRgbReady(a)||!MaintenanceJobs.Valid(kind,color))
                return new("",kind,DateTimeOffset.UtcNow,"not-ready");
            if(a.Snapshot?.AgentVersion is not ("1.1.26" or "1.1.27" or "1.1.28" or "1.1.29" or "1.1.30" or "1.1.31" or "1.1.32" or "1.1.33" or "1.1.34" or "1.1.35" or "1.1.36" or "1.1.37" or "1.1.38" or "1.1.39" or "1.1.40" or "1.1.41")||a.Snapshot.Rgb?.SetupAvailable!=true)
                return new("",kind,DateTimeOffset.UtcNow,"old-agent");
        }
        if(MaintenanceJobs.KeyboardLight(kind)){
            if(origin!="admin-api"||browserChanges!=null||LinuxStation(a)||!PolicyRgbReady(a)||!MaintenanceJobs.Valid(kind,color))
                return new("",kind,DateTimeOffset.UtcNow,"not-ready");
            if(a.Snapshot?.AgentVersion!=ReleaseVersion.Current)return new("",kind,DateTimeOffset.UtcNow,"old-agent");
            if(a.LastSeen is not {} last||DateTimeOffset.UtcNow-last>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline");
        }
        if(MaintenanceJobs.LightingSetup(kind)){
            if(origin is not ("admin-api" or "telegram")||color!=null||LinuxStation(a)||!PolicyRgbReady(a))return new("",kind,DateTimeOffset.UtcNow,"not-ready");
            if(a.Snapshot?.Rgb?.SetupAvailable!=true)return new("",kind,DateTimeOffset.UtcNow,"old-agent");
            if(a.LastSeen is not {} last||DateTimeOffset.UtcNow-last>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline");
        }
        if(LinuxStation(a)&&kind.StartsWith("rgb-",StringComparison.Ordinal)){
            if(kind is not ("rgb-pc" or "rgb-mouse")||!PolicyRgbReady(a)||!MaintenanceJobs.Valid(kind,color))
                return new("",kind,DateTimeOffset.UtcNow,"not-ready");
            if(a.LastSeen is not {} seen||DateTimeOffset.UtcNow-seen>=TimeSpan.FromSeconds(45))
                return new("",kind,DateTimeOffset.UtcNow,"offline");
        }
        if(MaintenanceJobs.NetworkStop(kind)){
            if(origin!="admin-api")return new("",kind,DateTimeOffset.UtcNow,"not-ready");
            if(!ServiceOnline(a))return new("",kind,DateTimeOffset.UtcNow,"service-offline");
            if(a.ServiceVersion!=ReleaseVersion.Current)return new("",kind,DateTimeOffset.UtcNow,"old-service");
        }
        if(kind==MaintenanceJobs.Faceit){
            if(origin is not ("admin-api" or "telegram")||color!=null||LinuxStation(a)||!ServiceOnline(a))return new("",kind,DateTimeOffset.UtcNow,"not-ready");
            if(a.ServiceVersion!=ReleaseVersion.Current)return new("",kind,DateTimeOffset.UtcNow,"old-service");
        }
        if(kind==RgbSdkProvisioning.Command){
            if(origin!="admin-api"||color!=null||!ServiceOnline(a))return new("",kind,DateTimeOffset.UtcNow,"not-ready");
            if(!RgbSdkProvisioning.Supported(a.ServiceVersion))return new("",kind,DateTimeOffset.UtcNow,"old-service");
        }
        if(DesktopApps.Valid(kind)&&(origin!="admin-api"||!ServiceOnline(a)||!AppReady(a,kind)||color!=null))return new("",kind,DateTimeOffset.UtcNow,"not-ready");
        if(MaintenanceJobs.StartsZapret(kind)&&!ZapretAllowed(id))return new("",kind,DateTimeOffset.UtcNow,"region-blocked");
        if(BrowserModes.Command(kind)){if(!ServiceOnline(a)||!BrowserModes.Valid(a.BrowserModes))return new("",kind,DateTimeOffset.UtcNow,"old-service");if(!BrowserModes.ReadyForCommand(kind,a.BrowserModes))return new("",kind,DateTimeOffset.UtcNow,"not-ready");} if(kind=="update-steam"||LauncherWorkflow.FromKind(kind)!=null&&(origin!="admin-api"||!LauncherPilotAllowed(a,kind)))return new("",kind,DateTimeOffset.UtcNow,"not-ready"); var consent=MaintenanceJobs.Restart(kind)&&origin is ("admin-api" or "telegram")?(silentRestart?"silent":urgentRestart?"urgent":"ask"):null; if(consent=="ask"&&!a.RestartConsentReady)return new("",kind,DateTimeOffset.UtcNow,"old-service"); if(silentRestart&&(!a.RestartConsentReady||!Version.TryParse(a.ServiceVersion,out var serviceVersion)||serviceVersion<new Version(1,1,7)))return new("",kind,DateTimeOffset.UtcNow,"old-service"); if((silentRestart||urgentRestart)&&(consent is not ("urgent" or "silent")||origin!="admin-api"||string.IsNullOrWhiteSpace(restartReason)||restartReason.Length>200||restartReason.Any(char.IsControl)))return new("",kind,DateTimeOffset.UtcNow,"not-ready"); if(a.Jobs.Any(j=>j.State is "queued" or "delivered"))return new("",kind,DateTimeOffset.UtcNow,"busy"); if(kind==OpenRgbCommand.Kind){if(a.LastSeen is not {} rgbTime||DateTimeOffset.UtcNow-rgbTime>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline");if(!a.RemoteCommands&&(!PinConfigured(a)||!a.PinProtection||a.Snapshot?.MaintenanceAllowed!=true)||!OpenRgbCommand.Ready(a.Snapshot?.Rgb,color,DateTimeOffset.UtcNow))return new("",kind,DateTimeOffset.UtcNow,"old-agent");} if(MaintenanceJobs.SignalRgb(kind)){if(a.LastSeen is not {} rgbSeen||DateTimeOffset.UtcNow-rgbSeen>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline");if(!a.RemoteCommands&&(!PinConfigured(a)||!a.PinProtection||a.Snapshot?.MaintenanceAllowed!=true)||!SignalReady(a.Snapshot))return new("",kind,DateTimeOffset.UtcNow,"old-agent");} string? gameWindow=null; if(GameRecovery.Guide(kind)!=null){if(GameRecovery.UpdateGame(kind)!=null&&(origin!="admin-api"||!UpdateAllowed(a,kind)))return new("",kind,DateTimeOffset.UtcNow,"not-ready");if(a.Jobs.Any(GameRecoveryEvidence.NeedsReview))return new("",kind,DateTimeOffset.UtcNow,"review-required");gameWindow=GameMaintenanceWindow?.Invoke(id);if(gameWindow==null)return new("",kind,DateTimeOffset.UtcNow,"maintenance-blocked");if(a.LastSeen is not {} seenRecovery||DateTimeOffset.UtcNow-seenRecovery>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline");if(a.Snapshot?.GameRecoveryReady!=true||!a.RemoteCommands&&(!PinConfigured(a)||!a.PinProtection))return new("",kind,DateTimeOffset.UtcNow,"old-agent");} if(LauncherReview.Valid(kind)){if(a.LastSeen is not {} last||DateTimeOffset.UtcNow-last>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline");if(!LauncherReview.SupportsKind(kind,a.Snapshot?.AgentVersion))return new("",kind,DateTimeOffset.UtcNow,"old-agent");} if(kind=="agent-fullscreen") { if(a.LastSeen is not {} fullSeen || DateTimeOffset.UtcNow-fullSeen>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline");if(!MaintenanceJobs.SupportsFullscreen(a.Snapshot?.AgentVersion))return new("",kind,DateTimeOffset.UtcNow,"old-agent"); } if(kind=="device-test-local"){if(a.LastSeen is not {} seenLocal||DateTimeOffset.UtcNow-seenLocal>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline");if(a.Snapshot?.PeripheralHealthReady!=true||!a.RemoteCommands&&(!PinConfigured(a)||!a.PinProtection))return new("",kind,DateTimeOffset.UtcNow,"old-agent");} if(kind=="device-test") { if(a.LastSeen is not {} seen || DateTimeOffset.UtcNow-seen>=TimeSpan.FromSeconds(45))return new("",kind,DateTimeOffset.UtcNow,"offline"); if(!DeviceTests.Supports(a.Snapshot?.AgentVersion))return new("",kind,DateTimeOffset.UtcNow,"old-agent"); }
        var audit=waitForDesktop||confirmNvidiaBundle||confirmNvidiaAppTerms||BrowserAutomation.Command(kind)||OpenRgbMachine.ColorJob(kind)||kind is "update-ghub" or "rgb-pc" or "rgb-mouse" or RgbSdkProvisioning.Command or MaintenanceJobs.Faceit||
            MaintenanceJobs.UsbReconnect(kind)||MaintenanceJobs.KeyboardSupport(kind)||MaintenanceJobs.KeyboardLight(kind)||MaintenanceJobs.MsiColor(kind)||MaintenanceJobs.LightingSetup(kind)||MaintenanceJobs.NetworkFix(kind)||MaintenanceJobs.NetworkStop(kind)||
            MaintenanceJobs.Restart(kind)||LauncherWorkflow.FromKind(kind)!=null||DesktopApps.Valid(kind)||GameRecovery.UpdateGame(kind)!=null;
        var j=new Job(Guid.NewGuid().ToString("N"),kind,DateTimeOffset.UtcNow,Color:color,Origin:audit?origin:null,Actor:audit?actor:null,
            RestartConsent:consent,RestartReason:urgentRestart||silentRestart?restartReason:null,GameMaintenanceWindowId:gameWindow,BrowserChanges:browserChanges,
            ConfirmNvidiaBundle:confirmNvidiaBundle,ConfirmNvidiaAppTerms:confirmNvidiaAppTerms,
            WaitForDesktop:waitForDesktop,Progress:waitForDesktop?DesktopWaitProgress:null);
        if(waitForDesktop&&(!MaintenanceJobs.AuthorizedDesktopWait(j)||confirmGHubBeforeMouse||DesktopWaitBlock(a)!=null))
            return new("",kind,DateTimeOffset.UtcNow,"not-ready");
        if(confirmGHubBeforeMouse)j=PrepareMouse(a,j);
        a=Copy(a);a.Jobs.Add(j); TrimJobs(a.Jobs);Save(a);Changed?.Invoke();Queued?.Invoke(id,MaintenanceJobs.Privileged(j.Kind));return j; } }
    /// <summary>До выдачи отмена окончательная. После выдачи результат подтверждает только исполнитель.</summary>
    internal Job? CancelJob(string id,string jobId,string actor,bool active){
        lock(gate){
            var station=records.Find(x=>x.Id==id);
            if(station==null)return null;
            station=ExpiredCopy(station);
            var index=station.Jobs.FindIndex(j=>j.Id==jobId);
            if(index<0)return null;
            var job=station.Jobs[index];
            if(job.State=="queued")
                job=job with{State="cancelled",Result="Отменено администратором до доставки.",Progress=null,
                    Updated=DateTimeOffset.UtcNow,CancelledBy=actor};
            else if(job.State=="delivered"&&active&&!job.CancelRequested)
                job=job with{CancelRequested=true,CancelledBy=actor,Updated=DateTimeOffset.UtcNow};
            else return job;
            station=Copy(station);
            station.Jobs[index]=job;
            Save(station);
            Changed?.Invoke();
            if(job.CancelRequested)Queued?.Invoke(id,MaintenanceJobs.Privileged(job.Kind));
            return job;
        }
    }

    // Poll may deliberately withhold the payload (a paused client or one-shot launch).
    // Only the executing role receives the cancellation signal, never a second launch permit.
    internal string? PendingCancellation(string id,bool service){
        lock(gate)return records.Find(a=>a.Id==id)?.Jobs.Find(j=>j.State=="delivered"&&j.CancelRequested&&
            MaintenanceJobs.Privileged(j.Kind)==service)?.Id;
    }
    static bool Expire(AgentRecord a) { var changed=false; var now=DateTimeOffset.UtcNow; for(int i=0;i<a.Jobs.Count;i++){var j=a.Jobs[i]; if(MaintenanceJobs.Restart(j.Kind)&&j.State=="delivered"&&now-j.Created>TimeSpan.FromHours(24))a.Jobs[i]=j with {State="expired",Progress=null,Result="Нет подтверждения перезагрузки за 24 часа.",Updated=now}; else if(GameRecovery.Guide(j.Kind)!=null&&j.State=="delivered"&&now-(j.GameDeliveredAt??j.Created)>TimeSpan.FromMinutes(120))a.Jobs[i]=j with {State="expired",Progress=null,Result="Подтверждение команды не получено за 120 минут. Не повторять автоматически; проверьте состояние лаунчера и зафиксируйте итог.",Updated=now}; else if((j.State=="queued" || (j.State=="delivered" && !MaintenanceJobs.Privileged(j.Kind))) && now-j.Created>TimeSpan.FromMinutes(j.State=="delivered"?(j.Kind is "agent-fullscreen" or OpenRgbCommand.Kind?2:120):j.Kind==OpenRgbCommand.Kind?2:MaintenanceCommandCatalog.Find(j.Kind)?.QueueMinutes??30)) a.Jobs[i]=j with { State="expired", Progress=null,Result=j.State=="queued"?"Истёк срок доставки. Задание не передавалось.":"Истёк срок ожидания результата; фактическое выполнение не подтверждено. Проверьте ПК перед повтором.",Updated=now };
        if(j.CancelRequested&&a.Jobs[i].State=="expired")
            a.Jobs[i]=a.Jobs[i] with{CancelRequested=false,Result="Отмена не подтверждена. "+a.Jobs[i].Result};
        if(!ReferenceEquals(j,a.Jobs[i]))changed=true;} return changed; }
    /// <summary>Обновляет состояние станции и выдаёт подходящее задание её роли.</summary>
    /// <param name="id">ID предварительно авторизованной станции.</param>
    /// <param name="s">Необязательный снимок Agent.</param>
    /// <param name="service">Истина для Service, иначе Agent.</param>
    /// <param name="heartbeat">Необязательный отчёт возможностей и прогресса Service.</param>
    /// <param name="pause">Не выдавать новое задание при установленной паузе.</param>
    /// <param name="adminSession">Необязательный локальный PIN-сеанс Agent.</param>
    /// <param name="pinProtection">Поддержка защиты PIN.</param>
    /// <param name="stationTools">Поддержка локальных инструментов станции.</param>
    /// <returns>Доставляемое задание либо null. Доставка не означает успешное исполнение.</returns>
    public Job? Poll(string id,Snapshot? s,bool service,ServiceHeartbeat? heartbeat=null,bool pause=false,string? adminSession=null,bool pinProtection=false,bool stationTools=false,bool remoteCommands=false,bool fromServerHost=false,string? guestPermit=null) { lock(gate) { var i=records.FindIndex(a=>a.Id==id); if(i<0)return null; var a=records[i]; a=Copy(ExpiredCopy(a));
        // Reconfirm the server role on authenticated Service contact, including older registrations.
        if(service){
            var local=fromServerHost&&ServerName(a.Snapshot?.Machine??a.Name);
            if(a.ServerHost!=local){a=a with{ServerHost=local};Changed?.Invoke();}
        }
        // Legacy agents require a local grant. New agents isolate remote jobs from the admin UI.
        var sessionValid=!service&&PinStatus(id,adminSession).SessionValid;
        // A legacy service reports just a bool. New services must agree with their explicit worker status.
        var automationReady=heartbeat is {AutomationReady:true,AutomationStatus:null or "ready"};
        var automationStatus=heartbeat?.AutomationStatus switch{
            null=>null, "ready" when automationReady=>"ready",
            "on-demand" or "starting" or "recording" or "occupied" or "missing" or "provider-failed" or "claimed" or "studio" or "pending" or "stale" or "paused" or "unavailable"=>heartbeat.AutomationStatus,
            _=>"unavailable"
        };
        var interactiveReady=!service&&(remoteCommands||sessionValid);
        if(!service&&!remoteCommands&&PinConfigured(a)&&!sessionValid){if(s!=null)s=s with{MaintenanceAllowed=false};else if(a.Snapshot?.MaintenanceAllowed==true)s=a.Snapshot with{MaintenanceAllowed=false};}
        if((!service&&(a.PinProtection!=pinProtection||a.StationTools!=stationTools||a.RemoteCommands!=remoteCommands))||(s!=null && !SameSnapshot(a.Snapshot,s)) || (service && (a.ServiceVersion!=(heartbeat?.Version??"0.3.0")||a.AutomationReady!=automationReady||a.AutomationStatus!=automationStatus||a.AppsStatus!=DesktopApps.KnownStatus(heartbeat?.AppsStatus)||a.LauncherOpenReady!=(heartbeat?.LauncherOpenReady==true)||a.DesktopAppsReady!=(heartbeat?.DesktopAppsReady==true)||a.FirmwareRestartReady!=(heartbeat?.FirmwareRestartReady??false)||a.FixesReady!=(heartbeat?.FixesReady??false)||a.NetworkIssues!=heartbeat?.NetworkIssues||a.ApexNetworkReady!=(heartbeat?.ApexNetworkReady??false)||a.ZapretStageReady!=(heartbeat?.ZapretStageReady??false)||a.WarpFallbackReady!=(heartbeat is {CombinedNetworkReady:true,ApexNetworkReady:true,WarpFallbackReady:true})||a.WindowsHealthReady!=(heartbeat?.WindowsHealthReady??false)||a.WindowsServicingReady!=(heartbeat?.WindowsServicingReady??false)||a.StorageHealthReady!=(heartbeat?.StorageHealthReady??false)||a.BootHealthReady!=(heartbeat?.BootHealthReady??false)||a.GameNetworkReady!=(heartbeat?.GameNetworkReady??false)||a.BrowserRollbackReady!=(heartbeat?.BrowserRollbackReady??false)||a.Updater!=(UpdaterObservation.Valid(heartbeat?.Updater)?heartbeat!.Updater:null))))Changed?.Invoke();
        a=service?a with { ServiceLastSeen=DateTimeOffset.UtcNow, ServiceVersion=heartbeat?.Version??"0.3.0", AutomationReady=automationReady, AutomationStatus=automationStatus,AppsStatus=DesktopApps.KnownStatus(heartbeat?.AppsStatus),LauncherOpenReady=heartbeat?.LauncherOpenReady==true,DesktopAppsReady=heartbeat?.DesktopAppsReady==true,FirmwareRestartReady=heartbeat?.FirmwareRestartReady??false, FixesReady=heartbeat?.FixesReady??false, NetworkIssues=heartbeat?.NetworkIssues,ApexNetworkReady=heartbeat?.ApexNetworkReady??false,ZapretStageReady=heartbeat?.ZapretStageReady??false,WarpFallbackReady=heartbeat is {CombinedNetworkReady:true,ApexNetworkReady:true,WarpFallbackReady:true},WindowsHealthReady=heartbeat?.WindowsHealthReady??false,WindowsServicingReady=heartbeat?.WindowsServicingReady??false,StorageHealthReady=heartbeat?.StorageHealthReady??false,BootHealthReady=heartbeat?.BootHealthReady??false,GameNetworkReady=heartbeat?.GameNetworkReady??false,BrowserRollbackReady=heartbeat?.BrowserRollbackReady??false,RestartConsentReady=heartbeat?.RestartConsentReady??false,LauncherWorkflowReady=heartbeat?.LauncherWorkflowReady??false,BrowserModes=BrowserModes.Valid(heartbeat?.BrowserModes)?heartbeat!.BrowserModes:null,Updater=UpdaterObservation.Valid(heartbeat?.Updater)?heartbeat!.Updater:null }:a with { LastSeen=DateTimeOffset.UtcNow,Snapshot=s??a.Snapshot,PinProtection=pinProtection,StationTools=stationTools,RemoteCommands=remoteCommands }; if(pause){Save(a);return null;}
        a=DispatchPolicy(a,service);
        var n=a.Jobs.FindIndex(j=>j.State=="delivered" && MaintenanceJobs.Privileged(j.Kind)==service); if(service&&n>=0&&heartbeat?.JobId==a.Jobs[n].Id&&heartbeat.Progress!=null&&a.Jobs[n].Progress!=heartbeat.Progress){a.Jobs[n]=a.Jobs[n] with { Progress=heartbeat.Progress };Changed?.Invoke();} Job? job=n>=0?a.Jobs[n]:null; if(job!=null&&service&&job.Kind==MaintenanceJobs.BrowserRollback&&heartbeat?.BrowserRollbackReady!=true){Save(a);return null;} if(job!=null&&service&&MaintenanceJobs.GameNetwork(job.Kind)&&heartbeat?.GameNetworkReady!=true){Save(a);return null;} if(job!=null&&service&&MaintenanceJobs.BootHealth(job.Kind)&&heartbeat?.BootHealthReady!=true){Save(a);return null;} if(job!=null&&service&&MaintenanceJobs.StorageHealth(job.Kind)&&heartbeat?.StorageHealthReady!=true){Save(a);return null;} if(job!=null&&service&&MaintenanceJobs.Servicing(job.Kind)&&heartbeat?.WindowsServicingReady!=true){Save(a);return null;} if(job!=null&&service&&MaintenanceJobs.WindowsHealth(job.Kind)&&heartbeat?.WindowsHealthReady!=true){Save(a);return null;} if(job!=null&&service&&MaintenanceJobs.PackageStage(job.Kind)&&heartbeat?.ZapretStageReady!=true){Save(a);return null;} if(job!=null&&service&&MaintenanceJobs.Fix(job.Kind)&&heartbeat?.FixesReady!=true){Save(a);return null;} if(job!=null&&service&&job.Kind=="update-steam"&&!MaintenanceJobs.SupportsSteamUpdate(heartbeat?.Version)){Save(a);return null;} if(job!=null&&service&&job.RestartConsent=="ask"&&heartbeat?.RestartConsentReady!=true){Save(a);return null;} if(job!=null&&service&&MaintenanceJobs.Restart(job.Kind)&&!MaintenanceJobs.SupportsRestart(heartbeat?.Version)){Save(a);return null;} if(job!=null&&service&&job.Kind=="update-software-scan"&&!MaintenanceJobs.SupportsSoftwareRefresh(heartbeat?.Version)){Save(a);return null;} if(job!=null&&service&&job.Kind.StartsWith("update-")&&!ReleaseVersion.ServiceCompatible(heartbeat?.Version)){Save(a);return null;} n=a.Jobs.FindIndex(j=>j.State=="queued" && MaintenanceJobs.Privileged(j.Kind)==service);
        if(job==null&&n>=0&&a.Jobs[n].WaitForDesktop&&HoldDesktopWait(a,n,service)){
            Save(a);return null;
        }
        if((job??(n>=0?a.Jobs[n]:null)) is {ConfirmNvidiaAppTerms:true} appTerms&&
            (!service||!MaintenanceJobs.AuthorizedNvidiaAppTerms(appTerms)||NvidiaAppTermsBlock(a)!=null)){
            if(job==null){
                a.Jobs[n]=appTerms with{State="declined",Result="Подтверждение NVIDIA App недоступно. Проверьте версии службы и агента и доступность ПК.",Updated=DateTimeOffset.UtcNow};
                Changed?.Invoke();
            }
            Save(a);return null;
        }
        if(service&&(job??(n>=0?a.Jobs[n]:null)) is {MouseAfterGHub:not null} hub&&
           (!MouseContinuation.Authorized(hub)||a.ServiceVersion!=ReleaseVersion.Current||job==null&&!MouseUpdateReady(a))){
            // A downgraded Service would ignore the continuation and could start a full installer.
            if(job==null){
                a.Jobs[n]=hub with{State="declined",Result="Условия для обновления G HUB изменились. Проверьте версии службы и агента и доступ к рабочему столу.",Updated=DateTimeOffset.UtcNow};
                Changed?.Invoke();
            }
            Save(a);return null;
        }
        if(!service&&(job??(n>=0?a.Jobs[n]:null)) is {} keyboard&&MaintenanceJobs.KeyboardLight(keyboard.Kind)&&
            (keyboard.Origin!="admin-api"||!MaintenanceJobs.Valid(keyboard.Kind,keyboard.Color)||LinuxStation(a)||
             a.Snapshot?.AgentVersion!=ReleaseVersion.Current||!PolicyRgbReady(a))){
            if(job==null&&n>=0)a.Jobs[n]=a.Jobs[n] with{State="declined",Result="Для управления клавиатурой нужен актуальный агент Windows и разрешение на подсветку.",Updated=DateTimeOffset.UtcNow};
            Save(a);Changed?.Invoke();return null;
        }
        if(!service&&(job??(n>=0?a.Jobs[n]:null)) is {} openColor&&OpenRgbMachine.ColorJob(openColor.Kind)&&
            (LinuxStation(a)||a.Snapshot?.Rgb?.PcLighting==null||
             OpenRgbMachine.RequiresRam(openColor.Kind)&&(openColor.Origin!="admin-api"||a.Snapshot.AgentVersion!=ReleaseVersion.Current||
                a.Snapshot.Rgb.PcLighting.Package!="ready"))){
            if(job==null&&n>=0)a.Jobs[n]=a.Jobs[n] with{State="declined",Result="Агент не поддерживает переключение OpenRGB.",Updated=DateTimeOffset.UtcNow};
            Save(a);Changed?.Invoke();return null;
        }
        if(!service&&MaintenanceJobs.MsiColor(job?.Kind??(n>=0?a.Jobs[n].Kind:null))&&
           (LinuxStation(a)||a.Snapshot?.AgentVersion is not ("1.1.26" or "1.1.27" or "1.1.28" or "1.1.29" or "1.1.30" or "1.1.31" or "1.1.32" or "1.1.33" or "1.1.34" or "1.1.35" or "1.1.36" or "1.1.37" or "1.1.38" or "1.1.39" or "1.1.40" or "1.1.41")||a.Snapshot.Rgb?.SetupAvailable!=true)){
            if(job==null&&n>=0)a.Jobs[n]=a.Jobs[n] with{State="declined",Result="Агент не поддерживает управление MSI Center.",Updated=DateTimeOffset.UtcNow};
            Save(a);Changed?.Invoke();return null;
        }
        // An older Linux agent may reconnect while a colour change is pending.
        if(!service&&LinuxStation(a)&&!PolicyRgbReady(a)&&(job?.Kind??(n>=0?a.Jobs[n].Kind:null)) is "rgb-pc" or "rgb-mouse"){
            if(job==null&&n>=0){
                a.Jobs[n]=a.Jobs[n] with{State="declined",Result="Агент Linux не поддерживает команды OpenRGB.",Updated=DateTimeOffset.UtcNow};
                Save(a);Changed?.Invoke();
            }else Save(a);
            return null;
        }
        if(service&&(job??(n>=0?a.Jobs[n]:null)) is {Origin:GuestConnection.Origin} guestJob&&
            (guestJob.Id!=guestPermit||!GuestConnection.Valid(guestJob)||a.ServiceVersion!=ReleaseVersion.Current||
             job==null&&DateTimeOffset.UtcNow-guestJob.Created>TimeSpan.FromSeconds(15))){
            if(job==null){a.Jobs[n]=guestJob with{State="declined",Result="Гостевой доступ к сети больше не подтверждён.",Updated=DateTimeOffset.UtcNow};Changed?.Invoke();}
            Save(a);return null;
        }
        // A station can change its public address between request and dispatch.
        // Do not redeliver a blocked command or relabel work that may be running.
        if(MaintenanceJobs.StartsZapret(job?.Kind??(n>=0?a.Jobs[n].Kind:null))&&!ZapretAllowed(id)){
            if(job==null&&n>=0){
                a.Jobs[n]=a.Jobs[n] with{State="declined",Result="Запуск Zapret отклонён. Для текущего внешнего IP не подтверждён регион Россия.",Updated=DateTimeOffset.UtcNow};
                Save(a);Changed?.Invoke();
            }else Save(a);
            return null;
        }
        if(service&&(job??(n>=0?a.Jobs[n]:null)) is {} usb&&(MaintenanceJobs.UsbReconnect(usb.Kind)||MaintenanceJobs.KeyboardSupport(usb.Kind))&&
           (a.ServiceVersion!=ReleaseVersion.Current||LinuxStation(a)||usb.Origin!="admin-api"||
            usb.Kind==MaintenanceJobs.KeyboardInstall&&job==null&&!UcalReady(a)||
            usb.Color!=null||usb.BrowserChanges!=null||usb.RestartConsent!=null||usb.RestartReason!=null)){
            // A delivered job may already be executing. Withhold it without rewriting the result.
            if(job==null){
                a.Jobs[n]=usb with{State="declined",Result="Для обслуживания устройства нужны подтверждение администратора и актуальная служба F5 для Windows.",Updated=DateTimeOffset.UtcNow};
                Changed?.Invoke();
            }
            Save(a);return null;
        }
        if(service&&a.ServiceVersion!=ReleaseVersion.Current&&(job?.Kind??(n>=0?a.Jobs[n].Kind:null))==MaintenanceJobs.Faceit){
            if(job==null&&n>=0)a.Jobs[n]=a.Jobs[n] with{State="declined",Result="Для FACEIT AC требуется актуальная служба F5.",Updated=DateTimeOffset.UtcNow};
            Save(a);Changed?.Invoke();return null;
        }
        if(service&&a.ServiceVersion!=ReleaseVersion.Current&&MaintenanceJobs.NetworkStop(job?.Kind??(n>=0?a.Jobs[n].Kind:null))){
            if(job==null&&n>=0){
                a.Jobs[n]=a.Jobs[n] with{State="declined",Result="Для остановки требуется актуальная служба F5.",Updated=DateTimeOffset.UtcNow};
                Save(a);Changed?.Invoke();
            }else Save(a);
            return null;
        }
        if(service&&!RgbSdkProvisioning.Supported(a.ServiceVersion)){
            if(job?.Kind==RgbSdkProvisioning.Command){Save(a);return null;}
            if(job==null&&n>=0&&a.Jobs[n].Kind==RgbSdkProvisioning.Command){
                a.Jobs[n]=a.Jobs[n] with{State="declined",Result="Для загрузки SDK требуется Service 1.1.16.",Updated=DateTimeOffset.UtcNow};
                Save(a);Changed?.Invoke();return null;
            }
        }
        if(job==null&&n>=0&&DesktopApps.Valid(a.Jobs[n].Kind)&&(!AppReady(a,a.Jobs[n].Kind)||!DesktopApps.Allowed(a.Jobs[n]))){
            a.Jobs[n]=a.Jobs[n] with{State="declined",Result="Станция больше не готова к запуску приложения.",Updated=DateTimeOffset.UtcNow};Save(a);return null;
        }
        if(job==null&&n>=0&&service&&MaintenanceJobs.NeedsAutomation(a.Jobs[n].Kind)&&
           a.Jobs[n].MouseAfterGHub==null&&!CanAutomate(a)){
            a.Jobs[n]=a.Jobs[n] with{State="declined",Result="FlaUI Worker потерял готовность до передачи задания. Проверьте состояние на ПК и повторите запуск.",Updated=DateTimeOffset.UtcNow};
            Save(a);Changed?.Invoke();return null;
        }
        if(job==null&&n>=0&&a.Jobs[n].Kind==BrowserModes.OverrideCommand&&!BrowserModes.CanOverride(a.BrowserModes,a.Jobs[n].BrowserChanges)){Save(a);return null;}
        if(job==null&&n>=0&&BrowserModes.Command(a.Jobs[n].Kind)&&!BrowserModes.ReadyForCommand(a.Jobs[n].Kind,a.BrowserModes)){Save(a);return null;}
        if(job==null&&n>=0&&(a.Jobs[n].Kind=="update-steam"||LauncherWorkflow.FromKind(a.Jobs[n].Kind)!=null&&(!LauncherPilotAllowed(a,a.Jobs[n].Kind)||a.Jobs[n].Origin!="admin-api"))){
            a.Jobs[n]=a.Jobs[n] with{State="declined",Result="Допуск пилота обслуживания лаунчера больше не подтверждён.",Updated=DateTimeOffset.UtcNow};Save(a);Changed?.Invoke();return null;
        }
        // GameRecovery is at-most-once dispatch: a lost response is ambiguous, never retry an external action.
        if(job!=null&&GameRecovery.Guide(job.Kind)!=null){Save(a);return null;} if(job==null&&n>=0&&GameRecovery.Guide(a.Jobs[n].Kind)!=null&&(!GameWindowValid(id,a.Jobs[n])||!UpdateAllowed(a,a.Jobs[n].Kind))){a.Jobs[n]=a.Jobs[n] with{State="declined",Result="Окно обслуживания или свежее наблюдение игры больше не подтверждены. Требуется новое решение оператора.",Updated=DateTimeOffset.UtcNow};Save(a);Changed?.Invoke();return null;} if(service&&n>=0&&a.Jobs[n].RestartConsent=="silent"&&(heartbeat?.RestartConsentReady!=true||!Version.TryParse(heartbeat.Version,out var restartVersion)||restartVersion<new Version(1,1,7))){
            a.Jobs[n]=a.Jobs[n] with{State="declined",Result="Для перезагрузки без уведомления требуется Service 1.1.7.",Updated=DateTimeOffset.UtcNow};
            Save(a);Changed?.Invoke();return null;
        } if(job==null&&n>=0&&a.Jobs[n].RestartConsent=="ask"&&heartbeat?.RestartConsentReady!=true){a.Jobs[n]=a.Jobs[n] with{State="declined",Result="Служба не поддерживает диалог согласования. Обновите службу или отдельно подтвердите срочную перезагрузку.",Updated=DateTimeOffset.UtcNow};Save(a);Changed?.Invoke();return null;} if(job!=null&&job.Kind=="device-test-local"&&((s??a.Snapshot)?.PeripheralHealthReady!=true||!interactiveReady)){Save(a);return null;} if(job!=null&&job.Kind==OpenRgbCommand.Kind&&(!OpenRgbCommand.Ready(a.Snapshot?.Rgb,job.Color,DateTimeOffset.UtcNow)||!remoteCommands&&(a.Snapshot?.MaintenanceAllowed!=true||!sessionValid))){Save(a);return null;} if(job!=null&&MaintenanceJobs.SignalRgb(job.Kind)&&(!SignalReady(a.Snapshot)||!remoteCommands&&(a.Snapshot?.MaintenanceAllowed!=true||!sessionValid))){Save(a);return null;} if(job!=null&&GameRecovery.Guide(job.Kind)!=null&&((s??a.Snapshot)?.GameRecoveryReady!=true||!interactiveReady)){Save(a);return null;} if(job!=null&&LauncherReview.Valid(job.Kind)&&!LauncherReview.SupportsKind(job.Kind,(s??a.Snapshot)?.AgentVersion)){Save(a);return null;} if(job!=null&&job.Kind=="agent-fullscreen"&&!MaintenanceJobs.SupportsFullscreen((s??a.Snapshot)?.AgentVersion)){Save(a);return null;} if(job==null && n>=0 && (a.Jobs[n].Kind!="device-test-local"||((s??a.Snapshot)?.PeripheralHealthReady==true&&interactiveReady)) && (a.Jobs[n].Kind!="agent-fullscreen"||MaintenanceJobs.SupportsFullscreen((s??a.Snapshot)?.AgentVersion)) && (a.Jobs[n].Kind!=OpenRgbCommand.Kind||(OpenRgbCommand.Ready(a.Snapshot?.Rgb,a.Jobs[n].Color,DateTimeOffset.UtcNow)&&(remoteCommands||a.Snapshot?.MaintenanceAllowed==true&&sessionValid))) && (!MaintenanceJobs.SignalRgb(a.Jobs[n].Kind)||(SignalReady(a.Snapshot)&&(remoteCommands||a.Snapshot?.MaintenanceAllowed==true&&sessionValid))) && (GameRecovery.Guide(a.Jobs[n].Kind)==null||((s??a.Snapshot)?.GameRecoveryReady==true&&interactiveReady)) && (!LauncherReview.Valid(a.Jobs[n].Kind)||LauncherReview.SupportsKind(a.Jobs[n].Kind,(s??a.Snapshot)?.AgentVersion)) && (!service||!a.Jobs[n].Kind.StartsWith("update-")||ReleaseVersion.ServiceCompatible(heartbeat?.Version)) && (a.Jobs[n].Kind!="update-software-scan"||MaintenanceJobs.SupportsSoftwareRefresh(heartbeat?.Version)) && (!MaintenanceJobs.Fix(a.Jobs[n].Kind)||heartbeat?.FixesReady==true) && (a.Jobs[n].Kind!=MaintenanceJobs.BrowserRollback||heartbeat?.BrowserRollbackReady==true) && (!MaintenanceJobs.GameNetwork(a.Jobs[n].Kind)||heartbeat?.GameNetworkReady==true) && (!MaintenanceJobs.BootHealth(a.Jobs[n].Kind)||heartbeat?.BootHealthReady==true) && (!MaintenanceJobs.StorageHealth(a.Jobs[n].Kind)||heartbeat?.StorageHealthReady==true) && (!MaintenanceJobs.Servicing(a.Jobs[n].Kind)||heartbeat?.WindowsServicingReady==true) && (!MaintenanceJobs.WindowsHealth(a.Jobs[n].Kind)||heartbeat?.WindowsHealthReady==true) && (!MaintenanceJobs.ZapretNetworkFix(a.Jobs[n].Kind)||heartbeat?.ApexNetworkReady==true) && (!MaintenanceJobs.WarpFix(a.Jobs[n].Kind)||a.WarpFallbackReady) && (!MaintenanceJobs.PackageStage(a.Jobs[n].Kind)||heartbeat?.ZapretStageReady==true) && (a.Jobs[n].Kind!="update-steam"||MaintenanceJobs.SupportsSteamUpdate(heartbeat?.Version)) && (!MaintenanceJobs.Restart(a.Jobs[n].Kind)||MaintenanceJobs.SupportsRestart(heartbeat?.Version)) && (a.Jobs[n].Kind!="restart-firmware"||heartbeat?.FirmwareRestartReady==true)) { job=a.Jobs[n] with { State="delivered",Updated=DateTimeOffset.UtcNow,GameDeliveredAt=GameRecovery.Guide(a.Jobs[n].Kind)!=null?DateTimeOffset.UtcNow:null }; a.Jobs[n]=job;Changed?.Invoke(); } Save(a); return job; } }
    /// <summary>Сохраняет явный локальный отчёт периферии с действующим PIN-сеансом, без повторного запуска теста.</summary>
    internal bool SaveLocalPeripheralReport(string id,LocalPeripheralReport report){lock(gate){var a=records.Find(x=>x.Id==id);var r=report.Result;if(a==null||r==null||!Guid.TryParseExact(report.Id,"N",out _)||!PinStatus(id,report.Session).SessionValid||!a.PinProtection||r.State!="completed"||r.Summary!=DiagnosticFindings.PeripheralIssue&&r.Summary!=DiagnosticFindings.PeripheralNoIssue||r.Findings==null||!DiagnosticFindings.Valid("device-test-local",r.Findings)||!DiagnosticFindings.ValidNote("device-test-local",r)||r.Summary==DiagnosticFindings.PeripheralNoIssue&&r.Findings.Any(f=>f.State=="attention"))return false;var existing=a.Jobs.FirstOrDefault(j=>j.Id==report.Id);if(existing!=null)return existing.Kind=="device-test-local"&&existing.Origin=="local-pin"&&existing.State==r.State&&existing.Result==r.Summary&&existing.OperatorNote==r.OperatorNote&&(existing.Findings??[]).SequenceEqual(r.Findings);a=Copy(ExpiredCopy(a));if(a.Jobs.Any(j=>j.State is "queued" or "delivered"))return false;var now=DateTimeOffset.UtcNow;a.Jobs.Add(new(report.Id,"device-test-local",now,"completed",r.Summary,now,Findings:r.Findings,Origin:"local-pin",OperatorNote:r.OperatorNote));while(a.Jobs.Count>100)a.Jobs.RemoveAt(0);Save(a);Changed?.Invoke();return true;}}
    /// <summary>Сохраняет терминальный результат доставленного задания соответствующей роли.</summary>
    /// <param name="id">ID авторизованной станции.</param>
    /// <param name="jobId">ID задания.</param>
    /// <param name="r">Проверенный результат и допустимые диагностические признаки.</param>
    /// <param name="service">Признак роли Service.</param>
    /// <returns>Истина при сохранении или совпадении уже принятого результата; ложь при конфликте, неверной роли или состоянии.</returns>
    public bool Complete(string id,string jobId,JobResult r,bool service) { lock(gate) {
        var a=records.Find(a=>a.Id==id);
        if(a==null)return false;
        a=ExpiredCopy(a);
        var i=a.Jobs.FindIndex(j=>j.Id==jobId);
        if(i<0)return false;
        var job=a.Jobs[i];
        if(MaintenanceJobs.Privileged(job.Kind)!=service||r.State=="cancelled"&&!job.CancelRequested||
           !DiagnosticFindings.ValidNote(job.Kind,r)||!DiagnosticFindings.Valid(job.Kind,r.Findings)||
           r.Findings!=null&&!service&&job.Kind!="device-test-local"||
           r.Findings!=null&&job.Kind=="device-test-local"&&(r.State!="completed"||
               r.Summary!=DiagnosticFindings.PeripheralIssue&&r.Summary!=DiagnosticFindings.PeripheralNoIssue||
               r.Summary==DiagnosticFindings.PeripheralNoIssue&&r.Findings.Any(f=>f.State=="attention"))||
           r.State!="completed"&&r.Findings?.Any(f=>f.State!="unknown")==true)return false;
        if(job.State==r.State&&job.Result==r.Summary&&job.OperatorNote==r.OperatorNote&&
            (job.Findings??[]).SequenceEqual(r.Findings??[]))return true;
        if(job.State!="delivered")return false;
        // A real success or failure can race the request. Keep the initiator in the audit trail.
        // Confirmed cancellations retain the flag to distinguish retries from never-delivered work.
        a=Copy(a);
        a.Jobs[i]=job with{State=r.State,Result=r.Summary,Findings=r.Findings,OperatorNote=r.OperatorNote,
            CancelRequested=r.State=="cancelled",Progress=null,Updated=DateTimeOffset.UtcNow};
        var done=a.Jobs[i];
        if(!LinuxStation(a)&&done is {State:"completed",Origin:"admin-api" or "telegram"}&&
           (OpenRgbMachine.ColorJob(done.Kind)||MaintenanceJobs.MsiColor(done.Kind)||done.Kind is "rgb-pc" or "rgb-mouse")&&MaintenanceJobs.Valid(done.Kind,done.Color)){
            var targets=a.DesiredRgb??new RgbTargets();
            if(done.Kind=="rgb-mouse")targets=targets with{Mouse=done.Color};
            if(OpenRgbMachine.PcWritten(done.Kind,r.Summary)||done.Kind is "rgb-pc" or MaintenanceJobs.MsiBoard or MaintenanceJobs.MsiBoth)targets=targets with{Pc=done.Color};
            if(OpenRgbMachine.RamWritten(done.Kind,r.Summary)||done.Kind is MaintenanceJobs.MsiRam or MaintenanceJobs.MsiBoth||done.Kind=="rgb-pc"&&r.Summary.StartsWith("MSI Center · MB и DRAM ·",StringComparison.Ordinal))
                targets=targets with{Dram=done.Color};
            a=a with{DesiredRgb=targets};
        }
        var mouseQueued=ContinueMouse(a,job,done);
        Save(a);Changed?.Invoke();if(mouseQueued)Queued?.Invoke(id,false);return true; } }
}
