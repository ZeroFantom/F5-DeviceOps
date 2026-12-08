using System.Collections.Concurrent;
sealed class OperationTracker(EventStore events) {
    public record State(string Id,string Kind,string Stage,int? Percent,string Status,DateTimeOffset Updated);
    readonly ConcurrentDictionary<string,State> rows=new();
    public bool Start(string id,string kind){if(!Guid.TryParseExact(id,"N",out _))return false;foreach(var x in rows)if(x.Value.Updated<DateTimeOffset.UtcNow.AddHours(-2))rows.TryRemove(x.Key,out _);if(rows.Count>=500)return false;var added=rows.TryAdd(id,new(id,kind,"Подготовка",null,"running",DateTimeOffset.UtcNow));if(added){try{events.Audit(kind+" "+id+":started");}catch{}}return added;}
    public void Update(string id,string stage,int? percent=null){if(rows.TryGetValue(id,out var row)&&row.Status=="running"){rows[id]=row with{Stage=stage,Percent=percent,Updated=DateTimeOffset.UtcNow};if(row.Stage!=stage&&((row.Kind is "storage-init" or "remote-deployment")||percent==null||percent/25!=(row.Percent??-25)/25)){try{events.Audit(row.Kind+" "+id+" · "+stage);}catch{}}}}
    public void End(string id,bool ok){if(rows.TryGetValue(id,out var row)){rows[id]=row with{Status=ok?"completed":"failed",Stage=ok?"Завершено":"Операция не завершена",Percent=ok?100:row.Percent,Updated=DateTimeOffset.UtcNow};try{events.Audit(row.Kind+" "+id+":"+(ok?"completed":"failed"));}catch{}}}
    public State? Get(string id)=>rows.GetValueOrDefault(id);
}
