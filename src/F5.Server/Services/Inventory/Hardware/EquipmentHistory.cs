using F5.Shared;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;

internal sealed record EquipmentObservation(DateTimeOffset At,string State,string Fingerprint);
internal sealed record EquipmentHistoryState(Dictionary<string,EquipmentObservation> Last,EquipmentHistoryEvent[] Events);
internal static class EquipmentHistory {
    internal static string Key(string id)=>"equipment-history:"+id;
    internal static T? Read<T>(SqliteConnection c,SqliteTransaction? t,string key) where T:class {
        using var cmd=Database.Command(c,t,"SELECT payload FROM settings WHERE id=$id",("$id",key));
        return cmd.ExecuteScalar() is string json?Database.Decode<T>(json):null;
    }
    static EquipmentHistoryState Load(SqliteConnection c,SqliteTransaction t,string id)=>Read<EquipmentHistoryState>(c,t,Key(id))??new(new(StringComparer.Ordinal),[]);
    static void Save(SqliteConnection c,SqliteTransaction t,string id,EquipmentHistoryState state)=>Database.Put(c,t,"settings",Key(id),Database.Json(state));
    static EquipmentHistoryState Event(EquipmentHistoryState state,DateTimeOffset now,string scope,string kind,string[] details)=>state with{Events=state.Events.Append(new EquipmentHistoryEvent(now,scope,kind,details.Select(x=>new string(x.Where(ch=>!char.IsControl(ch)).Take(160).ToArray())).Take(16).ToArray())).TakeLast(100).ToArray()};
    internal static void PassportEvent(SqliteConnection c,SqliteTransaction t,string id,string scope,string kind,string[] details,DateTimeOffset now)=>Save(c,t,id,Event(Load(c,t,id),now,scope,kind,details));
    internal static void Reset(SqliteConnection c,SqliteTransaction t,string id,string scope,DateTimeOffset observed,DateTimeOffset now){
        var state=Load(c,t,id);
        foreach(var key in state.Last.Keys.Where(k=>k==scope||k.StartsWith(scope+":",StringComparison.Ordinal)).ToArray())state.Last.Remove(key);
        if(scope=="components")foreach(var key in ComponentInventory.Keys)state.Last[scope+":"+key]=new(observed,"match","");
        else state.Last[scope]=new(observed,"match","");
        Save(c,t,id,Event(state,now,scope,"baseline-set",[]));
    }
    internal static void Observe(SqliteConnection c,SqliteTransaction t,string id,string scope,string status,string[] details,DateTimeOffset observed,DateTimeOffset now)=>
        ObserveBatch(c,t,id,[(scope,status,details)],observed,now);
    internal static void ObserveBatch(SqliteConnection c,SqliteTransaction t,string id,IEnumerable<(string Scope,string Status,string[] Details)> observations,DateTimeOffset observed,DateTimeOffset now){
        var state=Load(c,t,id);bool dirty=false;
        foreach(var (scope,status,details) in observations){
            if(status is not ("changed" or "match"))continue;
            state.Last.TryGetValue(scope,out var previous);
            if(previous!=null&&observed<=previous.At)continue;
            var fingerprint=status=="changed"?Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Database.Json(details.Select(s=>s.ToUpperInvariant()).OrderBy(s=>s,StringComparer.Ordinal).ToArray())))):"";
            if(status=="changed"&&(previous?.State!="changed"||previous.Fingerprint!=fingerprint))state=Event(state,now,scope,"changed",details);
            if(status=="match"&&previous?.State=="changed")state=Event(state,now,scope,"restored",[]);
            state.Last[scope]=new(observed,status,fingerprint);dirty=true;
        }
        if(dirty)Save(c,t,id,state);
    }
    internal static void PersistenceTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-equipment-history-"+Guid.NewGuid().ToString("N"));
        try{
            var now=DateTimeOffset.UtcNow;var db=new Database(dir);
            void Write(Database d,Action<SqliteConnection,SqliteTransaction> write){using var c=d.Open();using var t=c.BeginTransaction();write(c,t);t.Commit();}
            Write(db,(c,t)=>Reset(c,t,"pc","components",now,now));
            Write(db,(c,t)=>Observe(c,t,"pc","components:gpu","changed",["− A","+ B"],now.AddSeconds(1),now));
            db=new Database(dir);
            Write(db,(c,t)=>{Observe(c,t,"pc","components:gpu","changed",["+ B","− A"],now.AddSeconds(2),now);Observe(c,t,"pc","components:gpu","unknown",[],now.AddSeconds(3),now);Observe(c,t,"pc","components:gpu","match",[],now.AddSeconds(1),now);Observe(c,t,"pc","components:gpu","match",[],now.AddSeconds(4),now);});
            using(var c=db.Open()){var events=Read<EquipmentHistoryState>(c,null,Key("pc"))!.Events;if(!events.Select(x=>x.Kind).SequenceEqual(new[]{"baseline-set","changed","restored"}))throw new Exception("Equipment history transition / persistence failed");}
            Write(db,(c,t)=>Reset(c,t,"pc","components",now.AddSeconds(5),now));
            using(var c=db.Open()){if(Read<EquipmentHistoryState>(c,null,Key("pc"))!.Events.Last().Kind!="baseline-set"||Read<EquipmentHistoryState>(c,null,Key("other"))!=null)throw new Exception("Equipment history reset or isolation failed");}
            Console.WriteLine("PASS: persisted equipment history, deduplication, unknown and recovery");
        }finally{SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
