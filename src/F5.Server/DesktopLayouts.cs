using F5.Shared;
sealed class DesktopLayouts(Store store,RealtimeSignals signals,Database database){
    readonly object gate=new();
    Dictionary<string,DesktopLayoutProfile> profiles=Load(database);
    const string SettingsKey="desktop-layout-profiles";
    static Dictionary<string,DesktopLayoutProfile> Load(Database db){using var c=db.Open();using var cmd=Database.Command(c,null,"SELECT payload FROM settings WHERE id=$id",("$id",SettingsKey));if(cmd.ExecuteScalar() is not string json)return new(StringComparer.Ordinal);if(json.Length>32*1024*1024)throw new InvalidDataException("Desktop profiles too large");var loaded=Database.Decode<DesktopLayoutProfile[]>(json);if(loaded.Length>MaxProfiles||loaded.Any(p=>p==null||!TransferPolicyId(p.SourceId)||!DesktopLayout.Valid(p.Grid)))throw new InvalidDataException("Invalid persisted desktop profile");return loaded.ToDictionary(p=>p.SourceId,StringComparer.Ordinal);}
    void SaveProfiles(Dictionary<string,DesktopLayoutProfile> next){using var c=database.Open();using var t=c.BeginTransaction();Database.Put(c,t,"settings",SettingsKey,Database.Json(next.Values.ToArray()));t.Commit();profiles=next;}
    sealed record Entry(string AgentId,DesktopTask Task,string State="queued",string? Summary=null);
    readonly Dictionary<string,Entry> jobs=new(StringComparer.Ordinal);
    const int MaxJobs=500,MaxProfiles=100;
    void Prune(){var now=DateTimeOffset.UtcNow;foreach(var id in jobs.Where(x=>!store.Exists(x.Value.AgentId)||x.Value.Task.ExpiresAt.AddMinutes(30)<=now).Select(x=>x.Key).ToArray())jobs.Remove(id);foreach(var id in jobs.Where(x=>x.Value.Task.ExpiresAt<=now&&x.Value.State is "queued" or "delivered").Select(x=>x.Key).ToArray())jobs[id]=jobs[id] with{State="expired"};var deleted=profiles.Keys.Where(id=>!store.Exists(id)).ToArray();if(deleted.Length>0){var next=new Dictionary<string,DesktopLayoutProfile>(profiles,StringComparer.Ordinal);foreach(var id in deleted)next.Remove(id);SaveProfiles(next);}}
    bool Ready(AgentView? a)=>a!=null&&a.Online&&a.AdminPinReady&&a.AdminPinConfigured&&a.StationToolsReady;
    bool Busy(string id)=>jobs.Values.Any(j=>j.AgentId==id&&j.State is "queued" or "delivered");
    IResult Queue(string[] ids,string kind,DesktopGrid? grid=null,string? source=null){
        if(ids is not {Length:>=1 and <=100}||ids.Any(id=>!TransferPolicyId(id)))return Results.BadRequest();
        lock(gate){Prune();var fleet=store.Views();var unique=ids.Distinct().ToArray();if(jobs.Count+unique.Length>MaxJobs)return Results.StatusCode(429);
            if(source!=null&&(unique.Contains(source)||!store.Exists(source)))return Results.BadRequest();
            if(unique.Any(id=>!Ready(fleet.FirstOrDefault(x=>x.Id==id))||Busy(id)))return Results.Conflict(new{error="Все выбранные станции должны быть в сети, поддерживать PIN и не иметь активного задания рабочего стола."});
            if(source!=null&&unique.Any(id=>store.ClubOf(id)!=store.ClubOf(source)))return Results.BadRequest(new{error="Перенос разрешён внутри одного клуба."});
            foreach(var id in unique){var t=new DesktopTask(Guid.NewGuid().ToString("N"),kind,grid,DateTimeOffset.UtcNow.AddMinutes(20));jobs[t.Id]=new(id,t);signals.Wake(id,false);}return Results.NoContent();}
    }
    static bool TransferPolicyId(string? id)=>Guid.TryParseExact(id,"N",out _);
    IResult Apply(DesktopApplyRequest r){
        if(!r.Confirm||!TransferPolicyId(r.SourceId))return Results.BadRequest();
        lock(gate){Prune();if(!profiles.TryGetValue(r.SourceId,out var p))return Results.NotFound();return Queue(r.AgentIds,"apply",p.Grid,r.SourceId);}
    }
    IResult Poll(string id){lock(gate){Prune();if(!Ready(store.Views().FirstOrDefault(a=>a.Id==id)))return Results.NoContent();var e=jobs.Values.FirstOrDefault(j=>j.AgentId==id&&j.State is "queued" or "delivered");if(e==null)return Results.NoContent();jobs[e.Task.Id]=e with{State="delivered"};return Results.Ok(e.Task);}}
    IResult Complete(string id,DesktopTaskResult r){
        if(!TransferPolicyId(r.Id)||r.Summary is not {Length:>=1 and <=3000})return Results.BadRequest();
        lock(gate){Prune();if(!jobs.TryGetValue(r.Id,out var e)||e.AgentId!=id)return Results.NotFound();if(e.State is "completed" or "failed")return Results.NoContent();if(e.State!="delivered")return Results.Conflict();
            if(e.Task.Kind=="capture"&&r.Success){if(!DesktopLayout.Valid(r.Grid))return Results.BadRequest();var a=store.Views().FirstOrDefault(x=>x.Id==id);if(a==null)return Results.NotFound();var next=new Dictionary<string,DesktopLayoutProfile>(profiles,StringComparer.Ordinal);if(next.Count>=MaxProfiles&&!next.ContainsKey(id))next.Remove(next.Values.OrderBy(p=>p.CapturedAt).First().SourceId);next[id]=new(id,a.Name,DateTimeOffset.UtcNow,r.Grid!);SaveProfiles(next);}
            else if(r.Grid!=null)return Results.BadRequest();
            jobs[r.Id]=e with{State=r.Success?"completed":"failed",Summary=r.Summary};signals.Fleet();return Results.NoContent();}
    }
    internal void Map(RouteGroupBuilder admin,RouteGroupBuilder agent,Func<HttpContext,string> bearer){
        admin.MapGet("/desktop/layouts",()=>{lock(gate){Prune();return Results.Ok(new DesktopDashboard(profiles.Values.ToArray(),jobs.Values.Select(e=>new DesktopTaskView(e.Task.Id,e.AgentId,e.Task.Kind,e.State,e.Summary,e.Task.ExpiresAt)).ToArray()));}});
        admin.MapPost("/desktop/capture",(DesktopCaptureRequest r)=>Queue([r.SourceId],"capture"));
        admin.MapPost("/desktop/apply",(DesktopApplyRequest r)=>Apply(r));
        admin.MapPost("/desktop/repair",(DesktopRepairRequest r)=>r.Confirm?Queue(r.AgentIds,"repair"):Results.BadRequest());
        agent.MapGet("/desktop/work",(HttpContext c,string id)=>store.Auth(id,bearer(c))?Poll(id):Results.Unauthorized());
        agent.MapPost("/desktop/result",(HttpContext c,string id,DesktopTaskResult r)=>store.Auth(id,bearer(c))?Complete(id,r):Results.Unauthorized());
    }
}
