using F5.Shared;
sealed class DesktopLayouts(Store store,RealtimeSignals signals,Database database){
    readonly object gate=new();
    Dictionary<string,DesktopLayoutProfile> profiles=Load(database);
    const string SettingsKey="desktop-layout-profiles";
    static Dictionary<string,DesktopLayoutProfile> Load(Database db){
        using var c=db.Open();
        using var cmd=Database.Command(c,null,"SELECT payload FROM settings WHERE id=$id",("$id",SettingsKey));
        if(cmd.ExecuteScalar() is not string json)return new(StringComparer.Ordinal);
        if(json.Length>32*1024*1024)throw new InvalidDataException("Desktop profiles too large");
        var loaded=Database.Decode<DesktopLayoutProfile[]>(json);
        if(loaded.Length>MaxProfiles)throw new InvalidDataException("Invalid persisted desktop profile count");
        var safe=new Dictionary<string,DesktopLayoutProfile>(StringComparer.Ordinal);
        foreach(var p in loaded){
            if(p==null||!TransferPolicyId(p.SourceId))throw new InvalidDataException("Invalid desktop profile");
            if(DesktopLayout.Migrate(p) is { } profile)safe.Add(profile.SourceId,profile);
        }
        var migrated=Database.Json(safe.Values.ToArray());
        if(json!=migrated){
            using var tx=c.BeginTransaction();
            Database.Put(c,tx,"settings",SettingsKey,migrated);
            tx.Commit();
        }
        return safe;
    }
    void SaveProfiles(Dictionary<string,DesktopLayoutProfile> next){using var c=database.Open();using var t=c.BeginTransaction();var json=Database.Json(next.Values.ToArray());if(json.Length>30*1024*1024)throw new InvalidDataException("Лимит хранилища эталонов рабочего стола.");Database.Put(c,t,"settings",SettingsKey,json);t.Commit();profiles=next;}
    long sequence;
    sealed record Entry(string AgentId,DesktopTask Task,long Order,string State="queued",string? Summary=null,DateTimeOffset? RefreshVersion=null);
    readonly Dictionary<string,Entry> jobs=new(StringComparer.Ordinal);
    const int MaxJobs=500,MaxProfiles=100;
    void Prune(){var now=DateTimeOffset.UtcNow;foreach(var id in jobs.Where(x=>!store.Exists(x.Value.AgentId)||x.Value.Task.ExpiresAt.AddMinutes(30)<=now).Select(x=>x.Key).ToArray())jobs.Remove(id);foreach(var id in jobs.Where(x=>x.Value.Task.ExpiresAt<=now&&x.Value.State is "queued" or "delivered").Select(x=>x.Key).ToArray())jobs[id]=jobs[id] with{State="expired"};var deleted=profiles.Keys.Where(id=>!store.Exists(id)).ToArray();if(deleted.Length>0){var next=new Dictionary<string,DesktopLayoutProfile>(profiles,StringComparer.Ordinal);foreach(var id in deleted)next.Remove(id);SaveProfiles(next);}}
    bool Ready(AgentView? a)=>a!=null&&a.Online&&a.StationToolsReady&&(a.RemoteCommands||a.AdminPinReady&&a.AdminPinConfigured);
    bool Busy(string id)=>jobs.Values.Any(j=>j.AgentId==id&&j.State is "queued" or "delivered");
    IResult Queue(string[] ids,string kind,DesktopGrid? grid=null,string? source=null,DesktopContent? content=null,
        DesktopRename[]? renames=null,DesktopBackground? image=null,bool applySource=false,string? repair=null,DateTimeOffset? refreshVersion=null){
        if(ids is not {Length:>=1 and <=100}||ids.Any(id=>!TransferPolicyId(id)))return Results.BadRequest();
        lock(gate){
            Prune();
            var fleet=store.Views();
            var unique=ids.Distinct().ToArray();
            if(source!=null&&(!store.Exists(source)||(applySource?unique.Length!=1||unique[0]!=source:unique.Contains(source))))
                return Results.BadRequest(new{error="Проверьте выбор эталона и получателей."});
            if(unique.Any(id=>!Ready(fleet.FirstOrDefault(x=>x.Id==id))||Busy(id)))
                return Results.Conflict(new{error="Проверьте связь с выбранными ПК и завершение предыдущих заданий."});
            if(kind!="repair"&&unique.Any(id=>fleet.First(x=>x.Id==id).Snapshot?.AgentVersion!=ReleaseVersion.Current))
                return Results.Conflict(new{error="Обновите Agent. Прежние версии могут передать файлы и снимок экрана."});
            if(unique.Any(id=>store.ClubOf(id)!=store.ClubOf(source??unique[0])))
                return Results.BadRequest(new{error="Перенос разрешён внутри одного клуба."});
            var count=1+(repair==null?0:1)+(grid!=null&&image!=null?1:0);
            if(jobs.Count+count*unique.Length>MaxJobs)return Results.StatusCode(429);
            var expires=DateTimeOffset.UtcNow.AddMinutes(20);
            void Add(string id,string action,DesktopGrid? icons=null,DesktopBackground? background=null){
                var task=new DesktopTask(Guid.NewGuid().ToString("N"),action,icons,expires,icons==null?null:content,icons==null?null:renames,background);
                jobs.Add(task.Id,new(id,task,++sequence,RefreshVersion:refreshVersion));
            }
            foreach(var id in unique){
                if(repair!=null)Add(id,repair);
                Add(id,renames is {Length:>0}?kind+"-edited":kind,grid,grid==null?image:null);
                if(grid!=null&&image!=null)Add(id,"wallpaper-"+image.Target,background:image);
            }
            foreach(var id in unique)signals.Wake(id,false);
            return Results.NoContent();
        }
    }
    IResult Capture(DesktopCaptureRequest r){
        if(r.IncludeContent&&!r.Confirm)return Results.BadRequest(new{error="Подтвердите копирование ярлыков."});
        if(!r.RefreshMetadata)return Queue([r.SourceId],r.IncludeContent?"capture-content":"capture");
        if(!r.IncludeContent||r.CapturedAt==null||!TransferPolicyId(r.SourceId))return Results.BadRequest();
        lock(gate){
            Prune();
            if(!profiles.TryGetValue(r.SourceId,out var p)||p.CapturedAt!=r.CapturedAt)
                return Results.Conflict(new{error="Эталон изменился. Откройте его заново."});
            return Queue([r.SourceId],"capture-content",refreshVersion:p.CapturedAt);
        }
    }
    sealed record Rollout(string[] AgentIds,bool Confirm,string? SourceId=null,DateTimeOffset? CapturedAt=null,
        bool IncludeContent=false,string[]? ExcludeIcons=null,bool ApplySource=false,bool Repair=false,bool QuarantineMissing=false,DesktopBackground? Background=null);
    IResult Schedule(Rollout? r){
        if(r is not {Confirm:true}||r.QuarantineMissing&&!r.Repair||r.Background!=null&&!DesktopAppearance.ValidBackground(r.Background))
            return Results.BadRequest(new{error="Проверьте параметры рабочего стола и формат обоев."});
        var repair=r.Repair?(r.QuarantineMissing?"repair":"repair-only"):null;
        if(r.SourceId!=null){
            if(r.CapturedAt==null)return Results.BadRequest();
            return Apply(new(r.SourceId,r.AgentIds,true,r.IncludeContent,r.ExcludeIcons,r.CapturedAt,r.ApplySource),repair,r.Background);
        }
        if(r.ApplySource||r.IncludeContent||r.CapturedAt!=null||r.ExcludeIcons!=null)return Results.BadRequest();
        if(r.Background!=null)return Queue(r.AgentIds,"wallpaper-"+r.Background.Target,image:r.Background,repair:repair);
        return repair==null?Results.BadRequest():Queue(r.AgentIds,repair);
    }
    static bool TransferPolicyId(string? id)=>Guid.TryParseExact(id,"N",out _);
    IResult Apply(DesktopApplyRequest r,string? repair=null,DesktopBackground? image=null){
        if(!r.Confirm||!TransferPolicyId(r.SourceId))return Results.BadRequest();
        lock(gate){
            Prune();
            if(!profiles.TryGetValue(r.SourceId,out var p))return Results.NotFound();
            if(r.CapturedAt!=null&&p.CapturedAt!=r.CapturedAt)return Results.Conflict(new{error="Эталон изменился. Просмотрите его заново."});
            if(r.IncludeContent&&p.Content==null)return Results.Conflict(new{error="Снимите эталон заново, чтобы копировать ярлыки."});
            if(r.ExcludeIcons is {Length:>500})return Results.BadRequest();
            var excluded=(r.ExcludeIcons??[]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(!excluded.IsSubsetOf(p.Grid.Icons.Select(i=>i.Key)))return Results.BadRequest();
            // The source program inventory is only for the administrator's picker.
            // A layout-only task doesn't need to disclose the source PC's original paths.
            var grid=p.Grid with{Programs=null,Icons=p.Grid.Icons.Where(i=>!excluded.Contains(i.Key)).ToArray()};
            if(grid.Icons.Length==0)return Results.BadRequest();
            grid=grid with{Icons=grid.Icons.Select(i=>i with{
                IconPng=i.IconPng??((r.IncludeContent||i.Target!=null)&&i.UseTargetIcon!=true?i.OriginalIconPng:null),
                OriginalIconPng=null,OriginalTarget=r.IncludeContent&&i.Target==null?i.OriginalTarget:null
            }).ToArray()};
            var aliases=p.Renames?.Where(x=>!excluded.Contains(x.To)).ToArray();
            if((p.Renames is {Length:>0}||grid.Icons.Any(i=>i.Customized)||r.ApplySource)&&r.CapturedAt==null)
                return Results.Conflict(new{error="Проверьте версию изменённого эталона."});
            var content=r.IncludeContent?p.Content:null;
            if(content!=null)content=new(content.Entries.Where(e=>!excluded.Contains(e.Path)).ToArray());
            return Queue(r.AgentIds,r.IncludeContent?"apply-content":"apply",grid,r.SourceId,content,aliases,image,r.ApplySource,repair);
        }
    }
    IResult Poll(string id,bool supportsShortcuts){
        lock(gate){
            Prune();
            var agent=store.Views().FirstOrDefault(a=>a.Id==id);
            if(!Ready(agent))return Results.NoContent();
            var e=jobs.Values.Where(j=>j.AgentId==id&&j.State is "queued" or "delivered").MinBy(j=>j.Order);
            if(e==null)return Results.NoContent();
            // Even pre-release builds may share the same version. Never dispatch a
            // capture to a client that might send an image or ordinary file bytes.
            if(e.Task.Kind!="repair"&&agent!.Snapshot?.AgentVersion!=ReleaseVersion.Current||
               !supportsShortcuts&&e.Task.Kind is ("capture" or "capture-content")){
                jobs[e.Task.Id]=e with{State="failed",Summary="Для этой операции нужен обновлённый Agent с поддержкой ярлыков."};
                signals.Fleet();
                return Results.NoContent();
            }
            jobs[e.Task.Id]=e with{State="delivered"};
            return Results.Ok(e.Task);
        }
    }
    IResult Complete(string id,DesktopTaskResult r){
        if(r.Preview!=null)return Results.BadRequest();
        if(!TransferPolicyId(r.Id)||r.Summary is not {Length:>=1 and <=3000})return Results.BadRequest();
        lock(gate){Prune();if(!jobs.TryGetValue(r.Id,out var e)||e.AgentId!=id)return Results.NotFound();if(e.State is "completed" or "failed")return Results.NoContent();if(e.State!="delivered")return Results.Conflict();
            if(e.Task.Kind is ("capture" or "capture-content")&&r.Success){
                if(!DesktopLayout.ShortcutsOnly(r.Grid)||r.Grid!.Icons.Length==0||r.Grid.Icons.Any(i=>i.Customized)||
                    (e.Task.Kind=="capture-content"?!DesktopContentRules.Valid(r.Content):r.Content!=null)||
                    r.Content?.Entries.Any(link=>!r.Grid.Icons.Any(icon=>icon.Key==link.Path))==true)return Results.BadRequest();
                var a=store.Views().FirstOrDefault(x=>x.Id==id);
                if(a==null)return Results.NotFound();
                var next=new Dictionary<string,DesktopLayoutProfile>(profiles,StringComparer.Ordinal);
                if(next.Count>=MaxProfiles&&!next.ContainsKey(id))next.Remove(next.Values.OrderBy(p=>p.CapturedAt).First().SourceId);
                if(e.RefreshVersion is {} version){
                    if(!next.TryGetValue(id,out var saved)||saved.CapturedAt!=version){
                        jobs[r.Id]=e with{State="failed",Summary="Эталон изменился. Значки не обновлены."};
                        signals.Fleet();return Results.NoContent();
                    }
                    try{next[id]=DesktopLayout.Refresh(saved,r.Grid,r.Content!);}
                    catch(InvalidDataException){
                        jobs[r.Id]=e with{State="failed",Summary="Проверьте размер и формат значков. Предыдущий эталон сохранён."};
                        signals.Fleet();return Results.NoContent();
                    }
                    var icons=next[id].Grid.Icons;
                    r=r with{Summary=$"Значки в эталоне · {icons.Count(i=>i.OriginalIconPng!=null||i.IconPng!=null)} из {icons.Length}. Раскладка сохранена."};
                }else next[id]=new(id,a.Name,DateTimeOffset.UtcNow,r.Grid,r.Content,r.Content?.Entries.Length??0);
                try{SaveProfiles(next);}catch(InvalidDataException){
                    jobs[r.Id]=e with{State="failed",Summary="Исчерпан лимит хранилища эталонов. Предыдущий эталон сохранён."};
                    signals.Fleet();return Results.NoContent();
                }}
            else if(r.Grid!=null||r.Content!=null)return Results.BadRequest();
            jobs[r.Id]=e with{State=r.Success?"completed":"failed",Summary=r.Summary};signals.Fleet();return Results.NoContent();}
    }
    static async Task<T?> ReadAdmin<T>(HttpContext ctx,int bytes) where T:class{
        if(!ctx.Request.HasJsonContentType()||ctx.Request.ContentLength>bytes)return null;
        var limit=ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
        if(limit is {IsReadOnly:false})limit.MaxRequestBodySize=bytes;
        try{return await ctx.Request.ReadFromJsonAsync<T>(ctx.RequestAborted);}
        catch(System.Text.Json.JsonException){return null;}
    }
    internal void Map(RouteGroupBuilder admin,RouteGroupBuilder agent,Func<HttpContext,string> bearer){
        admin.MapGet("/desktop/layouts",(string? detail)=>{
            lock(gate){
                Prune();
                var list=profiles.Values.Where(p=>detail==null||p.SourceId==detail).Select(p=>new{
                    p.SourceId,p.SourceName,p.CapturedAt,p.ContentCount,canCopy=p.Content!=null,
                    grid=detail!=null?p.Grid:p.Grid with{Programs=null,Icons=p.Grid.Icons.Select(i=>new DesktopIcon(i.Key,i.X,i.Y)).ToArray()}
                }).ToArray();
                return Results.Ok(new{profiles=list,tasks=jobs.Values.OrderBy(j=>j.Order).Select(e=>new DesktopTaskView(e.Task.Id,e.AgentId,e.Task.Kind,e.State,e.Summary,e.Task.ExpiresAt)).ToArray()});
            }
        });
        admin.MapPost("/desktop/rollout",async Task<IResult>(HttpContext ctx)=>Schedule(await ReadAdmin<Rollout>(ctx,5*1024*1024)));
        admin.MapPost("/desktop/capture",(DesktopCaptureRequest r)=>Capture(r));
        admin.MapPost("/desktop/edit",async Task<IResult>(HttpContext ctx)=>{
            var r=await ReadAdmin<DesktopEditRequest>(ctx,4*1024*1024);
            if(r==null||!TransferPolicyId(r.SourceId))return Results.BadRequest();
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
        agent.MapGet("/desktop/work",(HttpContext c,string id)=>store.Auth(id,bearer(c))?Poll(id,c.Request.Query["shortcuts"]=="1"):Results.Unauthorized());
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
