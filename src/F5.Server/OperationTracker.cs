using Microsoft.Data.Sqlite;

// Durable operation ledger. The record is NOT a job queue and must never replay external side effects.
sealed class OperationTracker {
    public record State(string Id,string Kind,string Stage,int? Percent,string Status,DateTimeOffset Updated);
    readonly Database database;readonly EventStore events;readonly object gate=new();
    internal const int Retained=10000,Days=30,MaxRunning=500;
    static readonly HashSet<string> Kinds=new(StringComparer.Ordinal){"remote-deployment","storage-init","storage-browse","storage-mkdir","storage-upload","storage-download"};
    static readonly HashSet<string> Statuses=new(StringComparer.Ordinal){"running","completed","failed","unknown"};
    internal OperationTracker(Database database,EventStore events){
        this.database=database;this.events=events;
        using var c=database.Open();using var t=c.BeginTransaction();
        // Additive schema: older F5 binaries ignore this table; no incompatible version change.
        Database.Execute(c,t,"CREATE TABLE IF NOT EXISTS operations(id TEXT PRIMARY KEY NOT NULL,kind TEXT NOT NULL,stage TEXT NOT NULL,percent INTEGER,status TEXT NOT NULL,updated INTEGER NOT NULL); CREATE INDEX IF NOT EXISTS ix_operations_updated ON operations(updated DESC,id DESC); CREATE INDEX IF NOT EXISTS ix_operations_status ON operations(status,updated DESC,id DESC);");
        Database.Execute(c,t,"UPDATE operations SET status='unknown',stage=$stage,updated=$now WHERE status='running'",("$stage","Сервер перезапущен; исход операции неизвестен. Проверьте вручную."),("$now",Database.Time(DateTimeOffset.UtcNow)));
        Prune(c,t,DateTimeOffset.UtcNow);t.Commit();
    }
    internal static void Prune(SqliteConnection c,SqliteTransaction t,DateTimeOffset now){
        Database.Execute(c,t,"DELETE FROM operations WHERE status<>'running' AND updated<$cut",("$cut",Database.Time(now.AddDays(-Days))));
        Database.Execute(c,t,"DELETE FROM operations WHERE status<>'running' AND id IN (SELECT id FROM operations WHERE status<>'running' ORDER BY updated DESC,id DESC LIMIT -1 OFFSET $max)",("$max",Retained));
    }
    static State Read(SqliteDataReader r)=>new(r.GetString(0),r.GetString(1),r.GetString(2),r.IsDBNull(3)?null:r.GetInt32(3),r.GetString(4),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(5)));
    const string Columns="id,kind,stage,percent,status,updated";
    static string Clean(string stage)=>new string(stage.Where(c=>!char.IsControl(c)).Take(240).ToArray()).Trim();
    void Audit(string code){try{events.Audit(code);}catch{}}
    public bool Start(string id,string kind){
        if(!Guid.TryParseExact(id,"N",out _)||!Kinds.Contains(kind))return false;
        lock(gate){
            using var c=database.Open();using var t=c.BeginTransaction();
            using(var count=Database.Command(c,t,"SELECT COUNT(*) FROM operations WHERE status='running'"))if(Convert.ToInt32(count.ExecuteScalar())>=MaxRunning)return false;
            var now=DateTimeOffset.UtcNow;
            var added=Database.Execute(c,t,"INSERT OR IGNORE INTO operations(id,kind,stage,percent,status,updated) VALUES($id,$kind,$stage,NULL,'running',$now)",("$id",id),("$kind",kind),("$stage","Подготовка"),("$now",Database.Time(now)))==1;
            t.Commit();
            if(added)Audit(kind+" "+id+":started");
            return added;
        }
    }
    public void Update(string id,string stage,int? percent=null){
        if(!Guid.TryParseExact(id,"N",out _))return;
        stage=Clean(stage);if(stage.Length==0)stage="Выполнение";if(percent!=null)percent=Math.Clamp(percent.Value,0,99);
        lock(gate){
            try{
                using var c=database.Open();using var t=c.BeginTransaction();
                State? row;using(var cmd=Database.Command(c,t,"SELECT "+Columns+" FROM operations WHERE id=$id AND status='running'",("$id",id)))using(var reader=cmd.ExecuteReader())row=reader.Read()?Read(reader):null;
                if(row==null||row.Stage==stage&&row.Percent==percent)return;
                Database.Execute(c,t,"UPDATE operations SET stage=$stage,percent=$pct,updated=$now WHERE id=$id AND status='running'",("$stage",stage),("$pct",percent),("$now",Database.Time(DateTimeOffset.UtcNow)),("$id",id));t.Commit();
                if(row.Stage!=stage&&((row.Kind is "storage-init" or "remote-deployment")||percent==null||percent/25!=(row.Percent??-25)/25))Audit(row.Kind+" "+id+" · "+stage);
            }catch(Exception e){Console.Error.WriteLine("Operation progress persistence failed: "+e.GetType().Name);}
        }
    }
    public void End(string id,bool ok){
        if(!Guid.TryParseExact(id,"N",out _))return;
        lock(gate){
            try{
                using var c=database.Open();using var t=c.BeginTransaction();
                State? row;using(var cmd=Database.Command(c,t,"SELECT "+Columns+" FROM operations WHERE id=$id AND status='running'",("$id",id)))using(var reader=cmd.ExecuteReader())row=reader.Read()?Read(reader):null;
                if(row==null)return;
                var state=ok?"completed":"failed";
                Database.Execute(c,t,"UPDATE operations SET stage=$stage,percent=$pct,status=$status,updated=$now WHERE id=$id AND status='running'",("$stage",ok?"Завершено":"Операция не завершена"),("$pct",ok?100:row.Percent),("$status",state),("$now",Database.Time(DateTimeOffset.UtcNow)),("$id",id));t.Commit();
                Audit(row.Kind+" "+id+":"+state);
            }catch(Exception e){Console.Error.WriteLine("Operation final state persistence failed: "+e.GetType().Name);}
        }
    }
    public State? Get(string id){
        if(!Guid.TryParseExact(id,"N",out _))return null;
        using var c=database.Open();using var cmd=Database.Command(c,null,"SELECT "+Columns+" FROM operations WHERE id=$id",("$id",id));using var reader=cmd.ExecuteReader();return reader.Read()?Read(reader):null;
    }
    public State[] List(string? status,int limit=100){
        if(!string.IsNullOrEmpty(status)&&!Statuses.Contains(status))throw new InvalidDataException("Неизвестный статус операции.");
        using var c=database.Open();using var cmd=Database.Command(c,null,"SELECT "+Columns+" FROM operations WHERE ($status IS NULL OR status=$status) ORDER BY updated DESC,id DESC LIMIT $limit",("$status",string.IsNullOrEmpty(status)?null:status),("$limit",Math.Clamp(limit,1,500)));
        using var reader=cmd.ExecuteReader();var list=new List<State>();while(reader.Read())list.Add(Read(reader));return list.ToArray();
    }
    internal static void SelfTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-operations-"+Guid.NewGuid().ToString("N"));
        try{
            void Assert(bool value){if(!value)throw new InvalidOperationException("Operation ledger contract failed");}
            var db=new Database(dir);var events=new EventStore(db);var first=new OperationTracker(db,events);
            string a=Guid.NewGuid().ToString("N"),b=Guid.NewGuid().ToString("N"),c=Guid.NewGuid().ToString("N");
            Assert(!first.Start("invalid","storage-init")&&!first.Start(a,"unknown"));
            Assert(first.Start(a,"storage-init")&&first.Start(b,"remote-deployment")&&first.Start(c,"storage-upload")&&!first.Start(a,"storage-init"));
            first.Update(a,"Проверка",42);first.End(a,true);first.Update(a,"Не менять",10);first.End(a,false);
            first.Update(b,"Передача",100);first.End(c,false);
            Assert(first.Get(a) is {Status:"completed",Percent:100}&&first.Get(b) is {Status:"running",Percent:99}&&first.Get(c) is {Status:"failed"});
            var restored=new OperationTracker(new Database(dir),events);
            Assert(restored.Get(b) is {Status:"unknown",Percent:99}&&restored.Get(a) is {Status:"completed"}&&restored.Get(c) is {Status:"failed"});
            restored.End(b,true);Assert(restored.Get(b)?.Status=="unknown"&&!restored.Start(b,"remote-deployment"));
            Assert(restored.List("unknown").Single().Id==b&&restored.List(null,1).Length==1&&restored.List("running").Length==0);
            using(var conn=db.Open())using(var t=conn.BeginTransaction()){Database.Execute(conn,t,"UPDATE operations SET updated=0 WHERE id=$id",("$id",a));Prune(conn,t,DateTimeOffset.UtcNow);t.Commit();}
            Assert(restored.Get(a)==null&&restored.Get(b)!=null);
            Console.WriteLine("PASS: durable operation ledger, restart uncertainty, no replay, terminal states, filters and retention");
        }finally{SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
