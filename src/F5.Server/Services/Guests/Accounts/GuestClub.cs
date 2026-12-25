using F5.Shared;
using System.Globalization;

sealed class GuestClub(Store store,GuestAccounts accounts,GuestFriends friends,GuestSupport support,FaceitLinks faceit) {
    // The general chat is club-scoped, independent of games and rooms.
    // Identity comes from the authenticated lease. Never snapshot FACEIT in a message.
    internal sealed class Chat {
        readonly Dictionary<string,List<ClubMessage>> rooms=new(StringComparer.OrdinalIgnoreCase);
        readonly object gate=new();
        void Prune(DateTimeOffset now){
            foreach(var pair in rooms.ToArray()){
                pair.Value.RemoveAll(m=>now-m.At>=TimeSpan.FromMinutes(30));
                if(pair.Value.Count==0)rooms.Remove(pair.Key);
            }
        }
        internal void Expire(){lock(gate)Prune(DateTimeOffset.UtcNow);}
        internal IResult Post(string club,GuestAccountView sender,string? input,DateTimeOffset now){
            var text=GuestLanChat.Normalize(input);
            if(text==null||text.Any(c=>char.GetUnicodeCategory(c)==UnicodeCategory.Format))return Results.BadRequest();
            lock(gate){
                Prune(now);
                if(!rooms.TryGetValue(club,out var rows))rooms[club]=rows=[];
                if(rows.Count(m=>now-m.At<TimeSpan.FromSeconds(10))>=40||
                    rows.Count(m=>now-m.At<TimeSpan.FromSeconds(10)&&m.ProfileId==sender.Id)>=5)return Results.StatusCode(429);
                rows.Add(new(Guid.NewGuid().ToString("N"),sender.Id,sender.Nick,text,now));
                if(rows.Count>80)rows.RemoveAt(0);
                return Results.NoContent();
            }
        }
        internal ClubMessage[] Read(string club,DateTimeOffset now){
            lock(gate){Prune(now);return rooms.TryGetValue(club,out var rows)?rows.ToArray():[];}
        }
    }
    readonly Chat chat=new();
    internal async Task Cleanup(CancellationToken ct){
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(15));
        while(await timer.WaitForNextTickAsync(ct)){
            chat.Expire();
            faceit.Expire();
        }
    }
    internal void Map(RouteGroupBuilder agent,Func<HttpContext,string> bearer){
        GuestAccountView? Me(HttpContext c,string station)=>store.Auth(station,bearer(c))&&support.AccountsEnabled(station)?accounts.Current(station):null;
        agent.MapGet("/guest-club",(HttpContext c,string id)=>{
            if(Me(c,id) is not {} me||store.ClubOf(id) is not {} club||accounts.BrowserRequestSession(id) is not {} session)return Results.Unauthorized();
            var active=accounts.ActiveProfiles();
            var states=friends.List(me,_=>null).ToDictionary(x=>x.ProfileId,x=>x.State);
            var players=store.ClubOnline(club).Where(pc=>active.ContainsKey(pc.Id)).Select(pc=>{
                var user=active[pc.Id];
                return new ClubPlayer(user.Id,user.Nick,pc.Name,faceit.Public(user.Id),states.GetValueOrDefault(user.Id));
            }).OrderByDescending(x=>x.ProfileId==me.Id).ThenByDescending(x=>x.Friendship=="incoming").ThenBy(x=>x.Station).ToArray();
            var messages=chat.Read(club,DateTimeOffset.UtcNow).Select(x=>x with{Friendship=states.GetValueOrDefault(x.ProfileId)}).ToArray();
            if(accounts.BrowserRequestSession(id)!=session||store.ClubOf(id)!=club)return Results.Unauthorized();
            return Results.Ok(new GuestClubView(club,me.Id,players,messages,faceit.View(me.Id,session)));
        });
        agent.MapPost("/guest-club",(HttpContext c,string id,GuestLanChatSend req)=>
            Me(c,id) is {} me&&store.ClubOf(id) is {} club?chat.Post(club,me,req.Text,DateTimeOffset.UtcNow):Results.Unauthorized());
        agent.MapPost("/guest-faceit",(HttpContext c,string id,FaceitControl request)=>
            Me(c,id) is {} me&&accounts.BrowserRequestSession(id) is {} session?
                faceit.Change(me.Id,id,session,request):Results.Unauthorized());
    }
}
