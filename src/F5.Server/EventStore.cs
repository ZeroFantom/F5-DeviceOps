using F5.Shared;
/// <summary>Хранит события компонентов и аудит сервера в SQLite; окно выдачи составляет семь дней.</summary>
sealed class EventStore(Database database) {
    public record Row(string Id,DateTimeOffset At,string Source,string Code,string? JobId,DateTimeOffset Received);
    readonly object gate=new(); readonly Dictionary<string,DateTimeOffset> lastWrite=new();
    /// <summary>Проверяет и атомарно сохраняет пакет событий существующей станции с ограничением частоты.</summary>
    public bool Append(string id,string source,EventBatch batch){
        if(!Guid.TryParseExact(id,"N",out _)||batch.Events is null||batch.Events.Length is <1 or >64||batch.Events.Any(e=>e==null||!Guid.TryParseExact(e.Id,"N",out _)||!(ComponentEventSpool.SourceValid(source)?ComponentEventSpool.CodeValid(source,e.Code):EventCodes.Valid(e.Code))||(e.JobId!=null&&!Guid.TryParseExact(e.JobId,"N",out _))||e.At>DateTimeOffset.UtcNow.AddMinutes(10)))return false;
        lock(gate){var now=DateTimeOffset.UtcNow;var key=id+":"+source;if(lastWrite.TryGetValue(key,out var last)&&now-last<TimeSpan.FromSeconds(5))return false;
            using var c=database.Open();using var t=c.BeginTransaction();
            // Refuse late batches from a removed PC even if the request authenticated just before deletion.
            using(var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",id)))if(check.ExecuteScalar()==null)return false;
            foreach(var e in batch.Events)Database.InsertEvent(c,t,id,new(e.Id,e.At,source,e.Code,e.JobId,now));
            Database.TrimEvents(c,t,id,Database.Time(now.AddDays(-7)));t.Commit();
            if(lastWrite.Count>10000)lastWrite.Clear();lastWrite[key]=now;return true;
        }
    }
    /// <summary>Сохраняет серверное событие. Вызывающий код отвечает за отсутствие чувствительных данных.</summary>
    public void Audit(string code){var now=DateTimeOffset.UtcNow;using var c=database.Open();using var t=c.BeginTransaction();Database.InsertEvent(c,t,"server",new(Guid.NewGuid().ToString("N"),now,"server",code,null,now));Database.TrimEvents(c,t,"server",Database.Time(now.AddDays(-7)));t.Commit();}
    /// <summary>Возвращает последние события указанного источника в пределах окна хранения и лимита.</summary>
    public Row[] View(string id,int limit=200){using var c=database.Open();using var cmd=Database.Command(c,null,"SELECT payload FROM events WHERE pc=$id AND received>=$cut ORDER BY received DESC,seq DESC LIMIT $limit",("$id",id),("$cut",Database.Time(DateTimeOffset.UtcNow.AddDays(-7))),("$limit",Math.Clamp(limit,1,2000)));using var r=cmd.ExecuteReader();var result=new List<Row>();while(r.Read())result.Add(Database.Decode<Row>(r.GetString(0)));return result.ToArray();}
}
