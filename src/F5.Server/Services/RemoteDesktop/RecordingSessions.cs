using F5.Shared;

// One short-lived recording per station. The web lease never goes to the station,
// and the per-capture ID offered to the station cannot control the web lease.
internal sealed partial class RecordingSessions(Database database) {
    const int MaxConcurrentRecordings = 32;
    const string Saved="recorded-ui-steps-v1";
    sealed record Flow(string Key,int Revision,string Name,string Target,string? Application,string? Sha256,
        RecordingStep[] Steps,DateTimeOffset UpdatedAt);
    sealed record Edit(string Key,int Revision,string Name,int[] Order,string? RecordingId=null);
    sealed record Source(string Owner,string Target,RecordingFrame Frame,DateTimeOffset Until);
    readonly Dictionary<string,Source> sources=new();
    Flow[] List(){
        using var c=database.Open();
        return EquipmentHistory.Read<Flow[]>(c,null,Saved)??[];
    }
    void Prune(DateTimeOffset now){
        foreach(var id in sources.Where(x=>x.Value.Until<=now).Select(x=>x.Key).ToArray())sources.Remove(id);
    }
    // Allow reordering or pruning real captured controls, never injecting arbitrary UI actions.
    IResult Save(string owner,Edit edit){
        if(!Guid.TryParseExact(edit.Key,"N",out _)||edit.Name is not {Length:>0 and <=80}||edit.Name!=edit.Name.Trim()||
            edit.Name.Any(char.IsControl)||edit.Order is not {Length:>0 and <=RecordingProtocol.Limit}||
            edit.Order.Distinct().Count()!=edit.Order.Length||edit.Revision is <0 or int.MaxValue)
            return Results.BadRequest(new{error="Проверьте название и шаги."});
        lock(gate){
            var now=DateTimeOffset.UtcNow;
            Prune(now);
            var all=List();
            var old=all.FirstOrDefault(x=>x.Key==edit.Key);
            if((old?.Revision??0)!=edit.Revision)return Results.Conflict(new{error="Сценарий изменён. Откройте актуальную версию."});
            if(old==null&&all.Length>=100)return Results.Conflict(new{error="В библиотеке уже 100 записей."});
            var source=old;
            if(edit.RecordingId!=null){
                if(!sources.TryGetValue(edit.RecordingId,out var row)||row.Owner!=owner)
                    return Results.Conflict(new{error="Срок хранения записи истёк. Запишите сценарий заново."});
                var frame=row.Frame;
                source=new(edit.Key,0,edit.Name,row.Target,frame.Application,frame.Sha256,frame.Steps,now);
            }
            if(source==null||edit.Order.Any(i=>i<0||i>=source.Steps.Length))return Results.BadRequest();
            var flow=source with{Name=edit.Name,Revision=edit.Revision+1,UpdatedAt=now,Steps=edit.Order.Select(i=>source.Steps[i]).ToArray()};
            StoreFlows(all.Where(x=>x.Key!=edit.Key).Prepend(flow).ToArray());
            return Results.Ok(flow);
        }
    }
    void StoreFlows(Flow[] flows){
        using var c=database.Open();using var tx=c.BeginTransaction();
        Database.Put(c,tx,"settings",Saved,Database.Json(flows));
        tx.Commit();
    }
    IResult Delete(string key,int revision){
        lock(gate){
            var all=List();
            var old=all.FirstOrDefault(x=>x.Key==key);
            if(old==null)return Results.NotFound();
            if(old.Revision!=revision)return Results.Conflict(new{error="Сценарий изменён. Откройте актуальную версию."});
            StoreFlows(all.Where(x=>x.Key!=key).ToArray());
            return Results.NoContent();
        }
    }
    internal void Map(RouteGroupBuilder admin,RouteGroupBuilder agent,Store store,Releases releases,Func<HttpContext,string> bearer){
        admin.MapGet("/recordings",()=>Results.Ok(List()));
        admin.MapPost("/recordings",(HttpContext ctx,Edit edit)=>AdminSessions.SameOrigin(ctx)?Save(Secrets.Hash(bearer(ctx)),edit):Results.Unauthorized());
        admin.MapDelete("/recordings/{key}",(HttpContext ctx,string key,int revision)=>
            AdminSessions.SameOrigin(ctx)?Delete(key,revision):Results.Unauthorized());
        agent.MapPost("/recording/play",(HttpContext ctx,string id,RecordingPlayback req)=>{
            if(!store.Auth(id,bearer(ctx)))return Results.Unauthorized();
            if(!Guid.TryParseExact(req.Id,"N",out _)||releases.Target(id)?.State=="applying"||store.PcBusy(id))return Results.Conflict();
            return Progress(id,req);
        });
    }
    sealed class Capture(string owner,string lease,string target,DateTimeOffset now){
        public readonly string Owner=owner,Lease=lease,Target=target;
        public readonly DateTimeOffset Created=now;
        public DateTimeOffset Renewed=now,LastReport=now;
        public RecordingFrame Frame=new(Guid.NewGuid().ToString("N"),"requested",[]);
        public string Command="start";
        public RecordingPlan? Plan;
        public int Completed;
        public bool Active=>!RecordingProtocol.Done(Frame.Phase);
        public RecordingOrder Order=>new(Frame.Id,Target,Command);
    }
    readonly object gate=new();
    readonly Dictionary<string,Capture> sessions=new();

