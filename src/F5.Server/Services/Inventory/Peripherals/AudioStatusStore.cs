using F5.Shared;
using Microsoft.Data.Sqlite;

/// <summary>Разрешение отдельно на ПК, последнее состояние Mute/громкости. Без истории активности и уровня микрофона.</summary>
internal sealed class AudioStatusStore(Database database){
    internal record Saved(bool Enabled,DateTimeOffset? Received=null,AudioEndpointReport? Report=null);
    internal static string Key(string id)=>"audio-status:"+id;
    // Apply this default on first use and after upgrades. A saved opt-out always wins.
    Saved Read(SqliteConnection c,SqliteTransaction? t,string id)=>EquipmentHistory.Read<Saved>(c,t,Key(id))??new(true);
    internal bool Enabled(string id){using var c=database.Open();return Read(c,null,id).Enabled;}
    internal bool Configure(string id,AudioStatusRequest req){
        if(!req.Confirmed)return false;
        using var c=database.Open();using var t=c.BeginTransaction();
        using(var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",id)))if(check.ExecuteScalar()==null)return false;
        var old=Read(c,t,id);
        if(old.Enabled!=req.Enabled)Database.Put(c,t,"settings",Key(id),Database.Json(new Saved(req.Enabled)));
        t.Commit();return true;
    }
    internal void Observe(string id,AudioEndpointReport report,DateTimeOffset now){
        if(!AudioStatusPolicy.Valid(report,now))return;
        using var c=database.Open();using var t=c.BeginTransaction();
        var old=Read(c,t,id);
        if(!old.Enabled||old.Report!=null&&report.At<=old.Report.At)return;
        Database.Put(c,t,"settings",Key(id),Database.Json(new Saved(true,now,report)));t.Commit();
    }
    internal AudioStatusView View(string id,DateTimeOffset now){
        using var c=database.Open();var saved=Read(c,null,id);
        if(!saved.Enabled)return new(false,"disabled",null,null,null);
        if(saved.Received is not {} at||saved.Report==null)return new(true,"unknown",null,null,null);
        if(at<now.AddSeconds(-90)||at>now.AddSeconds(5))return new(true,"stale",at,null,null);
        return new(true,"observed",at,saved.Report.Output,saved.Report.Microphone);
    }
    internal static void SelfTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-audio-status-"+Guid.NewGuid().ToString("N"));
        try{
            var db=new Database(dir);var id=Guid.NewGuid().ToString("N");
            using(var c=db.Open())using(var t=c.BeginTransaction()){Database.Put(c,t,"agents",id,"{}");t.Commit();}
            var store=new AudioStatusStore(db);var now=DateTimeOffset.UtcNow;var report=new AudioEndpointReport(now,new(true,40),new(false,70));
            if(!store.Enabled(id)||store.View(id,now).State!="unknown")throw new Exception("Audio status default");
            if(store.Configure(id,new(false,false))||!store.Enabled(id))throw new Exception("Unconfirmed audio change");
            store.Observe(id,report,now);var view=store.View(id,now);
            if(view.Output?.Muted!=true||view.Microphone?.Muted!=false||store.View(id,now.AddSeconds(91)).Output!=null)throw new Exception("Audio status projection");
            if(!store.Configure(id,new(false,true)))throw new Exception("Audio status revoke");
            store=new AudioStatusStore(db);
            store.Observe(id,report,now);
            if(store.Enabled(id)||store.View(id,now).State!="disabled")throw new Exception("Audio opt-out not retained");
            if(!store.Configure(id,new(true,true))||store.View(id,now).State!="unknown")throw new Exception("Revoked audio sample retained");
            Console.WriteLine("PASS: audio status default, mute separation, expiry and persisted opt-out");
        }finally{SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
