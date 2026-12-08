using F5.Shared;
using Microsoft.Data.Sqlite;

// Only category codes, station identity and timestamps; no chat, guest identity or arbitrary text.
sealed class GuestTickets {
    readonly Database database;readonly EventStore events;readonly object gate=new();
    internal record Change(string Expected,string Status,bool Confirmed);
    public record AdminRow(string AgentId,string Name,GuestTicketState Ticket,string? Assignee=null);
    internal record Actor(string Key,string Name);
    // Assignment is informational: every authenticated administrator may finish the request.
    internal static bool MayChange(string? owner,Actor? actor)=>true;
    internal static string CleanName(string? name)=>new string((name??"").Where(c=>!char.IsControl(c)&&!char.IsSurrogate(c)&&char.GetUnicodeCategory(c)!=System.Globalization.UnicodeCategory.Format).Take(80).ToArray()).Trim();
    internal GuestTickets(Database database,EventStore events){
        this.database=database;this.events=events;
        using var c=database.Open();using var t=c.BeginTransaction();
        Database.Execute(c,t,"CREATE TABLE IF NOT EXISTS guest_tickets(id TEXT PRIMARY KEY NOT NULL,pc TEXT NOT NULL,category TEXT NOT NULL,status TEXT NOT NULL,created INTEGER NOT NULL,updated INTEGER NOT NULL); CREATE UNIQUE INDEX IF NOT EXISTS ix_guest_ticket_open ON guest_tickets(pc) WHERE status IN ('new','accepted'); CREATE INDEX IF NOT EXISTS ix_guest_ticket_updated ON guest_tickets(updated DESC,id DESC); CREATE INDEX IF NOT EXISTS ix_guest_ticket_pc ON guest_tickets(pc,updated DESC);");
        Database.Execute(c,t,"CREATE TABLE IF NOT EXISTS guest_ticket_owners(ticket TEXT PRIMARY KEY NOT NULL,actor TEXT NOT NULL,name TEXT NOT NULL);");
        GuestTicketAlerts.Schema(c,t);
        Prune(c,t,DateTimeOffset.UtcNow);t.Commit();
    }
    internal static void Prune(SqliteConnection c,SqliteTransaction t,DateTimeOffset now){
        Database.Execute(c,t,"DELETE FROM guest_tickets WHERE NOT EXISTS(SELECT 1 FROM agents WHERE agents.id=guest_tickets.pc) OR (status='closed' AND updated<$cut)",("$cut",Database.Time(now.AddDays(-7))));
        Database.Execute(c,t,"DELETE FROM guest_tickets WHERE status='closed' AND id IN (SELECT id FROM guest_tickets WHERE status='closed' ORDER BY updated DESC,id DESC LIMIT -1 OFFSET 10000)");
        Database.Execute(c,t,"DELETE FROM guest_ticket_owners WHERE NOT EXISTS(SELECT 1 FROM guest_tickets WHERE guest_tickets.id=guest_ticket_owners.ticket)");
        Database.Execute(c,t,"DELETE FROM guest_ticket_delivery WHERE NOT EXISTS(SELECT 1 FROM guest_tickets WHERE guest_tickets.id=guest_ticket_delivery.ticket)");
    }
    static GuestTicketState Read(SqliteDataReader r)=>new(r.GetString(0),r.GetString(1),r.GetString(2),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3)),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4)));
    const string Columns="id,category,status,created,updated";
    static GuestTicketState? Latest(SqliteConnection c,SqliteTransaction? t,string pc){
        using var cmd=Database.Command(c,t,"SELECT "+Columns+" FROM guest_tickets WHERE pc=$pc ORDER BY CASE WHEN status='closed' THEN 1 ELSE 0 END,updated DESC,id DESC LIMIT 1",("$pc",pc));
        using var reader=cmd.ExecuteReader();return reader.Read()?Read(reader):null;
    }
    void Audit(string code){try{events.Audit(code);}catch{}}
    IResult Create(string pc,GuestTicketRequest req){
        if(!req.Confirmed||!GuestTicketCategories.Valid(req.Category))return Results.BadRequest(new{error="Выберите категорию и подтвердите отправку."});
        lock(gate){
            using var c=database.Open();using var t=c.BeginTransaction();
            using(var station=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$pc",("$pc",pc)))if(station.ExecuteScalar()==null)return Results.NotFound();
            var now=DateTimeOffset.UtcNow;var existing=Latest(c,t,pc);
            if(existing!=null&&(existing.Status!="closed"||now-existing.Updated<TimeSpan.FromMinutes(1)))return Results.Ok(existing);
            var row=new GuestTicketState(Guid.NewGuid().ToString("N"),req.Category,"new",now,now);
            Database.Execute(c,t,"INSERT INTO guest_tickets(id,pc,category,status,created,updated) VALUES($id,$pc,$category,'new',$at,$at)",("$id",row.Id),("$pc",pc),("$category",row.Category),("$at",Database.Time(now)));t.Commit();
            Audit("guest ticket created "+row.Id);return Results.Ok(row);
        }
    }
    internal IResult List(Store store,string? status,string? club=null){
        if(!string.IsNullOrEmpty(status)&&status is not ("new" or "accepted" or "closed"))return Results.BadRequest(new{error="Неизвестный статус."});
        var stations=store.Views().Where(x=>club==null||string.Equals(x.Club,club,StringComparison.OrdinalIgnoreCase)).ToDictionary(x=>x.Id,x=>x.Name);
        using var c=database.Open();using var cmd=Database.Command(c,null,"SELECT t.id,t.category,t.status,t.created,t.updated,t.pc,o.name FROM guest_tickets t JOIN agents a ON a.id=t.pc LEFT JOIN guest_ticket_owners o ON o.ticket=t.id WHERE ($status IS NULL OR t.status=$status) ORDER BY CASE t.status WHEN 'new' THEN 0 WHEN 'accepted' THEN 1 ELSE 2 END,t.updated DESC,t.id DESC LIMIT 500",("$status",string.IsNullOrEmpty(status)?null:status));
        using var reader=cmd.ExecuteReader();var list=new List<AdminRow>();
        while(reader.Read()){var pc=reader.GetString(5);if(stations.TryGetValue(pc,out var name))list.Add(new(pc,name,Read(reader),reader.IsDBNull(6)?null:reader.GetString(6)));}
        return Results.Ok(list);
    }
    internal IResult Update(string id,Change req,Actor? actor=null,IReadOnlySet<string>? scope=null){
        if(!Guid.TryParseExact(id,"N",out _)||!req.Confirmed||!(req.Expected=="new"&&req.Status is "accepted" or "closed"||req.Expected=="accepted"&&req.Status=="closed"))return Results.BadRequest(new{error="Недопустимый переход статуса."});
        lock(gate){
            using var c=database.Open();using var t=c.BeginTransaction();
            string pc;string? owner;
            using(var lookup=Database.Command(c,t,"SELECT t.pc,o.actor FROM guest_tickets t JOIN agents a ON a.id=t.pc LEFT JOIN guest_ticket_owners o ON o.ticket=t.id WHERE t.id=$id",("$id",id)))using(var reader=lookup.ExecuteReader()){
                if(!reader.Read())return Results.Conflict(new{error="Обращение уже изменено или удалено."});
                pc=reader.GetString(0);owner=reader.IsDBNull(1)?null:reader.GetString(1);
            }
            if(scope!=null&&!scope.Contains(pc))return Results.NotFound();
            if(!MayChange(owner,actor))return Results.Conflict(new{error="Обращение принял другой сотрудник. Обратитесь к администратору."});
            var n=Database.Execute(c,t,"UPDATE guest_tickets SET status=$next,updated=$at WHERE id=$id AND status=$expected AND EXISTS(SELECT 1 FROM agents WHERE agents.id=guest_tickets.pc)",("$next",req.Status),("$at",Database.Time(DateTimeOffset.UtcNow)),("$id",id),("$expected",req.Expected));
            if(n!=1)return Results.Conflict(new{error="Обращение уже изменено или удалено. Обновите список."});
            if(req.Status=="accepted"){
                var assigned=actor??new Actor("web","Администратор веб-панели");
                Database.Execute(c,t,"INSERT INTO guest_ticket_owners(ticket,actor,name) VALUES($id,$actor,$name) ON CONFLICT(ticket) DO NOTHING",("$id",id),("$actor",assigned.Key),("$name",assigned.Name));
            }
            t.Commit();Audit("guest ticket "+req.Status+" "+id+(actor==null?" via recovery":" actor="+actor.Key));return Results.NoContent();
        }
    }
    internal static void SelfTest(){
        var a=new Actor("tg:one:1","A");var b=new Actor("tg:one:2","B");
        if(!MayChange(null,a)||!MayChange(a.Key,a)||!MayChange(a.Key,b)||!MayChange(a.Key,null)||CleanName("A\nB")!="AB")throw new InvalidOperationException("Guest ticket ownership failed");
        var root=Path.Combine(Path.GetTempPath(),"f5-ticket-admin-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var db=new Database(root);var tickets=new GuestTickets(db,new EventStore(db));var id=Guid.NewGuid().ToString("N");var now=Database.Time(DateTimeOffset.UtcNow);
            using(var c=db.Open())using(var t=c.BeginTransaction()){
                Database.Put(c,t,"agents","pc-one","{}");
                Database.Execute(c,t,"INSERT INTO guest_tickets VALUES($id,'pc-one','audio','new',$now,$now)",("$id",id),("$now",now));t.Commit();
            }
            void Assert(bool ok){if(!ok)throw new InvalidOperationException("Guest ticket shared admin contract failed");}
            Assert(tickets.Update(id,new("new","accepted",true),a) is IStatusCodeHttpResult {StatusCode:204});
            Assert(tickets.Update(id,new("new","closed",true),b) is IStatusCodeHttpResult {StatusCode:409});
            Assert(tickets.Update(id,new("accepted","closed",true),b,new HashSet<string>{"other-pc"}) is IStatusCodeHttpResult {StatusCode:404});
            Assert(tickets.Update(id,new("accepted","closed",true),b,new HashSet<string>{"pc-one"}) is IStatusCodeHttpResult {StatusCode:204});
            using(var c=db.Open()){
                using var owner=Database.Command(c,null,"SELECT name FROM guest_ticket_owners WHERE ticket=$id",("$id",id));Assert((string?)owner.ExecuteScalar()=="A");
                using var status=Database.Command(c,null,"SELECT status FROM guest_tickets WHERE id=$id",("$id",id));Assert((string?)status.ExecuteScalar()=="closed");
            }
            Console.WriteLine("PASS: equal admin rights, stale transition rejection, club scope and preserved assignee");
        }finally{SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
    }
    internal void Map(RouteGroupBuilder admin,RouteGroupBuilder agent,Store store,GuestSupport support,Func<HttpContext,string> bearer){
        bool Authorized(HttpContext ctx,string id)=>store.Auth(id,bearer(ctx));
        agent.MapPost("/guest-ticket",(HttpContext ctx,string id,GuestTicketRequest req)=>{
            if(!Authorized(ctx,id))return Results.Unauthorized();
            if(!support.State(id).Enabled)return Results.StatusCode(403);
            return Create(id,req);
        });
        agent.MapGet("/guest-ticket",(HttpContext ctx,string id)=>{
            if(!Authorized(ctx,id))return Results.Unauthorized();
            if(!support.State(id).Enabled)return Results.StatusCode(403);
            using var c=database.Open();var row=Latest(c,null,id);return row==null?Results.NoContent():Results.Ok(row);
        });
        admin.MapGet("/guest-tickets",(string? status)=>List(store,status));
        admin.MapPost("/guest-tickets/{id}/status",(HttpContext ctx,string id,Change req)=>Update(id,req,ctx.Items["f5-admin-account"] is AdminAccounts.Account member?new Actor(member.Id,member.Name):null));
    }
}