    Capture? Current(string pc,DateTimeOffset now){
        if(!sessions.TryGetValue(pc,out var s))return null;
        if(now-s.Renewed>TimeSpan.FromSeconds(25)){sessions.Remove(pc);return null;}
        if(s.Active&&(now-s.Created>TimeSpan.FromMinutes(RecordingProtocol.Minutes)||
           now-s.LastReport>TimeSpan.FromSeconds(s.Frame.Phase=="requested"?90:15)))
            s.Frame=s.Frame with{Phase="failed",Error="expired"};
        return s;
    }
    internal bool Busy(string pc){lock(gate)return Current(pc,DateTimeOffset.UtcNow)?.Active==true;}
    internal RecordingOrder? Offer(string pc,string? declined){
        lock(gate){
            var s=Current(pc,DateTimeOffset.UtcNow);
            if(s is {Frame.Phase:"requested"}&&s.Frame.Id==declined)s.Frame=s.Frame with{Phase="failed",Error="cancelled"};
            return s is {Command:"start" or "play",Frame.Phase:"requested"}?s.Order:null;
        }
    }
    internal IResult Control(string pc,string owner,RecordingControl request,bool eligible){
        if(!Guid.TryParseExact(request.LeaseId,"N",out _))return Results.BadRequest();
        lock(gate){
            var now=DateTimeOffset.UtcNow;
            var s=Current(pc,now);
            if(request.Command is "start" or "play"){
                var target=request.Target;
                RecordingPlan? plan=null;
                if(request.Command=="play"){
                    var saved=List().FirstOrDefault(f=>f.Key==request.Key&&f.Revision==request.Revision);
                    if(saved==null)return Results.Conflict(new{error="Сохраните изменения и откройте актуальную версию."});
                    target=saved.Target;
                    plan=new(saved.Application??"",saved.Steps);
                    if(!RecordingProtocol.Replayable(target,plan))return Results.BadRequest(new{error="Эту запись нельзя запустить напрямую."});
                }
                if(!RecordingProtocol.Target(target))return Results.BadRequest();
                if(!eligible)return Results.Conflict(new{error="Проверьте связь с Agent, завершите другие задания и закройте вручную открытый Worker."});
                if(s?.Active==true)return Results.Conflict(new{error="На этой станции уже идёт запись."});
                foreach(var key in sessions.Keys.ToArray())Current(key,now);
                // Playback consumes a fixed, validated plan. Live capture has a separate, smaller memory budget.
                var playback = plan != null;
                var limit = playback ? DeviceOpsDefaults.Server.MaxStationsPerBatch : MaxConcurrentRecordings;
                if (sessions.Count(pair => pair.Key != pc && (pair.Value.Plan != null) == playback) >= limit)
                    return Results.Conflict(new { error = playback
                        ? "Достигнут лимит одновременных воспроизведений."
                        : "Достигнут лимит одновременных записей." });
                sessions[pc]=s=new(owner,request.LeaseId,target!,now){Command=request.Command,Plan=plan};
            }
            if(s==null||s.Owner!=owner||s.Lease!=request.LeaseId)return Results.NotFound();
            switch(request.Command){
                case "start":case "play":case "read":break;
                case "stop":
                    s.Command="stop";
                    if(s.Plan!=null&&s.Active)s.Frame=s.Frame with{Phase="failed",Error="cancelled"};
                    else if(s.Frame.Phase=="requested")s.Frame=s.Frame with{Phase="stopped"};
                    break;
                case "pause" when s.Frame.Phase=="recording"&&s.Command!="stop":s.Command="pause";break;
                case "resume" when s.Frame.Phase=="paused"&&s.Command!="stop":s.Command="resume";break;
                default:return Results.Conflict(new{error="Состояние записи изменилось."});
            }
            s.Renewed=now;
            return Results.Ok(new{target=s.Target,command=s.Command,frame=s.Frame,completed=s.Completed});
        }
    }
    IResult Progress(string pc,RecordingPlayback report){
        lock(gate){
            var now=DateTimeOffset.UtcNow;
            var s=Current(pc,now);
            if(s==null||s.Plan==null||s.Frame.Id!=report.Id||s.Command!="play"||!s.Active)return Results.Conflict();
            if(report.Completed<s.Completed||report.Completed>s.Completed+1||report.Completed>s.Plan.Steps.Length||
               report.State is not ("waiting" or "playing" or "stopped" or "failed" or "cancelled")||
               report.State=="stopped"&&(s.Frame.Phase!="playing"||report.Completed!=s.Plan.Steps.Length)||
               report.State=="playing"&&s.Frame.Phase=="waiting"&&report.Completed!=0||
               report.State=="waiting"&&(s.Frame.Phase=="playing"||report.Completed!=0)||
               s.Frame.Phase=="requested"&&report.State is not ("waiting" or "failed" or "cancelled"))return Results.BadRequest();
            s.Completed=report.Completed;
            s.LastReport=now;
            s.Frame=s.Frame with{Phase=report.State=="cancelled"?"failed":report.State,
                Error=report.State switch{"failed"=>"unavailable","cancelled"=>"cancelled",_=>null}};
            return Results.Ok(s.Plan);
        }
    }
    internal IResult Exchange(string pc,RecordingFrame frame){
        lock(gate){
            var now=DateTimeOffset.UtcNow;
            var s=Current(pc,now);
            if(s==null||s.Plan!=null||!s.Active||s.Frame.Id!=frame.Id)return Results.Conflict();
            var old=s.Frame;
            if(!RecordingProtocol.Valid(s.Target,frame)||
               old.Phase=="requested"&&frame.Phase is not ("waiting" or "failed")||
               old.Phase is "recording" or "paused"&&frame.Phase=="waiting"||
               old.Application!=null&&old.Application!=frame.Application||old.Sha256!=null&&old.Sha256!=frame.Sha256||
               old.Phase=="paused"&&s.Command=="pause"&&frame.Steps.Length!=old.Steps.Length||
               frame.Steps.Length<old.Steps.Length||!old.Steps.SequenceEqual(frame.Steps.Take(old.Steps.Length)))return Results.BadRequest();
            if(frame.Phase=="stopped"&&frame.Steps.Length!=0){
                Prune(now);
                if(sources.Count>=100)sources.Remove(sources.MinBy(row=>row.Value.Until).Key);
                sources[frame.Id]=new(s.Owner,s.Target,frame,now.AddMinutes(15));
            }
            s.Frame=frame;
            s.LastReport=now;
            return Results.Ok(s.Order);
        }
    }
}
