using F5.Shared;

// One short-lived recording per station. The web lease never goes to the station,
// and the per-capture ID offered to the station cannot control the web lease.
internal sealed class RecordingSessions {
    sealed class Capture(string owner,string lease,string target,DateTimeOffset now){
        public readonly string Owner=owner,Lease=lease,Target=target;
        public readonly DateTimeOffset Created=now;
        public DateTimeOffset Renewed=now,LastReport=now;
        public RecordingFrame Frame=new(Guid.NewGuid().ToString("N"),"requested",[]);
        public string Command="start";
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
            return s is {Command:"start",Frame.Phase:"requested"}?s.Order:null;
        }
    }
    internal IResult Control(string pc,string owner,RecordingControl request,bool eligible){
        if(!Guid.TryParseExact(request.LeaseId,"N",out _))return Results.BadRequest();
        lock(gate){
            var now=DateTimeOffset.UtcNow;
            var s=Current(pc,now);
            if(request.Command=="start"){
                if(!RecordingProtocol.Target(request.Target))return Results.BadRequest();
                if(!eligible)return Results.Conflict(new{error="Проверьте связь с Agent, завершите другие задания и закройте вручную открытый Worker."});
                if(s?.Active==true)return Results.Conflict(new{error="На этой станции уже идёт запись."});
                foreach(var key in sessions.Keys.ToArray())Current(key,now);
                if(sessions.Count>=32&&s==null)return Results.Conflict(new{error="Достигнут лимит одновременных записей."});
                sessions[pc]=s=new(owner,request.LeaseId,request.Target!,now);
            }
            if(s==null||s.Owner!=owner||s.Lease!=request.LeaseId)return Results.NotFound();
            switch(request.Command){
                case "start":case "read":break;
                case "stop":
                    s.Command="stop";
                    if(s.Frame.Phase=="requested")s.Frame=s.Frame with{Phase="stopped"};
                    break;
                case "pause" when s.Frame.Phase=="recording"&&s.Command!="stop":s.Command="pause";break;
                case "resume" when s.Frame.Phase=="paused"&&s.Command!="stop":s.Command="resume";break;
                default:return Results.Conflict(new{error="Состояние записи изменилось."});
            }
            s.Renewed=now;
            return Results.Ok(new{target=s.Target,command=s.Command,frame=s.Frame});
        }
    }
    internal IResult Exchange(string pc,RecordingFrame frame){
        lock(gate){
            var now=DateTimeOffset.UtcNow;
            var s=Current(pc,now);
            if(s==null||!s.Active||s.Frame.Id!=frame.Id)return Results.Conflict();
            var old=s.Frame;
            if(!RecordingProtocol.Valid(s.Target,frame)||
               old.Phase=="requested"&&frame.Phase is not ("waiting" or "failed")||
               old.Phase is "recording" or "paused"&&frame.Phase=="waiting"||
               old.Application!=null&&old.Application!=frame.Application||old.Sha256!=null&&old.Sha256!=frame.Sha256||
               old.Phase=="paused"&&s.Command=="pause"&&frame.Steps.Length!=old.Steps.Length||
               frame.Steps.Length<old.Steps.Length||!old.Steps.SequenceEqual(frame.Steps.Take(old.Steps.Length)))return Results.BadRequest();
            s.Frame=frame;
            s.LastReport=now;
            return Results.Ok(s.Order);
        }
    }
}
