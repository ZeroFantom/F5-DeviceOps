using F5.Shared;

// A guest may request fixed, permitted connection checks on their own station only.
// Session generations are kept here, never in the durable job or its audit fields.
sealed class GuestNetworkAccess {
    sealed record Grant(string Session,string JobId,DateTimeOffset Issued);
    readonly object gate=new();
    readonly Dictionary<string,Grant> grants=new();
    // Keep the permit and the poll atomic with respect to a new request.
    // Always acquire the grant lock before the store lock, just like Request.
    internal IResult Dispatch(string id,string? session,bool enabled,Func<string?,IResult> poll){
        lock(gate)return poll(Permit(id,session,enabled));
    }
    internal string? Permit(string id,string? session,bool enabled){
        lock(gate){
            if(!grants.TryGetValue(id,out var g))return null;
            if(!enabled||g.Session!=session||DateTimeOffset.UtcNow-g.Issued>TimeSpan.FromMinutes(6)){
                grants.Remove(id);
                return null;
            }
            return g.JobId;
        }
    }
    internal IResult Request(Store store,string id,string session,GuestConnectionRequest request){
        if(request.RequestId!=null||request.Confirm)return Results.BadRequest();
        if(!string.IsNullOrEmpty(request.JobId)){
            if(request.Target!=null||!Guid.TryParseExact(request.JobId,"N",out _))return Results.BadRequest();
            if(Permit(id,session,true)!=request.JobId||store.ClubOf(id) is not {} club||
                store.JobStatus(id,request.JobId,club) is not {Origin:GuestConnection.Origin} j||!GuestConnection.Valid(j))return Results.NotFound();
            return Status(j);
        }
        if(GuestConnection.Command(request.Target) is not {} kind)return Results.BadRequest();
        lock(gate){
            if(grants.TryGetValue(id,out var last)&&DateTimeOffset.UtcNow-last.Issued<TimeSpan.FromSeconds(10))
                return Results.StatusCode(429);
            var j=store.Queue(id,kind,origin:GuestConnection.Origin,actor:request.Target);
            if(j is not {Id.Length:32})return Results.Conflict(new{error=j?.State??"unavailable"});
            grants[id]=new(session,j.Id,j.Created);
            return Results.Ok(new GuestConnectionStatus(j.Id,"queued","Запрос передан службе…"));
        }
    }

    /// <summary>Возвращает только нормализованный результат разрешённого задания без внутренних журналов.</summary>
    internal static IResult Status(Job j){
        var text=j.State switch{
            "queued"=>"Запрос передан службе…",
            "delivered"=>"Проверяем подключение…",
            "completed" when j.Actor=="zapret-warp"=>"Zapret и WARP в глобальном режиме UDP подключены. Проверьте соединение в игре.",
            "completed" when j.Actor=="warp"=>"WARP подключён. Проверьте соединение в игре.",
            "completed" when j.Actor=="zapret"=>"Zapret запущен. Доступ к разрешённым ресурсам проверен.",
            "completed"=>j.Actor=="discord"?"API и сервер обновлений Discord доступны. Проверьте голос в канале Discord.":"YouTube доступен.",
            _=>"Подключение не подтверждено. Обратитесь к администратору."
        };
        return Results.Ok(new GuestConnectionStatus(j.Id,j.State,text));
    }
}
