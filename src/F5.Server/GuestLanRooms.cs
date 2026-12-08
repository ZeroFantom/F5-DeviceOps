using F5.Shared;
using System.Net;

sealed class GuestLanRooms(Store store,GuestSupport support){
    sealed record Room(string Host,string Club,string Game,string Address,int Port,DateTimeOffset Expires);
    sealed record Invitation(string Id,string Host,string Target,DateTimeOffset Expires);
    readonly object gate=new();readonly Dictionary<string,Room> rooms=new();readonly Dictionary<string,Invitation> invites=new();
    static bool Eq(string? a,string? b)=>a!=null&&b!=null&&string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    bool Ready(string id,string club)=>Eq(store.ClubOf(id),club)&&support.State(id).Enabled&&store.Views().Any(a=>a.Id==id&&a.Online);
    void Prune(DateTimeOffset now){foreach(var id in rooms.Where(x=>x.Value.Expires<=now||!Ready(x.Key,x.Value.Club)).Select(x=>x.Key).ToArray())rooms.Remove(id);
        foreach(var id in invites.Where(x=>x.Value.Expires<=now||!rooms.TryGetValue(x.Value.Host,out var r)||!Ready(x.Value.Target,r.Club)).Select(x=>x.Key).ToArray())invites.Remove(id);}
    void RemoveHost(string host){rooms.Remove(host);foreach(var id in invites.Where(x=>x.Value.Host==host).Select(x=>x.Key).ToArray())invites.Remove(id);}
    internal IResult Open(string host,string? observed,GuestLanOpen req){
        var club=store.ClubOf(host);
        if(!req.Confirmed||club==null||!GuestLanGames.Valid(req.Game,req.Port)||!GuestLanGames.PrivateIPv4(observed)||req.LocalAddresses==null||req.LocalAddresses.Length>16||!req.LocalAddresses.Contains(observed!,StringComparer.Ordinal)||!Ready(host,club))return Results.BadRequest(new{error="Требуется активный ПК в локальной сети и совпадение его адреса с прямым подключением к серверу."});
        lock(gate){var now=DateTimeOffset.UtcNow;Prune(now);if(rooms.Count>=1000&&!rooms.ContainsKey(host))return Results.StatusCode(429);RemoveHost(host);rooms[host]=new(host,club,req.Game,observed!,req.Port,now.AddMinutes(15));return Results.NoContent();}
    }
    internal GuestLanRoomView[] List(string? club){
        lock(gate){Prune(DateTimeOffset.UtcNow);var names=store.Views().ToDictionary(x=>x.Id,x=>x.Name);
            return rooms.Values.Where(r=>club==null||Eq(r.Club,club)).Select(r=>new GuestLanRoomView(r.Host,names.GetValueOrDefault(r.Host,"ПК"),r.Game,r.Expires)).ToArray();}
    }
    internal IResult Invite(GuestLanInviteRequest req,string? scope=null){
        if(!req.Confirmed||req.TargetIds==null||req.TargetIds.Length is <1 or >20||req.TargetIds.Any(x=>!Guid.TryParseExact(x,"N",out _))||req.TargetIds.Distinct().Count()!=req.TargetIds.Length||!Guid.TryParseExact(req.HostId,"N",out _))return Results.BadRequest(new{error="Выберите до 20 разных ПК."});
        lock(gate){var now=DateTimeOffset.UtcNow;Prune(now);if(!rooms.TryGetValue(req.HostId,out var room)||scope!=null&&!Eq(scope,room.Club))return Results.NotFound(new{error="Хост не открыл игровую комнату."});
            if(req.TargetIds.Any(x=>x==room.Host||!Ready(x,room.Club)))return Results.BadRequest(new{error="Все участники должны быть на связи, в том же клубе и с включённой поддержкой."});
            if(invites.Count+req.TargetIds.Length>2000||req.TargetIds.Any(x=>invites.Values.Count(i=>i.Target==x)>=5))return Results.StatusCode(429);
            foreach(var target in req.TargetIds){if(invites.Values.Any(i=>i.Host==room.Host&&i.Target==target))continue;
                var id=Guid.NewGuid().ToString("N");invites[id]=new(id,room.Host,target,now.AddMinutes(2));}
            return Results.NoContent();}
    }
    IResult InviteNames(string host,GuestLanNames req){
        if(req.Names==null||req.Names.Length is <1 or >20||req.Names.Any(n=>string.IsNullOrWhiteSpace(n)||n.Length>80))return Results.BadRequest();
        var club=store.ClubOf(host);if(club==null)return Results.NotFound();var pcs=store.Views().Where(x=>Eq(x.Club,club)).ToArray();var ids=new List<string>();
        foreach(var name in req.Names){var matches=pcs.Where(x=>Eq(x.Name,name)).ToArray();if(matches.Length!=1)return Results.BadRequest(new{error="Имя ПК не найдено или неоднозначно."});ids.Add(matches[0].Id);}
        return Invite(new(host,ids.ToArray(),req.Confirmed),club);
    }
    GuestLanInvitation[] Pending(string target){
        lock(gate){Prune(DateTimeOffset.UtcNow);var names=store.Views().ToDictionary(x=>x.Id,x=>x.Name);return invites.Values.Where(i=>i.Target==target).Select(i=>new GuestLanInvitation(i.Id,names.GetValueOrDefault(i.Host,"ПК"),rooms[i.Host].Game,i.Expires)).ToArray();}
    }
    IResult Decide(string target,string id,GuestLanDecision req){
        if(!req.Confirmed)return Results.BadRequest();
        lock(gate){Prune(DateTimeOffset.UtcNow);if(!invites.TryGetValue(id,out var i)||i.Target!=target||!rooms.TryGetValue(i.Host,out var room))return Results.NotFound();
            invites.Remove(id);return req.Accept?Results.Ok(new GuestLanJoin(room.Game,room.Address,room.Port)):Results.NoContent();}
    }
    internal void Map(RouteGroupBuilder admin,RouteGroupBuilder agent,Func<HttpContext,string> bearer){
        bool Auth(HttpContext c,string id)=>store.Auth(id,bearer(c))&&support.State(id).Enabled;
        admin.MapGet("/game-rooms",()=>Results.Ok(List(null)));
        admin.MapPost("/game-rooms/invite",(HttpContext c,GuestLanInviteRequest req)=>AdminSessions.SameOrigin(c)?Invite(req):Results.Unauthorized());
        agent.MapPost("/game-rooms/open",(HttpContext c,string id,GuestLanOpen req)=>!Auth(c,id)?Results.Unauthorized():Open(id,c.Connection.RemoteIpAddress?.MapToIPv4().ToString(),req));
        agent.MapPost("/game-rooms/close",(HttpContext c,string id,GuestLanDecision req)=>{if(!Auth(c,id))return Results.Unauthorized();if(!req.Confirmed)return Results.BadRequest();lock(gate)RemoveHost(id);return Results.NoContent();});
        agent.MapPost("/game-rooms/invite",(HttpContext c,string id,GuestLanNames req)=>!Auth(c,id)?Results.Unauthorized():InviteNames(id,req));
        agent.MapGet("/game-rooms/invitations",(HttpContext c,string id)=>!Auth(c,id)?Results.Unauthorized():Results.Ok(Pending(id)));
        agent.MapPost("/game-rooms/invitations/{inviteId}",(HttpContext c,string id,string inviteId,GuestLanDecision req)=>!Auth(c,id)?Results.Unauthorized():Decide(id,inviteId,req));
    }
}
