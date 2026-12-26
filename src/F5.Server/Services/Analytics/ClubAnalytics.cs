using Microsoft.Data.Sqlite;
using F5.Shared;
sealed partial class ClubAnalytics {
    readonly Database db;
    const int Retention=90;
    sealed record Previous(DateTimeOffset At,string RunId,long Sequence,string[] Running,string? Foreground,Cs2MapSample? Cs2Map=null,DotaMatchSample? DotaMatch=null,string? RecoveryWindow=null,bool? DesktopReady=null,bool GameObserved=false);
    public sealed record UsageRank(string Name,bool Game,long RunningSeconds,long ActiveSeconds,long ObservedStarts,int Stations);
    public sealed record TrafficRank(string Id,string Name,long DownloadBytes,long UploadBytes,double PeakDownloadMbps,double PeakUploadMbps,long MeasuredSeconds);
    public sealed record StationActivity(string Id,string Name,long ActiveSeconds,long GameSeconds);
    public sealed record GameStation(string Game,string Id,string Name,long ActiveSeconds,long RunningSeconds,long ObservedStarts);
    public sealed record GpuUsage(double? AverageGpuPercent,double? PeakGpuPercent,double? AverageDedicatedBytes,long? PeakDedicatedBytes,double? AverageSharedBytes,long? PeakSharedBytes,long GpuSamples,long DedicatedSamples,long SharedSamples);
    public sealed record HourlyUsage(DateTimeOffset At,long RunningSeconds,long ActiveSeconds,long ObservedStarts,double? AverageCpuPercent,double? PeakCpuPercent,double? AverageRamBytes,long? PeakRamBytes,long CpuSamples,long RamSamples,GpuUsage? Graphics=null);
    public sealed record DailyUsage(DateTimeOffset At,string Name,bool Game,long RunningSeconds,long ActiveSeconds,long ObservedStarts);
    public sealed record ResourceUsage(DateTimeOffset At,string Name,bool Game,bool Launcher,double? AverageCpuPercent,double? PeakCpuPercent,double? AverageRamBytes,long? PeakRamBytes,long CpuSamples,long RamSamples,GpuUsage? Graphics=null);
    public sealed record MapUsage(string Map,string Mode,long LoadedSeconds,long LiveSeconds,long ObservedEntries,int Stations);
    public sealed record DotaMatchUsage(string MatchId,DateTimeOffset FirstSeen,DateTimeOffset LastSeen,long LiveSeconds,long ObservedSeconds,int Stations);
    public sealed record Report(int Days,DateTimeOffset From,DateTimeOffset To,UsageRank[] Games,UsageRank[] Applications,TrafficRank[] Traffic,StationActivity[] Activity,int Stations,GameStation[] GameStations,DailyUsage[] Daily,ResourceUsage[] Resources,MapUsage[] Cs2Maps,DotaMatchUsage[] DotaMatches,int DotaUniqueMatches);
    internal ClubAnalytics(Database database){
        db=database;using var c=db.Open();using var t=c.BeginTransaction();
        Database.Execute(c,t,"""
        CREATE TABLE IF NOT EXISTS analytics_usage(day INTEGER NOT NULL,id TEXT NOT NULL,app TEXT NOT NULL,running INTEGER NOT NULL,active INTEGER NOT NULL,starts INTEGER NOT NULL,PRIMARY KEY(day,id,app)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS analytics_hourly(hour INTEGER NOT NULL,app TEXT NOT NULL,id TEXT NOT NULL,running INTEGER NOT NULL DEFAULT 0,active INTEGER NOT NULL DEFAULT 0,starts INTEGER NOT NULL DEFAULT 0,cpu_sum REAL NOT NULL DEFAULT 0,cpu_peak REAL NOT NULL DEFAULT 0,cpu_count INTEGER NOT NULL DEFAULT 0,ram_sum REAL NOT NULL DEFAULT 0,ram_peak INTEGER NOT NULL DEFAULT 0,ram_count INTEGER NOT NULL DEFAULT 0,PRIMARY KEY(hour,app,id)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_analytics_hourly_app ON analytics_hourly(app,hour);
        CREATE TABLE IF NOT EXISTS analytics_graphics(kind INTEGER NOT NULL,bucket INTEGER NOT NULL,app TEXT NOT NULL,id TEXT NOT NULL,gpu_sum REAL NOT NULL,gpu_peak REAL NOT NULL,gpu_count INTEGER NOT NULL,ded_sum REAL NOT NULL,ded_peak INTEGER NOT NULL,ded_count INTEGER NOT NULL,shared_sum REAL NOT NULL,shared_peak INTEGER NOT NULL,shared_count INTEGER NOT NULL,PRIMARY KEY(kind,bucket,app,id)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_analytics_graphics_app ON analytics_graphics(kind,app,bucket);
        CREATE TABLE IF NOT EXISTS analytics_cs2_maps(day INTEGER NOT NULL,id TEXT NOT NULL,map TEXT NOT NULL,mode TEXT NOT NULL,loaded INTEGER NOT NULL,live INTEGER NOT NULL,entries INTEGER NOT NULL,PRIMARY KEY(day,id,map,mode)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS analytics_sessions(session TEXT PRIMARY KEY NOT NULL,id TEXT NOT NULL,app TEXT NOT NULL,started INTEGER NOT NULL,seen INTEGER NOT NULL,open INTEGER NOT NULL,payload TEXT NOT NULL);
        CREATE UNIQUE INDEX IF NOT EXISTS ix_analytics_sessions_open ON analytics_sessions(id,app) WHERE open=1;
        CREATE INDEX IF NOT EXISTS ix_analytics_sessions_history ON analytics_sessions(app,started DESC,session DESC);
        CREATE INDEX IF NOT EXISTS ix_analytics_sessions_seen ON analytics_sessions(seen);
        CREATE TABLE IF NOT EXISTS analytics_dota(day INTEGER NOT NULL,id TEXT NOT NULL,match TEXT NOT NULL,first INTEGER NOT NULL,last INTEGER NOT NULL,observed INTEGER NOT NULL,live INTEGER NOT NULL,PRIMARY KEY(day,id,match)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS analytics_frames(id TEXT NOT NULL,app TEXT NOT NULL,at INTEGER NOT NULL,payload TEXT NOT NULL,PRIMARY KEY(id,app,at)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_analytics_frames_app ON analytics_frames(app,at DESC);
        CREATE INDEX IF NOT EXISTS ix_analytics_frames_at ON analytics_frames(at);
        CREATE TABLE IF NOT EXISTS analytics_usage_state(id TEXT PRIMARY KEY NOT NULL,payload TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS analytics_resources(day INTEGER NOT NULL,id TEXT NOT NULL,app TEXT NOT NULL,cpu_sum REAL NOT NULL,cpu_peak REAL NOT NULL,cpu_count INTEGER NOT NULL,ram_sum REAL NOT NULL,ram_peak INTEGER NOT NULL,ram_count INTEGER NOT NULL,PRIMARY KEY(day,id,app)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS analytics_traffic(day INTEGER NOT NULL,id TEXT NOT NULL,rx INTEGER NOT NULL,tx INTEGER NOT NULL,peak_rx REAL NOT NULL,peak_tx REAL NOT NULL,seconds INTEGER NOT NULL,PRIMARY KEY(day,id)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS analytics_network_points(id TEXT NOT NULL,at INTEGER NOT NULL,payload TEXT NOT NULL,PRIMARY KEY(id,at)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_analytics_network_at ON analytics_network_points(at);
        """);t.Commit();
    }
    static long Day(DateTimeOffset now)=>now.ToUnixTimeSeconds()/86400;
    static long Hour(DateTimeOffset now)=>now.ToUnixTimeSeconds()/3600;
    static bool Detailed(string key)=>key.StartsWith("game:",StringComparison.Ordinal)||key.StartsWith("app:",StringComparison.Ordinal)&&UsageCatalog.Launcher(key[4..])!=null;
    static string[] Names(UsageSample s)=>s.Running.Where(UsageCatalog.Include).Select(UsageCatalog.Key).Distinct(StringComparer.Ordinal).ToArray();
    // The sample covers known processes only. No observation is not proof of an idle club session.
    Previous? FreshUsage(string id,DateTimeOffset now){
        using var c=db.Open();
        using var cmd=Database.Command(c,null,"SELECT payload FROM analytics_usage_state WHERE id=$id",("$id",id));
        if(cmd.ExecuteScalar() is not string json)return null;
        var sample=Database.Decode<Previous>(json);
        return sample?.Running!=null&&sample.At<=now&&now-sample.At<=TimeSpan.FromSeconds(25)?sample:null;
    }
    internal string? RecoveryWindow(string id,DateTimeOffset now,string? approvedWindow=null){
        var sample=FreshUsage(id,now);
        // An explicit lock also overrides a scheduled maintenance window.
        return sample==null||sample.DesktopReady==false?null:approvedWindow??sample.RecoveryWindow;
    }
    static bool GameObserved(Previous sample)=>sample.GameObserved||sample.Running.Any(x=>x.StartsWith("game:",StringComparison.Ordinal));
    // Only an explicitly deferred installer waits for a new, game-free desktop report.
    internal bool DesktopReadyAfter(string id,DateTimeOffset queued,DateTimeOffset now)=>
        FreshUsage(id,now) is {DesktopReady:true,RecoveryWindow:not null} sample&&sample.At>queued&&!GameObserved(sample);
    internal string GameActivity(string id,DateTimeOffset now){
        var sample=FreshUsage(id,now);
        if(sample==null)return "unknown";
        return GameObserved(sample)?"game-observed":"no-known-game";
    }
    internal void Observe(string id,UsageSample sample,DateTimeOffset now){
        if(!UsageCatalog.Valid(sample))return;
        using var c=db.Open();using var t=c.BeginTransaction();
        Previous? old;using(var cmd=Database.Command(c,t,"SELECT payload FROM analytics_usage_state WHERE id=$id",("$id",id)))old=cmd.ExecuteScalar() is string json?Database.Decode<Previous>(json):null;
        if(old!=null&&(now<=old.At||old.RunId==sample.RunId&&sample.Sequence<=old.Sequence||old.RunId==sample.RunId&&now-old.At<TimeSpan.FromSeconds(5)))return;
        var names=Names(sample);var foreground=!sample.Idle&&sample.Foreground is {} fg&&UsageCatalog.Include(fg)?UsageCatalog.Key(fg):null;
        var continuous=old!=null&&old.RunId==sample.RunId&&sample.Sequence==old.Sequence+1&&now-old.At<=TimeSpan.FromSeconds(25);
        var seconds=continuous?(long)Math.Floor((now-old!.At).TotalSeconds):0L;
        foreach(var n in names){
            var before=old!=null&&old.RunId==sample.RunId&&old.Running.Contains(n,StringComparer.Ordinal);
            var start=before?0:1;var running=before?seconds:0;var active=before&&foreground==n&&old!.Foreground==n?seconds:0;
            if(start!=0||running!=0){
            var startDay=Day(now);var previousDay=old==null?startDay:Day(old.At);
            var beforeMidnight=running>0&&previousDay<startDay?Math.Min(running,Math.Max(0,DateTimeOffset.FromUnixTimeSeconds(startDay*86400).ToUnixTimeSeconds()-old!.At.ToUnixTimeSeconds())):0;
            if(beforeMidnight>0)WriteUsage(c,t,previousDay,id,n,beforeMidnight,active>0?beforeMidnight:0,0);
            WriteUsage(c,t,startDay,id,n,running-beforeMidnight,active>0?active-beforeMidnight:0,start);
            if(Detailed(n)){
                var hour=Hour(now);
                var previousHour=old==null?hour:Hour(old.At);
                var first=running>0&&previousHour<hour?Math.Clamp(hour*3600-old!.At.ToUnixTimeSeconds(),0,running):0;
                if(first>0)WriteHour(c,t,previousHour,id,n,first,active>0?first:0,0);
                if(running-first>0||start>0)WriteHour(c,t,hour,id,n,running-first,active>0?running-first:0,start);
            }
            }
        }
        if(sample.Resources!=null&&UsageCatalog.ValidResources(sample)){
            foreach(var group in sample.Resources.GroupBy(x=>UsageCatalog.Key(x.Name))){
                var entries=group.ToArray();
                double? cpu=entries.All(x=>x.CpuPercent.HasValue)?Math.Clamp(entries.Sum(x=>x.CpuPercent!.Value),0,100):null;
                long? ram=entries.All(x=>x.RamBytes.HasValue)?entries.Sum(x=>x.RamBytes!.Value):null;
                double? gpu=entries.All(x=>x.GpuPercent.HasValue)?entries.Max(x=>x.GpuPercent):null;
                long? dedicated=entries.All(x=>x.DedicatedGpuBytes.HasValue)?entries.Sum(x=>x.DedicatedGpuBytes!.Value):null;
                long? shared=entries.All(x=>x.SharedGpuBytes.HasValue)?entries.Sum(x=>x.SharedGpuBytes!.Value):null;
                if(cpu==null&&ram==null&&gpu==null&&dedicated==null&&shared==null)continue;
                if(gpu!=null||dedicated!=null||shared!=null){
                    WriteGraphics(c,t,0,Day(now),id,group.Key,gpu,dedicated,shared);
                    WriteGraphics(c,t,1,Hour(now),id,group.Key,gpu,dedicated,shared);
                }
                Database.Execute(c,t,"""
                    INSERT INTO analytics_resources(day,id,app,cpu_sum,cpu_peak,cpu_count,ram_sum,ram_peak,ram_count)
                    VALUES($day,$id,$app,$cpu,$cpu,$cn,$ram,$ram,$rn)
                    ON CONFLICT(day,id,app) DO UPDATE SET cpu_sum=cpu_sum+excluded.cpu_sum,cpu_peak=MAX(cpu_peak,excluded.cpu_peak),cpu_count=cpu_count+excluded.cpu_count,
                    ram_sum=ram_sum+excluded.ram_sum,ram_peak=MAX(ram_peak,excluded.ram_peak),ram_count=ram_count+excluded.ram_count
                    """,("$day",Day(now)),("$id",id),("$app",group.Key),("$cpu",cpu??0),("$cn",cpu.HasValue?1:0),("$ram",ram??0),("$rn",ram.HasValue?1:0));
                WriteHour(c,t,Hour(now),id,group.Key,0,0,0,cpu,ram);
            }
        }
        var map=names.Contains("game:Counter-Strike 2",StringComparer.Ordinal)&&UsageCatalog.ValidCs2Map(sample.Cs2Map)?sample.Cs2Map:null;
        if(map!=null){
            var same=continuous&&old!.Cs2Map is {} prior&&prior.Map==map.Map&&prior.Mode==map.Mode;
            var loaded=same?seconds:0;var live=same&&old!.Cs2Map!.Phase=="live"&&map.Phase=="live"?seconds:0;
            var day=Day(now);var previousDay=old==null?day:Day(old.At);
            var first=loaded>0&&previousDay<day?Math.Clamp(day*86400-old!.At.ToUnixTimeSeconds(),0,loaded):0;
            if(first>0)WriteMap(c,t,previousDay,id,map,first,live>0?first:0,0);
            if(loaded-first>0||!same)WriteMap(c,t,day,id,map,loaded-first,live>0?live-first:0,same?0:1);
        }
        var dota=names.Contains("game:Dota 2",StringComparer.Ordinal)&&UsageCatalog.ValidDotaMatch(sample.DotaMatch)?sample.DotaMatch:null;
        if(dota!=null){
            var same=continuous&&old!.DotaMatch?.MatchId==dota.MatchId;
            var observed=same?seconds:0;var live=same&&old!.DotaMatch!.Phase=="live"&&dota.Phase=="live"?seconds:0;
            var day=Day(now);var previousDay=old==null?day:Day(old.At);
            var first=observed>0&&previousDay<day?Math.Clamp(day*86400-old!.At.ToUnixTimeSeconds(),0,observed):0;
            if(first>0)WriteDota(c,t,previousDay,id,dota.MatchId,old!.At,DateTimeOffset.FromUnixTimeSeconds(day*86400),first,live>0?first:0);
            WriteDota(c,t,day,id,dota.MatchId,same&&observed>0?first>0?DateTimeOffset.FromUnixTimeSeconds(day*86400):old!.At:now,now,observed-first,live>0?live-first:0);
        }
        if(!sample.Idle&&sample.Frame is {} frame&&UsageCatalog.ValidFrame(frame)&&
            sample.Foreground!=null&&frame.Name.Equals(sample.Foreground,StringComparison.OrdinalIgnoreCase)&&
            names.Contains(UsageCatalog.Key(frame.Name),StringComparer.Ordinal))
            Database.Execute(c,t,"INSERT OR IGNORE INTO analytics_frames(id,app,at,payload) VALUES($id,$app,$at,$p)",
                ("$id",id),("$app",UsageCatalog.Key(frame.Name)),("$at",Database.Time(now)),("$p",Database.Json(frame)));
        ObserveSessions(c,t,id,sample,now,names,foreground,continuous,seconds,old?.Foreground,map);
        // Timing of user input is an analytics signal only. Both launcher and game
        // maintenance use the current desktop report. Legacy senders provide only a
        // positive availability flag, which must never override an explicit false.
        var recoveryWindow=(sample.GameRecoveryAvailable??sample.MaintenanceIdle)
            ? (continuous?old?.RecoveryWindow:null)??Guid.NewGuid().ToString("N") : null;
        Database.Execute(c,t,"INSERT INTO analytics_usage_state(id,payload) VALUES($id,$p) ON CONFLICT(id) DO UPDATE SET payload=excluded.payload",("$id",id),
            ("$p",Database.Json(new Previous(now,sample.RunId,sample.Sequence,names,foreground,map,dota,recoveryWindow,
                DesktopReady:sample.GameRecoveryAvailable,GameObserved:sample.GameObserved))));t.Commit();
    }
    public sealed record FramePoint(DateTimeOffset At,string StationId,string Station,int Frames,double Fps,double MeanFrameMs,double P99FrameMs,double Low1Fps,double? Low01Fps);
    internal FramePoint[] ReadFrames(AgentView[] stations,string name,int hours,DateTimeOffset now){
        var ids=stations.ToDictionary(a=>a.Id,a=>a.Name,StringComparer.Ordinal);
        if(ids.Count==0)return [];
        using var c=db.Open();
        using var cmd=Database.Command(c,null,"""
            SELECT id,at,payload FROM analytics_frames WHERE app=$app AND at BETWEEN $from AND $now
                AND id IN (SELECT value FROM json_each($ids)) ORDER BY at DESC,id LIMIT 500
            """,("$app","game:"+name),("$from",Database.Time(now.AddHours(-Math.Clamp(hours,1,168)))),("$now",Database.Time(now)),("$ids",Database.Json(ids.Keys.ToArray())));
        using var r=cmd.ExecuteReader();var rows=new List<FramePoint>();
        while(r.Read()){
            var id=r.GetString(0);var x=Database.Decode<FrameSample>(r.GetString(2));
            if(UsageCatalog.ValidFrame(x))rows.Add(new(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)),id,ids[id],x.Frames,1000/x.MeanFrameMs,x.MeanFrameMs,x.P99FrameMs,x.Low1Fps,x.Low01Fps));
        }
        rows.Reverse();return rows.ToArray();
    }
    public sealed record ActivityCell(int Weekday,int Hour,long RunningSeconds,long ActiveSeconds,long ObservedStarts,int ObservedHours);
    public sealed record ActivityHeatmap(DateTimeOffset From,DateTimeOffset To,int Stations,int UtcOffsetMinutes,ActivityCell[] Cells);
    internal ActivityHeatmap ReadHeatmap(AgentView[] stations,string? name,bool game,int days,int offset,DateTimeOffset now){
        days=Math.Clamp(days,1,30);offset=Math.Clamp(offset,-720,840);
        // Use complete UTC-hour buckets, shifted by a whole-hour display offset.
        // An absent bucket is not evidence that the game or station was idle.
        var end=Hour(now);var from=end-days*24+1;
        var ids=stations.Select(a=>a.Id).Distinct(StringComparer.Ordinal).ToArray();
        var key=name==null?null:game?"game:"+name:"app:"+name.ToLowerInvariant();
        var rows=new List<(long Bucket,long Running,long Active,long Starts)>();
        if(ids.Length>0&&(key==null||Detailed(key))){
            using var c=db.Open();
            using var cmd=Database.Command(c,null,"""
                SELECT hour,SUM(running),SUM(active),SUM(starts) FROM analytics_hourly
                WHERE hour BETWEEN $from AND $end AND id IN (SELECT value FROM json_each($ids))
                    AND (($app IS NULL AND app LIKE 'game:%') OR app=$app)
                GROUP BY hour ORDER BY hour
                """,("$from",from),("$end",end),("$ids",Database.Json(ids)),("$app",key));
            using var r=cmd.ExecuteReader();
            while(r.Read())rows.Add((r.GetInt64(0),r.GetInt64(1),r.GetInt64(2),r.GetInt64(3)));
        }
        var cells=rows.GroupBy(x=>{
            var local=DateTimeOffset.FromUnixTimeSeconds(x.Bucket*3600).ToOffset(TimeSpan.FromMinutes(offset));
            return (Weekday:((int)local.DayOfWeek+6)%7,Hour:local.Hour);
        }).Select(g=>new ActivityCell(g.Key.Weekday,g.Key.Hour,g.Sum(x=>x.Running),g.Sum(x=>x.Active),g.Sum(x=>x.Starts),g.Count()))
            .OrderBy(x=>x.Weekday).ThenBy(x=>x.Hour).ToArray();
        return new(DateTimeOffset.FromUnixTimeSeconds(from*3600),now,ids.Length,offset,cells);
    }
    public sealed record PerformanceStation(string Id,string Name,long Samples,double? Fps,double? Low1Fps,double? Low01Fps,double? MeanFrameMs,double? MeanP99Ms,long RecentSamples,long BaselineSamples,double? RecentFps,double? BaselineFps,double? RecentLow1,double? BaselineLow1,double? FpsChangePercent,double? Low1ChangePercent,string Status);
    public sealed record FrameGame(string Name,int Stations);
    public sealed record PerformanceComparison(DateTimeOffset From,DateTimeOffset RecentFrom,DateTimeOffset To,int MinimumSamples,PerformanceStation[] Stations){
        public FrameGame[] AvailableGames { get; init; }=[];
    }

    // One indexed existence check per game and allowed station, independent of the number of frames.
    static FrameGame[] FrameGames(SqliteConnection c,string[] ids,DateTimeOffset from,DateTimeOffset now){
        using var cmd=Database.Command(c,null,"""
            SELECT game.value,COUNT(*) FROM json_each($games) game CROSS JOIN json_each($ids) pc
            WHERE EXISTS (
                SELECT 1 FROM analytics_frames f
                WHERE f.id=pc.value AND f.app='game:'||game.value AND f.at BETWEEN $from AND $now
            )
            GROUP BY game.value ORDER BY COUNT(*) DESC,game.value
            """,("$games",Database.Json(UsageCatalog.GameTitles.ToArray())),("$ids",Database.Json(ids)),
            ("$from",Database.Time(from)),("$now",Database.Time(now)));
        using var r=cmd.ExecuteReader();var games=new List<FrameGame>();
        while(r.Read())games.Add(new(r.GetString(0),r.GetInt32(1)));
        return games.ToArray();
    }
    internal PerformanceComparison ComparePerformance(AgentView[] stations,string name,int hours,DateTimeOffset now){
        var period=Math.Clamp(hours,1,168);var from=now.AddHours(-period);var recent=now.AddHours(-period/4.0);
        const int minimum=5;
        var ids=stations.ToDictionary(a=>a.Id,a=>a.Name,StringComparer.Ordinal);
        var rows=new Dictionary<string,PerformanceStation>(StringComparer.Ordinal);
        FrameGame[] games=[];
        if(ids.Count>0){
            using var c=db.Open();
            games=FrameGames(c,ids.Keys.ToArray(),from,now);
            // The persisted contract uses PascalCase JSON. Use every eligible capture in the range,
            // not the latest-500 display sample. One capture has one vote in each mean.
            using var cmd=Database.Command(c,null,"""
                WITH points AS (
                    SELECT id,at,1000.0/json_extract(payload,'$.MeanFrameMs') AS fps,
                        json_extract(payload,'$.Low1Fps') AS low1,json_extract(payload,'$.Low01Fps') AS low01,
                        json_extract(payload,'$.MeanFrameMs') AS frame,json_extract(payload,'$.P99FrameMs') AS p99
                    FROM analytics_frames WHERE app=$app AND at BETWEEN $from AND $now
                    AND id IN (SELECT value FROM json_each($ids))
                )
                SELECT id,COUNT(*),AVG(fps),AVG(low1),AVG(low01),AVG(frame),AVG(p99),
                    SUM(CASE WHEN at >= $recent THEN 1 ELSE 0 END),SUM(CASE WHEN at < $recent THEN 1 ELSE 0 END),
                    AVG(CASE WHEN at >= $recent THEN fps END),AVG(CASE WHEN at < $recent THEN fps END),
                    AVG(CASE WHEN at >= $recent THEN low1 END),AVG(CASE WHEN at < $recent THEN low1 END)
                FROM points WHERE fps>0 AND low1>0 GROUP BY id
                """,("$app","game:"+name),("$from",Database.Time(from)),("$now",Database.Time(now)),
                ("$recent",Database.Time(recent)),("$ids",Database.Json(ids.Keys.ToArray())));
            using var r=cmd.ExecuteReader();
            while(r.Read()){
                var id=r.GetString(0);double? Value(int n)=>r.IsDBNull(n)?null:r.GetDouble(n);
                var recentCount=r.GetInt64(7);var baselineCount=r.GetInt64(8);
                var recentFps=Value(9);var baselineFps=Value(10);var recentLow=Value(11);var baselineLow=Value(12);
                bool enough=recentCount>=minimum&&baselineCount>=minimum;
                double? Change(double? current,double? baseline)=>enough&&current is double v&&baseline is double b&&b>0?100*(v-b)/b:null;
                var fpsChange=Change(recentFps,baselineFps);var lowChange=Change(recentLow,baselineLow);
                var status=!enough||fpsChange==null||lowChange==null?"insufficient":fpsChange<=-25||lowChange<=-25?"possible-drop":"no-drop-detected";
                rows[id]=new(id,ids[id],r.GetInt64(1),Value(2),Value(3),Value(4),Value(5),Value(6),recentCount,baselineCount,recentFps,baselineFps,recentLow,baselineLow,fpsChange,lowChange,status);
            }
        }
        var result=ids.Select(x=>rows.GetValueOrDefault(x.Key)??new PerformanceStation(x.Key,x.Value,0,null,null,null,null,null,0,0,null,null,null,null,null,null,"no-data"))
            .OrderBy(x=>x.Status=="possible-drop"?0:x.Samples>=minimum?1:x.Samples>0?2:3)
            .ThenByDescending(x=>x.Fps).ThenBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Id,StringComparer.Ordinal).ToArray();
        return new(from,recent,now,minimum,result){AvailableGames=games};
    }
    static void WriteDota(SqliteConnection c,SqliteTransaction t,long day,string id,string match,DateTimeOffset first,DateTimeOffset last,long observed,long live)=>Database.Execute(c,t,"""
        INSERT INTO analytics_dota(day,id,match,first,last,observed,live) VALUES($day,$id,$m,$f,$l,$o,$v)
        ON CONFLICT(day,id,match) DO UPDATE SET first=MIN(first,excluded.first),last=MAX(last,excluded.last),observed=observed+excluded.observed,live=live+excluded.live
        """,("$day",day),("$id",id),("$m",match),("$f",Database.Time(first)),("$l",Database.Time(last)),("$o",observed),("$v",live));
    static void WriteMap(SqliteConnection c,SqliteTransaction t,long day,string id,Cs2MapSample map,long loaded,long live,long entries)=>Database.Execute(c,t,"""
        INSERT INTO analytics_cs2_maps(day,id,map,mode,loaded,live,entries) VALUES($day,$id,$map,$mode,$l,$v,$e)
        ON CONFLICT(day,id,map,mode) DO UPDATE SET loaded=loaded+excluded.loaded,live=live+excluded.live,entries=entries+excluded.entries
        """,("$day",day),("$id",id),("$map",map.Map),("$mode",map.Mode),("$l",loaded),("$v",live),("$e",entries));
    static void WriteUsage(SqliteConnection c,SqliteTransaction t,long day,string id,string n,long running,long active,long start)=>Database.Execute(c,t,"""
            INSERT INTO analytics_usage(day,id,app,running,active,starts) VALUES($day,$id,$app,$r,$a,$s)
            ON CONFLICT(day,id,app) DO UPDATE SET running=running+excluded.running,active=active+excluded.active,starts=starts+excluded.starts
            """,("$day",day),("$id",id),("$app",n),("$r",running),("$a",active),("$s",start));
    static void WriteHour(SqliteConnection c,SqliteTransaction t,long hour,string id,string key,long running,long active,long starts,double? cpu=null,long? ram=null)=>Database.Execute(c,t,"""
        INSERT INTO analytics_hourly(hour,app,id,running,active,starts,cpu_sum,cpu_peak,cpu_count,ram_sum,ram_peak,ram_count)
        VALUES($h,$app,$id,$r,$a,$s,$cpu,$cpu,$cn,$ram,$ram,$rn)
        ON CONFLICT(hour,app,id) DO UPDATE SET running=running+excluded.running,active=active+excluded.active,starts=starts+excluded.starts,
        cpu_sum=cpu_sum+excluded.cpu_sum,cpu_peak=MAX(cpu_peak,excluded.cpu_peak),cpu_count=cpu_count+excluded.cpu_count,
        ram_sum=ram_sum+excluded.ram_sum,ram_peak=MAX(ram_peak,excluded.ram_peak),ram_count=ram_count+excluded.ram_count
        """,("$h",hour),("$app",key),("$id",id),("$r",running),("$a",active),("$s",starts),("$cpu",cpu??0),("$cn",cpu.HasValue?1:0),("$ram",ram??0),("$rn",ram.HasValue?1:0));
    static void WriteGraphics(SqliteConnection c,SqliteTransaction t,int kind,long bucket,string id,string key,double? gpu,long? dedicated,long? shared)=>Database.Execute(c,t,"""
        INSERT INTO analytics_graphics(kind,bucket,app,id,gpu_sum,gpu_peak,gpu_count,ded_sum,ded_peak,ded_count,shared_sum,shared_peak,shared_count)
        VALUES($kind,$b,$app,$id,$gpu,$gpu,$gn,$ded,$ded,$dn,$shared,$shared,$sn)
        ON CONFLICT(kind,bucket,app,id) DO UPDATE SET gpu_sum=gpu_sum+excluded.gpu_sum,gpu_peak=MAX(gpu_peak,excluded.gpu_peak),gpu_count=gpu_count+excluded.gpu_count,
        ded_sum=ded_sum+excluded.ded_sum,ded_peak=MAX(ded_peak,excluded.ded_peak),ded_count=ded_count+excluded.ded_count,
        shared_sum=shared_sum+excluded.shared_sum,shared_peak=MAX(shared_peak,excluded.shared_peak),shared_count=shared_count+excluded.shared_count
        """,("$kind",kind),("$b",bucket),("$app",key),("$id",id),("$gpu",gpu??0),("$gn",gpu.HasValue?1:0),("$ded",dedicated??0),("$dn",dedicated.HasValue?1:0),("$shared",shared??0),("$sn",shared.HasValue?1:0));
    static Dictionary<(long Bucket,string App),GpuUsage> ReadGraphics(SqliteConnection c,HashSet<string> ids,int kind,long from,long end,string? key=null){
        var rows=new List<(long Bucket,string App,double Gpu,double GpuPeak,long GpuCount,double Ded,long DedPeak,long DedCount,double Shared,long SharedPeak,long SharedCount)>();
        using(var cmd=Database.Command(c,null,"SELECT bucket,app,id,gpu_sum,gpu_peak,gpu_count,ded_sum,ded_peak,ded_count,shared_sum,shared_peak,shared_count FROM analytics_graphics WHERE kind=$kind AND bucket BETWEEN $from AND $end AND ($app IS NULL OR app=$app)",("$kind",kind),("$from",from),("$end",end),("$app",key)))using(var r=cmd.ExecuteReader())while(r.Read())
            if(ids.Contains(r.GetString(2)))rows.Add((r.GetInt64(0),r.GetString(1),r.GetDouble(3),r.GetDouble(4),r.GetInt64(5),r.GetDouble(6),r.GetInt64(7),r.GetInt64(8),r.GetDouble(9),r.GetInt64(10),r.GetInt64(11)));
        return rows.GroupBy(x=>(x.Bucket,x.App)).ToDictionary(g=>g.Key,g=>{
            var gn=g.Sum(x=>x.GpuCount);var dn=g.Sum(x=>x.DedCount);var sn=g.Sum(x=>x.SharedCount);
            return new GpuUsage(gn>0?g.Sum(x=>x.Gpu)/gn:null,gn>0?g.Max(x=>x.GpuPeak):null,
                dn>0?g.Sum(x=>x.Ded)/dn:null,dn>0?g.Max(x=>x.DedPeak):null,
                sn>0?g.Sum(x=>x.Shared)/sn:null,sn>0?g.Max(x=>x.SharedPeak):null,gn,dn,sn);
        });
    }
    internal HourlyUsage[] ReadHourly(AgentView[] stations,string name,bool game,int hours,DateTimeOffset now){
        var ids=stations.Select(a=>a.Id).ToHashSet(StringComparer.Ordinal);
        var key=game?"game:"+name:"app:"+name.ToLowerInvariant();
        if(!Detailed(key))return [];
        var end=Hour(now);var from=end-Math.Clamp(hours,1,168)+1;
        using var c=db.Open();
        var rows=new List<(long Hour,long Running,long Active,long Starts,double Cpu,double CpuPeak,long CpuCount,double Ram,long RamPeak,long RamCount)>();
        using(var cmd=Database.Command(c,null,"SELECT hour,id,running,active,starts,cpu_sum,cpu_peak,cpu_count,ram_sum,ram_peak,ram_count FROM analytics_hourly WHERE app=$app AND hour BETWEEN $from AND $end",("$app",key),("$from",from),("$end",end)))using(var r=cmd.ExecuteReader())while(r.Read())
            if(ids.Contains(r.GetString(1)))rows.Add((r.GetInt64(0),r.GetInt64(2),r.GetInt64(3),r.GetInt64(4),r.GetDouble(5),r.GetDouble(6),r.GetInt64(7),r.GetDouble(8),r.GetInt64(9),r.GetInt64(10)));
        var graphics=ReadGraphics(c,ids,1,from,end,key);
        return rows.GroupBy(x=>x.Hour).Select(g=>{
            var cpuCount=g.Sum(x=>x.CpuCount);var ramCount=g.Sum(x=>x.RamCount);
            return new HourlyUsage(DateTimeOffset.FromUnixTimeSeconds(g.Key*3600),g.Sum(x=>x.Running),g.Sum(x=>x.Active),g.Sum(x=>x.Starts),
                cpuCount>0?g.Sum(x=>x.Cpu)/cpuCount:null,cpuCount>0?g.Max(x=>x.CpuPeak):null,
                ramCount>0?g.Sum(x=>x.Ram)/ramCount:null,ramCount>0?g.Max(x=>x.RamPeak):null,cpuCount,ramCount,graphics.GetValueOrDefault((g.Key,key)));
        }).OrderBy(x=>x.At).ToArray();
    }
    internal void Network(string id,NetworkSample sample,NetworkTrafficStore.Point point){
        using var c=db.Open();using var t=c.BeginTransaction();var now=point.At;
        if(Database.Execute(c,t,"INSERT OR IGNORE INTO analytics_network_points(id,at,payload) VALUES($id,$at,$p)",("$id",id),("$at",Database.Time(now)),("$p",Database.Json(point)))==0)return;
        if(sample.DownloadBytes is {} rx&&sample.UploadBytes is {} tx&&sample.IntervalSeconds is {} duration&&sample.DownloadMbps is {} prx&&sample.UploadMbps is {} ptx){
            Database.Execute(c,t,"""
            INSERT INTO analytics_traffic(day,id,rx,tx,peak_rx,peak_tx,seconds) VALUES($day,$id,$rx,$tx,$prx,$ptx,$s)
            ON CONFLICT(day,id) DO UPDATE SET rx=rx+excluded.rx,tx=tx+excluded.tx,peak_rx=MAX(peak_rx,excluded.peak_rx),peak_tx=MAX(peak_tx,excluded.peak_tx),seconds=seconds+excluded.seconds
            """,("$day",Day(now)),("$id",id),("$rx",rx),("$tx",tx),("$prx",prx),("$ptx",ptx),("$s",(long)Math.Round(duration)));
        }
        t.Commit();
    }
    internal NetworkTrafficStore.Point[] History(string id,DateTimeOffset now){
        using var c=db.Open();using var cmd=Database.Command(c,null,"SELECT payload FROM (SELECT at,payload FROM analytics_network_points WHERE id=$id AND at>=$at ORDER BY at DESC LIMIT 1440) ORDER BY at",("$id",id),("$at",Database.Time(now.AddHours(-4))));
        using var r=cmd.ExecuteReader();var points=new List<NetworkTrafficStore.Point>();while(r.Read())points.Add(Database.Decode<NetworkTrafficStore.Point>(r.GetString(0)));return points.ToArray();
    }
    internal Report Read(AgentView[] stations,int days,DateTimeOffset now){
        days=Math.Clamp(days,1,Retention);var from=DateTimeOffset.FromUnixTimeSeconds((Day(now)-days+1)*86400);
        var ids=stations.ToDictionary(a=>a.Id,a=>a.Name,StringComparer.Ordinal);
        using var c=db.Open();
        var rows=new List<(string Id,string App,long Running,long Active,long Starts)>();
        using(var cmd=Database.Command(c,null,"SELECT id,app,SUM(running),SUM(active),SUM(starts) FROM analytics_usage WHERE day>=$d GROUP BY id,app",("$d",Day(from))))using(var r=cmd.ExecuteReader())while(r.Read()){var id=r.GetString(0);if(ids.ContainsKey(id))rows.Add((id,r.GetString(1),r.GetInt64(2),r.GetInt64(3),r.GetInt64(4)));}
        var ranks=rows.GroupBy(x=>x.App).Select(g=>new UsageRank(g.Key[(g.Key.IndexOf(':')+1)..],g.Key.StartsWith("game:",StringComparison.Ordinal),g.Sum(x=>x.Running),g.Sum(x=>x.Active),g.Sum(x=>x.Starts),g.Select(x=>x.Id).Distinct().Count())).ToArray();
        // Keep separate rankings by active time, running time and observed starts available to the UI.
        UsageRank[] Top(bool game)=>ranks.Where(x=>x.Game==game).OrderByDescending(x=>x.ActiveSeconds).ThenBy(x=>x.Name,StringComparer.Ordinal).Take(100).Concat(ranks.Where(x=>x.Game==game).OrderByDescending(x=>x.RunningSeconds).ThenBy(x=>x.Name,StringComparer.Ordinal).Take(100)).Concat(ranks.Where(x=>x.Game==game).OrderByDescending(x=>x.ObservedStarts).ThenBy(x=>x.Name,StringComparer.Ordinal).Take(100)).Distinct().ToArray();
        var traffic=new List<TrafficRank>();using(var cmd=Database.Command(c,null,"SELECT id,SUM(rx),SUM(tx),MAX(peak_rx),MAX(peak_tx),SUM(seconds) FROM analytics_traffic WHERE day>=$d GROUP BY id",("$d",Day(from))))using(var r=cmd.ExecuteReader())while(r.Read()){var id=r.GetString(0);if(ids.TryGetValue(id,out var name))traffic.Add(new(id,name,r.GetInt64(1),r.GetInt64(2),r.GetDouble(3),r.GetDouble(4),r.GetInt64(5)));}
        var activity=rows.GroupBy(x=>x.Id).Select(g=>new StationActivity(g.Key,ids[g.Key],g.Sum(x=>x.Active),g.Where(x=>x.App.StartsWith("game:",StringComparison.Ordinal)).Sum(x=>x.Active))).OrderByDescending(x=>x.ActiveSeconds).ToArray();
        var gameStations=rows.Where(x=>x.App.StartsWith("game:",StringComparison.Ordinal)).GroupBy(x=>x.App).SelectMany(g=>g.OrderByDescending(x=>x.Active).ThenBy(x=>ids[x.Id],StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Id,StringComparer.Ordinal).Select(x=>new GameStation(x.App[5..],x.Id,ids[x.Id],x.Active,x.Running,x.Starts))).ToArray();
        var dailyRows=new List<(long Day,string App,long Running,long Active,long Starts)>();
        using(var cmd=Database.Command(c,null,"SELECT day,id,app,running,active,starts FROM analytics_usage WHERE day BETWEEN $from AND $to",("$from",Day(from)),("$to",Day(now))))using(var r=cmd.ExecuteReader())while(r.Read())
            if(ids.ContainsKey(r.GetString(1)))dailyRows.Add((r.GetInt64(0),r.GetString(2),r.GetInt64(3),r.GetInt64(4),r.GetInt64(5)));
        var daily=dailyRows.GroupBy(x=>(x.Day,x.App)).Select(g=>new DailyUsage(DateTimeOffset.FromUnixTimeSeconds(g.Key.Day*86400),g.Key.App[(g.Key.App.IndexOf(':')+1)..],g.Key.App.StartsWith("game:",StringComparison.Ordinal),g.Sum(x=>x.Running),g.Sum(x=>x.Active),g.Sum(x=>x.Starts))).OrderBy(x=>x.At).ThenBy(x=>x.Name).ToArray();
        var resourceRows=new List<(long Day,string App,double Cpu,double CpuPeak,long CpuCount,double Ram,long RamPeak,long RamCount)>();
        using(var cmd=Database.Command(c,null,"SELECT day,id,app,cpu_sum,cpu_peak,cpu_count,ram_sum,ram_peak,ram_count FROM analytics_resources WHERE day BETWEEN $from AND $to",("$from",Day(from)),("$to",Day(now))))using(var r=cmd.ExecuteReader())while(r.Read())
            if(ids.ContainsKey(r.GetString(1)))resourceRows.Add((r.GetInt64(0),r.GetString(2),r.GetDouble(3),r.GetDouble(4),r.GetInt64(5),r.GetDouble(6),r.GetInt64(7),r.GetInt64(8)));
        var graphics=ReadGraphics(c,ids.Keys.ToHashSet(StringComparer.Ordinal),0,Day(from),Day(now));
        var resources=resourceRows.GroupBy(x=>(x.Day,x.App)).Select(g=>{
            var name=g.Key.App[(g.Key.App.IndexOf(':')+1)..];var game=g.Key.App.StartsWith("game:",StringComparison.Ordinal);
            var cpuCount=g.Sum(x=>x.CpuCount);var ramCount=g.Sum(x=>x.RamCount);
            return new ResourceUsage(DateTimeOffset.FromUnixTimeSeconds(g.Key.Day*86400),name,game,!game&&UsageCatalog.Launcher(name)!=null,
                cpuCount>0?g.Sum(x=>x.Cpu)/cpuCount:null,cpuCount>0?g.Max(x=>x.CpuPeak):null,
                ramCount>0?g.Sum(x=>x.Ram)/ramCount:null,ramCount>0?g.Max(x=>x.RamPeak):null,cpuCount,ramCount,graphics.GetValueOrDefault(g.Key));
        }).OrderBy(x=>x.At).ThenBy(x=>x.Name).ToArray();
        var mapRows=new List<(string Id,string Map,string Mode,long Loaded,long Live,long Entries)>();
        using(var cmd=Database.Command(c,null,"SELECT id,map,mode,SUM(loaded),SUM(live),SUM(entries) FROM analytics_cs2_maps WHERE day BETWEEN $from AND $to GROUP BY id,map,mode",("$from",Day(from)),("$to",Day(now))))using(var r=cmd.ExecuteReader())while(r.Read())
            if(ids.ContainsKey(r.GetString(0)))mapRows.Add((r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt64(3),r.GetInt64(4),r.GetInt64(5)));
        var maps=mapRows.GroupBy(x=>(x.Map,x.Mode)).Select(g=>new MapUsage(g.Key.Map,g.Key.Mode,g.Sum(x=>x.Loaded),g.Sum(x=>x.Live),g.Sum(x=>x.Entries),g.Select(x=>x.Id).Distinct().Count()))
            .OrderByDescending(x=>x.LiveSeconds).ThenByDescending(x=>x.LoadedSeconds).ThenBy(x=>x.Map,StringComparer.Ordinal).ThenBy(x=>x.Mode,StringComparer.Ordinal).Take(500).ToArray();
        var dotaRows=new List<(string Id,string Match,long First,long Last,long Observed,long Live)>();
        using(var cmd=Database.Command(c,null,"SELECT id,match,MIN(first),MAX(last),SUM(observed),SUM(live) FROM analytics_dota WHERE day BETWEEN $from AND $to GROUP BY id,match",("$from",Day(from)),("$to",Day(now))))using(var r=cmd.ExecuteReader())while(r.Read())
            if(ids.ContainsKey(r.GetString(0)))dotaRows.Add((r.GetString(0),r.GetString(1),r.GetInt64(2),r.GetInt64(3),r.GetInt64(4),r.GetInt64(5)));
        var matches=dotaRows.GroupBy(x=>x.Match).Select(g=>new DotaMatchUsage(g.Key,DateTimeOffset.FromUnixTimeMilliseconds(g.Min(x=>x.First)),DateTimeOffset.FromUnixTimeMilliseconds(g.Max(x=>x.Last)),g.Sum(x=>x.Live),g.Sum(x=>x.Observed),g.Select(x=>x.Id).Distinct().Count())).OrderByDescending(x=>x.LastSeen).ThenBy(x=>x.MatchId,StringComparer.Ordinal).ToArray();
        return new(days,from,now,Top(true),Top(false),traffic.OrderByDescending(x=>x.DownloadBytes+x.UploadBytes).ThenBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Id,StringComparer.Ordinal).ToArray(),activity,ids.Count,gameStations,daily,resources,maps,matches.Take(500).ToArray(),matches.Length);
    }
    internal static void SelfTest(){
        ActivityHintsTest();
        var dir=Path.Combine(Path.GetTempPath(),"f5-analytics-"+Guid.NewGuid().ToString("N"));try{
            var db=new Database(dir);var a=new ClubAnalytics(db);var now=new DateTimeOffset(2026,1,1,12,0,0,TimeSpan.Zero);var id=Guid.NewGuid().ToString("N");var run=Guid.NewGuid().ToString("N");
            var other=Guid.NewGuid().ToString("N");
            a.Observe(other,new(run,1,[],null,true),now.AddSeconds(10));
            if(a.RecoveryWindow(other,now.AddSeconds(10))!=null)throw new Exception("Missing desktop evidence");
            a.Observe(other,new(run,2,[],null,true,MaintenanceIdle:true),now.AddSeconds(20));
            if(a.RecoveryWindow(other,now.AddSeconds(20))==null)throw new Exception("Legacy affirmative report");
            a.Observe(other,new(run,3,[],null,true,MaintenanceIdle:true,GameRecoveryAvailable:false),now.AddSeconds(30));
            if(a.RecoveryWindow(other,now.AddSeconds(30))!=null)throw new Exception("Locked desktop overrides legacy flag");
            void RecoveryTest(long seq,bool ready,params string[] running)=>a.Observe(other,
                new(run,seq,running,null,false,GameRecoveryAvailable:ready),now.AddSeconds(seq*10));
            RecoveryTest(6,true);
            var active=a.RecoveryWindow(other,now.AddSeconds(60));
            RecoveryTest(7,true,"lghub");
            if(active==null||a.RecoveryWindow(other,now.AddSeconds(70))!=active||
                a.RecoveryWindow(other,now.AddSeconds(96))!=null)throw new Exception("Active keyboard input must not delay maintenance");
            RecoveryTest(8,true,"cs2");
            if(a.RecoveryWindow(other,now.AddSeconds(80))!=active||a.DesktopReadyAfter(other,now,now.AddSeconds(80)))
                throw new Exception("Manual maintenance and deferred game-free scheduling must be independent");
            RecoveryTest(9,false);
            if(a.RecoveryWindow(other,now.AddSeconds(90),"approved")!=null)throw new Exception("Desktop not available");
            a.Observe(other,new(run,10,[],null,false,GameRecoveryAvailable:true,GameObserved:true),now.AddSeconds(100));
            if(a.GameActivity(other,now.AddSeconds(100))!="game-observed"||a.RecoveryWindow(other,now.AddSeconds(100))==null||
               a.DesktopReadyAfter(other,now,now.AddSeconds(100)))throw new Exception("Game outside the process sample");
            RecoveryTest(11,true);
            if(!a.DesktopReadyAfter(other,now,now.AddSeconds(110)))throw new Exception("Deferred installer did not resume");
            var station=new AgentView(id,"PC-01","LAB",null,null,[],false);
            if(a.GameActivity(id,now)!="unknown")throw new Exception("Missing game activity evidence");
            a.Observe(id,new(run,1,["cs2","chrome"],"cs2",false,Cs2Map:new("de_mirage","competitive","live")),now);
            if(a.GameActivity(id,now)!="game-observed"||a.GameActivity(id,now.AddSeconds(26))!="unknown"||a.GameActivity(id,now.AddSeconds(-1))!="unknown")throw new Exception("Game activity freshness gate");
            a.Observe(id,new(run,2,["cs2","chrome"],"cs2",false,[new("cs2",25,1024L*1024*1024,72,2048L*1024*1024,512L*1024*1024)],new("de_mirage","competitive","live")),now.AddSeconds(10));
            a.Observe(id,new(run,2,["cs2"],"cs2",false),now.AddSeconds(11));
            a.Observe(id,new(run,3,["cs2"],null,true),now.AddSeconds(20));
            a.Observe(id,new(run,4,["cs2"],"cs2",false),now.AddMinutes(2));
            a.Network(id,new([],8,4,[],"unavailable",DownloadBytes:10000000,UploadBytes:5000000,IntervalSeconds:10),new(now,8,4));
            a=new ClubAnalytics(new Database(dir));var result=a.Read([station],7,now.AddMinutes(3));var g=result.Games.Single();
            if(g.Name!="Counter-Strike 2"||g.ActiveSeconds!=10||g.RunningSeconds!=20||g.ObservedStarts!=1||result.GameStations.Single().ActiveSeconds!=10||result.Traffic.Single().DownloadBytes!=10000000||a.History(id,now.AddMinutes(3)).Length!=1)throw new Exception("Analytics persistence or interval accounting");
            var map=result.Cs2Maps.Single();
            if(map.Map!="de_mirage"||map.LoadedSeconds!=10||map.LiveSeconds!=10||map.ObservedEntries!=1||map.Stations!=1)throw new Exception("CS2 map interval analytics");
            var sessions=a.ReadSessions([station],"Counter-Strike 2",true,7,0,now.AddMinutes(3));
            if(sessions.Rows.Length!=2||sessions.Rows[1].RunningSeconds!=20||sessions.Rows[1].ActiveSeconds!=10||
                sessions.Rows[1].State!="gap"||sessions.Rows[1].Cpu.Average!=25||sessions.Rows[1].Gpu.Peak!=72||
                sessions.Rows[1].LastMap!="de_mirage"||sessions.Rows[0].RunningSeconds!=0||
                sessions.Rows[0].State!="gap"||sessions.HasMore||a.ReadSessions([],"Counter-Strike 2",true,7,0,now.AddMinutes(3)).Rows.Length!=0)
                throw new Exception("Session history gaps, measured resources or station filter");
            var resource=result.Resources.Single();
            if(resource.Graphics?.AverageGpuPercent!=72||resource.Graphics.PeakDedicatedBytes!=2048L*1024*1024||resource.Graphics.SharedSamples!=1||a.ReadHourly([station],"Counter-Strike 2",true,24,now.AddMinutes(3)).Single().Graphics?.PeakGpuPercent!=72)throw new Exception("GPU analytics persistence");
            if(resource.AverageCpuPercent!=25||resource.PeakRamBytes!=1024L*1024*1024||resource.CpuSamples!=1||
                result.Daily.Where(x=>x.Game).Sum(x=>x.ActiveSeconds)!=10)throw new Exception("Daily resource analytics");
            if(UsageCatalog.ValidResources(new(run,5,["cs2"],"cs2",false,[new("cs2",101,1)])))throw new Exception("Invalid resource accepted");
            var boundary=now.AddHours(1);var otherRun=Guid.NewGuid().ToString("N");
            a.Observe(id,new(otherRun,1,["steam"],"steam",false,[new("steam",null,100)]),boundary.AddSeconds(-5));
            a.Observe(id,new(otherRun,2,["steam"],"steam",false,[new("steam",12,200)]),boundary.AddSeconds(5));
            a.Observe(id,new(otherRun,2,["steam"],"steam",false,[new("steam",99,999)]),boundary.AddSeconds(6));
            a.Observe(id,new(otherRun,3,["steam"],"steam",false),boundary.AddMinutes(2));
            var hourly=a.ReadHourly([station],"steam",false,24,boundary.AddMinutes(3));
            if(hourly.Length!=2||hourly[0].RunningSeconds!=5||hourly[1].RunningSeconds!=5||
                hourly.Sum(x=>x.ActiveSeconds)!=10||hourly.Sum(x=>x.ObservedStarts)!=1||
                hourly[0].AverageCpuPercent!=null||hourly[1].AverageCpuPercent!=12||
                hourly[1].PeakRamBytes!=200||a.ReadHourly([],"steam",false,24,boundary).Length!=0)
                throw new Exception("Hourly boundary, duplicate, gap or station filtering");
            a.Observe(id,new(otherRun,4,[],null,true),boundary.AddMinutes(2).AddSeconds(10));
            if(a.GameActivity(id,boundary.AddMinutes(2).AddSeconds(10))!="no-known-game")throw new Exception("Known game absence evidence");
            var steamSessions=a.ReadSessions([station],"steam",false,7,0,boundary.AddMinutes(3));
            if(steamSessions.Rows.Length!=2||steamSessions.Rows[0].State!="not-observed"||steamSessions.Rows[1].RunningSeconds!=10||
                steamSessions.Rows[1].State!="gap"||steamSessions.Rows[1].Cpu.Samples!=1)throw new Exception("Session closure or duplicate accounting");
            var frameAt=boundary.AddMinutes(10);var frameRun=Guid.NewGuid().ToString("N");
            a.Observe(id,new(frameRun,1,["cs2"],"cs2",false,Frame:new("cs2",1000,10,20,25,10)),frameAt);
            a.Observe(id,new(frameRun,1,["cs2"],"cs2",false,Frame:new("cs2",1000,10,20,25,10)),frameAt.AddSeconds(1));
            a.Observe(id,new(frameRun,2,["cs2"],null,true,Frame:new("cs2",1000,10,20,25,10)),frameAt.AddSeconds(10));
            var framePoints=a.ReadFrames([station],"Counter-Strike 2",24,frameAt.AddMinutes(1));
            if(framePoints.Length!=1||framePoints[0].Fps!=100||framePoints[0].Low01Fps!=10||
                a.ReadFrames([],"Counter-Strike 2",24,frameAt.AddMinutes(1)).Length!=0)throw new Exception("Frame capture deduplication and filter");
            var unmeasured=station with {Id=Guid.NewGuid().ToString("N")};
            if(a.ComparePerformance([station,unmeasured],"Call of Duty",24,frameAt.AddMinutes(1)).AvailableGames is not [{Name:"Counter-Strike 2",Stations:1}]||
               a.ComparePerformance([unmeasured],"Call of Duty",24,frameAt.AddMinutes(1)).AvailableGames.Length!=0||
               a.ComparePerformance([station],"Call of Duty",1,frameAt.AddHours(2)).AvailableGames.Length!=0)
                throw new Exception("Frame games station or interval filter");
            var heatNow=frameAt.AddMinutes(1);
            var heat=a.ReadHeatmap([station],"steam",false,7,180,heatNow);
            if(heat.Cells.Length!=2||heat.Cells.Sum(x=>x.ActiveSeconds)!=10||heat.Cells.Sum(x=>x.ObservedStarts)!=1||
                heat.Cells.Any(x=>x.Weekday!=3||x.ObservedHours!=1)||!heat.Cells.Any(x=>x.Hour==15)||!heat.Cells.Any(x=>x.Hour==16)||
                a.ReadHeatmap([],"steam",false,7,180,heatNow).Cells.Length!=0||
                a.ReadHeatmap([station],null,true,7,180,heatNow).Cells.Sum(x=>x.ActiveSeconds)!=10)
                throw new Exception("Heatmap hour offset, game filter or station scope");
            // A missing console observation reserves a sequence number; even a short
            // gap must not be interpreted as measured running or active time.
            var gapId=Guid.NewGuid().ToString("N");var gapRun=Guid.NewGuid().ToString("N");
            var gapStation=new AgentView(gapId,"GAP","LAB",null,null,[],false);
            a.Observe(gapId,new(gapRun,1,["steam"],"steam",false),frameAt);
            a.Observe(gapId,new(gapRun,3,["steam"],"steam",false),frameAt.AddSeconds(20));
            var gapRows=a.ReadSessions([gapStation],"steam",false,7,0,frameAt.AddSeconds(21)).Rows;
            if(gapRows.Length!=2||gapRows[1].State!="gap"||gapRows.Any(x=>x.RunningSeconds!=0||x.ActiveSeconds!=0))
                throw new Exception("Console observation sequence gap");
            var comparisonNow=frameAt.AddHours(24);var compareId=Guid.NewGuid().ToString("N");var emptyId=Guid.NewGuid().ToString("N");
            var comparePc=new AgentView(compareId,"COMPARE","LAB",null,null,[],false);
            var emptyPc=new AgentView(emptyId,"EMPTY","LAB",null,null,[],false);
            using(var conn=db.Open())using(var tx=conn.BeginTransaction()){
                for(var i=0;i<5;i++){
                    foreach(var (at,mean,low) in new[]{(comparisonNow.AddHours(-12).AddMinutes(i),10.0,80.0),(comparisonNow.AddHours(-1).AddMinutes(i),20.0,40.0)})
                        Database.Execute(conn,tx,"INSERT INTO analytics_frames(id,app,at,payload) VALUES($id,$app,$at,$p)",
                            ("$id",compareId),("$app","game:Counter-Strike 2"),("$at",Database.Time(at)),("$p",Database.Json(new FrameSample("cs2",1000,mean,mean*2,low,null))));
                }
                tx.Commit();
            }
            var comparison=a.ComparePerformance([comparePc,emptyPc],"Counter-Strike 2",24,comparisonNow);
            var drop=comparison.Stations.Single(x=>x.Id==compareId);
            if(drop.Status!="possible-drop"||drop.Samples!=10||drop.RecentSamples!=5||drop.BaselineSamples!=5||
                drop.FpsChangePercent!=-50||drop.Low1ChangePercent!=-50||drop.Fps!=75||
                comparison.Stations.Single(x=>x.Id==emptyId).Status!="no-data"||
                a.ComparePerformance([station],"Counter-Strike 2",24,comparisonNow).Stations.Single().Status!="insufficient"||
                a.ComparePerformance([],"Counter-Strike 2",24,comparisonNow).Stations.Length!=0)
                throw new Exception("Performance comparison sample coverage and self-baseline");
            var dotaAt=boundary.AddHours(1);var dotaRun=Guid.NewGuid().ToString("N");
            a.Observe(id,new(dotaRun,1,["dota2"],"dota2",false,DotaMatch:new("123","live")),dotaAt);
            a.Observe(id,new(dotaRun,2,["dota2"],"dota2",false,DotaMatch:new("123","live")),dotaAt.AddSeconds(10));
            a.Observe(id,new(dotaRun,3,["dota2"],"dota2",false,DotaMatch:new("123","postgame")),dotaAt.AddSeconds(20));
            var dotaReport=a.Read([station],7,dotaAt.AddMinutes(1));
            if(dotaReport.DotaUniqueMatches!=1||dotaReport.DotaMatches.Single().LiveSeconds!=10||dotaReport.DotaMatches.Single().ObservedSeconds!=20)throw new Exception("Dota match interval accounting");
            // The ranking for a selected game must cover the entire registered park, not only the first 100 PCs.
            var extra=Enumerable.Range(1,105).Select(i=>new AgentView(Guid.NewGuid().ToString("N"),$"PC-{i+1:000}","LAB",null,null,[],false)).ToArray();
            using(var conn=db.Open())using(var tx=conn.BeginTransaction()){foreach(var pc in extra)WriteUsage(conn,tx,Day(now),pc.Id,"game:Counter-Strike 2",20,10,1);tx.Commit();}
            if(a.Read([station,..extra],7,dotaAt.AddMinutes(1)).GameStations.Count(x=>x.Game=="Counter-Strike 2")!=106)throw new Exception("Game station ranking was truncated");
            Console.WriteLine("PASS: analytics server persistence, interval accounting, gaps, duplicate and idle handling, complete game station ranking");
        }finally{SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
