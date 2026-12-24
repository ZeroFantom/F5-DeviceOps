using F5.Shared;

// Questions and answers stay in bounded volatile memory. Only the operator's host list is durable.
internal sealed partial class GuestInferencePool {
    internal sealed record Policy(long Revision,bool Enabled,string[] Hosts,string[] GameHosts);
    sealed class Request(string source,string session,string club,PoolQuestion input,DateTimeOffset now) {
        internal readonly string Source=source,Session=session,Club=club,Id=input.Id;
        internal readonly DateTimeOffset Created=now;
        internal DateTimeOffset ClientSeen=now;
        internal string? Host,Answer;
        internal PoolQuestion? Input=input;
        internal string State="queued";
    }
    sealed record Node(string State,DateTimeOffset At);
    sealed record Dispatch(string Source,string Host,long WaitMs,DateTimeOffset At);
    readonly object gate=new();
    readonly Database db;
    readonly Dictionary<string,Request> requests=new();
    readonly Dictionary<string,Node> nodes=new();
    readonly Queue<Dispatch> recent=new();
    const string Key="guest-inference-pool";
    Policy policy;
    readonly Func<DateTimeOffset> utcNow;
    internal GuestInferencePool(Database db,Func<DateTimeOffset>? clock=null){
        utcNow=clock??(()=>DateTimeOffset.UtcNow);
        this.db=db;using var c=db.Open();policy=EquipmentHistory.Read<Policy>(c,null,Key)??new(0,false,[],[]);
    }
    internal GuestState Apply(string id,GuestState state,Func<string,string?> clubOf){
        lock(gate)return state with{PoolEnabled=state.Enabled&&policy.Enabled&&clubOf(id) is {} club&&policy.Hosts.Any(h=>h!=id&&clubOf(h)==club),PoolHost=policy.Enabled&&policy.Hosts.Contains(id),MinecraftHost=policy.GameHosts.Contains(id)};
    }
    void Prune(DateTimeOffset now){
        foreach(var r in requests.Values.ToArray()){
            if(now-r.ClientSeen>TimeSpan.FromSeconds(25)||now-r.Created>TimeSpan.FromMinutes(2))requests.Remove(r.Id);
            else if(r.State=="running"&&(!nodes.TryGetValue(r.Host!,out var node)||now-node.At>TimeSpan.FromSeconds(20)))Finish(r,null);
        }
    }
    static void Finish(Request r,string? answer){r.Input=null;r.Answer=answer;r.State=answer==null?"unavailable":"completed";}
    internal async Task Cleanup(CancellationToken ct){
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(10));
        while(await timer.WaitForNextTickAsync(ct))lock(gate)Prune(utcNow());
    }
    internal IResult Configure(Policy change,Func<string,bool> exists){
        if(change.GameHosts==null||change.GameHosts.Length>100||change.GameHosts.Distinct().Count()!=change.GameHosts.Length||change.GameHosts.Any(id=>!Guid.TryParseExact(id,"N",out _)||!exists(id))||change.Hosts==null||change.Hosts.Intersect(change.GameHosts).Any()||change.Hosts.Length>100||change.Hosts.Distinct().Count()!=change.Hosts.Length||
            change.Hosts.Any(id=>!Guid.TryParseExact(id,"N",out _)||!exists(id))||change.Enabled&&change.Hosts.Length==0)return Results.BadRequest();
        lock(gate){
            if(policy.Revision!=change.Revision)return Results.Conflict();
            var next=change with{Revision=checked(policy.Revision+1)};
            using var c=db.Open();using var tx=c.BeginTransaction();Database.Put(c,tx,"settings",Key,Database.Json(next));tx.Commit();
            policy=next;requests.Clear();nodes.Clear();worlds.Clear();seats.Clear();return Results.NoContent();
        }
    }
    internal object View(bool canChange){
        lock(gate){var now=utcNow();Prune(now);return new{policy,canChange,worlds=policy.GameHosts.Select(id=>new{id,report=worlds.TryGetValue(id,out var w)&&Fresh(w)?w.Report:null}).ToArray(),queued=requests.Values.Count(x=>x.State=="queued"),
            nodes=policy.Hosts.Select(id=>new{id,state=nodes.TryGetValue(id,out var n)&&now-n.At<TimeSpan.FromSeconds(20)?n.State:"offline"}).ToArray(),recent=recent.Reverse().ToArray()};}
    }
    internal IResult Submit(string source,string session,string club,PoolQuestion q,Func<string,string?> clubOf){
        if(!Guid.TryParseExact(q.Id,"N",out _)||string.IsNullOrWhiteSpace(q.Question)||q.Question.Length>500||q.Materials is not {Length:>0 and <=6}||
            q.Materials.Any(x=>string.IsNullOrWhiteSpace(x)||x.Length>4000)||q.Materials.Sum(x=>x.Length)>6000)return Results.BadRequest();
        lock(gate){
            var now=utcNow();Prune(now);
            if(!policy.Enabled||!policy.Hosts.Any(h=>h!=source&&clubOf(h)==club))return Results.Conflict();
            if(requests.TryGetValue(q.Id,out var prior))return prior.Source==source&&prior.Session==session?Results.Ok(new PoolReply(prior.State)):Results.Conflict();
            if(requests.Count>=32||requests.Values.Any(x=>x.Source==source&&x.State is "queued" or "running"))return Results.StatusCode(429);
            requests.Add(q.Id,new(source,session,club,q,now));return Results.Ok(new PoolReply("queued"));
        }
    }
    internal IResult Read(string source,string session,string club,PoolId id,bool cancel){
        lock(gate){var now=utcNow();Prune(now);
            if(id.Id==null||!requests.TryGetValue(id.Id,out var r)||r.Source!=source||r.Session!=session||r.Club!=club)return Results.NotFound();
            if(cancel){requests.Remove(id.Id);return Results.NoContent();}
            r.ClientSeen=now;return Results.Ok(new PoolReply(r.State,r.Answer));
        }
    }
    internal IResult Poll(string host,string club,PoolWorker worker,bool permitted,Func<string,string,string,bool> live){
        if(worker.State is not ("ready" or "occupied" or "no-model" or "no-memory" or "running")||
            worker.ActiveId!=null&&!Guid.TryParseExact(worker.ActiveId,"N",out _))return Results.BadRequest();
        lock(gate){
            var now=utcNow();Prune(now);
            if(!policy.Enabled||!policy.Hosts.Contains(host))return Results.StatusCode(403);
            var active=requests.Values.FirstOrDefault(x=>x.Host==host&&x.State=="running");
            var state=permitted?worker.State:"occupied";nodes[host]=new(state,now);
            if(active!=null){
                if(!permitted||active.Club!=club||!live(active.Source,active.Session,active.Club)||state!="running"||active.Id!=worker.ActiveId)Finish(active,null);
                else return Results.Ok(new PoolAssignment(active.Id,"",[]));
            }
            if(state!="ready"||worker.ActiveId!=null)return Results.NoContent();
            foreach(var r in requests.Values.Where(x=>x.State=="queued"&&x.Source!=host&&x.Club==club).OrderBy(x=>x.Created)){
                if(!live(r.Source,r.Session,r.Club)){Finish(r,null);continue;}
                r.State="running";r.Host=host;nodes[host]=new("running",now);
                recent.Enqueue(new(r.Source,host,(long)(now-r.Created).TotalMilliseconds,now));if(recent.Count>32)recent.Dequeue();
                var input=r.Input!;r.Input=null;return Results.Ok(new PoolAssignment(r.Id,input.Question,input.Materials));
            }
            return Results.NoContent();
        }
    }
    internal IResult Complete(string host,string club,PoolResult result,Func<string,string,string,bool> live){
        if(result.Answer?.Length>4000||!Guid.TryParseExact(result.Id,"N",out _))return Results.BadRequest();
        lock(gate){Prune(utcNow());
            if(!policy.Enabled||!policy.Hosts.Contains(host)||!requests.TryGetValue(result.Id,out var r)||r.Host!=host||r.Club!=club||r.State!="running"||!live(r.Source,r.Session,r.Club))return Results.Conflict();
            Finish(r,string.IsNullOrWhiteSpace(result.Answer)?null:result.Answer);return Results.NoContent();
        }
    }
}
