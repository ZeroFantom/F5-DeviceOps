using F5.Shared;
using Microsoft.Data.Sqlite;

internal sealed class DeviceUseStore {
    internal record Switch(bool Enabled);
    internal record Acknowledge(string Control,long Evidence);
    internal record Metric(string Control,int Observations,int Down,int AffectedMinutes);
    internal record Alert(string Control,string Priority,string Reason,long Evidence);
    internal sealed record Station(string Id,string Name,bool Enabled){
        public int Samples {get;set;}
        public List<Metric> Controls {get;}=[];
        public List<Alert> Alerts {get;}=[];
    }
    readonly Database db;
    internal DeviceUseStore(Database database){
        db=database;using var c=db.Open();
        Database.Execute(c,null,"""
            CREATE TABLE IF NOT EXISTS device_use_policy(station TEXT PRIMARY KEY REFERENCES agents(id) ON DELETE CASCADE,since_minute INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS device_use_minute(station TEXT NOT NULL REFERENCES agents(id) ON DELETE CASCADE,minute INTEGER NOT NULL,samples INTEGER NOT NULL,downs TEXT NOT NULL,mic INTEGER NOT NULL,PRIMARY KEY(station,minute));
            CREATE INDEX IF NOT EXISTS device_use_age ON device_use_minute(minute);
            CREATE TABLE IF NOT EXISTS device_use_ack(station TEXT NOT NULL REFERENCES agents(id) ON DELETE CASCADE,control TEXT NOT NULL,evidence INTEGER NOT NULL,PRIMARY KEY(station,control));
            CREATE TRIGGER IF NOT EXISTS device_use_remove_station AFTER DELETE ON agents BEGIN
                DELETE FROM device_use_policy WHERE station=OLD.id;
                DELETE FROM device_use_minute WHERE station=OLD.id;
                DELETE FROM device_use_ack WHERE station=OLD.id;
            END;
            """);
    }
    static long Minute(DateTimeOffset now)=>now.ToUnixTimeSeconds()/60;
    internal bool Enabled(string id){
        using var c=db.Open();using var cmd=Database.Command(c,null,"SELECT 1 FROM device_use_policy WHERE station=$s",("$s",id));
        return cmd.ExecuteScalar()!=null;
    }
    internal void Configure(string id,bool enabled,DateTimeOffset now){
        using var c=db.Open();using var t=c.BeginTransaction();
        if(enabled)Database.Execute(c,t,"INSERT OR IGNORE INTO device_use_policy SELECT $s,$m WHERE EXISTS(SELECT 1 FROM agents WHERE id=$s)",("$s",id),("$m",Minute(now)+1));
        else{
            Database.Execute(c,t,"DELETE FROM device_use_policy WHERE station=$s",("$s",id));
            Database.Execute(c,t,"DELETE FROM device_use_minute WHERE station=$s",("$s",id));
        }
        t.Commit();
    }
    internal IResult Record(string id,DeviceUseMinute report,DateTimeOffset now){
        if(!DeviceUse.Valid(report,Minute(now)))return Results.BadRequest();
        using var c=db.Open();using var t=c.BeginTransaction();
        using var policy=Database.Command(c,t,"SELECT since_minute FROM device_use_policy WHERE station=$s",("$s",id));
        if(policy.ExecuteScalar() is not long since||report.Minute<since)return Results.StatusCode(403);
        Database.Execute(c,t,"INSERT OR IGNORE INTO device_use_minute VALUES($s,$m,$n,$d,$mic)",("$s",id),("$m",report.Minute),("$n",report.Samples),("$d",Database.Json(report.Down)),("$mic",report.Mic));
        t.Commit();return Results.NoContent();
    }
    internal async Task Cleanup(CancellationToken ct){
        using var timer=new PeriodicTimer(TimeSpan.FromMinutes(15));
        do{
            using var c=db.Open();using var t=c.BeginTransaction();var cutoff=Minute(DateTimeOffset.UtcNow)-1440;
            Database.Execute(c,t,"DELETE FROM device_use_minute WHERE minute<$m",("$m",cutoff));
            Database.Execute(c,t,"DELETE FROM device_use_ack WHERE evidence<$e",("$e",cutoff*60000));t.Commit();
        }while(await timer.WaitForNextTickAsync(ct));
    }

