using Microsoft.Data.Sqlite;

// Durable operation ledger. The record is NOT a job queue and must never replay external side effects.
sealed class OperationTracker {
    public record State(string Id,string Kind,string Stage,int? Percent,string Status,DateTimeOffset Updated);
    readonly Database database;readonly EventStore events;readonly object gate=new();
    internal const int Retained=10000,Days=30,MaxRunning=500;
    static readonly Dictionary<string,string> Kinds=new(StringComparer.Ordinal){
        ["remote-deployment"]="Удалённое развёртывание",["langame-vpn-toggle"]="Отправка переключения VPN",["storage-init"]="Настройка NAS",
        ["storage-browse"]="Чтение каталога",["storage-mkdir"]="Создание папки",
        ["storage-upload"]="Загрузка файла",["storage-download"]="Скачивание файла",
        ["storage-file-action"]="Изменение файла",["storage-trash-action"]="Изменение корзины"
    };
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
        if(!Guid.TryParseExact(id,"N",out _)||!Kinds.ContainsKey(kind))return false;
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
    internal sealed record HistoryPage(State[] Rows,int Total,int Offset,int Limit,Dictionary<string,int> Counts);

    // Keep the original /operations array contract for existing integrations. Counts and
    // page rows must use the same SQLite snapshot even if a running operation finishes.
    internal HistoryPage History(string? status,string? kind,string? query,int limit,int offset){
        if(string.IsNullOrEmpty(status))status=null;
        if(string.IsNullOrEmpty(kind))kind=null;
        if(status!=null&&!Statuses.Contains(status))throw new InvalidDataException("Неизвестный статус операции.");
        if(kind!=null&&!Kinds.ContainsKey(kind))throw new InvalidDataException("Неизвестный тип операции.");
        if(limit is <1 or >200||offset<0)throw new InvalidDataException("Выберите от 1 до 200 записей и неотрицательное смещение.");
        if(query is {Length:>100}||query?.Any(char.IsControl)==true)throw new InvalidDataException("Введите до 100 символов без переносов строк.");
        query=query?.Trim();
        using var c=database.Open();
        var where=" WHERE ($kind IS NULL OR kind=$kind)";
        var args=new List<(string,object?)>{("$kind",kind)};
        if(!string.IsNullOrEmpty(query)){
            // SQLite's built-in LIKE does not fold Cyrillic case. The query stays a literal
            // substring, including '%' and '_', and never becomes part of the SQL.
            c.CreateFunction<string,string,string,string,bool>("f5_operation_match",static (id,type,stage,q)=>
                id.Contains(q,StringComparison.OrdinalIgnoreCase)||type.Contains(q,StringComparison.OrdinalIgnoreCase)||
                stage.Contains(q,StringComparison.OrdinalIgnoreCase)||Kinds.GetValueOrDefault(type,"").Contains(q,StringComparison.OrdinalIgnoreCase),
                isDeterministic:true);
            where+=" AND f5_operation_match(id,kind,stage,$q)";
            args.Add(("$q",query));
        }
        using var t=c.BeginTransaction(deferred:true);
        var counts=Statuses.ToDictionary(s=>s,_=>0,StringComparer.Ordinal);
        using(var cmd=Database.Command(c,t,"SELECT status,COUNT(*) FROM operations"+where+" GROUP BY status",args.ToArray()))
        using(var reader=cmd.ExecuteReader())while(reader.Read())counts[reader.GetString(0)]=reader.GetInt32(1);
        if(status!=null){where+=" AND status=$status";args.Add(("$status",status));}
        args.Add(("$limit",limit));args.Add(("$offset",offset));
        var rows=new List<State>();
        using(var cmd=Database.Command(c,t,"SELECT "+Columns+" FROM operations"+where+" ORDER BY updated DESC,id DESC LIMIT $limit OFFSET $offset",args.ToArray()))
        using(var reader=cmd.ExecuteReader())while(reader.Read())rows.Add(Read(reader));
        t.Commit();
        return new(rows.ToArray(),status==null?counts.Values.Sum():counts[status],offset,limit,counts);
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
            var all=first.History(null,null,null,3,0);
            Assert(all.Total==3&&all.Counts["completed"]==1&&all.Counts["failed"]==1&&all.Counts["running"]==1);
            Assert(first.History(null,null,"пЕРЕдАЧА",10,0).Rows.Single().Id==b);
            Assert(first.History(null,"storage-init","НАСТРОЙКА",1,0).Rows.Single().Id==a);
            Assert(first.History(null,null,c.ToUpperInvariant(),10,0).Rows.Single().Id==c);
            Assert(first.History(null,null,"%",10,0).Total==0);
            Assert(first.History(null,null,null,1,1).Rows.Single()==all.Rows[1]);
            Assert(first.History("failed",null,null,1,1) is {Rows.Length:0,Total:1} filtered&&filtered.Counts["completed"]==1);
            var restored=new OperationTracker(new Database(dir),events);
            Assert(restored.Get(b) is {Status:"unknown",Percent:99}&&restored.Get(a) is {Status:"completed"}&&restored.Get(c) is {Status:"failed"});
            restored.End(b,true);Assert(restored.Get(b)?.Status=="unknown"&&!restored.Start(b,"remote-deployment"));
            Assert(restored.List("unknown").Single().Id==b&&restored.List(null,1).Length==1&&restored.List("running").Length==0);
            Assert(restored.History("unknown",null,"ПРОВЕРЬТЕ",1,0).Rows.Single().Id==b);
            using(var conn=db.Open())using(var t=conn.BeginTransaction()){Database.Execute(conn,t,"UPDATE operations SET updated=0 WHERE id=$id",("$id",a));Prune(conn,t,DateTimeOffset.UtcNow);t.Commit();}
            Assert(restored.Get(a)==null&&restored.Get(b)!=null);
            foreach(var kind in new[]{"storage-file-action","storage-trash-action"}){
                var action=Guid.NewGuid().ToString("N");
                Assert(restored.Start(action,kind));
                restored.End(action,true);
                Assert(restored.History("completed",kind,null,10,0).Rows.Single().Id==action);
            }
            Console.WriteLine("PASS: durable operation ledger, restart uncertainty, no replay, terminal states, filters and retention");
        }finally{SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
