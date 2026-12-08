using Microsoft.Data.Sqlite;
using System.Text.Json;
using F5.Shared;
sealed class GuestFeedback {
    readonly Database db;readonly string root;readonly object gate=new();readonly F5Tariffs tariffs=new();
    internal GuestFeedback(Database db,string root){this.db=db;this.root=root;using var c=db.Open();Database.Execute(c,null,"CREATE TABLE IF NOT EXISTS guest_ideas(id TEXT PRIMARY KEY,pc TEXT NOT NULL,club TEXT NOT NULL,body TEXT NOT NULL,at INTEGER NOT NULL,state TEXT NOT NULL); CREATE INDEX IF NOT EXISTS ix_guest_ideas_at ON guest_ideas(at);");}
    internal record Decision(string State,bool Confirmed);
    internal record ClubRules(string Club,GuestBonusRule[] Rules);
    internal static bool ValidIdea(string? s)=>s is {Length:>=5 and <=1000}&&s.Trim()==s&&!s.Any(c=>char.IsControl(c)&&c!='\n'||char.IsSurrogate(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format);
    void Prune(SqliteConnection c,SqliteTransaction t,DateTimeOffset now)=>Database.Execute(c,t,"DELETE FROM guest_ideas WHERE at<$cut",("$cut",Database.Time(now.AddDays(-90))));
    internal IResult Add(string pc,string club,GuestIdeaRequest req,DateTimeOffset now){
        if(!req.Confirmed||!ValidIdea(req.Text))return Results.BadRequest(new{error="Подтвердите предложение длиной 5–1000 символов."});
        lock(gate){using var c=db.Open();using var t=c.BeginTransaction();Prune(c,t,now);
            using(var limit=Database.Command(c,t,"SELECT COUNT(*) FROM guest_ideas WHERE pc=$pc AND at>=$at",("$pc",pc),("$at",Database.Time(now.AddHours(-1)))))if(Convert.ToInt64(limit.ExecuteScalar())>=3)return Results.StatusCode(429);
            using(var cap=Database.Command(c,t,"SELECT COUNT(*) FROM guest_ideas"))if(Convert.ToInt64(cap.ExecuteScalar())>=10000)return Results.StatusCode(429);
            var id=Guid.NewGuid().ToString("N");Database.Execute(c,t,"INSERT INTO guest_ideas VALUES($id,$pc,$club,$body,$at,'new')",("$id",id),("$pc",pc),("$club",club),("$body",req.Text),("$at",Database.Time(now)));t.Commit();return Results.Ok(new GuestIdeaReceipt(id));}
    }
    internal object List(DateTimeOffset now){
        lock(gate){using var c=db.Open();using var t=c.BeginTransaction();Prune(c,t,now);t.Commit();
            using var cmd=Database.Command(c,null,"SELECT id,pc,club,body,at,state FROM guest_ideas ORDER BY at DESC LIMIT 500");using var r=cmd.ExecuteReader();var rows=new List<object>();while(r.Read())rows.Add(new{id=r.GetString(0),agentId=r.GetString(1),club=r.GetString(2),text=r.GetString(3),at=DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4)),state=r.GetString(5)});return rows;}
    }
    internal bool Update(string id,Decision req){if(!Guid.TryParseExact(id,"N",out _)||!req.Confirmed||req.State is not ("new" or "reviewed" or "planned" or "done" or "declined"))return false;lock(gate){using var c=db.Open();return Database.Execute(c,null,"UPDATE guest_ideas SET state=$state WHERE id=$id",("$state",req.State),("$id",id))==1;}}
    GuestBonusRule[] Rules(string club){
        try{var path=Path.Combine(root,"guest-bonus-rules.json");if(!File.Exists(path))return [];using var s=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);if(s.Length>128*1024)return [];
            var rows=JsonSerializer.Deserialize<ClubRules[]>(s,new JsonSerializerOptions(JsonSerializerDefaults.Web));if(rows==null||rows.Length>100||rows.Any(x=>x==null||string.IsNullOrWhiteSpace(x.Club)||x.Rules==null||x.Rules.Length>100||x.Rules.Any(r=>!GuestBonusCalculator.Valid(r))))return [];
            var match=rows.Where(x=>string.Equals(x.Club,club,StringComparison.OrdinalIgnoreCase)).ToArray();return match.Length==1?match[0].Rules:[];}catch{return [];}
    }
    internal void Map(RouteGroupBuilder admin,RouteGroupBuilder agent,Store store,GuestSupport support,StationGroups groups,Func<HttpContext,string> bearer){
        admin.MapGet("/guest-ideas",()=>Results.Ok(List(DateTimeOffset.UtcNow)));
        admin.MapPost("/guest-ideas/{id}",(HttpContext ctx,string id,Decision req)=>!AdminSessions.SameOrigin(ctx)?Results.Unauthorized():Update(id,req)?Results.NoContent():Results.BadRequest());
        agent.MapPost("/guest-ideas",(HttpContext ctx,string id,GuestIdeaRequest req)=>{
            if(!store.Auth(id,bearer(ctx)))return Results.Unauthorized();if(!support.State(id).Enabled)return Results.StatusCode(403);var club=store.ClubOf(id);return club==null?Results.NotFound():Add(id,club,req,DateTimeOffset.UtcNow);});
        agent.MapPost("/guest-bonus-estimate",async Task<IResult>(HttpContext ctx,string id,GuestBonusRequest req)=>{
            if(!store.Auth(id,bearer(ctx)))return Results.Unauthorized();if(!support.State(id).Enabled)return Results.StatusCode(403);var club=store.ClubOf(id);if(club==null)return Results.NotFound();if(req.Kind is "tariff" or "hourly-quote"){if(req.Club==null&&req.Zone==null){var context=groups.Context(id,club);if(context.Zone==null)return Results.Ok(new GuestBonusResult(false,null,"Для этого ПК тарифная зона не назначена. Обратитесь к администратору или укажите клуб и зал явно."));req=req with{Club=context.Club,Zone=context.Zone};}return Results.Ok(await tariffs.Estimate(req with{DayType=req.DayType??"now"},ctx.RequestAborted));}return Results.Ok(F5Loyalty.Calculate(req));});
    }
    internal static void SelfTest(){
        GuestBonusCalculator.SelfTest();F5Loyalty.SelfTest();F5Tariffs.SelfTest();GuestTariffZones.SelfTest();var root=Path.Combine(Path.GetTempPath(),"f5-ideas-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{var db=new Database(root);var s=new GuestFeedback(db,root);var now=DateTimeOffset.UtcNow;
            void Assert(bool ok){if(!ok)throw new InvalidOperationException("Guest idea contract failed");}
            Assert(s.Add("pc","club",new("Add a game",false),now) is IStatusCodeHttpResult{StatusCode:400});
            for(int i=0;i<3;i++)Assert(s.Add("pc","club",new("Add a game "+i,true),now) is IStatusCodeHttpResult{StatusCode:200});
            Assert(s.Add("pc","club",new("More games",true),now) is IStatusCodeHttpResult{StatusCode:429});
            Assert(s.Rules("club").Length==0);Assert(((System.Collections.ICollection)s.List(now.AddDays(91))).Count==0);
            Console.WriteLine("PASS: explicit idea confirmation, spam limit, retention and missing bonus configuration");
        }finally{SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
    }
}
