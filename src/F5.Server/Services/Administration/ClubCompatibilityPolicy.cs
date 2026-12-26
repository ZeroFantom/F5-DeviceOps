using F5.Shared;
using Microsoft.Data.Sqlite;

/// <summary>Подтверждённая конфигурация диска и кратковременная декларация окна обслуживания.
/// Не является автоматическим определением состояния LANGAME/Gizmo или разрешением на произвольную команду.</summary>
internal sealed class ClubCompatibilityPolicy(Database db,TimeProvider? clock=null){
    readonly object gate=new();
    readonly TimeProvider time=clock??TimeProvider.System;
    readonly Dictionary<string,Window> windows=new(StringComparer.Ordinal);
    internal sealed record Policy(long Revision,string Mode);
    internal sealed record Window(string Id,long Revision,DateTimeOffset Until,string Actor);
    internal sealed record VersionEvidence(string State,string? Expected,string? Agent,string? Service,DateTimeOffset? CompletedAt);
    internal sealed record View(Policy Policy,Window? Maintenance,string SessionState,VersionEvidence? ReleaseEvidence=null,ReleasePersistenceGate.View? Persistence=null);
    // Compare fresh reported versions only, not cached offline values. No claim about the cause or physical image persistence.
    internal static VersionEvidence CheckRelease(AgentView station,ReleaseTarget? target){
        var agent=station.Online&&Releases.ValidVersion(station.Snapshot?.AgentVersion)?station.Snapshot!.AgentVersion:null;
        var service=station.ServiceOnline&&Releases.ValidVersion(station.ServiceVersion)?station.ServiceVersion:null;
        if(target is not {State:"completed"}||target.Id!=station.Id||!Releases.ValidVersion(target.Version))
            return new("no-completed-target",null,agent,service,null);
        var expected=target.Version;
        var state=agent!=null&&agent!=expected||service!=null&&service!=expected?"version-mismatch":
            agent==null||service==null?"incomplete":"reported-match";
        return new(state,expected,agent,service,target.Updated);
    }
    internal sealed record Change(long Revision,string Mode,bool Confirm);
    internal sealed record MaintenanceChange(long Revision,int Minutes,bool Confirm);
    static string Key(string id)=>"station-compatibility:v1:"+id;
    static bool ValidMode(string? mode)=>mode is "unknown" or "ordinary" or "frozen" or "diskless";
    static Policy Load(SqliteConnection c,SqliteTransaction? t,string id){
        var saved=EquipmentHistory.Read<Policy>(c,t,Key(id))??new(0,"unknown");
        if(saved.Revision<0||!ValidMode(saved.Mode))throw new InvalidDataException("Invalid station compatibility policy");
        return saved;
    }
    void Prune(DateTimeOffset now){
        foreach(var id in windows.Where(p=>p.Value.Until<=now).Select(p=>p.Key).ToArray())windows.Remove(id);
    }
    internal View Read(string id){
        lock(gate){
            using var c=db.Open();var policy=Load(c,null,id);
            Prune(time.GetUtcNow());
            var window=windows.GetValueOrDefault(id);
            if(window!=null&&window.Revision!=policy.Revision){windows.Remove(id);window=null;}
            return new(policy,window,"unknown");
        }
    }
    internal static bool Valid(Change? req)=>req!=null&&req.Confirm&&req.Revision>=0&&req.Revision<long.MaxValue&&ValidMode(req.Mode);
    internal Policy? Set(string id,Change req){
        if(!Valid(req))return null;
        lock(gate){
            using var c=db.Open();using var t=c.BeginTransaction();var old=Load(c,t,id);
            if(old.Revision!=req.Revision)return null;
            var next=new Policy(old.Revision+1,req.Mode);
            Database.Put(c,t,"settings",Key(id),Database.Json(next));t.Commit();windows.Remove(id);return next;
        }
    }
    internal static bool Valid(MaintenanceChange? req)=>req!=null&&req.Confirm&&req.Revision>=0&&req.Minutes is >=5 and <=60;
    internal Window? Begin(string id,MaintenanceChange req,string actor){
        if(!Valid(req)||string.IsNullOrEmpty(actor))return null;
        lock(gate){
            using var c=db.Open();var policy=Load(c,null,id);var now=time.GetUtcNow();Prune(now);
            if(policy.Revision!=req.Revision||policy.Mode=="unknown"||windows.ContainsKey(id)||windows.Count>=10000)return null;
            // Deliberately memory-only: restart/expiry/configuration change invalidates declaration.
            var result=new Window(Guid.NewGuid().ToString("N"),policy.Revision,now.AddMinutes(req.Minutes),actor);
            windows[id]=result;return result;
        }
    }
    internal bool End(string id,string windowId){
        lock(gate){Prune(time.GetUtcNow());return windows.TryGetValue(id,out var current)&&current.Id==windowId&&windows.Remove(id);}
    }
    internal void Forget(string id){
        lock(gate){
            windows.Remove(id);
            using var c=db.Open();using var t=c.BeginTransaction();
            Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",Key(id)));t.Commit();
        }
    }
    sealed class TestClock:TimeProvider{
        internal DateTimeOffset Current=new(2026,1,1,0,0,0,TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow()=>Current;
    }
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-compat-policy-"+Guid.NewGuid().ToString("N"));
        try{
            var clock=new TestClock();var db=new Database(root);var p=new ClubCompatibilityPolicy(db,clock);
            if(p.Read("a").Policy!=new Policy(0,"unknown")||p.Begin("a",new(0,15,true),"test")!=null||
               p.Set("a",new(0,"frozen",false))!=null||p.Set("a",new(0,"invalid",true))!=null)throw new Exception("Unknown compatibility policy");
            if(p.Set("a",new(0,"frozen",true))!=new Policy(1,"frozen")||p.Set("a",new(0,"ordinary",true))!=null)throw new Exception("Compatibility revision");
            var window=p.Begin("a",new(1,15,true),"test")??throw new Exception("Maintenance declaration");
            if(p.Begin("a",new(1,15,true),"test")!=null||p.End("a","wrong")||p.End("b",window.Id)||p.Read("a").SessionState!="unknown")throw new Exception("Maintenance isolation");
            var reopened=new ClubCompatibilityPolicy(new Database(root),clock);
            if(reopened.Read("a").Policy!=new Policy(1,"frozen")||reopened.Read("a").Maintenance!=null)throw new Exception("Restart carried maintenance declaration");
            clock.Current=window.Until;
            if(p.Read("a").Maintenance!=null)throw new Exception("Expired maintenance declaration");
            _=p.Begin("a",new(1,15,true),"test");
            _=p.Set("a",new(1,"diskless",true));
            if(p.Read("a").Maintenance!=null||p.Begin("a",new(1,15,true),"test")!=null)throw new Exception("Revision did not revoke maintenance");
            p.Forget("a");
            if(p.Read("a").Policy.Revision!=0)throw new Exception("Deleted policy retained");
            var station=new AgentView("a","PC-A","LAB",clock.Current,null,[],true,ServiceOnline:true,ServiceVersion:"1.1.0");
            var snapshot=new Snapshot("PC-A","Windows",[],null,"1.1.0");
            station=station with{Snapshot=snapshot};
            var target=new ReleaseTarget("a","1.1.0","completed","",clock.Current);
            if(CheckRelease(station,target).State!="reported-match"||
               CheckRelease(station with{ServiceVersion="1.0.0"},target).State!="version-mismatch"||
               CheckRelease(station with{Snapshot=snapshot with{AgentVersion="1.0.0"}},target).State!="version-mismatch"||
               CheckRelease(station with{ServiceOnline=false,ServiceVersion="1.0.0"},target) is not {State:"incomplete",Service:null}||
               CheckRelease(station with{Online=false},target) is not {State:"incomplete",Agent:null}||
               CheckRelease(station with{ServiceVersion="invalid"},target).State!="incomplete"||
               CheckRelease(station,target with{State="applying"}).State!="no-completed-target"||
               CheckRelease(station,target with{Id="b"}).State!="no-completed-target")
                throw new Exception("Release version evidence after image rollback");
            Console.WriteLine("PASS: compatibility mode, revision, temporary maintenance declaration, restart and release evidence");
        }finally{SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
