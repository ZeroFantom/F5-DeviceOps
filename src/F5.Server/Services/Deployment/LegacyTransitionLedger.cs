using F5.Shared;

/// <summary>Отдельная история автоматической миграции. Не удаляет регистрацию, ключи или историю станции.</summary>
internal sealed class LegacyTransitionLedger(Database database){
    const string Prefix="legacy-transition:v1:";
    readonly object gate=new();
    readonly HashSet<string> running=new(StringComparer.Ordinal);
    internal sealed record Row(string State,string Target,int Failures,DateTimeOffset? UpdatedAt,string Detail,string? Attempt=null);
    static string Key(string id)=>Prefix+id;
    static Row Empty()=>new("waiting",ReleaseVersion.Current,0,null,"Ожидание свежей проверки станции.");
    static Row Read(Microsoft.Data.Sqlite.SqliteConnection c,Microsoft.Data.Sqlite.SqliteTransaction? t,string id){
        var row=EquipmentHistory.Read<Row>(c,t,Key(id))??Empty();
        if(row.State is not ("waiting" or "failed" or "running" or "review" or "quarantined" or "completed")||
           !ReleaseVersion.UpdateCompatible(row.Target)||row.Failures is <0 or >3||
           row.Attempt!=null&&!Guid.TryParseExact(row.Attempt,"N",out _))throw new InvalidDataException("Invalid legacy transition ledger");
        return row;
    }
    static Row Current(Row r)=>r.Target==ReleaseVersion.Current||r.State is "quarantined" or "review" or "running"?r:Empty();
    internal Row View(string id){
        lock(gate){try{
            using var c=database.Open();var r=Current(Read(c,null,id));
            return r.State=="running"&&!running.Contains(id)?r with{State="review",Detail="Попытка прервана. Проверьте прежнее состояние перед повтором."}:r;
        }catch(Exception e)when(e is IOException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException or InvalidOperationException){return Empty() with{State="review",Detail="Журнал миграции недоступен."};}}
    }
    internal bool Blocked(string id)=>View(id).State is "quarantined" or "review" or "running";
    internal bool Eligible(string id,DateTimeOffset now){
        var r=View(id);return r.State is "waiting" or "failed"&&(!r.UpdatedAt.HasValue||now-r.UpdatedAt.Value>=TimeSpan.FromMinutes(2));
    }
    internal bool Begin(string id,string attempt,DateTimeOffset now){
        lock(gate){
            using var c=database.Open();using var t=c.BeginTransaction();
            var old=Current(Read(c,t,id));
            if(old.State is not ("waiting" or "failed")||old.Failures>=3||old.Attempt==attempt||running.Contains(id))return false;
            var next=old with{State="running",Attempt=attempt,Target=ReleaseVersion.Current,UpdatedAt=now,Detail="Выполняется подписанный переход."};
            Database.Put(c,t,"settings",Key(id),Database.Json(next));t.Commit();running.Add(id);return true;
        }
    }
    internal void Waiting(string id,DateTimeOffset now,string detail){
        lock(gate){
            using var c=database.Open();using var t=c.BeginTransaction();var old=Current(Read(c,t,id));
            if(old.State is "waiting" or "failed"){
                Database.Put(c,t,"settings",Key(id),Database.Json(old with{UpdatedAt=now,Detail=detail}));t.Commit();
            }
        }
    }
    // Only a confirmed rollback of the exact attempt counts as a failed installation.
    // Unknown outcome blocks retry until inspection; transient pre-apply waits never count.
    internal void Finish(string id,string attempt,string result,DateTimeOffset now){
        lock(gate){try{
            using var c=database.Open();using var t=c.BeginTransaction();var old=Read(c,t,id);
            if(old.State!="running"||old.Attempt!=attempt||!running.Contains(id))return;
            var next=result switch{
                "completed"=>old with{State="completed",Failures=0,Detail="Подписанная установка подтверждена; ожидаются свежие версии компонентов."},
                "rolled-back"=>old with{State=old.Failures+1>=3?"quarantined":"failed",Failures=old.Failures+1,Detail=old.Failures+1>=3?"Три подтверждённых неудачных перехода. Автоматические обновления приостановлены; установите подписанный ZIP вручную.":"Прежняя версия восстановлена; возможен следующий контролируемый переход."},
                "waiting"=>old with{State="waiting",Detail="Допуск изменился до применения; ожидается повторная проверка."},
                _=>old with{State="review",Detail="Итог перехода не подтверждён. Требуется проверка станции перед повтором."}
            };
            Database.Put(c,t,"settings",Key(id),Database.Json(next with{UpdatedAt=now}));t.Commit();
        }finally{running.Remove(id);}}
    }
    internal void Review(string id,DateTimeOffset now,string detail){
        lock(gate){using var c=database.Open();using var t=c.BeginTransaction();var row=Current(Read(c,t,id));
            if(row.State is "waiting" or "failed"){Database.Put(c,t,"settings",Key(id),Database.Json(row with{State="review",UpdatedAt=now,Detail=detail}));t.Commit();}}
    }
    internal bool Reset(string id,DateTimeOffset now){
        lock(gate){
            if(running.Contains(id))return false;
            using var c=database.Open();using var t=c.BeginTransaction();var row=Read(c,t,id);
            if(row.State is not ("quarantined" or "review" or "running"))return false;
            Database.Put(c,t,"settings",Key(id),Database.Json(Empty() with{UpdatedAt=now,Detail="Проверено администратором; ожидается новый допуск."}));t.Commit();return true;
        }
    }
    internal void ConfirmHealthy(AgentView station,DateTimeOffset now){
        // A manual ZIP upgrade can recover quarantine without deleting historical
        // registration; require post-attempt fresh service, Updater and Agent proof.
        if(!station.ServiceOnline||!station.Online||station.ServiceVersion!=ReleaseVersion.Current||
           station.Snapshot?.AgentVersion!=ReleaseVersion.Current||station.Updater?.Version!=ReleaseVersion.Current||station.Updater.State is not ("idle" or "completed"))return;
        lock(gate){
            if(running.Contains(station.Id))return;
            using var c=database.Open();using var t=c.BeginTransaction();var row=Read(c,t,station.Id);
            if(row.UpdatedAt is not {} at||station.LastSeen is not {} a||a<=at||station.ServiceLastSeen is not {} b||b<=at||row.State=="completed"&&row.Detail=="Все компоненты подтверждены.")return;
            Database.Put(c,t,"settings",Key(station.Id),Database.Json(row with{State="completed",Target=ReleaseVersion.Current,Failures=0,UpdatedAt=now,Detail="Все компоненты подтверждены."}));t.Commit();
        }
    }
    internal static void SelfTest(){
        var dir=Directory.CreateTempSubdirectory("f5-legacy-ledger-").FullName;
        try{
            var db=new Database(dir);var a=new LegacyTransitionLedger(db);var now=DateTimeOffset.UtcNow;var id=Guid.NewGuid().ToString("N");var other=Guid.NewGuid().ToString("N");
            string Attempt()=>Guid.NewGuid().ToString("N");
            var first=Attempt();if(!a.Begin(id,first,now))throw new Exception("Legacy ledger claim");
            a.Finish(id,first,"waiting",now);if(a.View(id).Failures!=0)throw new Exception("Transient counted");
            for(var i=1;i<=3;i++){
                var attempt=Attempt();if(!a.Begin(id,attempt,now.AddMinutes(3*i)))throw new Exception("Legacy ledger retry");
                a.Finish(id,attempt,"rolled-back",now.AddMinutes(3*i));a.Finish(id,attempt,"rolled-back",now.AddMinutes(3*i));
                if(a.View(id).Failures!=i)throw new Exception("Legacy ledger duplicate failure");
            }
            if(!new LegacyTransitionLedger(new Database(dir)).Blocked(id)||a.View(id).State!="quarantined"||a.Blocked(other)||a.Begin(id,Attempt(),now.AddMinutes(20)))throw new Exception("Legacy ledger quarantine");
            var second=Attempt();if(!a.Begin(other,second,now))throw new Exception("Legacy ledger other station");
            if(new LegacyTransitionLedger(new Database(dir)).View(other).State!="review")throw new Exception("Legacy interrupted attempt must review");
            a.Finish(other,second,"unknown",now);if(a.View(other).Failures!=0||a.View(other).State!="review")throw new Exception("Unknown outcome counted");
            var current=new AgentView(id,"LAB","LAB",now.AddMinutes(21),new Snapshot("LAB","Windows",[],null,ReleaseVersion.Current),[],true,true,now.AddMinutes(21),ReleaseVersion.Current,Updater:new(ReleaseVersion.Current,"idle"));
            a.ConfirmHealthy(current,now.AddMinutes(21));
            if(a.Blocked(id)||a.View(id).Failures!=0||a.View(id).State!="completed")throw new Exception("Current verified station cannot remain quarantined");
            if(!a.Reset(other,now)||a.Blocked(other)||a.View(other).Failures!=0)throw new Exception("Legacy ledger reset");
            Console.WriteLine("PASS: three distinct confirmed rollbacks quarantine exact station; waits/unknown not counted; durable review and reversible recovery");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
    }
}
