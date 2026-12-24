using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
using Microsoft.Data.Sqlite;

// Persistent planning reservations; the optional one-shot pilot grant is scoped to an active single-station wave.
internal sealed class GameUpdateReservations(Database db){
    const string Key="game-update-plans:v1";
    internal sealed record SaveRequest(GameUpdatePlanner.Request Request,bool Confirm);
    internal sealed record ClaimRequest(int Wave,bool Confirm);
    internal sealed record ReleaseRequest(string ReservationId,bool Confirm);
    internal sealed record ScanRequest(string RunId,string StationId,bool Confirm);
    internal sealed record StartRequest(string ReservationId,bool Confirm);
    internal sealed record ReviewRequest(string RunId,string StationId,string Outcome,string Note,bool Confirm);
    internal sealed record StationReview(string StationId,string Outcome,string Note,string Actor,DateTimeOffset At,string? ObservedBuild,DateTimeOffset? ReportAt,string? ScanJobId=null);
    internal sealed record PilotAttempt(string StationId,DateTimeOffset At);
    internal sealed record WaveRun(string Id,int Wave,string[] StationIds,DateTimeOffset Started,string Actor,StationReview[] Reviews,DateTimeOffset? Closed=null,PilotAttempt? Pilot=null);
    internal sealed record Reservation(string Id,int Wave,string[] StationIds,int BudgetMbps,DateTimeOffset Until,string Actor);
    internal sealed record Saved(string Id,string Club,DateTimeOffset Created,string Actor,GameUpdatePlanner.Request Request,GameUpdatePlanner.Plan Plan,Reservation? Active=null,WaveRun[]? Runs=null);
    sealed record State(Saved[] Plans);
    static State Load(SqliteConnection c,SqliteTransaction? t)=>EquipmentHistory.Read<State>(c,t,Key)??new([]);
    static bool SameClub(string a,string b)=>string.Equals(a.Trim(),b.Trim(),StringComparison.OrdinalIgnoreCase);
    static bool Actor(string actor)=>!string.IsNullOrWhiteSpace(actor)&&actor.Length<=128;
    static WaveRun? Running(Saved p)=>(p.Runs??[]).FirstOrDefault(r=>r.Closed==null);
    static bool PriorWavesPassed(Saved p,int wave)=>p.Plan.Stations.Where(r=>r.Wave.HasValue&&r.Wave.Value<wave).Select(r=>r.Wave!.Value).Distinct().All(w=>
        (p.Runs??[]).Any(r=>r.Wave==w&&r.Closed!=null&&r.Reviews.Length==r.StationIds.Length&&r.Reviews.All(v=>v.Outcome=="matches-reference")));
    static bool AvailableWave(Saved p,int wave)=>!(p.Runs??[]).Any(r=>r.Wave==wave)&&PriorWavesPassed(p,wave);
    static bool SameWave(Saved p,int wave,GameUpdatePlanner.Plan current){
        if(current.ExecutionSupported||current.Game!=p.Request.Game||current.ReferenceBuild!=p.Plan.ReferenceBuild||
            current.Stations.Any(x=>!SameClub(x.Club,p.Club)))return false;
        var rows=p.Plan.Stations.Where(r=>r.Wave==wave).ToArray();
        return rows.Length>0&&rows.Length<=current.WaveCapacity&&rows.All(r=>r.ProductId!=null&&r.BuildVersion!=null&&
            current.Stations.Any(c=>c.Id==r.Id&&c.State=="candidate"&&c.ProductId==r.ProductId&&c.BuildVersion==r.BuildVersion&&c.InstallDrive==r.InstallDrive));
    }
    static Saved Current(Saved p,DateTimeOffset now)=>p.Active is {} a&&a.Until<=now?p with{Active=null}:p;
    internal Saved[] Read(DateTimeOffset now){
        using var c=db.Open();return Load(c,null).Plans.Select(p=>Current(p,now)).OrderByDescending(p=>p.Created).ToArray();
    }
    internal Saved? Find(string id,DateTimeOffset now)=>Read(now).FirstOrDefault(p=>p.Id==id);
    internal Saved? Save(GameUpdatePlanner.Request request,GameUpdatePlanner.Plan plan,string actor,DateTimeOffset now){
        if(!Actor(actor)||!GameUpdatePlanner.Valid(request)||plan.ExecutionSupported||plan.Game!=request.Game||plan.Eligible==0||plan.At>now||now-plan.At>TimeSpan.FromSeconds(15)||plan.Stations.Length!=request.AgentIds.Length||plan.Stations.Select(r=>r.Club).Distinct(StringComparer.Ordinal).Count()!=1)return null;
        using var c=db.Open();using var t=c.BeginTransaction();
        var plans=Load(c,t).Plans.Select(p=>Current(p,now)).ToList();
        if(plans.Count>=50)return null;
        var saved=new Saved(Guid.NewGuid().ToString("N"),plan.Stations[0].Club,now,actor,request,plan);
        plans.Add(saved);Database.Put(c,t,"settings",Key,Database.Json(new State(plans.ToArray())));t.Commit();return saved;
    }
    internal Saved? Claim(string id,int wave,GameUpdatePlanner.Plan current,string actor,DateTimeOffset now){
        if(wave<1||!Actor(actor)||current.ExecutionSupported||current.At>now||now-current.At>TimeSpan.FromSeconds(15))return null;
        using var c=db.Open();using var t=c.BeginTransaction();var plans=Load(c,t).Plans.Select(p=>Current(p,now)).ToArray();
        int i=Array.FindIndex(plans,p=>p.Id==id);if(i<0)return null;var p=plans[i];
        if(plans.Any(x=>SameClub(x.Club,p.Club)&&(x.Active!=null||Running(x)!=null))||!AvailableWave(p,wave)||!SameWave(p,wave,current))return null;
        var rows=p.Plan.Stations.Where(r=>r.Wave==wave).ToArray();
        if(rows.Length==0||rows.Length>current.WaveCapacity||rows.Any(r=>r.ProductId==null||r.BuildVersion==null||
            !current.Stations.Any(c=>c.Id==r.Id&&c.State=="candidate"&&c.ProductId==r.ProductId&&c.BuildVersion==r.BuildVersion&&c.InstallDrive==r.InstallDrive)))return null;
        // Reserve only planning capacity. Expiry never indicates a launcher stopped.
        var lease=new Reservation(Guid.NewGuid().ToString("N"),wave,rows.Select(r=>r.Id).ToArray(),rows.Length*p.Request.PerStationMbps,now.AddMinutes(5),actor);
        plans[i]=p with{Active=lease};Database.Put(c,t,"settings",Key,Database.Json(new State(plans)));t.Commit();return plans[i];
    }
    internal Saved? Start(string id,StartRequest req,GameUpdatePlanner.Plan current,string actor,DateTimeOffset now){
        if(!req.Confirm||!Actor(actor)||current.At>now||now-current.At>TimeSpan.FromSeconds(15))return null;
        using var c=db.Open();using var t=c.BeginTransaction();var plans=Load(c,t).Plans.Select(p=>Current(p,now)).ToArray();
        int i=Array.FindIndex(plans,p=>p.Id==id);if(i<0)return null;var p=plans[i];
        if(p.Active is not {} a||a.Id!=req.ReservationId||!AvailableWave(p,a.Wave)||!SameWave(p,a.Wave,current)||
            plans.Any(x=>SameClub(x.Club,p.Club)&&Running(x)!=null)||
            p.Request.ReferenceStationId==null||p.Plan.ReferenceBuild==null||p.Request.MinFreeGiB==null||!p.Request.UseObservedLoad||
            current.Stations.Where(x=>a.StationIds.Contains(x.Id)).Any(x=>x.StorageState!="meets-threshold"||x.InstallDrive==null))return null;
        var run=new WaveRun(Guid.NewGuid().ToString("N"),a.Wave,a.StationIds,now,actor,[]);
        plans[i]=p with{Active=null,Runs=[..(p.Runs??[]),run]};
        Database.Put(c,t,"settings",Key,Database.Json(new State(plans)));t.Commit();return plans[i];
    }
    // Consumed before handing permission to UIA. A lost reply never permits a replay.
    internal bool ClaimPilot(string planId,string runId,string station,GameUpdatePlanner.Plan current,DateTimeOffset now){
        if(current.At>now||now-current.At>TimeSpan.FromSeconds(15))return false;
        using var c=db.Open();using var t=c.BeginTransaction();var plans=Load(c,t).Plans.Select(p=>Current(p,now)).ToArray();
        int i=Array.FindIndex(plans,p=>p.Id==planId&&p.Request.Game=="phasmophobia"&&Running(p) is {} r&&r.Id==runId&&r.StationIds.Length==1&&r.StationIds[0]==station&&r.Pilot==null&&r.Reviews.Length==0);
        if(i<0)return false;var p=plans[i];var run=Running(p)!;
        if(!SameWave(p,run.Wave,current)||!p.Request.UseObservedLoad||p.Request.MinFreeGiB==null||p.Request.ReferenceStationId==null||
            !current.Stations.Any(x=>x.Id==station&&x.StorageState=="meets-threshold"&&x.ProductId=="739630"&&x.InstallDrive!=null))return false;
        var updated=run with{Pilot=new(station,now)};
        plans[i]=p with{Runs=(p.Runs??[]).Select(r=>r.Id==run.Id?updated:r).ToArray()};
        Database.Put(c,t,"settings",Key,Database.Json(new State(plans)));t.Commit();return true;
    }
    internal Saved? PilotPlan(string station,DateTimeOffset now)=>Read(now).FirstOrDefault(p=>p.Request.Game=="phasmophobia"&&Running(p) is {} r&&r.StationIds.Length==1&&r.StationIds[0]==station&&r.Pilot==null&&r.Reviews.Length==0);
    internal static bool ValidReview(ReviewRequest? req)=>req!=null&&req.Confirm&&Guid.TryParseExact(req.RunId,"N",out _)&&Guid.TryParseExact(req.StationId,"N",out _)&&
        req.Outcome is ("matches-reference" or "stopped-unverified")&&!string.IsNullOrWhiteSpace(req.Note)&&req.Note.Length<=500&&!req.Note.Any(char.IsControl);
    internal Saved? Review(string id,ReviewRequest req,PcSoftware? sample,string? currentClub,string actor,DateTimeOffset now,Job? scan=null){
        if(!ValidReview(req)||!Actor(actor))return null;
        using var c=db.Open();using var t=c.BeginTransaction();var plans=Load(c,t).Plans.Select(p=>Current(p,now)).ToArray();
        int i=Array.FindIndex(plans,p=>p.Id==id);if(i<0)return null;var p=plans[i];var run=Running(p);
        if(run==null||run.Id!=req.RunId||!run.StationIds.Contains(req.StationId)||run.Reviews.Any(v=>v.StationId==req.StationId))return null;
        var original=p.Plan.Stations.Single(r=>r.Id==req.StationId);
        var evidence=sample!=null&&sample.At>run.Started&&sample.At<=now&&now-sample.At<=TimeSpan.FromMinutes(3)&&currentClub!=null&&SameClub(currentClub,p.Club)?GameDiagnostics.VersionEvidence(p.Request.Game,sample,now):null;
        if(req.Outcome=="matches-reference"&&(scan==null||scan.Kind!=CommandId.UpdateSoftwareScan||scan.State!="completed"||scan.Created<=run.Started||sample?.ScanJobId!=scan.Id||sample.At<scan.Created||evidence==null||evidence.ProductId!=original.ProductId||evidence.BuildVersion!=p.Plan.ReferenceBuild||!string.Equals(evidence.Drive,original.InstallDrive,StringComparison.OrdinalIgnoreCase)||
            sample!.Games.Any(g=>g.Launcher==evidence.Launcher&&g.ProductId==evidence.ProductId&&!string.Equals(g.Drive,original.InstallDrive,StringComparison.OrdinalIgnoreCase))))return null;
        var review=new StationReview(req.StationId,req.Outcome,req.Note.Trim(),actor,now,evidence?.BuildVersion,evidence==null?null:sample!.At,req.Outcome=="matches-reference"?scan?.Id:null);
        var reviews=run.Reviews.Append(review).ToArray();
        var updated=run with{Reviews=reviews,Closed=reviews.Length==run.StationIds.Length?now:null};
        plans[i]=p with{Runs=(p.Runs??[]).Select(r=>r.Id==run.Id?updated:r).ToArray()};
        Database.Put(c,t,"settings",Key,Database.Json(new State(plans)));t.Commit();return plans[i];
    }
    internal bool Release(string id,string reservationId,DateTimeOffset now){
        using var c=db.Open();using var t=c.BeginTransaction();var plans=Load(c,t).Plans.Select(p=>Current(p,now)).ToArray();
        int i=Array.FindIndex(plans,p=>p.Id==id&&p.Active?.Id==reservationId);if(i<0)return false;
        plans[i]=plans[i] with{Active=null};Database.Put(c,t,"settings",Key,Database.Json(new State(plans)));t.Commit();return true;
    }
    internal bool Delete(string id,DateTimeOffset now){
        using var c=db.Open();using var t=c.BeginTransaction();var plans=Load(c,t).Plans.Select(p=>Current(p,now)).ToArray();
        if(!plans.Any(p=>p.Id==id&&p.Active==null&&Running(p)==null))return false;
        Database.Put(c,t,"settings",Key,Database.Json(new State(plans.Where(p=>p.Id!=id).ToArray())));t.Commit();return true;
    }
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-game-plans-"+Guid.NewGuid().ToString("N"));
        try{
            var now=DateTimeOffset.UtcNow;var id=Guid.NewGuid().ToString("N");
            var req=new GameUpdatePlanner.Request("pubg",[id],1,100,100);
            var row=new GameUpdatePlanner.Row(id,"PC-01","LAB","candidate",[],1,"578080","123",InstallDrive:"D:");
            var plan=new GameUpdatePlanner.Plan(now,"pubg",1,100,100,1,0,[row]);
            var store=new GameUpdateReservations(new Database(root));
            var a=store.Save(req,plan,"fixture",now)??throw new Exception("Save plan");
            var b=store.Save(req,plan,"fixture",now)??throw new Exception("Save second plan");
            if(store.Claim(a.Id,1,plan with{Stations=[row with{BuildVersion="124"}]},"fixture",now)!=null)throw new Exception("Changed build accepted");
            var claim=store.Claim(a.Id,1,plan,"fixture",now)?.Active??throw new Exception("Reserve wave");
            store=new GameUpdateReservations(new Database(root));
            if(store.Find(a.Id,now)?.Active?.Id!=claim.Id||store.Claim(b.Id,1,plan,"fixture",now)!=null||store.Delete(a.Id,now)||store.Release(a.Id,"wrong",now)||!store.Release(a.Id,claim.Id,now))throw new Exception("Reservation isolation/persistence");
            if(store.Claim(b.Id,1,plan,"fixture",now)==null||store.Find(b.Id,now.AddMinutes(5))?.Active!=null||!store.Delete(b.Id,now.AddMinutes(5)))throw new Exception("Reservation expiry");
            now=now.AddMinutes(6);plan=plan with{At=now};
            var refId=Guid.NewGuid().ToString("N");var nextId=Guid.NewGuid().ToString("N");
            var strict=req with{Game="phasmophobia",AgentIds=[id,refId,nextId],ReferenceStationId=refId,MinFreeGiB=50,UseObservedLoad=true};
            var pilotRow=row with{ProductId="739630"};
            var nextRow=pilotRow with{Id=nextId,Name="PC-02",Wave=2};
            var reference=pilotRow with{Id=refId,State="blocked",Wave=null,BuildVersion="124"};
            var strictPlan=plan with{Game="phasmophobia",ReferenceStationId=refId,ReferenceBuild="124",Eligible=2,Blocked=1,Stations=[pilotRow with{StorageState="meets-threshold"},nextRow with{StorageState="meets-threshold"},reference]};
            var strictSaved=store.Save(strict,strictPlan,"fixture",now)??throw new Exception("Save strict plan");
            if(store.Claim(strictSaved.Id,2,strictPlan,"fixture",now)!=null)throw new Exception("Skipped wave accepted");
            var reservation=store.Claim(strictSaved.Id,1,strictPlan,"fixture",now)?.Active??throw new Exception("Reserve strict wave");
            var started=store.Start(strictSaved.Id,new(reservation.Id,true),strictPlan,"fixture",now)??throw new Exception("Start strict wave");
            var run=started.Runs!.Single();
            if(store.ClaimPilot(strictSaved.Id,"wrong",id,strictPlan,now)||store.ClaimPilot(strictSaved.Id,run.Id,nextId,strictPlan,now)||!store.ClaimPilot(strictSaved.Id,run.Id,id,strictPlan,now))throw new Exception("Pilot permit scope");
            store=new GameUpdateReservations(new Database(root));
            if(store.ClaimPilot(strictSaved.Id,run.Id,id,strictPlan,now)||store.Find(strictSaved.Id,now)?.Runs?.Single().Pilot?.StationId!=id)throw new Exception("Pilot replay or persistence");
            var later=now.AddMinutes(6);var freshPlan=strictPlan with{At=later};
            if(store.Claim(a.Id,1,plan with{At=later},"fixture",later)!=null||store.Delete(strictSaved.Id,later)||store.Find(strictSaved.Id,later)?.Runs?.Single().Closed!=null)throw new Exception("Active wave lost");
            var reqReview=new ReviewRequest(run.Id,id,"matches-reference","Launcher stopped; tested launch",true);
            var scan=new Job(Guid.NewGuid().ToString("N"),CommandId.UpdateSoftwareScan,now.AddMinutes(1),"completed");
            var fresh=new PcSoftware(later,[],[new("Phasmophobia","Steam","D:","739630","124")],[],ScanJobId:scan.Id);
            if(store.Review(strictSaved.Id,reqReview,fresh,"LAB","fixture",later)!=null||
               store.Review(strictSaved.Id,reqReview,fresh,"LAB","fixture",later,scan with{State="delivered"})!=null)throw new Exception("Uncorrelated scan accepted");
            if(store.Review(strictSaved.Id,reqReview,fresh with{At=now},"LAB","fixture",later,scan)!=null||
               store.Review(strictSaved.Id,reqReview,fresh with{Games=[new("Phasmophobia","Steam","D:","739630","123")]},"LAB","fixture",later,scan)!=null||
               store.Review(strictSaved.Id,reqReview,fresh,"OTHER","fixture",later,scan)!=null)throw new Exception("Invalid readback accepted");
            var reviewed=store.Review(strictSaved.Id,reqReview,fresh,"LAB","fixture",later,scan);
            if(reviewed?.Runs?.Single().Closed==null||store.Review(strictSaved.Id,reqReview,fresh,"LAB","fixture",later,scan)!=null||
               store.Claim(strictSaved.Id,2,freshPlan,"fixture",later)==null)throw new Exception("Wave completion or advancement failed");
            Console.WriteLine("PASS: persisted game plans, changed build rejection, club reservation isolation and expiry");
        }finally{SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
