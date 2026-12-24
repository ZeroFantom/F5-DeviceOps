using F5.Shared;
using Microsoft.Data.Sqlite;

internal sealed class DeviceUseStore {
    internal record Switch(bool Enabled);
    internal record Acknowledge(string Control,long Evidence);
    internal record Metric(string Control,int Observations,int Down,int AffectedMinutes,int Episodes,int LongestMinutes);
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
        // Scan only this day's completed minutes, aggregating on the server.
        var analysis=stations.Values.Where(s=>s.Enabled).ToDictionary(s=>s.Id,s=>new DeviceUseAnalysis(s,acknowledgments));
        using(var cmd=Database.Command(c,t,"""
            SELECT station,minute,samples,downs,mic FROM device_use_minute
            WHERE minute >= $start AND minute < $end ORDER BY station,minute
            """,("$start",Minute(now)-1440),("$end",Minute(now))))
        using(var r=cmd.ExecuteReader())while(r.Read()){
            if(analysis.TryGetValue(r.GetString(0),out var current))
                current.Add(r.GetInt64(1),r.GetInt32(2),Database.Decode<int[]>(r.GetString(3)),r.GetInt32(4));
        }
        foreach(var current in analysis.Values)current.Finish();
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