    internal Station[] View(AgentView[] pcs,DateTimeOffset now){
        using var c=db.Open();using var t=c.BeginTransaction(deferred:true);
        using var policies=Database.Command(c,t,"SELECT station FROM device_use_policy");
        var enabled=new HashSet<string>();
        using(var reader=policies.ExecuteReader())while(reader.Read())enabled.Add(reader.GetString(0));
        var stations=pcs.ToDictionary(p=>p.Id,p=>new Station(p.Id,p.Name,enabled.Contains(p.Id)));
        var acknowledgments=new Dictionary<(string,string),long>();
        using(var cmd=Database.Command(c,t,"SELECT station,control,evidence FROM device_use_ack"))
        using(var r=cmd.ExecuteReader())while(r.Read())acknowledgments[(r.GetString(0),r.GetString(1))]=r.GetInt64(2);
        // Aggregate only complete UTC minutes. An acknowledgement removes earlier episodes from thresholds.
        using(var cmd=Database.Command(c,t,"""
            WITH window AS (SELECT * FROM device_use_minute WHERE minute >= $start AND minute < $end),
            readings AS (
                SELECT station,minute,json_extract($names,'$['||j.key||']') AS sensor,samples AS observations,CAST(j.value AS INTEGER) AS down,
                    (samples>=10 AND j.value=samples) AS signal FROM window,json_each(downs) AS j
                UNION ALL SELECT station,minute,'mic',1,1-mic,1-mic FROM window WHERE mic>=0
            )
            SELECT r.station,r.sensor,SUM(observations),SUM(down),
                SUM(CASE WHEN signal THEN 1 ELSE 0 END),
                COUNT(CASE WHEN signal AND minute*60000>IFNULL(a.evidence,0) THEN 1 END),
                MIN(CASE WHEN signal AND minute*60000>IFNULL(a.evidence,0) THEN minute END),
                MAX(CASE WHEN signal AND minute*60000>IFNULL(a.evidence,0) THEN minute END)
            FROM readings r LEFT JOIN device_use_ack a ON a.station=r.station AND a.control=r.sensor
            GROUP BY r.station,r.sensor
            """,("$start",Minute(now)-1440),("$end",Minute(now)),("$names",Database.Json(DeviceUse.Controls))))
        using(var r=cmd.ExecuteReader())while(r.Read()){
            if(!stations.TryGetValue(r.GetString(0),out var station))continue;
            var sensor=r.GetString(1);var mic=sensor=="mic";
            var name=mic?"microphone":sensor;
            int observations=r.GetInt32(2),affected=r.GetInt32(4),fresh=r.GetInt32(5);
            if(sensor=="mouse-left")station.Samples=observations;
            station.Controls.Add(new(name,observations,r.GetInt32(3),affected));
            if(fresh<3||r.GetInt64(7)-r.GetInt64(6)<15||!mic&&r.GetInt32(3)<observations*0.9)continue;
            var priority=mic&&fresh>=10&&r.GetInt64(7)-r.GetInt64(6)>=30?"urgent":"planned";
            var reason=mic?$"В {fresh} минутах игры выход звука был доступен, а устройство записи по умолчанию не ответило. Проверьте гарнитуру и выбор входа.":
                $"В {fresh} минутах игры переключатель был нажат при каждом замере. Проверьте возврат кнопки в локальном тесте.";
            station.Alerts.Add(new(sensor,priority,reason,r.GetInt64(7)*60000));
        }
        t.Commit();
        foreach(var row in PeripheralFaults.Collect(db,pcs,now.AddHours(-24),now)){
            var fault=row.Evidence;var station=stations[row.StationId];var time=fault.At.ToUnixTimeMilliseconds();
            if(fault.Kind=="operator-issue"){
                foreach(var f in fault.Findings?.Where(f=>f.State=="attention")??[]){
                    string control=f.Control??f.Key;
                    Add(station,"test-"+control,"urgent","Оператор подтвердил замечание при локальной проверке.",time);
                }
                if(fault.Findings?.Any(f=>f.State=="attention")!=true)Add(station,"test-peripheral","urgent","Оператор отметил проблему при проверке периферии.",time);
            }else{
                var id=Secrets.Hash((fault.Device??"")+"|"+fault.ErrorCode)[..12];
                Add(station,"pnp-"+id,"planned","Windows повторно сообщила код "+fault.ErrorCode+" для "+fault.Device+".",time);
            }
        }
        return stations.Values.OrderByDescending(s=>s.Alerts.Any(a=>a.Priority=="urgent")).ThenByDescending(s=>s.Alerts.Count>0).ThenBy(s=>s.Name).ToArray();
        void Add(Station s,string key,string priority,string reason,long at){
            if(acknowledgments.GetValueOrDefault((s.Id,key))>=at||s.Alerts.Any(a=>a.Control==key&&a.Evidence>=at))return;
            s.Alerts.RemoveAll(a=>a.Control==key);s.Alerts.Add(new(key,priority,reason,at));
        }
    }
    internal IResult Dismiss(AgentView station,Acknowledge request,DateTimeOffset now){
        var alert=View([station],now).Single().Alerts.FirstOrDefault(a=>a.Control==request.Control);
        if(alert==null||alert.Evidence!=request.Evidence)return Results.Conflict();
        using var c=db.Open();Database.Execute(c,null,"""
            INSERT INTO device_use_ack(station,control,evidence) VALUES($s,$c,$e)
            ON CONFLICT(station,control) DO UPDATE SET evidence=MAX(evidence,excluded.evidence)
            """,("$s",station.Id),("$c",alert.Control),("$e",alert.Evidence));
        return Results.NoContent();
    }
}
