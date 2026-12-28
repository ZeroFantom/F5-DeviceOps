using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using F5.Shared;
using Microsoft.Data.Sqlite;

/// <summary>Ручной инвентарный реестр. Физический ID подтверждает администратор, а не модель USB.</summary>
internal sealed partial class PeripheralAssets(Database database) {
    internal record Move(DateTimeOffset At,string? FromStation,string? ToStation,string Basis="manual");
    internal record Asset(string Tag,string Kind,string Model,long Revision,string? StationId,DateTimeOffset UpdatedAt,long? NominalPerSwitch,string? NominalSource,Move[] History,string? Instance=null,DateTimeOffset? LinkedAt=null,SwitchReading[]? Wear=null,MaintenanceEntry[]? Maintenance=null,
        string? Identity=null,bool Automatic=false,string? PossibleFromStation=null,DateTimeOffset? PossibleAt=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Fingerprint=null,Move[]? Hints=null);
    internal record Assignment(string Tag,string Kind,string Model,long Revision,string? StationId,long? NominalPerSwitch,string? NominalSource,bool Confirmed,string? Instance=null,DateTimeOffset? ObservedAt=null,bool ClearLink=false,
        bool EditLabel=false,string? NewTag=null,string? ReplaceAutoTag=null,long? ReplaceAutoRevision=null);
    internal record SwitchReading(string Control,long? Count,string? Source,DateTimeOffset At,int Generation=0);
    internal record MaintenanceEntry(DateTimeOffset At,string Action,string? Control,long? PreviousCount,long? Count,string? Source,string? Note,int? Generation);
    internal record MaintenanceRequest(string Tag,long Revision,string Action,string? Control,long? Count,string? Source,string? Note,bool Confirmed);
    const string Prefix="peripheral-asset:";
    const int Capacity=5000;
    static string? Tag(string? raw){
        var s=raw?.Trim().ToUpperInvariant();
        return s!=null&&Regex.IsMatch(s,@"\A[A-Z0-9][A-Z0-9_-]{0,47}\z",RegexOptions.CultureInvariant)?s:null;
    }
    static bool Text(string? s,int max)=>s!=null&&s.Length>=1&&s.Length<=max&&!string.IsNullOrWhiteSpace(s)&&!s.Any(char.IsControl);
    static bool Valid(Assignment r)=>r.Confirmed&&(r.Instance==null&&r.ObservedAt==null||!r.ClearLink&&r.StationId!=null&&r.ObservedAt!=null&&r.Instance is {Length:64}&&r.Instance.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9'))&&Tag(r.Tag)!=null&&r.Kind is ("mouse" or "keyboard" or "headset" or "monitor")&&
        (Text(r.Model,120)||r.EditLabel&&r.Model=="")&&(!r.EditLabel||r.Instance!=null&&r.Revision>0&&r.ReplaceAutoTag==null)&&
        (r.NewTag==null||r.EditLabel&&Tag(r.NewTag)!=null)&&
        (r.ReplaceAutoTag==null?r.ReplaceAutoRevision==null:Tag(r.ReplaceAutoTag)!=null&&r.Instance!=null&&r.ReplaceAutoRevision>0)&&r.Revision>=0&&r.Revision<long.MaxValue&&
        (r.StationId==null||Guid.TryParseExact(r.StationId,"N",out _))&&
        (r.NominalPerSwitch==null&&r.NominalSource==null||r.Kind is ("keyboard" or "mouse")&&r.NominalPerSwitch is >=1 and <=1000000000&&Text(r.NominalSource,160));
    static Asset? Read(SqliteConnection c,SqliteTransaction? t,string tag){
        using var cmd=Database.Command(c,t,"SELECT payload FROM settings WHERE id=$id",("$id",Prefix+tag));
        return cmd.ExecuteScalar() is string json?Database.Decode<Asset>(json):null;
    }
    internal Asset[] List(string? station,string? tag,bool history=false){
        using var c=database.Open();
        if(tag!=null)return Read(c,null,tag) is {} a?[a]:[];
        using var cmd=Database.Command(c,null,"SELECT payload FROM settings WHERE id LIKE 'peripheral-asset:%' ORDER BY id LIMIT 5001");
        using var r=cmd.ExecuteReader();var list=new List<Asset>();
        while(r.Read()){
            var item=Database.Decode<Asset>(r.GetString(0));
            if(item.StationId==station||history&&(station==null||item.PossibleFromStation==station||item.Hints?.Any(x=>x.FromStation==station||x.ToStation==station)==true||item.History.Any(x=>x.FromStation==station||x.ToStation==station)))
                list.Add(station==null&&history?item with{Wear=null,Maintenance=null}:item);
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
        }else if(previous.Revision!=req.Revision||previous.Kind!=req.Kind||!req.EditLabel&&previous.Model!=req.Model.Trim())
            return ("conflict",null);
        var instance=previous?.StationId==req.StationId&&!req.ClearLink?previous?.Instance:null;
        var linkedAt=instance!=null?previous?.LinkedAt:null;
        var identity=previous?.Identity;
        var fingerprint=previous?.Fingerprint;
        var hints=previous?.Hints;
        if(req.Instance!=null){
            var observed=EquipmentHistory.Read<PeripheralPresenceStore.Saved>(c,t,PeripheralPresenceStore.Key(req.StationId!));
            var expectedKind=req.Kind=="headset"?"audio-endpoint":req.Kind;
            if(observed==null||observed.Received!=req.ObservedAt||observed.Received<now.AddSeconds(-120)||observed.Received>now.AddSeconds(5)||
                observed.At<now.AddSeconds(-120)||observed.At>now.AddSeconds(15)||
                observed.Devices.SingleOrDefault(d=>d.Instance==req.Instance&&d.Kind==expectedKind) is not {} device)return ("conflict",null);
            if(req.EditLabel){
                if(previous==null||previous.Instance!=req.Instance||previous.StationId!=req.StationId||
                    device.ErrorCode!=0||previous.Fingerprint!=null&&previous.Fingerprint!=device.UsbIdentity)return ("conflict",null);
                var newTag=Tag(req.NewTag)??tag;
                if(newTag!=tag&&Read(c,t,newTag)!=null)return ("conflict",null);
                var edited=previous with{Tag=newTag,Model=req.Model==""?device.Name:req.Model.Trim(),
                    UpdatedAt=now,Revision=previous.Revision+1,Automatic=req.Model==""};
                if(newTag!=tag)Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",Prefix+tag));
                Database.Put(c,t,"settings",Prefix+newTag,Database.Json(edited));
                t.Commit();return ("ok",edited);
            }
            if(req.ReplaceAutoTag!=null){
                var shadow=Read(c,t,Tag(req.ReplaceAutoTag)!);
                if(shadow==null||!shadow.Automatic||shadow.Tag==tag||shadow.StationId!=req.StationId||shadow.Instance!=req.Instance||
                    shadow.Kind!=req.Kind||shadow.Revision!=req.ReplaceAutoRevision||shadow.History.Length!=1||
                    shadow.History[0].Basis!="observed"||!Regex.IsMatch(shadow.Tag,@"\AF5-[KMD]-[0-9A-F]{10}\z")||
                    shadow.Wear is {Length:>0}||shadow.Maintenance is {Length:>0}||device.ErrorCode!=0||
                    previous?.Fingerprint!=null&&previous.Fingerprint!=device.UsbIdentity)return ("conflict",null);
                Database.Execute(c,t,"DELETE FROM settings WHERE id=$id",("$id",Prefix+shadow.Tag));
                identity=shadow.Identity;
                if(shadow.Hints!=null)hints=(hints??[]).Concat(shadow.Hints).OrderBy(h=>h.At).TakeLast(100).ToArray();
            }
            if(previous?.Fingerprint!=null&&device.UsbIdentity!=null&&previous.Fingerprint!=device.UsbIdentity)return ("conflict",null);
            fingerprint=device.UsbIdentity;
            identity=identity=="duplicate"?identity:fingerprint==null?"local":"serial";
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
        var asset=new Asset(tag,req.Kind,req.Model.Trim(),(previous?.Revision??0)+1,req.StationId,now,req.NominalPerSwitch,req.NominalSource?.Trim(),history,instance,linkedAt,previous?.Wear,previous?.Maintenance,identity,Fingerprint:fingerprint,Hints:hints);
        Database.Put(c,t,"settings",Prefix+tag,Database.Json(asset));t.Commit();return ("ok",asset);
    }
    static bool Control(string kind,string? control)=>control!=null&&(kind=="mouse"?control is ("left" or "right" or "middle" or "side1" or "side2"):
        kind=="keyboard"&&Regex.IsMatch(control,@"\A(?:Key[A-Z]|Digit[0-9]|F(?:[1-9]|1[0-2])|Space|Enter|Escape|Tab|Backspace|ShiftLeft|ShiftRight|ControlLeft|ControlRight|AltLeft|AltRight|ArrowUp|ArrowDown|ArrowLeft|ArrowRight|Numpad[0-9]|Insert|Delete|Home|End|PageUp|PageDown|CapsLock|Switch[0-9]{3})\z",RegexOptions.CultureInvariant));
    internal (string State,Asset? Asset) Maintain(MaintenanceRequest req,DateTimeOffset now){
        if(!req.Confirmed||Tag(req.Tag) is not {} tag||req.Revision<1||req.Revision==long.MaxValue||
            req.Action is not ("reading" or "switch-replaced" or "inspection" or "cleaning" or "repair")||
            (req.Note!=null&&!Text(req.Note,240)))return ("invalid",null);
        using var c=database.Open();using var t=c.BeginTransaction();
        var old=Read(c,t,tag);
        if(old==null)return ("missing",null);
        if(old.Revision!=req.Revision)return ("conflict",null);
        bool individual=req.Action is "reading" or "switch-replaced";
        if(individual&&old.Kind=="monitor"||individual&&!Control(old.Kind,req.Control)||!individual&&(req.Control!=null||req.Count!=null||req.Source!=null))return ("invalid",null);
        if(req.Action=="reading"&&(req.Count is not (>=0 and <=1000000000000L)||!Text(req.Source,160)))return ("invalid",null);
        if(req.Action=="switch-replaced"&&(req.Count!=null||req.Source!=null||!Text(req.Note,240)))return ("invalid",null);
        if(!individual&&!Text(req.Note,240))return ("invalid",null);
        var readings=(old.Wear??[]).ToList();
        var index=readings.FindIndex(x=>x.Control==req.Control);
        var prior=index>=0?readings[index]:null;
        SwitchReading? next=null;
        if(req.Action=="reading"){
            // A manual absolute reading, not input events. A different counter source or a decrease cannot silently reset the baseline.
            if(prior?.Count is {} n&&(req.Count<n||prior.Source!=req.Source!.Trim()))return ("conflict",null);
            next=new(req.Control!,req.Count,req.Source!.Trim(),now,prior?.Generation??0);
        }else if(req.Action=="switch-replaced"){
            if(prior?.Generation==int.MaxValue)return ("limit",null);
            // New component: count unknown until an appropriate measurement is supplied.
            next=new(req.Control!,null,null,now,(prior?.Generation??0)+1);
        }
        if(next!=null){
            if(index<0){if(readings.Count>=256)return ("limit",null);readings.Add(next);}else readings[index]=next;
        }
        var entries=(old.Maintenance??[]).Append(new MaintenanceEntry(now,req.Action,req.Control,prior?.Count,next?.Count,next?.Source,req.Note?.Trim(),next?.Generation)).TakeLast(100).ToArray();
        var updated=old with{Revision=old.Revision+1,UpdatedAt=now,Wear=readings.OrderBy(x=>x.Control,StringComparer.Ordinal).ToArray(),Maintenance=entries};
        Database.Put(c,t,"settings",Prefix+tag,Database.Json(updated));t.Commit();return ("ok",updated);
    }
    static Asset Public(Asset asset)=>asset with{Fingerprint=null};
    internal void Map(RouteGroupBuilder admin,Store store){
        admin.MapGet("/peripheral-assets",(string? stationId,string? tag,bool? history)=>{
            if(tag!=null){var key=Tag(tag);return key==null?Results.BadRequest():Results.Ok(List(null,key).Select(Public));}
            if(stationId==null)return history==true?Results.Ok(List(null,null,true).Select(Public)):Results.BadRequest();
            return store.Exists(stationId)?Results.Ok(List(stationId,null,history==true).Select(Public)):Results.NotFound();
        });
        admin.MapPost("/peripheral-assets/maintenance",(HttpContext ctx,MaintenanceRequest req)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            var result=Maintain(req,DateTimeOffset.UtcNow);
            return result.State switch{"ok"=>Results.Ok(Public(result.Asset!)),"missing"=>Results.NotFound(),"conflict"=>Results.Conflict(),"limit"=>Results.StatusCode(429),_=>Results.BadRequest()};
        });
        admin.MapPost("/peripheral-assets/assign",(HttpContext ctx,Assignment req)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            var result=Assign(req,DateTimeOffset.UtcNow);
            return result.State switch{"ok"=>Results.Ok(Public(result.Asset!)),"missing"=>Results.NotFound(),"conflict"=>Results.Conflict(),"limit"=>Results.StatusCode(429),_=>Results.BadRequest()};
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
            var reading=new MaintenanceRequest(req.Tag,4,"reading","left",12000000,"Service counter A",null,true);
            var measured=reopened.Maintain(reading,now).Asset??throw new Exception("Wear reading");
            if(measured.Wear?.Single().Count!=12000000||reopened.Maintain(reading,now).State!="conflict"||
                reopened.Maintain(reading with{Revision=5,Count=1},now).State!="conflict"||
                reopened.Maintain(reading with{Revision=5,Source="Different counter"},now).State!="conflict")throw new Exception("Wear monotonicity");
            var changed=reopened.Assign(req with{Revision=5,StationId=b},now).Asset??throw new Exception("Wear move");
            if(changed.Wear?.Single().Count!=12000000)throw new Exception("Wear lost on transfer");
            var replacement=reopened.Maintain(new(req.Tag,6,"switch-replaced","left",null,null,"Technician replaced switch",true),now).Asset??throw new Exception("Wear replacement");
            if(replacement.Wear?.Single().Count!=null||replacement.Wear?.Single().Generation!=1||replacement.Maintenance?.Last().PreviousCount!=12000000)throw new Exception("Wear replacement history");
            var next=reopened.Maintain(reading with{Revision=7,Count=42},now).Asset??throw new Exception("Wear new component");
            if(next.Wear?.Single().Count!=42||next.Wear?.Single().Generation!=1)throw new Exception("Wear new generation");
            RegistrationTests(db,now);
            Console.WriteLine("PASS: physical asset manual identity, move, return, maintenance and confirmed counter persistence");
        }finally{SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
