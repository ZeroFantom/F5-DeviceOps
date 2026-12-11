using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

/// <summary>Ручной инвентарный реестр. Физический ID подтверждает администратор, а не модель USB.</summary>
internal sealed class PeripheralAssets(Database database) {
    internal record Move(DateTimeOffset At,string? FromStation,string? ToStation);
    internal record Asset(string Tag,string Kind,string Model,long Revision,string? StationId,DateTimeOffset UpdatedAt,long? NominalPerSwitch,string? NominalSource,Move[] History,string? Instance=null,DateTimeOffset? LinkedAt=null);
    internal record Assignment(string Tag,string Kind,string Model,long Revision,string? StationId,long? NominalPerSwitch,string? NominalSource,bool Confirmed,string? Instance=null,DateTimeOffset? ObservedAt=null,bool ClearLink=false);
    const string Prefix="peripheral-asset:";
    const int Capacity=5000;
    static string? Tag(string? raw){
        var s=raw?.Trim().ToUpperInvariant();
        return s!=null&&Regex.IsMatch(s,@"\A[A-Z0-9][A-Z0-9_-]{0,47}\z",RegexOptions.CultureInvariant)?s:null;
    }
    static bool Text(string? s,int max)=>s!=null&&s.Length>=1&&s.Length<=max&&!string.IsNullOrWhiteSpace(s)&&!s.Any(char.IsControl);
    static bool Valid(Assignment r)=>r.Confirmed&&(r.Instance==null&&r.ObservedAt==null||!r.ClearLink&&r.StationId!=null&&r.ObservedAt!=null&&r.Instance is {Length:64}&&r.Instance.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9'))&&Tag(r.Tag)!=null&&r.Kind is ("mouse" or "keyboard" or "headset")&&Text(r.Model,120)&&r.Revision>=0&&r.Revision<long.MaxValue&&
        (r.StationId==null||Guid.TryParseExact(r.StationId,"N",out _))&&
        (r.NominalPerSwitch==null&&r.NominalSource==null||r.Kind!="headset"&&r.NominalPerSwitch is >=1 and <=1000000000&&Text(r.NominalSource,160));
    static Asset? Read(SqliteConnection c,SqliteTransaction? t,string tag){
        using var cmd=Database.Command(c,t,"SELECT payload FROM settings WHERE id=$id",("$id",Prefix+tag));
        return cmd.ExecuteScalar() is string json?Database.Decode<Asset>(json):null;
    }
    internal Asset[] List(string? station,string? tag){
        using var c=database.Open();
        if(tag!=null)return Read(c,null,tag) is {} a?[a]:[];
        using var cmd=Database.Command(c,null,"SELECT payload FROM settings WHERE id LIKE 'peripheral-asset:%' ORDER BY id LIMIT 5001");
        using var r=cmd.ExecuteReader();var list=new List<Asset>();
        while(r.Read()){
            var item=Database.Decode<Asset>(r.GetString(0));
            if(item.StationId==station)list.Add(item);
        }
        return list.ToArray();
    }
    internal (string State,Asset? Asset) Assign(Assignment req,DateTimeOffset now){
        if(!Valid(req))return ("invalid",null);
        var tag=Tag(req.Tag)!;
        using var c=database.Open();using var t=c.BeginTransaction();
        if(req.StationId!=null){
            using var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",req.StationId));
            if(check.ExecuteScalar()==null)return ("missing",null);
        }
        var previous=Read(c,t,tag);
        if(previous==null){
            if(req.Revision!=0||req.StationId==null)return ("conflict",null);
            using var count=Database.Command(c,t,"SELECT COUNT(*) FROM settings WHERE id LIKE 'peripheral-asset:%'");
            if(Convert.ToInt32(count.ExecuteScalar())>=Capacity)return ("limit",null);
        }else if(previous.Revision!=req.Revision||previous.Kind!=req.Kind||previous.Model!=req.Model.Trim())
            return ("conflict",null);
        var instance=previous?.StationId==req.StationId&&!req.ClearLink?previous?.Instance:null;
        var linkedAt=instance!=null?previous?.LinkedAt:null;
        if(req.Instance!=null){
            var observed=EquipmentHistory.Read<PeripheralPresenceStore.Saved>(c,t,PeripheralPresenceStore.Key(req.StationId!));
            var expectedKind=req.Kind=="headset"?"audio-endpoint":req.Kind;
            if(observed==null||observed.Received!=req.ObservedAt||observed.Received<now.AddSeconds(-120)||observed.Received>now.AddSeconds(5)||
                !observed.Devices.Any(d=>d.Instance==req.Instance&&d.Kind==expectedKind))return ("conflict",null);
            using(var cmd=Database.Command(c,t,"SELECT payload FROM settings WHERE id LIKE 'peripheral-asset:%' ORDER BY id LIMIT 5001"))
            using(var r=cmd.ExecuteReader())while(r.Read()){
                var other=Database.Decode<Asset>(r.GetString(0));
                if(other.Tag!=tag&&other.StationId==req.StationId&&other.Instance==req.Instance)return ("conflict",null);
            }
            instance=req.Instance;linkedAt=now;
        }
        var history=previous?.History??[];
        if(previous==null||previous.StationId!=req.StationId)
            history=history.Append(new Move(now,previous?.StationId,req.StationId)).TakeLast(100).ToArray();
        var asset=new Asset(tag,req.Kind,req.Model.Trim(),(previous?.Revision??0)+1,req.StationId,now,req.NominalPerSwitch,req.NominalSource?.Trim(),history,instance,linkedAt);
        Database.Put(c,t,"settings",Prefix+tag,Database.Json(asset));t.Commit();return ("ok",asset);
    }
    internal void Map(RouteGroupBuilder admin,Store store){
        admin.MapGet("/peripheral-assets",(string? stationId,string? tag)=>{
            if(tag!=null){var key=Tag(tag);return key==null?Results.BadRequest():Results.Ok(List(null,key));}
            if(stationId==null)return Results.BadRequest();
            return store.Exists(stationId)?Results.Ok(List(stationId,null)):Results.NotFound();
        });
        admin.MapPost("/peripheral-assets/assign",(HttpContext ctx,Assignment req)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            var result=Assign(req,DateTimeOffset.UtcNow);
            return result.State switch{"ok"=>Results.Ok(result.Asset),"missing"=>Results.NotFound(),"conflict"=>Results.Conflict(),"limit"=>Results.StatusCode(429),_=>Results.BadRequest()};
        });
    }
    internal static void SelfTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-peripheral-assets-"+Guid.NewGuid().ToString("N"));
        try{
            var db=new Database(dir);var a=Guid.NewGuid().ToString("N");var b=Guid.NewGuid().ToString("N");
            using(var c=db.Open())using(var t=c.BeginTransaction()){Database.Put(c,t,"agents",a,"{}");Database.Put(c,t,"agents",b,"{}");t.Commit();}
            var store=new PeripheralAssets(db);var now=DateTimeOffset.UtcNow;
            var req=new Assignment("F5-M-001","mouse","Test mouse",0,a,20000000,"Manufacturer specification",true);
            var first=store.Assign(req,now).Asset??throw new Exception("Asset create");
            if(first.Revision!=1||store.Assign(req,now).State!="conflict"||store.List(a,null).Length!=1)throw new Exception("Asset revision");
            var moved=store.Assign(req with{Revision=1,StationId=b},now.AddMinutes(1)).Asset??throw new Exception("Asset move");
            var returned=store.Assign(req with{Revision=2},now.AddMinutes(2)).Asset??throw new Exception("Asset return");
            if(moved.History.Length!=2||returned.History.Length!=3||returned.History[2].FromStation!=b||store.List(b,null).Length!=0)throw new Exception("Asset history");
            var reopened=new PeripheralAssets(new Database(dir));if(reopened.List(null,"F5-M-001").Single().Revision!=3)throw new Exception("Asset persistence");
            if(reopened.Assign(req with{Revision=3,Kind="keyboard"},now).State!="conflict"||reopened.Assign(req with{Revision=3,Confirmed=false},now).State!="invalid")throw new Exception("Asset validation");
            if(reopened.Assign(req with{Revision=3,StationId=null},now).Asset?.History.Length!=4||reopened.List(a,null).Length!=0)throw new Exception("Asset detach");
            Console.WriteLine("PASS: physical asset manual identity, revision, move, return and persistence");
        }finally{SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
