using Microsoft.Data.Sqlite;

/// <summary>Явное включение локального Admin AI; по умолчанию выключено.</summary>
internal sealed class AdminAiPolicy(Database db) {
    const string Key="admin-ai-policy:v1";
    readonly object gate=new();
    CancellationTokenSource generation=new();
    internal sealed record State(long Revision,bool Enabled);
    internal sealed record Change(long Revision,bool? Enabled,bool Confirm);
    static State Load(SqliteConnection c,SqliteTransaction? t){
        var state=EquipmentHistory.Read<State>(c,t,Key)??new(0,false);
        if(state.Revision<0)throw new InvalidDataException("Invalid Admin AI policy");
        return state;
    }
    internal State Read(){lock(gate){using var c=db.Open();return Load(c,null);}}
    internal static bool Valid(Change? req)=>req is {Confirm:true,Enabled:not null,Revision:>=0 and <long.MaxValue};
    internal State? Set(Change req){
        if(!Valid(req))return null;
        lock(gate){
            using var c=db.Open();using var t=c.BeginTransaction();var old=Load(c,t);
            if(old.Revision!=req.Revision)return null;
            var next=new State(old.Revision+1,req.Enabled!.Value);
            Database.Put(c,t,"settings",Key,Database.Json(next));t.Commit();
            var prior=generation;generation=new();prior.Cancel();prior.Dispose();
            return next;
        }
    }
    internal CancellationTokenSource? Begin(CancellationToken request){
        lock(gate){using var c=db.Open();return Load(c,null).Enabled?CancellationTokenSource.CreateLinkedTokenSource(request,generation.Token):null;}
    }
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-admin-ai-policy-"+Guid.NewGuid().ToString("N"));
        try{
            var p=new AdminAiPolicy(new Database(root));
            if(p.Read()!=new State(0,false)||p.Begin(CancellationToken.None)!=null||p.Set(new(0,true,false))!=null||p.Set(new(0,null,true))!=null)
                throw new InvalidOperationException("Admin AI default disabled");
            if(p.Set(new(0,true,true))!=new State(1,true)||p.Set(new(0,false,true))!=null)throw new InvalidOperationException("Admin AI policy revision");
            using var lease=p.Begin(CancellationToken.None)??throw new InvalidOperationException("Admin AI enable");
            if(new AdminAiPolicy(new Database(root)).Read()!=new State(1,true)||p.Set(new(1,false,true))!=new State(2,false)||!lease.IsCancellationRequested||p.Begin(CancellationToken.None)!=null)
                throw new InvalidOperationException("Admin AI persistence and revocation");
        }finally{SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
