using F5.Shared;
using Microsoft.Data.Sqlite;

// One relationship per unordered profile pair. Persisted independently of station leases.
sealed class GuestFriends(Database db,GuestAccounts accounts){
    const string Key="guest-friends:v1";
    const int MaxPerProfile=100,MaxLinks=20000;
    sealed record Link(GuestAccountView From,GuestAccountView To,bool Accepted);
    readonly object gate=new();
    static Link[] Load(SqliteConnection c,SqliteTransaction? t){
        using var cmd=Database.Command(c,t,"SELECT payload FROM settings WHERE id=$id",("$id",Key));
        return cmd.ExecuteScalar() is string json?Database.Decode<Link[]>(json):[];
    }
    static bool Has(Link l,string id)=>l.From.Id==id||l.To.Id==id;
    static GuestAccountView Other(Link l,string id)=>l.From.Id==id?l.To:l.From;
    static bool Pair(Link l,string a,string b)=>Has(l,a)&&Has(l,b)&&a!=b;
    internal bool AreFriends(string a,string b){
        lock(gate){using var c=db.Open();return Load(c,null).Any(l=>l.Accepted&&Pair(l,a,b));}
    }
    internal IResult Request(GuestAccountView me,GuestFriendRequest req){
        var target=accounts.FindNick(req.Nick);
        if(target==null||target.Id==me.Id)return Results.BadRequest(new{error="Проверьте ник друга."});
        lock(gate){using var c=db.Open();using var t=c.BeginTransaction();var links=Load(c,t);
            if(links.Any(l=>Pair(l,me.Id,target.Id)))return Results.Conflict(new{error="Заявка или дружба уже существует."});
            if(links.Length>=MaxLinks||links.Count(l=>Has(l,me.Id))>=MaxPerProfile||links.Count(l=>Has(l,target.Id))>=MaxPerProfile)return Results.StatusCode(429);
            Database.Put(c,t,"settings",Key,Database.Json(links.Append(new Link(me,target,false)).ToArray()));t.Commit();return Results.NoContent();
        }
    }
    internal IResult Decide(GuestAccountView me,GuestFriendDecision req){
        if(!Guid.TryParseExact(req.ProfileId,"N",out _)||req.ProfileId==me.Id||req.Action is not ("accept" or "decline" or "remove"))return Results.BadRequest();
        lock(gate){using var c=db.Open();using var t=c.BeginTransaction();var links=Load(c,t);var link=links.FirstOrDefault(l=>Pair(l,me.Id,req.ProfileId));
            if(link==null)return Results.NotFound();
            if(req.Action=="accept"&&(link.Accepted||link.To.Id!=me.Id)||req.Action=="decline"&&(link.Accepted||link.To.Id!=me.Id))return Results.Conflict();
            var next=req.Action=="accept"?links.Select(l=>l==link?l with{Accepted=true}:l).ToArray():links.Where(l=>l!=link).ToArray();
            Database.Put(c,t,"settings",Key,Database.Json(next));t.Commit();return Results.NoContent();
        }
    }
    internal GuestFriendView[] List(GuestAccountView me,Func<string,string?> online){
        lock(gate){using var c=db.Open();return Load(c,null).Where(l=>Has(l,me.Id)).Select(l=>{
            var other=Other(l,me.Id);var station=l.Accepted?online(other.Id):null;
            return new GuestFriendView(other.Id,other.Nick,l.Accepted?"friend":l.From.Id==me.Id?"outgoing":"incoming",station!=null,station);
        }).OrderBy(x=>x.State=="incoming"?0:x.Online?1:2).ThenBy(x=>x.Nick,StringComparer.OrdinalIgnoreCase).ToArray();}
    }
    internal void Map(RouteGroupBuilder agent,Store store,GuestSupport support,Func<HttpContext,string> bearer){
        GuestAccountView? Auth(HttpContext c,string id)=>store.Auth(id,bearer(c))&&support.AccountsEnabled(id)?accounts.Current(id):null;
        agent.MapGet("/guest-friends",(HttpContext c,string id)=>{
            if(Auth(c,id) is not {} me||store.ClubOf(id) is not {} club)return Results.Unauthorized();
            var presence=accounts.ActiveProfiles();var online=store.Views().Where(x=>x.Online&&x.Club.Equals(club,StringComparison.OrdinalIgnoreCase)&&support.AccountsEnabled(x.Id)&&presence.ContainsKey(x.Id))
                .ToDictionary(x=>presence[x.Id].Id,x=>x.Name,StringComparer.Ordinal);
            return Results.Ok(List(me,profile=>online.GetValueOrDefault(profile)));
        });
        agent.MapPost("/guest-friends/request",(HttpContext c,string id,GuestFriendRequest req)=>Auth(c,id) is {} me?Request(me,req):Results.Unauthorized());
        agent.MapPost("/guest-friends/decision",(HttpContext c,string id,GuestFriendDecision req)=>Auth(c,id) is {} me?Decide(me,req):Results.Unauthorized());
    }
    internal static void SelfTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-friends-"+Guid.NewGuid().ToString("N"));
        try{
            var db=new Database(dir);var f=new GuestFriends(db,new GuestAccounts(db));
            var a=new GuestAccountView(Guid.NewGuid().ToString("N"),"Alpha");var b=new GuestAccountView(Guid.NewGuid().ToString("N"),"Beta");
            using(var c=db.Open())using(var t=c.BeginTransaction()){Database.Put(c,t,"settings",Key,Database.Json(new[]{new Link(a,b,false)}));t.Commit();}
            if(f.List(a,_=>"PC").Single().State!="outgoing"||f.List(b,_=>"PC").Single().Online||f.AreFriends(a.Id,b.Id)||
                f.Decide(a,new(b.Id,"accept")) is not IStatusCodeHttpResult{StatusCode:409}||
                f.Decide(b,new(a.Id,"accept")) is not IStatusCodeHttpResult{StatusCode:204})throw new InvalidOperationException("Friend consent");
            var restored=new GuestFriends(new Database(dir),new GuestAccounts(db));
            if(!restored.AreFriends(a.Id,b.Id)||restored.List(a,_=>"PC-15").Single().Station!="PC-15"||
                restored.Decide(a,new(b.Id,"remove")) is not IStatusCodeHttpResult{StatusCode:204}||f.AreFriends(a.Id,b.Id))throw new InvalidOperationException("Friend persistence");
            Console.WriteLine("PASS: profile friendships, consent, persistence and removal");
        }finally{SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
    }
}
