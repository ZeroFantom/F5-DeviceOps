using F5.Shared;
internal sealed record EquipmentAlertPolicy(bool Enabled=false,int CooldownMinutes=10,long[]? Recipients=null,DateTimeOffset? Since=null);
internal sealed record EquipmentAlertCursor(DateTimeOffset Until,DateTimeOffset Attempted);
internal sealed record EquipmentAlertDelivery(long BotId,DateTimeOffset Since,Dictionary<long,EquipmentAlertCursor> Cursors);
internal sealed record EquipmentAlertItem(string Station,EquipmentHistoryEvent Event);
internal static class EquipmentAlerts {
    internal static bool Valid(EquipmentAlertPolicy p)=>p.CooldownMinutes is >=5 and <=60&&p.Recipients is {Length:<=10}&&p.Recipients.All(id=>id>0&&id<=4503599627370495)&&p.Recipients.Distinct().Count()==p.Recipients.Length&&(!p.Enabled||p.Recipients.Length>0);
    internal static EquipmentAlertItem[] Collect(Database db,AgentView[] stations,DateTimeOffset now){
        var result=new List<EquipmentAlertItem>();using var c=db.Open();using var t=c.BeginTransaction(deferred:true);
        foreach(var chunk in stations.Chunk(100)){
            var byKey=chunk.ToDictionary(a=>EquipmentHistory.Key(a.Id),a=>a.Name,StringComparer.Ordinal);
            var args=byKey.Keys.Select((k,i)=>(Name:"$id"+i,Value:(object?)k)).ToArray();
            using var cmd=Database.Command(c,t,"SELECT id,payload FROM settings WHERE id IN ("+string.Join(",",args.Select(x=>x.Name))+")",args);
            using var reader=cmd.ExecuteReader();
            while(reader.Read()){
                var name=byKey[reader.GetString(0)];
                result.AddRange(Database.Decode<EquipmentHistoryState>(reader.GetString(1)).Events.Where(e=>e.At>=now.AddHours(-24)&&e.At<=now.AddMinutes(-1)&&e.Kind is ("changed" or "restored")).Select(e=>new EquipmentAlertItem(name,e)));
            }
        }
        t.Commit();
        // Reuse explicitly enabled equipment digest, recipients, club scope and persisted cursor.
        result.AddRange(PeripheralFaults.Collect(db,stations,now.AddHours(-24),now.AddMinutes(-1)).Select(x=>new EquipmentAlertItem(x.StationName,new(x.Evidence.At,x.Evidence.Kind=="operator-issue"?"peripheral:test":"peripheral:pnp","changed",[]))));
        return result.OrderBy(e=>e.Event.At).ThenBy(e=>e.Station,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    internal static EquipmentAlertItem[] Reserve(Database db,string clubId,long botId,long recipient,EquipmentAlertPolicy policy,EquipmentAlertItem[] items,DateTimeOffset now){
        if(!Valid(policy)||!policy.Enabled||policy.Since is not {} since||!policy.Recipients!.Contains(recipient))return [];
        var until=now.AddMinutes(-1);if(until<=since)return [];
        using var c=db.Open();using var t=c.BeginTransaction();var key="telegram-equipment-attempts:"+clubId;
        var old=EquipmentHistory.Read<EquipmentAlertDelivery>(c,t,key);
        var cursors=old?.BotId==botId&&old.Since==since?old.Cursors.Where(x=>policy.Recipients.Contains(x.Key)).ToDictionary(x=>x.Key,x=>x.Value):new Dictionary<long,EquipmentAlertCursor>();
        cursors.TryGetValue(recipient,out var last);
        if(last!=null&&(now-last.Attempted<TimeSpan.FromMinutes(policy.CooldownMinutes)||until<=last.Until))return [];
        var lower=last?.Until??since;
        var pending=items.Where(x=>x.Event.At>lower&&x.Event.At<=until&&x.Event.At>=now.AddHours(-24)&&x.Event.Kind is ("changed" or "restored")).ToArray();
        if(pending.Length==0)return [];
        cursors[recipient]=new(until,now);Database.Put(c,t,"settings",key,Database.Json(new EquipmentAlertDelivery(botId,since,cursors)));t.Commit();return pending;
    }
    internal static string Message(string club,EquipmentAlertItem[] items){
        static string Scope(string s)=>s switch{"peripheral"=>"Периферия","peripheral:pnp"=>"Повторный код ошибки PnP","peripheral:test"=>"Замечания оператора при тесте","components:cpu"=>"CPU","components:gpu"=>"GPU","components:ram"=>"RAM","components:board"=>"Плата","components:disk"=>"Диски",_=>"Комплектующие"};
        return "F5 · "+HealthAlerts.Clean(club)+"\nИзменения оборудования и диагностика: "+items.Length+"\n"+string.Join("\n",items.Take(12).Select(x=>HealthAlerts.Clean(x.Station)+" · "+Scope(x.Event.Scope)+" · "+(x.Event.Kind=="changed"?"отклонение":"восстановлено")+" · "+x.Event.At.ToString("yyyy-MM-dd HH:mm")+" UTC"))+(items.Length>12?"\nЕщё событий: "+(items.Length-12):"")+"\nПодробности: F5 Control → Оборудование. Это наблюдение или оценка оператора, не доказательство физической замены или поломки.";
    }
    internal static void PersistenceTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-equipment-alert-test-"+Guid.NewGuid().ToString("N"));
        try{
            var now=DateTimeOffset.UtcNow;var db=new Database(dir);var p=new EquipmentAlertPolicy(true,10,[123,456],now.AddHours(-1));
            EquipmentAlertItem Item(DateTimeOffset at,string kind)=>new("PC",new(at,"components:gpu",kind,[]));
            var items=new[]{Item(now.AddHours(-2),"changed"),Item(now.AddMinutes(-5),"baseline-set"),Item(now.AddMinutes(-3),"changed"),Item(now.AddSeconds(-20),"restored")};
            if(Valid(p with{Recipients=[123,123]})||Reserve(db,"a",1,789,p,items,now).Length!=0||Reserve(db,"a",1,123,p,items,now).Length!=1||Reserve(new Database(dir),"a",1,123,p,items,now.AddMinutes(2)).Length!=0||Reserve(db,"a",1,456,p,items,now).Length!=1||Reserve(db,"b",1,123,p,items,now).Length!=1||Reserve(db,"a",1,123,p,items,now.AddMinutes(10)).Length!=1||Reserve(db,"a",1,123,p,items,now.AddMinutes(20)).Length!=0)throw new Exception("Equipment alert policy, cursor or cooldown failed");
            if(Reserve(db,"a",1,123,p with{Since=now.AddMinutes(1)},items,now.AddMinutes(20)).Length!=0||Reserve(db,"a",1,123,p with{Enabled=false},items,now.AddMinutes(20)).Length!=0)throw new Exception("Equipment alert reset / disabled failed");
            Console.WriteLine("PASS: persisted equipment alert cursor, recipient isolation, cooldown and policy reset");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
