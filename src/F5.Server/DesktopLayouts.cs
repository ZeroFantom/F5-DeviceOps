using F5.Shared;
sealed class DesktopLayouts(Store store,RealtimeSignals signals,Database database){
    readonly object gate=new();
    Dictionary<string,DesktopLayoutProfile> profiles=Load(database);
    const string SettingsKey="desktop-layout-profiles";
    static Dictionary<string,DesktopLayoutProfile> Load(Database db){using var c=db.Open();using var cmd=Database.Command(c,null,"SELECT payload FROM settings WHERE id=$id",("$id",SettingsKey));if(cmd.ExecuteScalar() is not string json)return new(StringComparer.Ordinal);if(json.Length>32*1024*1024)throw new InvalidDataException("Desktop profiles too large");var loaded=Database.Decode<DesktopLayoutProfile[]>(json);if(loaded.Length>MaxProfiles||loaded.Any(p=>p==null||!TransferPolicyId(p.SourceId)||!DesktopLayout.Valid(p.Grid)||!DesktopLayout.ValidRenames(p.Grid,p.Renames)||p.Content!=null&&!DesktopContentRules.Valid(p.Content)))throw new InvalidDataException("Invalid persisted desktop profile");return loaded.ToDictionary(p=>p.SourceId,StringComparer.Ordinal);}
    void SaveProfiles(Dictionary<string,DesktopLayoutProfile> next){using var c=database.Open();using var t=c.BeginTransaction();var json=Database.Json(next.Values.ToArray());if(json.Length>30*1024*1024)throw new InvalidDataException("Лимит хранилища эталонов рабочего стола.");Database.Put(c,t,"settings",SettingsKey,json);t.Commit();profiles=next;}
    sealed record Entry(string AgentId,DesktopTask Task,string State="queued",string? Summary=null);
    readonly Dictionary<string,Entry> jobs=new(StringComparer.Ordinal);
    const int MaxJobs=500,MaxProfiles=100;
    void Prune(){var now=DateTimeOffset.UtcNow;foreach(var id in jobs.Where(x=>!store.Exists(x.Value.AgentId)||x.Value.Task.ExpiresAt.AddMinutes(30)<=now).Select(x=>x.Key).ToArray())jobs.Remove(id);foreach(var id in jobs.Where(x=>x.Value.Task.ExpiresAt<=now&&x.Value.State is "queued" or "delivered").Select(x=>x.Key).ToArray())jobs[id]=jobs[id] with{State="expired"};var deleted=profiles.Keys.Where(id=>!store.Exists(id)).ToArray();if(deleted.Length>0){var next=new Dictionary<string,DesktopLayoutProfile>(profiles,StringComparer.Ordinal);foreach(var id in deleted)next.Remove(id);SaveProfiles(next);}}
    bool Ready(AgentView? a)=>a!=null&&a.Online&&a.StationToolsReady&&(a.RemoteCommands||a.AdminPinReady&&a.AdminPinConfigured);
    bool Busy(string id)=>jobs.Values.Any(j=>j.AgentId==id&&j.State is "queued" or "delivered");
    IResult Queue(string[] ids,string kind,DesktopGrid? grid=null,string? source=null,DesktopContent? content=null,DesktopRename[]? renames=null){
        if(ids is not {Length:>=1 and <=100}||ids.Any(id=>!TransferPolicyId(id)))return Results.BadRequest();
        lock(gate){Prune();var fleet=store.Views();var unique=ids.Distinct().ToArray();if(jobs.Count+unique.Length>MaxJobs)return Results.StatusCode(429);
            if(source!=null&&(unique.Contains(source)||!store.Exists(source)))return Results.BadRequest(new{error="Эталон должен существовать и не входить в список целевых ПК."});
            if(kind is ("capture-content" or "apply-content")&&unique.Any(id=>fleet.FirstOrDefault(x=>x.Id==id)?.Snapshot?.AgentVersion!=ReleaseVersion.Current))return Results.Conflict(new{error="Для полного эталона обновите Agent до текущего релиза."});
            if(kind=="repair-only"&&unique.Any(id=>fleet.FirstOrDefault(x=>x.Id==id)?.Snapshot?.AgentVersion!=ReleaseVersion.Current))return Results.Conflict(new{error="Для ремонта без перемещения ярлыков обновите Agent до текущего релиза."});
            if(unique.Any(id=>!Ready(fleet.FirstOrDefault(x=>x.Id==id))||Busy(id)))return Results.Conflict(new{error="Все выбранные станции должны быть в сети, поддерживать задания рабочего стола и не иметь активного задания рабочего стола."});
            if(source!=null&&unique.Any(id=>store.ClubOf(id)!=store.ClubOf(source)))return Results.BadRequest(new{error="Перенос разрешён внутри одного клуба."});
            foreach(var id in unique){var t=new DesktopTask(Guid.NewGuid().ToString("N"),renames is {Length:>0}?kind+"-edited":kind,grid,DateTimeOffset.UtcNow.AddMinutes(20),content,renames);jobs[t.Id]=new(id,t);signals.Wake(id,false);}return Results.NoContent();}
    }
    static bool TransferPolicyId(string? id)=>Guid.TryParseExact(id,"N",out _);
    IResult Apply(DesktopApplyRequest r){
        if(!r.Confirm||!TransferPolicyId(r.SourceId))return Results.BadRequest();
        lock(gate){
            Prune();
            if(!profiles.TryGetValue(r.SourceId,out var p))return Results.NotFound();
            if(r.CapturedAt!=null&&p.CapturedAt!=r.CapturedAt)return Results.Conflict(new{error="Эталон изменился. Просмотрите его заново."});
            if(r.IncludeContent&&p.Content==null)return Results.Conflict(new{error="У эталона нет сохранённых файлов."});
            if(r.ExcludeIcons is {Length:>500})return Results.BadRequest();
            var excluded=(r.ExcludeIcons??[]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(!excluded.IsSubsetOf(p.Grid.Icons.Select(i=>i.Key)))return Results.BadRequest();
            var grid=p.Grid with{Icons=p.Grid.Icons.Where(i=>!excluded.Contains(i.Key)).ToArray()};
            if(grid.Icons.Length==0&&!r.IncludeContent)return Results.BadRequest();
            var aliases=p.Renames?.Where(x=>!excluded.Contains(x.To)).ToArray();
            if(p.Renames is {Length:>0}&&r.CapturedAt==null)return Results.Conflict(new{error="Проверьте версию изменённого эталона."});
            var content=r.IncludeContent?p.Content:null;
            if(content!=null&&p.Renames is {Length:>0}){
                var skip=p.Renames.Where(x=>excluded.Contains(x.To)).Select(x=>x.To).ToHashSet(StringComparer.OrdinalIgnoreCase);
                content=new(content.Entries.Where(x=>!skip.Contains(x.Path)).ToArray());
            }
            return Queue(r.AgentIds,r.IncludeContent?"apply-content":"apply",grid,r.SourceId,content,aliases);
        }
    }
    IResult Poll(string id){lock(gate){Prune();if(!Ready(store.Views().FirstOrDefault(a=>a.Id==id)))return Results.NoContent();var e=jobs.Values.FirstOrDefault(j=>j.AgentId==id&&j.State is "queued" or "delivered");if(e==null)return Results.NoContent();jobs[e.Task.Id]=e with{State="delivered"};return Results.Ok(e.Task);}}
    IResult Complete(string id,DesktopTaskResult r){
        if(r.Preview!=null&&(r.Preview.Length is <4 or >524288||r.Preview[0]!=255||r.Preview[1]!=216||r.Preview[^2]!=255||r.Preview[^1]!=217))return Results.BadRequest();
        if(!TransferPolicyId(r.Id)||r.Summary is not {Length:>=1 and <=3000})return Results.BadRequest();
        lock(gate){Prune();if(!jobs.TryGetValue(r.Id,out var e)||e.AgentId!=id)return Results.NotFound();if(e.State is "completed" or "failed")return Results.NoContent();if(e.State!="delivered")return Results.Conflict();
            if(e.Task.Kind is ("capture" or "capture-content")&&r.Success){if(!DesktopLayout.Valid(r.Grid)||e.Task.Kind=="capture-content"&&!DesktopContentRules.Valid(r.Content)||e.Task.Kind=="capture"&&r.Content!=null)return Results.BadRequest();var a=store.Views().FirstOrDefault(x=>x.Id==id);if(a==null)return Results.NotFound();var next=new Dictionary<string,DesktopLayoutProfile>(profiles,StringComparer.Ordinal);if(next.Count>=MaxProfiles&&!next.ContainsKey(id))next.Remove(next.Values.OrderBy(p=>p.CapturedAt).First().SourceId);next[id]=new(id,a.Name,DateTimeOffset.UtcNow,r.Grid!,r.Content,r.Content?.Entries.Length??0,r.Preview);try{SaveProfiles(next);}catch(InvalidDataException){
                    jobs[r.Id]=e with{State="failed",Summary="Исчерпан лимит хранилища эталонов. Предыдущий эталон сохранён. Повторите снятие в режиме «Только сетка»."};
                    signals.Fleet();return Results.NoContent();
                }}
            else if(r.Grid!=null||r.Content!=null)return Results.BadRequest();
            jobs[r.Id]=e with{State=r.Success?"completed":"failed",Summary=r.Summary};signals.Fleet();return Results.NoContent();}
    }
    internal void Map(RouteGroupBuilder admin,RouteGroupBuilder agent,Func<HttpContext,string> bearer){
        admin.MapGet("/desktop/layouts",(string? preview)=>{lock(gate){Prune();return Results.Ok(new DesktopDashboard(profiles.Values.Select(p=>p with{Content=null,Preview=p.SourceId==preview?p.Preview:null}).ToArray(),jobs.Values.Select(e=>new DesktopTaskView(e.Task.Id,e.AgentId,e.Task.Kind,e.State,e.Summary,e.Task.ExpiresAt)).ToArray()));}});
        admin.MapPost("/desktop/capture",(DesktopCaptureRequest r)=>r.IncludeContent&&!r.Confirm?Results.BadRequest(new{error="Подтвердите копирование содержимого рабочего стола."}):Queue([r.SourceId],r.IncludeContent?"capture-content":"capture"));
        admin.MapPost("/desktop/edit",(DesktopEditRequest r)=>{
            if(!TransferPolicyId(r.SourceId))return Results.BadRequest();
            lock(gate){
                Prune();
                if(!profiles.TryGetValue(r.SourceId,out var p))return Results.NotFound();
                if(Busy(r.SourceId)||r.CapturedAt!=p.CapturedAt)return Results.Conflict(new{error="Эталон изменён или занят. Обновите список."});
                try{
                    var edited=DesktopLayout.Edit(p,r.Icons);
                    SaveProfiles(new(profiles,StringComparer.Ordinal){[r.SourceId]=edited});
                    signals.Fleet();
                    return Results.Ok(edited with{Content=null,Preview=null});
                }catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
            }
        });
        admin.MapPost("/desktop/apply",(DesktopApplyRequest r)=>Apply(r));
        admin.MapPost("/desktop/repair",(DesktopRepairRequest r)=>r.Confirm?Queue(r.AgentIds,r.TaskKind()):Results.BadRequest());
        agent.MapGet("/desktop/work",(HttpContext c,string id)=>store.Auth(id,bearer(c))?Poll(id):Results.Unauthorized());
        agent.MapPost("/desktop/result",async Task<IResult>(HttpContext c,string id)=>{
            if(!store.Auth(id,bearer(c)))return Results.Unauthorized();
            var limit=c.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
            if(limit is {IsReadOnly:false})limit.MaxRequestBodySize=8*1024*1024;
            if(!c.Request.HasJsonContentType())return Results.BadRequest();
            try{
                var result=await c.Request.ReadFromJsonAsync<DesktopTaskResult>(c.RequestAborted);
                return result==null?Results.BadRequest():Complete(id,result);
            }catch(System.Text.Json.JsonException){return Results.BadRequest();}
        });
    }
}
