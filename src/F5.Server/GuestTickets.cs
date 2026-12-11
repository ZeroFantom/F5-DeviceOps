using F5.Shared;
using Microsoft.Data.Sqlite;

// Only category codes, station identity and timestamps; no chat, guest identity or arbitrary text.
sealed class GuestTickets {
    readonly Database database;readonly EventStore events;readonly object gate=new();
    internal record Change(string Expected,string Status,bool Confirmed);
    public record AdminRow(string AgentId,string Name,GuestTicketState Ticket,string? Assignee=null);
    internal record Actor(string Key,string Name);
    internal record HistoryItem(DateTimeOffset At,string Kind,string? Status,string? Actor,string? Assignee);
    internal record AssignRequest(bool Confirmed,string? ExpectedOwner,string? AccountId);
    internal record Detail(string AgentId,string Name,GuestTicketState Ticket,string? Owner,string? Assignee,string Priority,string PriorityReason,DateTimeOffset EvaluatedAt,HistoryItem[] History,StationRecommendations.Recommendation[] Diagnostics);
    // Assignment is informational: every authenticated administrator may finish the request.
    internal static bool MayChange(string? owner,Actor? actor)=>true;
    internal static string CleanName(string? name)=>new string((name??"").Where(c=>!char.IsControl(c)&&!char.IsSurrogate(c)&&char.GetUnicodeCategory(c)!=System.Globalization.UnicodeCategory.Format).Take(80).ToArray()).Trim();
    internal GuestTickets(Database database,EventStore events){
        this.database=database;this.events=events;
        using var c=database.Open();using var t=c.BeginTransaction();
        Database.Execute(c,t,"CREATE TABLE IF NOT EXISTS guest_tickets(id TEXT PRIMARY KEY NOT NULL,pc TEXT NOT NULL,category TEXT NOT NULL,status TEXT NOT NULL,created INTEGER NOT NULL,updated INTEGER NOT NULL); CREATE UNIQUE INDEX IF NOT EXISTS ix_guest_ticket_open ON guest_tickets(pc) WHERE status IN ('new','accepted'); CREATE INDEX IF NOT EXISTS ix_guest_ticket_updated ON guest_tickets(updated DESC,id DESC); CREATE INDEX IF NOT EXISTS ix_guest_ticket_pc ON guest_tickets(pc,updated DESC);");
        Database.Execute(c,t,"CREATE TABLE IF NOT EXISTS guest_ticket_owners(ticket TEXT PRIMARY KEY NOT NULL,actor TEXT NOT NULL,name TEXT NOT NULL);");
        Database.Execute(c,t,"CREATE TABLE IF NOT EXISTS guest_ticket_history(seq INTEGER PRIMARY KEY,ticket TEXT NOT NULL,at INTEGER NOT NULL,kind TEXT NOT NULL,status TEXT,actor TEXT,assignee TEXT); CREATE INDEX IF NOT EXISTS ix_guest_ticket_history ON guest_ticket_history(ticket,seq DESC);");
        GuestTicketAlerts.Schema(c,t);
        Prune(c,t,DateTimeOffset.UtcNow);t.Commit();
    }
    internal static void Prune(SqliteConnection c,SqliteTransaction t,DateTimeOffset now){
        Database.Execute(c,t,"DELETE FROM guest_tickets WHERE NOT EXISTS(SELECT 1 FROM agents WHERE agents.id=guest_tickets.pc) OR (status='closed' AND updated<$cut)",("$cut",Database.Time(now.AddDays(-7))));
        Database.Execute(c,t,"DELETE FROM guest_tickets WHERE status='closed' AND id IN (SELECT id FROM guest_tickets WHERE status='closed' ORDER BY updated DESC,id DESC LIMIT -1 OFFSET 10000)");
        Database.Execute(c,t,"DELETE FROM guest_ticket_owners WHERE NOT EXISTS(SELECT 1 FROM guest_tickets WHERE guest_tickets.id=guest_ticket_owners.ticket)");
        Database.Execute(c,t,"DELETE FROM guest_ticket_history WHERE NOT EXISTS(SELECT 1 FROM guest_tickets WHERE guest_tickets.id=guest_ticket_history.ticket)");
        Database.Execute(c,t,"DELETE FROM guest_ticket_delivery WHERE NOT EXISTS(SELECT 1 FROM guest_tickets WHERE guest_tickets.id=guest_ticket_delivery.ticket)");
    }
    static GuestTicketState Read(SqliteDataReader r)=>new(r.GetString(0),r.GetString(1),r.GetString(2),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3)),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4)));
    const string Columns="id,category,status,created,updated";
    static GuestTicketState? Latest(SqliteConnection c,SqliteTransaction? t,string pc){
        using var cmd=Database.Command(c,t,"SELECT "+Columns+" FROM guest_tickets WHERE pc=$pc ORDER BY CASE WHEN status='closed' THEN 1 ELSE 0 END,updated DESC,id DESC LIMIT 1",("$pc",pc));
        using var reader=cmd.ExecuteReader();return reader.Read()?Read(reader):null;
    }
    static void Record(SqliteConnection c,SqliteTransaction t,string id,DateTimeOffset at,string kind,string? status,string? actor,string? assignee){
        Database.Execute(c,t,"INSERT INTO guest_ticket_history(ticket,at,kind,status,actor,assignee) VALUES($id,$at,$kind,$status,$actor,$assignee)",("$id",id),("$at",Database.Time(at)),("$kind",kind),("$status",status),("$actor",actor),("$assignee",assignee));
        Database.Execute(c,t,"DELETE FROM guest_ticket_history WHERE ticket=$id AND seq IN (SELECT seq FROM guest_ticket_history WHERE ticket=$id ORDER BY seq DESC LIMIT -1 OFFSET 100)",("$id",id));
    }
    static (string Priority,string Reason) Priority(GuestTicketState ticket,DateTimeOffset now){
        if(ticket.Status=="closed")return ("closed","Обращение закрыто.");
        var minutes=(now-ticket.Created).TotalMinutes;
        return minutes>=15?("high","Обращение открыто не менее 15 минут."):minutes>=5?("attention","Обращение открыто не менее 5 минут."):("normal","Недавнее обращение.");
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
            Database.Execute(c,t,"INSERT INTO guest_tickets(id,pc,category,status,created,updated) VALUES($id,$pc,$category,'new',$at,$at)",("$id",row.Id),("$pc",pc),("$category",row.Category),("$at",Database.Time(now)));Record(c,t,row.Id,now,"created","new",null,null);t.Commit();
            Audit("guest ticket created "+row.Id);return Results.Ok(row);
        }
    }
    // Read-only, club-scoped counts. No ticket ID, guest identity, assignee or arbitrary text leaves the server.
    internal string WidgetSummary(IEnumerable<string> clubIds,DateTimeOffset now){
        var ids=clubIds.ToHashSet(StringComparer.Ordinal);int fresh=0,accepted=0,attention=0,high=0;
        using var c=database.Open();
        using var cmd=Database.Command(c,null,"SELECT t.pc,t.status,t.created FROM guest_tickets t JOIN agents a ON a.id=t.pc WHERE t.status IN ('new','accepted')");
        using var r=cmd.ExecuteReader();
        while(r.Read()){
            if(!ids.Contains(r.GetString(0)))continue;
            if(r.GetString(1)=="new")fresh++;else accepted++;
            var age=now-DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2));
            if(age>=TimeSpan.FromMinutes(15))high++;
            else if(age>=TimeSpan.FromMinutes(5))attention++;
        }
        return TelegramWidgets.TicketReply(fresh,accepted,attention,high);
    }
    internal record ChatTicket(string Id,string Station,string Category,string Status);
    internal ChatTicket[] ChatOpen(IReadOnlyDictionary<string,string> stations){
        using var c=database.Open();
        using var cmd=Database.Command(c,null,"SELECT t.id,t.pc,t.category,t.status FROM guest_tickets t JOIN agents a ON a.id=t.pc WHERE t.status IN ('new','accepted') ORDER BY t.created,t.id");
        using var r=cmd.ExecuteReader();var list=new List<ChatTicket>();
        while(list.Count<5&&r.Read()){
            if(!stations.TryGetValue(r.GetString(1),out var station)||!Guid.TryParseExact(r.GetString(0),"N",out _)||!GuestTicketCategories.Valid(r.GetString(2)))continue;
            list.Add(new(r.GetString(0),CleanName(station),GuestTicketCategories.Label(r.GetString(2)),r.GetString(3)));
        }
        return list.ToArray();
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
            Record(c,t,id,DateTimeOffset.UtcNow,"status",req.Status,CleanName(actor?.Name??"Администратор веб-панели"),null);
            t.Commit();Audit("guest ticket "+req.Status+" "+id+(actor==null?" via recovery":" actor="+actor.Key));return Results.NoContent();
        }
    }
    internal IResult Assign(string id,AssignRequest req,AdminAccounts accounts,Actor? actor){
        if(!Guid.TryParseExact(id,"N",out _)||!req.Confirmed||req.ExpectedOwner?.Length>128||req.AccountId!=null&&!Guid.TryParseExact(req.AccountId,"N",out _))return Results.BadRequest(new{error="Проверьте назначение и подтверждение."});
        var target=req.AccountId==null?null:accounts.FindActive(req.AccountId);
        if(req.AccountId!=null&&target==null)return Results.BadRequest(new{error="Сотрудник недоступен."});
        return AssignCore(id,req.ExpectedOwner,target==null?null:new Actor(target.Id,CleanName(target.Name)),actor);
    }
    IResult AssignCore(string id,string? expected,Actor? target,Actor? actor){
        lock(gate){
            using var c=database.Open();using var t=c.BeginTransaction();
            string status;string? owner;
            using(var cmd=Database.Command(c,t,"SELECT t.status,o.actor FROM guest_tickets t JOIN agents a ON a.id=t.pc LEFT JOIN guest_ticket_owners o ON o.ticket=t.id WHERE t.id=$id",("$id",id)))using(var r=cmd.ExecuteReader()){
                if(!r.Read())return Results.NotFound();status=r.GetString(0);owner=r.IsDBNull(1)?null:r.GetString(1);
            }
            if(status!="accepted"||!string.Equals(owner,expected,StringComparison.Ordinal))return Results.Conflict(new{error="Обращение или назначение изменилось. Обновите карточку."});
            if(owner==target?.Key)return Results.NoContent();
            if(target==null)Database.Execute(c,t,"DELETE FROM guest_ticket_owners WHERE ticket=$id",("$id",id));
            else Database.Execute(c,t,"INSERT INTO guest_ticket_owners(ticket,actor,name) VALUES($id,$actor,$name) ON CONFLICT(ticket) DO UPDATE SET actor=excluded.actor,name=excluded.name",("$id",id),("$actor",target.Key),("$name",target.Name));
            var now=DateTimeOffset.UtcNow;
            Database.Execute(c,t,"UPDATE guest_tickets SET updated=$at WHERE id=$id",("$at",Database.Time(now)),("$id",id));
            Record(c,t,id,now,"assigned",status,CleanName(actor?.Name??"Администратор веб-панели"),target?.Name);
            t.Commit();Audit("guest ticket assignment changed "+id);return Results.NoContent();
        }
    }
    internal IResult ReadDetail(string id,Store store,HardwareStore hardware){
        if(!Guid.TryParseExact(id,"N",out _))return Results.BadRequest();
        string pc;string? owner,assignee;GuestTicketState ticket;HistoryItem[] history;
        using(var c=database.Open())using(var t=c.BeginTransaction(deferred:true)){
            using(var cmd=Database.Command(c,t,"SELECT t.id,t.category,t.status,t.created,t.updated,t.pc,o.actor,o.name FROM guest_tickets t JOIN agents a ON a.id=t.pc LEFT JOIN guest_ticket_owners o ON o.ticket=t.id WHERE t.id=$id",("$id",id)))using(var r=cmd.ExecuteReader()){
                if(!r.Read())return Results.NotFound();
                ticket=Read(r);pc=r.GetString(5);owner=r.IsDBNull(6)?null:r.GetString(6);assignee=r.IsDBNull(7)?null:r.GetString(7);
            }
            var items=new List<HistoryItem>();
            using(var cmd=Database.Command(c,t,"SELECT at,kind,status,actor,assignee FROM guest_ticket_history WHERE ticket=$id ORDER BY seq DESC LIMIT 100",("$id",id)))using(var r=cmd.ExecuteReader())
                while(r.Read())items.Add(new(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)),r.GetString(1),r.IsDBNull(2)?null:r.GetString(2),r.IsDBNull(3)?null:r.GetString(3),r.IsDBNull(4)?null:r.GetString(4)));
            history=items.ToArray();t.Commit();
        }
        var a=store.Views().FirstOrDefault(x=>x.Id==pc);if(a==null)return Results.NotFound();
        var now=DateTimeOffset.UtcNow;var priority=Priority(ticket,now);
        var diagnostic=StationRecommendations.HardwareItems(a,hardware.ReadRecommendationInput(a,now),now)
            .OrderBy(x=>x.Severity=="error"?0:x.Severity=="warning"?1:2).ThenBy(x=>x.Code,StringComparer.Ordinal).Take(64).ToArray();
        return Results.Ok(new Detail(pc,a.Name,ticket,owner,assignee,priority.Priority,priority.Reason,now,history,diagnostic));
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
            using(var c=db.Open())using(var t=c.BeginTransaction()){
                Database.Put(c,t,"agents","pc-other","{}");
                Database.Execute(c,t,"INSERT INTO guest_tickets VALUES($id,'pc-other','audio','accepted',$now,$now)",("$id",Guid.NewGuid().ToString("N")),("$now",now));t.Commit();
            }
            void Summary(string[] ids,int fresh,int accepted,int attention,int high){
                using var result=System.Text.Json.JsonDocument.Parse(tickets.WidgetSummary(ids,DateTimeOffset.FromUnixTimeMilliseconds(now).AddMinutes(15)));
                var r=result.RootElement;
                Assert(r.GetProperty("fresh").GetInt32()==fresh&&r.GetProperty("accepted").GetInt32()==accepted&&r.GetProperty("attention").GetInt32()==attention&&r.GetProperty("high").GetInt32()==high);
            }
            var chat=tickets.ChatOpen(new Dictionary<string,string>{{"pc-one","PC-1"}});
            Assert(chat.Length==1&&chat[0].Id==id&&chat[0].Station=="PC-1"&&chat[0].Status=="new");
            Assert(tickets.ChatOpen(new Dictionary<string,string>()).Length==0);
            Summary(["pc-one"],1,0,0,1);Summary(["pc-other"],0,1,0,1);Summary([],0,0,0,0);
            Assert(tickets.Update(id,new("new","accepted",true),a) is IStatusCodeHttpResult {StatusCode:204});
            Assert(tickets.Update(id,new("new","closed",true),b) is IStatusCodeHttpResult {StatusCode:409});
            Assert(tickets.AssignCore(id,"wrong",b,a) is IStatusCodeHttpResult {StatusCode:409});
            Assert(tickets.AssignCore(id,a.Key,b,a) is IStatusCodeHttpResult {StatusCode:204});
            Assert(tickets.AssignCore(id,b.Key,a,b) is IStatusCodeHttpResult {StatusCode:204});
            Assert(tickets.Update(id,new("accepted","closed",true),b,new HashSet<string>{"other-pc"}) is IStatusCodeHttpResult {StatusCode:404});
            Assert(tickets.Update(id,new("accepted","closed",true),b,new HashSet<string>{"pc-one"}) is IStatusCodeHttpResult {StatusCode:204});
            Summary(["pc-one"],0,0,0,0);
            Assert(tickets.ChatOpen(new Dictionary<string,string>{{"pc-one","PC-1"}}).Length==0);
            using(var c=db.Open()){
                using(var history=Database.Command(c,null,"SELECT COUNT(*) FROM guest_ticket_history WHERE ticket=$id",("$id",id)))Assert(Convert.ToInt64(history.ExecuteScalar())==4);
                using var owner=Database.Command(c,null,"SELECT name FROM guest_ticket_owners WHERE ticket=$id",("$id",id));Assert((string?)owner.ExecuteScalar()=="A");
                using var status=Database.Command(c,null,"SELECT status FROM guest_tickets WHERE id=$id",("$id",id));Assert((string?)status.ExecuteScalar()=="closed");
            }
            Console.WriteLine("PASS: equal admin rights, stale transition rejection, club scope and preserved assignee");
        }finally{SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
    }
    internal void Map(RouteGroupBuilder admin,RouteGroupBuilder agent,Store store,GuestSupport support,Func<HttpContext,string> bearer,AdminAccounts accounts,HardwareStore hardware){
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
        admin.MapGet("/guest-tickets/{id}/detail",(string id)=>ReadDetail(id,store,hardware));
        admin.MapPost("/guest-tickets/{id}/assignment",(HttpContext ctx,string id,AssignRequest req)=>Assign(id,req,accounts,ctx.Items["f5-admin-account"] is AdminAccounts.Account member?new Actor(member.Id,member.Name):null));
        admin.MapPost("/guest-tickets/{id}/status",(HttpContext ctx,string id,Change req)=>Update(id,req,ctx.Items["f5-admin-account"] is AdminAccounts.Account member?new Actor(member.Id,member.Name):null));
    }
}
