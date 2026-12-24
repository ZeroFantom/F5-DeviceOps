using F5.Shared;
using Microsoft.Data.Sqlite;

internal sealed class DownloadAlertStore
{
    internal record Dismissal(long Evidence);
    internal record Alert(string Id,string Name,string Game,string Reason,string Extension,DateTimeOffset At,bool BrowserRename,long Evidence,int Count);
    readonly Database db;
    readonly DownloadPolicies policies;
    internal DownloadAlertStore(Database database,DownloadPolicies rules)
    {
        policies=rules;
        db=database;
        using var c=db.Open();
        Database.Execute(c,null,"""
            CREATE TABLE IF NOT EXISTS download_alerts(
                seq INTEGER PRIMARY KEY AUTOINCREMENT,station TEXT NOT NULL REFERENCES agents(id) ON DELETE CASCADE,
                fingerprint TEXT NOT NULL,rule TEXT NOT NULL,extension TEXT NOT NULL,at INTEGER NOT NULL,
                browser INTEGER NOT NULL,received INTEGER NOT NULL,dismissed INTEGER NOT NULL DEFAULT 0,
                UNIQUE(station,fingerprint));
            CREATE INDEX IF NOT EXISTS download_recent ON download_alerts(station,received);
            CREATE INDEX IF NOT EXISTS download_active ON download_alerts(station,rule,seq) WHERE dismissed=0;
            CREATE TRIGGER IF NOT EXISTS download_remove_station AFTER DELETE ON agents BEGIN
                DELETE FROM download_alerts WHERE station=OLD.id;
            END;
            """);
    }

    static void Audit(SqliteConnection c,SqliteTransaction t,string id,string code,DateTimeOffset now)
    {
        Database.InsertEvent(c,t,id,new(Guid.NewGuid().ToString("N"),now,"server",code,null,now));
        Database.TrimEvents(c,t,id,Database.Time(now.AddDays(-7)));
    }

    internal IResult Record(string id,DownloadMatch item,Action notify)
    {
        var now=DateTimeOffset.UtcNow;
        if(item.Key is not {Length:64}||!item.Key.All(Uri.IsHexDigit)||
            (DownloadRules.Describe(item.Rule)==null&&!policies.Accepts(item.Rule))||
            !DownloadRules.AllowedExtension(item.Extension)||item.At<now.AddDays(-1)||item.At>now.AddMinutes(5))
            return Results.BadRequest();

        using var c=db.Open();using var t=c.BeginTransaction();
        using(var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$s",("$s",id)))
            if(check.ExecuteScalar()==null)return Results.NotFound();
        var key=item.Key.ToUpperInvariant();
        using(var existing=Database.Command(c,t,"SELECT 1 FROM download_alerts WHERE station=$s AND fingerprint=$k",("$s",id),("$k",key)))
            if(existing.ExecuteScalar()!=null)return Results.NoContent();
        using(var recent=Database.Command(c,t,"SELECT COUNT(*) FROM download_alerts WHERE station=$s AND received>$cut",("$s",id),("$cut",Database.Time(now.AddHours(-1)))))
            if((long)recent.ExecuteScalar()!>=64)return Results.StatusCode(429);
        Database.Execute(c,t,"""
            INSERT INTO download_alerts(station,fingerprint,rule,extension,at,browser,received)
            VALUES($s,$k,$rule,$ext,$at,$browser,$now)
            """,("$s",id),("$k",key),("$rule",item.Rule),("$ext",item.Extension),("$at",Database.Time(item.At)),
                ("$browser",item.BrowserRename),("$now",Database.Time(now)));
        Audit(c,t,id,"download-suspected-cheat",now);
        t.Commit();
        notify();
        return Results.NoContent();
    }

    internal Alert[] View(Func<AgentView[]> stations)
    {
        var results=new List<Alert>();
        var names=new Lazy<Dictionary<string,string>>(()=>stations().ToDictionary(pc=>pc.Id,pc=>pc.Name));
        using var c=db.Open();
        using var cmd=Database.Command(c,null,"""
            SELECT a.station,a.rule,a.extension,a.at,a.browser,a.seq,g.hits FROM download_alerts a
            JOIN (SELECT MAX(seq) AS latest,COUNT(*) AS hits FROM download_alerts
                  WHERE dismissed=0 GROUP BY station,rule) g ON a.seq=g.latest ORDER BY a.seq DESC
            """);
        using var reader=cmd.ExecuteReader();
        while(reader.Read()){
            var id=reader.GetString(0);
            var code=reader.GetString(1);
            if((DownloadRules.Describe(code)??DownloadName.StoredLabel(code)) is not {} label||!names.Value.TryGetValue(id,out var name))continue;
            results.Add(new(id,name,label.Game,label.Reason,reader.GetString(2),DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
                reader.GetBoolean(4),reader.GetInt64(5),reader.GetInt32(6)));
        }
        return results.ToArray();
    }

    internal IResult Dismiss(string id,long evidence)
    {
        using var c=db.Open();using var t=c.BeginTransaction();
        // Keep newer downloads, even when they match the same rule while the operator reviews the card.
        var changed=Database.Execute(c,t,"""
            UPDATE download_alerts SET dismissed=1 WHERE station=$s AND seq<=$seq AND dismissed=0 AND
                rule=(SELECT rule FROM download_alerts WHERE station=$s AND seq=$seq)
            """,("$s",id),("$seq",evidence));
        if(changed==0)return Results.NotFound();
        Audit(c,t,id,"download-alert-dismissed",DateTimeOffset.UtcNow);
        t.Commit();
        return Results.NoContent();
    }

    internal async Task Cleanup(CancellationToken ct)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMinutes(15));
        do{
            using var c=db.Open();
            Database.Execute(c,null,"DELETE FROM download_alerts WHERE received<$cut",("$cut",Database.Time(DateTimeOffset.UtcNow.AddDays(-7))));
        }while(await timer.WaitForNextTickAsync(ct));
    }
}
