using F5.Shared;
using Microsoft.Data.Sqlite;

// Persistent planning reservations only. They never authorize a station action.
internal sealed class GameUpdateReservations(Database db){
    const string Key="game-update-plans:v1";
    internal sealed record SaveRequest(GameUpdatePlanner.Request Request,bool Confirm);
    internal sealed record ClaimRequest(int Wave,bool Confirm);
    internal sealed record ReleaseRequest(string ReservationId,bool Confirm);
    internal sealed record Reservation(string Id,int Wave,string[] StationIds,int BudgetMbps,DateTimeOffset Until,string Actor);
    internal sealed record Saved(string Id,string Club,DateTimeOffset Created,string Actor,GameUpdatePlanner.Request Request,GameUpdatePlanner.Plan Plan,Reservation? Active=null);
    sealed record State(Saved[] Plans);
    static State Load(SqliteConnection c,SqliteTransaction? t)=>EquipmentHistory.Read<State>(c,t,Key)??new([]);
    static bool SameClub(string a,string b)=>string.Equals(a.Trim(),b.Trim(),StringComparison.OrdinalIgnoreCase);
    static bool Actor(string actor)=>!string.IsNullOrWhiteSpace(actor)&&actor.Length<=128;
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
        if(plans.Any(x=>SameClub(x.Club,p.Club)&&x.Active!=null)||current.Game!=p.Request.Game||current.ReferenceBuild!=p.Plan.ReferenceBuild||
            current.Stations.Any(x=>!SameClub(x.Club,p.Club)))return null;
        var rows=p.Plan.Stations.Where(r=>r.Wave==wave).ToArray();
        if(rows.Length==0||rows.Length>current.WaveCapacity||rows.Any(r=>r.ProductId==null||r.BuildVersion==null||
            !current.Stations.Any(c=>c.Id==r.Id&&c.State=="candidate"&&c.ProductId==r.ProductId&&c.BuildVersion==r.BuildVersion&&c.InstallDrive==r.InstallDrive)))return null;
        // Reserve only planning capacity. Expiry never indicates a launcher stopped.
        var lease=new Reservation(Guid.NewGuid().ToString("N"),wave,rows.Select(r=>r.Id).ToArray(),rows.Length*p.Request.PerStationMbps,now.AddMinutes(5),actor);
        plans[i]=p with{Active=lease};Database.Put(c,t,"settings",Key,Database.Json(new State(plans)));t.Commit();return plans[i];
    }
    internal bool Release(string id,string reservationId,DateTimeOffset now){
        using var c=db.Open();using var t=c.BeginTransaction();var plans=Load(c,t).Plans.Select(p=>Current(p,now)).ToArray();
        int i=Array.FindIndex(plans,p=>p.Id==id&&p.Active?.Id==reservationId);if(i<0)return false;
        plans[i]=plans[i] with{Active=null};Database.Put(c,t,"settings",Key,Database.Json(new State(plans)));t.Commit();return true;
    }
    internal bool Delete(string id,DateTimeOffset now){
        using var c=db.Open();using var t=c.BeginTransaction();var plans=Load(c,t).Plans.Select(p=>Current(p,now)).ToArray();
        if(!plans.Any(p=>p.Id==id&&p.Active==null))return false;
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
            Console.WriteLine("PASS: persisted game plans, changed build rejection, club reservation isolation and expiry");
        }finally{SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
