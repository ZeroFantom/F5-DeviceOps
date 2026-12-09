using Microsoft.Win32;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using F5.Shared;

/// <summary>Минимальный реестр доверенных станций отдельно от SQLite; не хранит исходные токены.</summary>
internal sealed record StationIdentity(string Id,string Name,string Club,string AgentHash,string? ServiceHash,PinVerifier? AdminPin){
    internal static StationIdentity From(AgentRecord a)=>new(a.Id,a.Name,a.Club,a.TokenHash,a.ServiceTokenHash,a.AdminPin);
    internal AgentRecord Restore()=>new(Id,Name,Club,AgentHash,null,null,[],ServiceHash,AdminPin:AdminPin);
}
internal sealed record StationLedgerState(bool Pending,StationIdentity[] Stations,string? Generation=null,string? NextGeneration=null);
internal sealed class StationRecoveryLedger(Func<string?> read,Action<string> write){
    const int MaxBytes=900_000;
    static bool Hex(string? value,int n)=>value!=null&&value.Length==n&&value.All(Uri.IsHexDigit);
    internal StationLedgerState? Read(){
        var text=read();if(text==null)return null;
        if(Encoding.UTF8.GetByteCount(text)>MaxBytes)throw new InvalidDataException("Station identity ledger too large");
        var state=Database.Decode<StationLedgerState>(text);
        if((state.Generation!=null&&!Guid.TryParseExact(state.Generation,"N",out _))||
            (state.NextGeneration!=null&&(!state.Pending||state.Generation==null||!Guid.TryParseExact(state.NextGeneration,"N",out _)||state.NextGeneration==state.Generation))||
            state.Stations==null||state.Stations.Any(a=>a==null||!Guid.TryParseExact(a.Id,"N",out _)||
            string.IsNullOrWhiteSpace(a.Name)||string.IsNullOrWhiteSpace(a.Club)||!Hex(a.AgentHash,64)||
            a.ServiceHash!=null&&!Hex(a.ServiceHash,64)||
            a.AdminPin is {} pin&&(!Hex(pin.Salt,32)||!Hex(pin.Hash,64)))||
            state.Stations.Select(a=>a.Id).Distinct(StringComparer.Ordinal).Count()!=state.Stations.Length||
            state.Stations.Select(a=>a.Club).Distinct(StringComparer.Ordinal).Count()>1)
            throw new InvalidDataException("Invalid station identity ledger");
        return state;
    }
    internal void Save(bool pending,IEnumerable<StationIdentity> identities,string? generation=null,string? nextGeneration=null){
        var json=Database.Json(new StationLedgerState(pending,identities.OrderBy(a=>a.Id,StringComparer.Ordinal).ToArray(),generation,nextGeneration));
        if(Encoding.UTF8.GetByteCount(json)>MaxBytes)throw new IOException("Station identity ledger limit reached");
        write(json);
    }
    // A pending marker is flushed BEFORE identity-changing SQLite writes. It must
    // never be used to resurrect identities from a missing database.
    internal void Begin(IEnumerable<AgentRecord> before,string generation,string next)=>Save(true,before.Select(StationIdentity.From),generation,next);
    internal void Complete(IEnumerable<AgentRecord> after,string generation)=>Save(false,after.Select(StationIdentity.From),generation);
    [SupportedOSPlatform("windows")]
    internal static StationRecoveryLedger Windows(string root){
        var scope=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToUpperInvariant())));
        var name=@"Software\F5-DeviceOps\StationRecovery\"+scope;
        return new(
            ()=>{using var key=Registry.CurrentUser.OpenSubKey(name,false);return key?.GetValue("State") as string;},
            value=>{using var key=Registry.CurrentUser.CreateSubKey(name,true)??throw new IOException("Station identity registry unavailable");key.SetValue("State",value,RegistryValueKind.String);key.Flush();});
    }
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-ledger-"+Guid.NewGuid().ToString("N"));
        string? value=null;
        var ledger=new StationRecoveryLedger(()=>value,s=>value=s);
        try{
            var a=new Store(new Database(Path.Combine(root,"first")),ledger);
            a.ConfigureClub("TEST");
            var pc=a.CreateBatch([new("PC-01","PC-01","TEST")])[0];
            a.SetPins([pc.Id],"123456");
            if(value==null||value.Contains(pc.Token)||value.Contains(pc.ServiceToken))throw new Exception("Raw token in recovery ledger");
            var b=new Store(new Database(Path.Combine(root,"clean")),ledger);
            if(!b.Auth(pc.Id,pc.Token)||!b.Auth(pc.Id,pc.ServiceToken,true)||b.Auth(pc.Id,pc.Token,true)||!b.PinStatus(pc.Id,null).Configured||
                b.Views().Single().Id!=pc.Id||b.RequireClub()!="TEST")throw new Exception("Identity recovery failed");
            if(!b.Remove(pc.Id))throw new Exception("Revocation failed");
            var c=new Store(new Database(Path.Combine(root,"revoked")),ledger);
            if(c.Exists(pc.Id)||c.Auth(pc.Id,pc.Token))throw new Exception("Revoked station restored");
            var other=c.CreateBatch([new("PC-02","PC-02",c.ConfigureClub("TEST").Name!)])[0];
            var current=ledger.Read()!;
            ledger.Save(true,current.Stations,current.Generation,Guid.NewGuid().ToString("N"));
            try{_ = new Store(new Database(Path.Combine(root,"pending")),ledger);throw new Exception("Pending identity ledger accepted");}
            catch(InvalidDataException){}
            var d=new Store(new Database(Path.Combine(root,"revoked")),ledger);
            if(!d.Auth(other.Id,other.Token)||ledger.Read()!.Pending)throw new Exception("Pending ledger reconciliation failed");
            // An older database must never roll back a later revocation.
            try{_ = new Store(new Database(Path.Combine(root,"first")),ledger);throw new Exception("Stale database accepted");}
            catch(InvalidDataException){}
            var stale=ledger.Read()!;
            // Simulate interruption after the SQLite commit, before registry completion.
            var generation=Guid.NewGuid().ToString("N");
            ledger.Save(true,stale.Stations,stale.Generation,generation);
            using(var sql=new Database(Path.Combine(root,"revoked")).Open())using(var tx=sql.BeginTransaction()){
                Database.Execute(sql,tx,"DELETE FROM agents WHERE id=$id",("$id",other.Id));
                Database.Put(sql,tx,"settings","station-identity-generation:v1",Database.Json(generation));tx.Commit();
            }
            var e=new Store(new Database(Path.Combine(root,"revoked")),ledger);
            if(e.Exists(other.Id)||ledger.Read()!.Pending||ledger.Read()!.Generation!=generation)throw new Exception("Committed generation reconciliation failed");
            var f=new Store(new Database(Path.Combine(root,"after-delete")),ledger);
            if(f.Exists(other.Id))throw new Exception("Revocation resurrected after reconciliation");
            Console.WriteLine("PASS: station identity recovery, role isolation, PIN, generation fencing and revocation");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();try{Directory.Delete(root,true);}catch{}}
    }
}
