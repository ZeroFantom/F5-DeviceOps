using F5.Shared;
using Microsoft.Data.Sqlite;

internal sealed record GuestAlertPolicy(bool Enabled=false,long[]? Recipients=null,DateTimeOffset? Since=null);
internal static class GuestTicketAlerts {
    internal record Item(string Id,string Station,string Category,DateTimeOffset Created);
    internal static bool Valid(GuestAlertPolicy p)=>p.Recipients is {Length:<=10}&&p.Recipients.All(id=>id>0&&id<=4503599627370495)&&p.Recipients.Distinct().Count()==p.Recipients.Length&&(!p.Enabled||p.Recipients.Length>0);
    internal static void Schema(SqliteConnection c,SqliteTransaction t){
        Database.Execute(c,t,"CREATE TABLE IF NOT EXISTS guest_ticket_delivery(ticket TEXT NOT NULL,club TEXT NOT NULL,bot INTEGER NOT NULL,recipient INTEGER NOT NULL,attempted INTEGER NOT NULL,status TEXT NOT NULL,PRIMARY KEY(ticket,club,bot,recipient));");
    }
    internal static Item[] Reserve(Database db,string club,long bot,long user,GuestAlertPolicy policy,IReadOnlyDictionary<string,string> stations,DateTimeOffset now){
        if(!Valid(policy)||!policy.Enabled||policy.Since is not {} since||!policy.Recipients!.Contains(user)||stations.Count==0)return [];
        var lower=since>now.AddHours(-24)?since:now.AddHours(-24);
        if(lower>=now)return [];
        using var c=db.Open();using var t=c.BeginTransaction();
        var result=new List<Item>();
        foreach(var chunk in stations.Keys.Chunk(100)){
            var args=chunk.Select((id,i)=>(Name:"$pc"+i,Value:(object?)id)).ToArray();
            var parameters=args.Concat(new (string Name,object? Value)[]{("$club",club),("$bot",bot),("$user",user),("$after",Database.Time(lower)),("$now",Database.Time(now))}).ToArray();
            using var cmd=Database.Command(c,t,"SELECT g.id,g.pc,g.category,g.created FROM guest_tickets g JOIN agents a ON a.id=g.pc WHERE g.status='new' AND g.created>$after AND g.created<=$now AND g.pc IN ("+string.Join(",",args.Select(x=>x.Name))+") AND NOT EXISTS(SELECT 1 FROM guest_ticket_delivery d WHERE d.ticket=g.id AND d.club=$club AND d.bot=$bot AND d.recipient=$user) ORDER BY g.created,g.id LIMIT 12",parameters);
            using var rd=cmd.ExecuteReader();while(rd.Read())result.Add(new(rd.GetString(0),stations[rd.GetString(1)],rd.GetString(2),DateTimeOffset.FromUnixTimeMilliseconds(rd.GetInt64(3))));
        }
        var batch=result.OrderBy(x=>x.Created).ThenBy(x=>x.Id,StringComparer.Ordinal).Take(12).ToArray();
        foreach(var item in batch)Database.Execute(c,t,"INSERT INTO guest_ticket_delivery(ticket,club,bot,recipient,attempted,status) VALUES($id,$club,$bot,$user,$now,'attempted')",("$id",item.Id),("$club",club),("$bot",bot),("$user",user),("$now",Database.Time(now)));
        t.Commit();return batch;
    }
    internal static void Complete(Database db,string club,long bot,long user,Item[] batch,string status){
        if(status is not ("sent" or "unconfirmed" or "skipped"))throw new ArgumentException("delivery status");
        using var c=db.Open();using var t=c.BeginTransaction();
        foreach(var x in batch)Database.Execute(c,t,"UPDATE guest_ticket_delivery SET status=$status WHERE ticket=$id AND club=$club AND bot=$bot AND recipient=$user AND status='attempted'",("$id",x.Id),("$club",club),("$bot",bot),("$user",user),("$status",status));
        t.Commit();
    }
    internal static string Message(string club,Item[] batch)=>"F5 · "+HealthAlerts.Clean(club)+"\nНовые обращения гостей: "+batch.Length+"\n"+string.Join("\n",batch.Select(x=>HealthAlerts.Clean(x.Station)+" · "+GuestTicketCategories.Label(x.Category)))+"\nОткройте F5 Control → Обращения гостей. Статусы могут измениться после отправки.";
    internal static void PersistenceTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-ticket-alerts-"+Guid.NewGuid().ToString("N"));
        try{
            var now=DateTimeOffset.UtcNow;var db=new Database(dir);_ = new GuestTickets(db,new EventStore(db));
            using(var c=db.Open())using(var t=c.BeginTransaction()){
                foreach(var pc in new[]{"a","b"})Database.Put(c,t,"agents",pc,"{}");
                void Insert(string id,string pc,string status,DateTimeOffset at)=>Database.Execute(c,t,"INSERT INTO guest_tickets(id,pc,category,status,created,updated) VALUES($id,$pc,'audio',$status,$at,$at)",("$id",id),("$pc",pc),("$status",status),("$at",Database.Time(at)));
                Insert("new","a","new",now.AddMinutes(-2));Insert("outside","b","new",now.AddMinutes(-2));Insert("old","a","closed",now.AddHours(-2));t.Commit();
            }
            var p=new GuestAlertPolicy(true,[123,456],now.AddHours(-1));var stations=new Dictionary<string,string>{{"a","PC-A"}};
            void Assert(bool ok){if(!ok)throw new InvalidOperationException("Guest alert persistence failed");}
            Assert(!Valid(p with{Recipients=[123,123]})&&!Valid(p with{Recipients=[]}));
            Assert(Reserve(db,"club",1,789,p,stations,now).Length==0&&Reserve(db,"club",1,123,p with{Since=now.AddMinutes(-1)},stations,now).Length==0);
            var first=Reserve(db,"club",1,123,p,stations,now);Assert(first.Length==1&&first[0].Id=="new"&&Message("Club",first).Contains("PC-A"));
            Complete(db,"club",1,123,first,"unconfirmed");
            Assert(Reserve(new Database(dir),"club",1,123,p,stations,now).Length==0);
            Assert(Reserve(db,"club",1,456,p,stations,now).Length==1);
            using(var c=db.Open())Database.Execute(c,null,"UPDATE guest_tickets SET status='accepted' WHERE id='new'");
            Assert(Reserve(db,"club",2,123,p,stations,now).Length==0);
            Console.WriteLine("PASS: guest alerts, explicit recipients, scope, timestamp, deduplication after restart, no retry and accepted ticket exclusion");
        }finally{SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
    }
}
