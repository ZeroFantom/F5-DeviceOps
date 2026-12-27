using F5.Shared;

sealed partial class DesktopLayouts(Store store,RealtimeSignals signals,Database database){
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
            if(DesktopLayout.Migrate(p) is { } profile){
                if(profile.Archive!=null&&!profile.Archive.Valid(profile.Grid))throw new InvalidDataException("Invalid desktop archive metadata");
                if(profile.DesktopSlideCount is <0 or >DesktopSlideshow.MaxFrames||
                   profile.LockSlideCount is <0 or >DesktopSlideshow.MaxFrames||
                   (profile.DesktopSlideCount+profile.LockSlideCount>0?!TransferPolicyId(profile.SlideshowId):profile.SlideshowId!=null))
                    throw new InvalidDataException("Invalid slideshow metadata");
                safe.Add(profile.SourceId,profile);
            }
        }
        var migrated=Database.Json(safe.Values.ToArray());
        if(json!=migrated){
            using var tx=c.BeginTransaction();
            Database.Put(c,tx,"settings",SettingsKey,migrated);
            tx.Commit();
        }
        return safe;
    }
    static string ImagesKey(string id)=>"desktop-layout-images:"+id;
    // Keep the large JPEGs out of summaries and the shared profile document. Update both
    // records in the same transaction so a new revision never points to old images.
    void SaveProfiles(Dictionary<string,DesktopLayoutProfile> next,string? captured=null,DesktopBackdrops? images=null){
        var json=Database.Json(next.Values.ToArray());
        if(json.Length>30*1024*1024)throw new InvalidDataException("Лимит хранилища эталонов рабочего стола.");
        using var c=database.Open();using var t=c.BeginTransaction();
        Database.Put(c,t,"settings",SettingsKey,json);
        foreach(var id in profiles.Keys.Except(next.Keys))
            Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",ImagesKey(id)));
        if(captured!=null){
            if(images!=null)Database.Put(c,t,"settings",ImagesKey(captured),Database.Json(images));
            else Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",ImagesKey(captured)));
        }
        t.Commit();
        profiles=next;
        PruneArchives();
    }
    DesktopBackdrops? ReadImages(DesktopLayoutProfile p){
        if(!p.HasDesktop&&!p.HasLock)return null;
        using var c=database.Open();
        var pair=EquipmentHistory.Read<DesktopBackdrops>(c,null,ImagesKey(p.SourceId));
        return pair!=null&&pair.ValidFor("both")&&p.HasDesktop==(pair.Desktop!=null)&&p.HasLock==(pair.Lock!=null)&&
            p.DesktopSlideCount==(pair.DesktopSlides?.Lengths.Length??0)&&p.LockSlideCount==(pair.LockSlides?.Lengths.Length??0)&&
            (pair.DesktopSlides==null||pair.DesktopSlides.Id==p.SlideshowId)&&
            (pair.LockSlides==null||pair.LockSlides.Id==p.SlideshowId)?pair:null;
    }

    long sequence;
    sealed record Entry(string AgentId,DesktopTask Task,long Order,DateTimeOffset CreatedAt,string Club,string State="queued",string? Summary=null,DateTimeOffset? RefreshVersion=null,bool PlacementSupported=false);
    readonly Dictionary<string,Entry> jobs=new(StringComparer.Ordinal);
    const int MaxJobs=500,MaxProfiles=100;
    // The wake is immediate. Allow one fallback heartbeat before reporting a missing Agent.
    static readonly TimeSpan DeliveryWindow=TimeSpan.FromSeconds(10),ResultWindow=TimeSpan.FromMinutes(2);
    void Prune(){
        var now=DateTimeOffset.UtcNow;
        foreach(var e in jobs.Values.ToArray()){
            if(!store.Exists(e.AgentId)||e.Task.ExpiresAt.AddMinutes(30)<=now){jobs.Remove(e.Task.Id);continue;}
            if(e.Task.ExpiresAt<=now&&e.State is "queued" or "delivered"){
                jobs[e.Task.Id]=Finish(e,"expired",e.State=="delivered"?
                    "Agent не вернул результат. Проверьте состояние ПК перед повтором.":
                    "Agent не принял задание вовремя. Проверьте связь и версии Agent и Service.");
                signals.Fleet();
            }
        }
        var deleted=profiles.Keys.Where(id=>!store.Exists(id)).ToArray();
        if(deleted.Length>0){
            var next=new Dictionary<string,DesktopLayoutProfile>(profiles,StringComparer.Ordinal);
            foreach(var id in deleted)next.Remove(id);
            SaveProfiles(next);
        }
    }
    static Entry Finish(Entry e,string state,string summary)=>e with{
        State=state,Summary=summary,Task=e.Task with{Background=null,Grid=null,Content=null,Renames=null,Archive=null}
    };
    void SetDeadline(string id,DateTimeOffset until){
        foreach(var e in jobs.Values.Where(x=>x.AgentId==id&&x.State is "queued" or "delivered").ToArray())
            jobs[e.Task.Id]=e with{Task=e.Task with{ExpiresAt=until}};
    }
    void Advance(string id){
        if(Busy(id)){
            SetDeadline(id,DateTimeOffset.UtcNow+DeliveryWindow);
            signals.Wake(id,false);
        }
        signals.Fleet();
    }
    // Only authenticated admin jobs with the remote capability. Local PIN state
    // neither grants permission nor delays work on the interactive Windows desktop.
    static bool Ready(AgentView? a)=>a is {Online:true,StationToolsReady:true,RemoteCommands:true};
    bool Busy(string id)=>jobs.Values.Any(j=>j.AgentId==id&&j.State is "queued" or "delivered");
    IResult Queue(string[] ids,string kind,DesktopGrid? grid=null,string? source=null,DesktopContent? content=null,
        DesktopRename[]? renames=null,DesktopBackground[]? images=null,bool applySource=false,string? repair=null,
        DateTimeOffset? refreshVersion=null,string? captureBackgrounds=null,bool includeFolders=false,DesktopFolderArchive? archive=null,bool? alignToGrid=null){
        if(ids is not {Length:>=1 and <=100}||ids.Any(id=>!TransferPolicyId(id)))return Results.BadRequest();
        lock(gate){
            Prune();
            var fleet=store.Views();
            var unique=ids.Distinct().ToArray();
            if(source!=null&&(!store.Exists(source)||(applySource?unique.Length!=1||unique[0]!=source:unique.Contains(source))))
                return Results.BadRequest(new{error="Проверьте выбор эталона и получателей."});
            if(unique.Any(id=>!Ready(fleet.FirstOrDefault(x=>x.Id==id))||Busy(id)))
                return Results.Conflict(new{error="Для немедленного запуска нужен доступный Agent без другого задания рабочего стола."});
            if(kind!="repair"&&unique.Any(id=>fleet.First(x=>x.Id==id).Snapshot?.AgentVersion!=ReleaseVersion.Current))
                return Results.Conflict(new{error="Обновите Agent. Прежние версии могут передать файлы и снимок экрана."});
            if(unique.Any(id=>store.ClubOf(id)!=store.ClubOf(source??unique[0])))
                return Results.BadRequest(new{error="Перенос разрешён внутри одного клуба."});
            var count=(kind=="images"?0:1)+(repair==null?0:1)+(images?.Length??0);
            if(count==0)return Results.BadRequest();
            // Keep the limit on live work, discarding the oldest finished rows first.
            var excess=jobs.Count+count*unique.Length-MaxJobs;
            if(excess>0){
                var old=jobs.Values.Where(j=>j.State is not ("queued" or "delivered")).OrderBy(j=>j.Order).Take(excess).ToArray();
                if(old.Length<excess)return Results.StatusCode(429);
                foreach(var e in old)jobs.Remove(e.Task.Id);
            }
            var now=DateTimeOffset.UtcNow;
            void Add(string id,string action,DesktopGrid? icons=null,DesktopBackground? background=null){
                var task=new DesktopTask(Guid.NewGuid().ToString("N"),action,icons,now+DeliveryWindow,
                    icons==null?null:content,icons==null?null:renames,background,captureBackgrounds,includeFolders,icons==null?null:archive,icons==null?null:alignToGrid);
                jobs.Add(task.Id,new(id,task,++sequence,now,fleet.First(a=>a.Id==id).Club,RefreshVersion:refreshVersion));
            }
            foreach(var id in unique){
                if(repair!=null)Add(id,repair);
                if(kind!="images")Add(id,renames is {Length:>0}?kind+"-edited":kind,grid);
                foreach(var image in images??[])Add(id,"wallpaper-"+image.Target,background:image);
            }
            foreach(var id in unique)signals.Wake(id,false);
            signals.Fleet();
            return Results.NoContent();
        }
    }
    IResult Capture(DesktopCaptureRequest r){
        if(r.IncludeFolders&&(!r.IncludeContent||!r.Confirm||r.RefreshMetadata))return Results.BadRequest();
        if(r.CaptureBackgrounds is not (null or "desktop" or "lock" or "both")||
            r.CaptureBackgrounds!=null&&(!r.Confirm||r.RefreshMetadata))return Results.BadRequest();
        if(r.IncludeContent&&!r.Confirm)return Results.BadRequest(new{error="Подтвердите копирование ярлыков."});
        if(!r.RefreshMetadata)return Queue([r.SourceId],r.IncludeContent?"capture-content":"capture",captureBackgrounds:r.CaptureBackgrounds,includeFolders:r.IncludeFolders);
        if(!r.IncludeContent||r.CapturedAt==null||!TransferPolicyId(r.SourceId))return Results.BadRequest();
        lock(gate){
            Prune();
            if(!profiles.TryGetValue(r.SourceId,out var p)||p.CapturedAt!=r.CapturedAt)
                return Results.Conflict(new{error="Эталон изменился. Откройте его заново."});
            return Queue([r.SourceId],"capture-content",refreshVersion:p.CapturedAt);
        }
    }
    sealed record Rollout(string[] AgentIds,bool Confirm,string? SourceId=null,DateTimeOffset? CapturedAt=null,
        bool IncludeContent=false,string[]? ExcludeIcons=null,bool ApplySource=false,bool Repair=false,bool QuarantineMissing=false,
        DesktopBackground? Background=null,string? ProfileBackgrounds=null,bool SkipGrid=false,bool Exact=false,bool? AlignToGrid=null);
    IResult Schedule(Rollout? r){
        if(r is not {Confirm:true}||r.Background?.Slideshow!=null||r.QuarantineMissing&&!r.Repair||r.Background!=null&&!DesktopAppearance.ValidBackground(r.Background)||
            r.AlignToGrid!=null&&!r.Exact||
            r.Exact&&(r.SourceId==null||!r.IncludeContent||r.Repair||r.SkipGrid||r.ApplySource||r.ExcludeIcons is {Length:>0})||
            r.ProfileBackgrounds is not (null or "desktop" or "lock" or "both")||
            r.ProfileBackgrounds!=null&&(r.Background!=null||r.SourceId==null)||r.SkipGrid&&(r.ProfileBackgrounds==null||r.IncludeContent||r.ExcludeIcons!=null))
            return Results.BadRequest(new{error="Проверьте параметры рабочего стола и формат обоев."});
        var repair=r.Repair?(r.QuarantineMissing?"repair":"repair-only"):null;
        if(r.SourceId!=null){
            if(r.CapturedAt==null)return Results.BadRequest();
            return Apply(new(r.SourceId,r.AgentIds,true,r.IncludeContent,r.ExcludeIcons,r.CapturedAt,r.ApplySource,r.Exact,r.AlignToGrid),
                repair,r.Background,r.ProfileBackgrounds,r.SkipGrid);
        }
        if(r.ApplySource||r.IncludeContent||r.CapturedAt!=null||r.ExcludeIcons!=null)return Results.BadRequest();
        if(r.Background!=null)return Queue(r.AgentIds,"images",images:[r.Background],repair:repair);
        return repair==null?Results.BadRequest():Queue(r.AgentIds,repair);
    }
    static bool TransferPolicyId(string? id)=>Guid.TryParseExact(id,"N",out _);
    IResult Apply(DesktopApplyRequest r,string? repair=null,DesktopBackground? image=null,string? profileBackgrounds=null,bool skipGrid=false){
        if(!r.Confirm||!TransferPolicyId(r.SourceId)||r.AlignToGrid!=null&&!r.Exact||r.Exact&&(!r.IncludeContent||r.ApplySource||r.CapturedAt==null||
            r.ExcludeIcons is {Length:>0}||skipGrid||repair!=null))return Results.BadRequest();
        lock(gate){
            Prune();
            if(!profiles.TryGetValue(r.SourceId,out var p))return Results.NotFound();
            if(r.Exact&&!p.CanSync)return Results.Conflict(new{error="Для точной синхронизации заново снимите полный эталон с ярлыками на обновлённом Agent."});
            if(r.AlignToGrid==false&&p.Grid.RawCoordinates!=true)return Results.Conflict(new{error="Для свободного размещения снимите новый полный эталон с подтверждёнными координатами Проводника."});
            if(r.CapturedAt!=null&&p.CapturedAt!=r.CapturedAt)return Results.Conflict(new{error="Эталон изменился. Просмотрите его заново."});
            DesktopBackground[]? images=image==null?null:[image];
            if(profileBackgrounds!=null){
                images=ReadImages(p)?.Select(profileBackgrounds);
                if(images==null)return Results.Conflict(new{error="Выбранных изображений нет в эталоне. Снимите его заново."});
                if(images.Any(bg=>bg.Slideshow is {} slides&&!ArchivePresent(slides.Id,bg.Target,slides.Bytes)))
                    return Results.Conflict(new{error="Файлы слайдшоу недоступны. Снимите эталон заново."});
                if(skipGrid)return Queue(r.AgentIds,"images",source:r.SourceId,images:images,applySource:r.ApplySource,repair:repair);
            }
            if(r.IncludeContent&&p.Content==null)return Results.Conflict(new{error="Снимите эталон заново, чтобы копировать ярлыки."});
            if(r.ExcludeIcons is {Length:>500})return Results.BadRequest();
            var excluded=(r.ExcludeIcons??[]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(!excluded.IsSubsetOf(p.Grid.Icons.Select(i=>i.Key)))return Results.BadRequest();
            // The source program inventory is only for the administrator's picker.
            // A layout-only task doesn't need to disclose the source PC's original paths.
            var grid=p.Grid with{Programs=null,Icons=p.Grid.Icons.Where(i=>!excluded.Contains(i.Key)).ToArray(),
                SystemIcons=p.Grid.SystemIcons?.Select(i=>new DesktopIcon(i.Key,i.X,i.Y)).ToArray()};
            if(grid.Icons.Length==0)return Results.BadRequest();
            grid=grid with{Icons=grid.Icons.Select(i=>i with{
                IconPng=i.IconPng??(!r.Exact&&(r.IncludeContent||i.Target!=null)&&i.UseTargetIcon!=true?i.OriginalIconPng:null),
                OriginalIconPng=r.Exact&&i.IconPng==null&&i.UseTargetIcon!=true?i.OriginalIconPng:null,OriginalTarget=r.IncludeContent&&i.Target==null?i.OriginalTarget:null
            }).ToArray()};
            var aliases=p.Renames?.Where(x=>!excluded.Contains(x.To)).ToArray();
            if((p.Renames is {Length:>0}||grid.Icons.Any(i=>i.Customized)||r.ApplySource)&&r.CapturedAt==null)
                return Results.Conflict(new{error="Проверьте версию изменённого эталона."});
            var content=r.IncludeContent?p.Content:null;
            if(content!=null)content=new(content.Entries.Where(e=>!excluded.Contains(e.Path)).ToArray());
            if(r.Exact&&p.Archive!=null&&!ArchivePresent(p.Archive))return Results.Conflict(new{error="Архив папок недоступен. Заново снимите эталон."});
            return Queue(r.AgentIds,r.Exact?"apply-content-exact":r.IncludeContent?"apply-content":"apply",grid,r.SourceId,content,aliases,images,r.ApplySource,repair,
                archive:r.Exact?p.Archive:null,alignToGrid:r.AlignToGrid);
        }
    }
    IResult Poll(string id,bool supportsShortcuts,bool supportsImages=false,bool supportsExact=false,bool supportsFolders=false,bool supportsSlides=false,bool supportsPlacement=false){
        lock(gate){
            Prune();
            var agent=store.Views().FirstOrDefault(a=>a.Id==id);
            if(!Ready(agent))return Results.NoContent();
            var e=jobs.Values.Where(j=>j.AgentId==id&&j.State is "queued" or "delivered").MinBy(j=>j.Order);
            if(e==null)return Results.NoContent();
            if(agent!.Club!=e.Club){
                jobs[e.Task.Id]=Finish(e,"failed","Изменился клуб станции.");
                signals.Fleet();
                return Results.NoContent();
            }
            // Even pre-release builds may share the same version. Never dispatch a
            // capture to a client that might send an image or ordinary file bytes.
            if(e.Task.Kind!="repair"&&agent!.Snapshot?.AgentVersion!=ReleaseVersion.Current||
               !supportsShortcuts&&e.Task.Kind is ("capture" or "capture-content")||e.Task.CaptureBackgrounds!=null&&!supportsImages||
               (!supportsShortcuts||!supportsExact)&&e.Task.Kind is ("apply-content-exact" or "apply-content-exact-edited")||
               !supportsFolders&&(e.Task.IncludeFolders||e.Task.Archive!=null)||
               !supportsSlides&&(e.Task.Background?.Slideshow!=null||e.Task.CaptureBackgrounds!=null)){
                jobs[e.Task.Id]=Finish(e,"failed","Обновите Agent и Service для работы с эталонами.");
                signals.Fleet();
                return Results.NoContent();
            }
            if(e.Task.AlignToGrid.HasValue&&!supportsPlacement){
                jobs[e.Task.Id]=Finish(e,"failed","Agent не поддерживает выбор выравнивания. Обновите Agent и Service.");
                signals.Fleet();
                return Results.NoContent();
            }
            if(e.State=="queued"){
                jobs[e.Task.Id]=e with{State="delivered",PlacementSupported=supportsPlacement};
                var transfer=e.Task.IncludeFolders||e.Task.Archive!=null||e.Task.CaptureBackgrounds!=null||e.Task.Background?.Slideshow!=null;
                SetDeadline(id,DateTimeOffset.UtcNow+(transfer?TimeSpan.FromMinutes(15):ResultWindow));
                signals.Fleet();
            }
            return Results.Ok(jobs[e.Task.Id].Task);
        }
    }
    sealed record DeleteReferenceRequest(string? SourceId,DateTimeOffset? CapturedAt,bool Confirm=false);
    IResult DeleteReference(DeleteReferenceRequest? request){
        if(request is not {Confirm:true,CapturedAt:not null}||!TransferPolicyId(request.SourceId))
            return Results.BadRequest(new{error="Проверьте идентификатор, версию эталона и подтверждение удаления."});
        lock(gate){
            Prune();
            var id=request.SourceId!;
            if(!profiles.TryGetValue(id,out var profile))return Results.NotFound();
            if(profile.CapturedAt!=request.CapturedAt||jobs.Values.Any(e=>e.AgentId==id&&
                e.State is ("queued" or "delivered")&&e.Task.Kind is ("capture" or "capture-content")))
                return Results.Conflict(new{error="Эталон изменился или снимается. Обновите список перед удалением."});
            // Only the saved reference is removed. SaveProfiles atomically removes its JPEGs,
            // while PruneArchives retains archives/slides referenced by immutable active jobs.
            var next=new Dictionary<string,DesktopLayoutProfile>(profiles,StringComparer.Ordinal);
            next.Remove(id);
            SaveProfiles(next);
            signals.Fleet();
            return Results.NoContent();
        }
    }
    sealed record CancelRequest(string AgentId,bool Confirm);
    IResult Cancel(string id,CancelRequest? request){
        if(request is not {Confirm:true}||!TransferPolicyId(id)||!TransferPolicyId(request.AgentId))
            return Results.BadRequest();
        lock(gate){
            Prune();
            if(!jobs.TryGetValue(id,out var entry)||entry.AgentId!=request.AgentId)return Results.NotFound();
            if(entry.State=="cancelled")return Results.NoContent();
            if(entry.State!="queued")return Results.Conflict(new{error="Задание уже передано или завершено."});
            jobs[id]=Finish(entry,"cancelled","Отменено до передачи на ПК.");
            signals.Fleet();
            return Results.NoContent();
        }
    }
    IResult Complete(string id,DesktopTaskResult r){
        if(r.Preview!=null)return Results.BadRequest();
        if(!TransferPolicyId(r.Id)||r.Summary is not {Length:>=1 and <=3000})return Results.BadRequest();
        lock(gate){Prune();if(!jobs.TryGetValue(r.Id,out var e)||e.AgentId!=id)return Results.NotFound();if(e.State is "completed" or "failed" or "partial")return Results.NoContent();if(e.State!="delivered")return Results.Conflict();
            if(e.Task.Kind is ("capture" or "capture-content")&&r.Success){
                if(r.Backdrops!=null&&!r.Backdrops.ValidFor(e.Task.CaptureBackgrounds)||
                    !DesktopLayout.ShortcutsOnly(r.Grid)||r.Grid!.Icons.Length==0&&r.Backdrops==null||r.Grid.Icons.Any(i=>i.Customized)||
                    (e.Task.Kind=="capture-content"?!DesktopContentRules.Valid(r.Content):r.Content!=null)||
                    r.Content?.Entries.Any(link=>!r.Grid.Icons.Any(icon=>icon.Key==link.Path))==true)return Results.BadRequest();
                // Only a capability-negotiated complete capture can attest unmodified pixel coordinates.
                var capturedGrid=r.Grid!;
                r=r with{Grid=capturedGrid with{RawCoordinates=e.PlacementSupported&&r.IncompleteGrid==false?capturedGrid.RawCoordinates:null}};
                if(e.Task.IncludeFolders!=(r.Archive!=null)||r.Archive!=null&&
                   (r.Archive.Id!=r.Id||!r.Archive.Valid(r.Grid)||r.IncompleteGrid!=false||!SealArchive(r.Archive)))
                    return Results.BadRequest();
                if(r.Backdrops is {} images&&(!SealSlides(r.Id,"desktop",images.DesktopSlides,images.Desktop)||
                   !SealSlides(r.Id,"lock",images.LockSlides,images.Lock)))return Results.BadRequest();
                var a=store.Views().FirstOrDefault(x=>x.Id==id);
                if(a==null)return Results.NotFound();
                var next=new Dictionary<string,DesktopLayoutProfile>(profiles,StringComparer.Ordinal);
                if(next.Count>=MaxProfiles&&!next.ContainsKey(id))next.Remove(next.Values.OrderBy(p=>p.CapturedAt).First().SourceId);
                if(e.RefreshVersion is {} version){
                    if(!next.TryGetValue(id,out var saved)||saved.CapturedAt!=version){
                        jobs[r.Id]=e with{State="failed",Summary="Эталон изменился. Значки не обновлены."};
                        signals.Fleet();return Results.NoContent();
                    }
                    try{
                        var refreshed=DesktopLayout.Refresh(saved,r.Grid,r.Content!);
                        var names=saved.Grid.Icons.Select(i=>i.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        // A metadata refresh does not explicitly replace the source icon list.
                        // A partial capture must never promote a profile to a removal authority.
                        next[id]=refreshed with{IncompleteGrid=r.IncompleteGrid!=false||!names.SetEquals(r.Grid.Icons.Select(i=>i.Key))?
                            true:saved.IncompleteGrid};
                    }
                    catch(InvalidDataException){
                        jobs[r.Id]=e with{State="failed",Summary="Проверьте размер и формат значков. Предыдущий эталон сохранён."};
                        signals.Fleet();return Results.NoContent();
                    }
                    var icons=next[id].Grid.Icons;
                    r=r with{Summary=$"Значки в эталоне · {icons.Count(i=>i.OriginalIconPng!=null||i.IconPng!=null)} из {icons.Length}. Раскладка сохранена."};
                }else{
                    // Preserve Explorer's exact coordinates. A hand-placed group can span several grid origins.
                    int desktopCount=r.Backdrops?.DesktopSlides?.Lengths.Length??0;
                    int lockCount=r.Backdrops?.LockSlides?.Lengths.Length??0;
                    next[id]=new(id,a.Name,DateTimeOffset.UtcNow,r.Grid,r.Content,r.Content?.Entries.Length??0,
                        HasDesktop:r.Backdrops?.Desktop!=null,HasLock:r.Backdrops?.Lock!=null,IncompleteGrid:r.IncompleteGrid,Archive:r.Archive,
                        SlideshowId:desktopCount+lockCount==0?null:r.Id,DesktopSlideCount:desktopCount,LockSlideCount:lockCount);
                }
                try{SaveProfiles(next,e.RefreshVersion==null?id:null,r.Backdrops);}catch(InvalidDataException){
                    jobs[r.Id]=e with{State="failed",Summary="Исчерпан лимит хранилища эталонов. Предыдущий эталон сохранён."};
                    signals.Fleet();return Results.NoContent();
                }}
            else if(r.Grid!=null||r.Content!=null||r.Backdrops!=null||r.Archive!=null)return Results.BadRequest();
            jobs[r.Id]=Finish(e,!r.Success?"failed":r.Partial?"partial":"completed",r.Summary);
            if(e.Task.CaptureBackgrounds!=null||e.Task.Background?.Slideshow!=null||e.Task.IncludeFolders||e.Task.Archive!=null)PruneArchives();
            Advance(id);return Results.NoContent();}
    }
    internal static void DispatchSelfTest(){
        var root=Directory.CreateTempSubdirectory("f5-offline-layouts-");
        try{
            var db=new Database(root.FullName);
            var now=DateTimeOffset.UtcNow;
            var snapshot=new Snapshot("PC","Windows",[],null,ReleaseVersion.Current);
            AgentRecord Station()=>new(Guid.NewGuid().ToString("N"),"PC","LAB","fixture",now.AddMinutes(-2),
                snapshot,[],StationTools:true,RemoteCommands:true);
            var source=Station() with{LastSeen=now};
            var target=Station();
            var invalid=new[]{
                Station() with{LastSeen=null,ServiceLastSeen=now},
                Station() with{Snapshot=null},
                Station() with{Snapshot=snapshot with{AgentVersion="0.0.1"}},
                Station() with{RemoteCommands=false,PinProtection=true},
                Station() with{StationTools=false}
            };
            using(var c=db.Open())using(var t=c.BeginTransaction()){
                foreach(var pc in invalid.Append(source).Append(target))Database.Put(c,t,"agents",pc.Id,Database.Json(pc));
                t.Commit();
            }
            var store=new Store(db);
            var layouts=new DesktopLayouts(store,new RealtimeSignals(store,"fixture"),db);
            var grid=new DesktopGrid(1920,1080,80,80,[new("Test.lnk",10,10)]);
            layouts.profiles[source.Id]=new(source.Id,source.Name,now,grid);
            var wallpaper=new DesktopBackground("both",Convert.FromBase64String("/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAMCAgICAgMCAgIDAwMDBAYEBAQEBAgGBgUGCQgKCgkICQkKDA8MCgsOCwkJDRENDg8QEBEQCgwSExIQEw8QEBD/2wBDAQMDAwQDBAgEBAgQCwkLEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBD/wAARCAACAAIDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAn/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFAEBAAAAAAAAAAAAAAAAAAAAAP/EABQRAQAAAAAAAAAAAAAAAAAAAAD/2gAMAwEAAhEDEQA/AJVAA//Z"));
            var photoProfile=layouts.profiles[source.Id] with{HasDesktop=true,HasLock=true};
            layouts.SaveProfiles(new(){[source.Id]=photoProfile},source.Id,new(wallpaper.Jpeg,wallpaper.Jpeg));
            var reopened=new DesktopLayouts(store,new RealtimeSignals(store,"fixture"),db);
            var pair=reopened.ReadImages(reopened.profiles[source.Id]);
            if(pair?.Desktop==null||pair.Lock==null||!pair.Desktop.SequenceEqual(wallpaper.Jpeg)||!pair.Lock.SequenceEqual(wallpaper.Jpeg))
                throw new Exception("Desktop profile image persistence");
            reopened.SaveProfiles(new());
            if(reopened.ReadImages(photoProfile)!=null)throw new Exception("Orphan desktop profile images");
            Console.WriteLine("PASS: reference backgrounds persist across reopen and are removed with the profile");
            var plan=new Rollout([target.Id],true,source.Id,now,Background:wallpaper);
            static void Expect(IResult result,int code){
                if((result as IStatusCodeHttpResult)?.StatusCode!=code)throw new Exception("Unexpected desktop status, expected "+code);
            }
            Expect(layouts.Schedule(plan),409);
            var backgroundOnly=new Rollout([target.Id],true,Background:wallpaper);
            Expect(layouts.Schedule(backgroundOnly),409);
            Expect(layouts.Apply(new(source.Id,[target.Id],true)),409);
            Expect(layouts.Capture(new(target.Id)),409);
            Expect(layouts.Schedule(new([target.Id],true,Repair:true)),409);
            store.Poll(target.Id,snapshot,false,stationTools:true,remoteCommands:true);
            Expect(layouts.Schedule(plan with{CapturedAt=now.AddDays(-1)}),409);
            foreach(var bad in invalid)Expect(layouts.Schedule(plan with{AgentIds=[target.Id,bad.Id]}),409);
            if(layouts.jobs.Count!=0)throw new Exception("Partial desktop queue");
            Expect(layouts.Schedule(plan),204);
            Expect(layouts.Schedule(plan),409);
            if(layouts.jobs.Count!=2||layouts.jobs.Values.Any(j=>j.State!="queued"||j.Task.ExpiresAt-j.CreatedAt!=DeliveryWindow))
                throw new Exception("Desktop delivery window");
            var expired=new DesktopLayouts(store,new RealtimeSignals(store,"fixture"),db);
            Expect(expired.Schedule(backgroundOnly),204);
            var queued=expired.jobs.Values.Single();
            expired.jobs[queued.Task.Id]=queued with{Task=queued.Task with{ExpiresAt=now.AddSeconds(-1)}};
            var cancel=new CancelRequest(target.Id,true);
            Expect(expired.Cancel(queued.Task.Id,cancel),409);
            var cancelled=new DesktopLayouts(store,new RealtimeSignals(store,"fixture"),db);
            cancelled.profiles[source.Id]=layouts.profiles[source.Id];
            Expect(cancelled.Schedule(plan),204);
            var layoutId=cancelled.jobs.Values.Single(x=>x.Task.Kind=="apply").Task.Id;
            var wallpaperId=cancelled.jobs.Values.Single(x=>x.Task.Kind=="wallpaper-both").Task.Id;
            Expect(cancelled.Cancel(layoutId,new(target.Id,false)),400);
            Expect(cancelled.Cancel(layoutId,new(source.Id,true)),404);
            Expect(cancelled.Cancel(Guid.NewGuid().ToString("N"),cancel),404);
            Expect(cancelled.Cancel(layoutId,cancel),204);
            Expect(cancelled.Cancel(layoutId,cancel),204);
            Expect(cancelled.Complete(target.Id,new(layoutId,true,"Fixture")),409);
            if(!cancelled.Busy(target.Id)||cancelled.jobs[wallpaperId].State!="queued")throw new Exception("Cancelled sibling desktop task");
            Expect(cancelled.Cancel(wallpaperId,cancel),204);
            store.Poll(target.Id,snapshot,false,stationTools:true,remoteCommands:true);
            Expect(cancelled.Poll(target.Id,true),204);
            if(cancelled.Busy(target.Id)||cancelled.jobs.Count!=2||cancelled.jobs.Values.Any(x=>x.State!="cancelled"))
                throw new Exception("Desktop cancellation history");
            Expect(expired.Poll(target.Id,true),204);
            if(expired.jobs[queued.Task.Id].State!="expired")throw new Exception("Stale wallpaper delivery");
            foreach(var kind in new[]{"apply","wallpaper-both"}){
                if((layouts.Poll(target.Id,true) as IValueHttpResult)?.Value is not DesktopTask task||task.Kind!=kind)
                    throw new Exception("Desktop reconnect delivery order");
                Expect(layouts.Cancel(task.Id,cancel),409);
                Expect(layouts.Complete(target.Id,new(task.Id,true,"Fixture")),204);
                Expect(layouts.Cancel(task.Id,cancel),409);
            }
            Console.WriteLine("PASS: desktop task cancellation before delivery only, station binding, idempotency and history");
            Expect(layouts.Poll(target.Id,true),204);
            var exact=plan with{IncludeContent=true,Exact=true,Background=null};
            var profile=layouts.profiles[source.Id] with{Content=new([])};
            layouts.profiles[source.Id]=profile;
            Expect(layouts.Schedule(exact),409);
            layouts.profiles[source.Id]=profile with{IncompleteGrid=true};
            Expect(layouts.Schedule(exact),409);
            layouts.profiles[source.Id]=profile with{IncompleteGrid=false};
            foreach(var invalidPlan in new[]{exact with{IncludeContent=false},exact with{Confirm=false},exact with{ApplySource=true},
                exact with{ExcludeIcons=["Test.lnk"]},exact with{Repair=true},exact with{CapturedAt=null},exact with{AgentIds=[source.Id]}})
                Expect(layouts.Schedule(invalidPlan),400);
            Expect(layouts.Schedule(exact),204);
            Expect(layouts.Poll(target.Id,true,true,false),204);
            if(layouts.Busy(target.Id)||!layouts.jobs.Values.Any(j=>j.Task.Kind=="apply-content-exact"&&j.State=="failed"))
                throw new Exception("Incompatible client received an exact rollout");
            Expect(layouts.Schedule(exact),204);
            if((layouts.Poll(target.Id,true,true,true) as IValueHttpResult)?.Value is not DesktopTask {Kind:"apply-content-exact",Content:not null} sync)
                throw new Exception("Exact desktop rollout not delivered");
            Expect(layouts.Complete(target.Id,new(sync.Id,true,"Verified")),204);
            Console.WriteLine("PASS: exact desktop sync requires a complete snapshot, revision and matching agent");
            // Explicit placement is optional for historical clients; a new request must never silently use old adaptive placement.
            Expect(layouts.Schedule(exact with{AlignToGrid=false}),409);
            Expect(layouts.Schedule(exact with{Exact=false,AlignToGrid=true}),400);
            Expect(layouts.Schedule(backgroundOnly with{AlignToGrid=true}),400);
            Expect(layouts.Schedule(exact with{AlignToGrid=true}),204);
            Expect(layouts.Poll(target.Id,true,true,true,true,true),204);
            if(layouts.Busy(target.Id))throw new Exception("Unsupported explicit placement was delivered");
            Expect(layouts.Schedule(exact with{AlignToGrid=true}),204);
            if((layouts.Poll(target.Id,true,true,true,true,true,true) as IValueHttpResult)?.Value is not DesktopTask {AlignToGrid:true} aligned)
                throw new Exception("Aligned desktop rollout not delivered");
            Expect(layouts.Complete(target.Id,new(aligned.Id,true,"Verified fixture")),204);
            layouts.profiles[source.Id]=profile with{IncompleteGrid=false,Grid=grid with{RawCoordinates=true}};
            Expect(layouts.Schedule(exact with{AlignToGrid=false}),204);
            if((layouts.Poll(target.Id,true,true,true,true,true,true) as IValueHttpResult)?.Value is not DesktopTask {AlignToGrid:false,Grid.RawCoordinates:true} free)
                throw new Exception("Raw desktop rollout not delivered");
            Expect(layouts.Complete(target.Id,new(free.Id,true,"Verified fixture")),204);
            Console.WriteLine("PASS: explicit grid/free placement capability and legacy raw-proof gate");

            layouts.ArchiveSelfTest(source.Id,target.Id,grid);
            Console.WriteLine("PASS: desktop wake, prompt failure, ordered steps, no delayed delivery to offline PCs");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();root.Delete(true);}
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
                    p.SourceId,p.SourceName,p.CapturedAt,p.ContentCount,canCopy=p.Content!=null,canSync=p.CanSync,p.HasDesktop,p.HasLock,p.DesktopSlideCount,p.LockSlideCount,
                    archive=p.Archive==null?null:new{p.Archive.Folders,p.Archive.Bytes,p.Archive.FileCount,p.Archive.Excluded},
                    backdrops=detail!=null&&ReadImages(p) is {} images?new{images.Desktop,images.Lock}:null,
                    grid=detail!=null?p.Grid:p.Grid with{Programs=null,
                        SystemIcons=p.Grid.SystemIcons?.Select(i=>new DesktopIcon(i.Key,i.X,i.Y)).ToArray(),Icons=p.Grid.Icons.Select(i=>new DesktopIcon(i.Key,i.X,i.Y)).ToArray()}
                }).ToArray();
                var tasks=jobs.Values.OrderBy(j=>j.Order).Select(e=>new DesktopTaskView(e.Task.Id,e.AgentId,e.Task.Kind,e.State,e.Summary,e.Task.ExpiresAt,e.CreatedAt)).ToArray();
                return Results.Ok(new{profiles=list,tasks});
            }
        });
        admin.MapPost("/desktop/rollout",async Task<IResult>(HttpContext ctx)=>Schedule(await ReadAdmin<Rollout>(ctx,5*1024*1024)));
        admin.MapPost("/desktop/layouts/delete",async Task<IResult>(HttpContext ctx)=>
            AdminSessions.SameOrigin(ctx)?DeleteReference(await ReadAdmin<DeleteReferenceRequest>(ctx,4096)):Results.Unauthorized());
        admin.MapPost("/desktop/tasks/{id}/cancel",async Task<IResult>(HttpContext ctx,string id)=>
            AdminSessions.SameOrigin(ctx)?Cancel(id,await ReadAdmin<CancelRequest>(ctx,4096)):Results.Unauthorized());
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
                    if(edited.Archive==null&&r.Folders is {Length:>0})return Results.BadRequest();
                    edited=edited with{Archive=edited.Archive?.Edit(edited.Grid,r.Folders)};
                    SaveProfiles(new(profiles,StringComparer.Ordinal){[r.SourceId]=edited});
                    signals.Fleet();
                    return Results.Ok(edited with{Content=null,Preview=null});
                }catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
            }
        });
        admin.MapPost("/desktop/apply",(DesktopApplyRequest r)=>Apply(r));
        admin.MapPost("/desktop/repair",(DesktopRepairRequest r)=>r.Confirm?Queue(r.AgentIds,r.TaskKind()):Results.BadRequest());
        agent.MapGet("/desktop/work",(HttpContext c,string id)=>store.Auth(id,bearer(c))?Poll(id,c.Request.Query["shortcuts"]=="1",c.Request.Query["backgrounds"]=="1",c.Request.Query["exact"]=="1",c.Request.Query["folders"]=="1",c.Request.Query["slides"]=="1",c.Request.Query["placement"]=="1"):Results.Unauthorized());
        agent.MapPost("/desktop/archive/upload",(HttpContext c,string id)=>ArchiveRequest(c,id,bearer,true));
        agent.MapPost("/desktop/archive/read",(HttpContext c,string id)=>ArchiveRequest(c,id,bearer,false));
        agent.MapPost("/desktop/result",async Task<IResult>(HttpContext c,string id)=>{
            if(!store.Auth(id,bearer(c)))return Results.Unauthorized();
            var limit=c.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
            if(limit is {IsReadOnly:false})limit.MaxRequestBodySize=LocalTransport.DesktopResultLimit;
            if(!c.Request.HasJsonContentType())return Results.BadRequest();
            try{
                var result=await c.Request.ReadFromJsonAsync<DesktopTaskResult>(c.RequestAborted);
                return result==null?Results.BadRequest():Complete(id,result);
            }catch(System.Text.Json.JsonException){return Results.BadRequest();}
        });
    }
}
