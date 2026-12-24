using Microsoft.Data.Sqlite;
using System.Text.Json;
using F5.Shared;

// A single local database. Connections are short-lived and pooled; transactions never span network IO.
sealed class Database {
    readonly string connection;
    internal string ArchiveDirectory=>Path.Combine(Path.GetDirectoryName(new SqliteConnectionStringBuilder(connection).DataSource)!,"desktop-archives");
    internal bool FreshSchema {get;}
    public Database(string directory) {
        Directory.CreateDirectory(directory);
        connection=new SqliteConnectionStringBuilder {DataSource=Path.Combine(directory,"deviceops.sqlite3"),Pooling=true,DefaultTimeout=5}.ToString();
        using var c=Open();
        using(var mode=Command(c,null,"PRAGMA journal_mode=WAL"))
            if(!string.Equals(Convert.ToString(mode.ExecuteScalar()),"wal",StringComparison.OrdinalIgnoreCase))throw new IOException("SQLite WAL unavailable; use local storage.");
        using var t=c.BeginTransaction();
        using var version=Command(c,t,"PRAGMA user_version");
        var v=Convert.ToInt32(version.ExecuteScalar());
        if(v==0){
            FreshSchema=true;
            Execute(c,t,Schema);
            Import(directory,c,t);
            Execute(c,t,"PRAGMA user_version=1");
        }else if(v!=1)throw new InvalidDataException("Unsupported F5 database schema: "+v);
        t.Commit();
    }
    public SqliteConnection Open(){var c=new SqliteConnection(connection);try{c.Open();Execute(c,null,"PRAGMA synchronous=FULL; PRAGMA busy_timeout=5000;");return c;}catch{c.Dispose();throw;}}
    public static SqliteCommand Command(SqliteConnection c,SqliteTransaction? t,string sql,params (string Name,object? Value)[] p){var cmd=c.CreateCommand();cmd.Transaction=t;cmd.CommandText=sql;foreach(var (name,value) in p)cmd.Parameters.AddWithValue(name,value??DBNull.Value);return cmd;}
    public static int Execute(SqliteConnection c,SqliteTransaction? t,string sql,params (string Name,object? Value)[] p){using var cmd=Command(c,t,sql,p);return cmd.ExecuteNonQuery();}
    public static T Decode<T>(string text)=>JsonSerializer.Deserialize<T>(text)??throw new InvalidDataException("Invalid database JSON: "+typeof(T).Name);
    public static long Time(DateTimeOffset t)=>t.ToUnixTimeMilliseconds();
    public static string Json<T>(T value)=>JsonSerializer.Serialize(value);
    public static void Put(SqliteConnection c,SqliteTransaction t,string table,string id,string payload){
        var sql=table switch {"agents"=>"INSERT INTO agents(id,payload) VALUES($id,$p) ON CONFLICT(id) DO UPDATE SET payload=excluded.payload", "software"=>"INSERT INTO software(id,payload) VALUES($id,$p) ON CONFLICT(id) DO UPDATE SET payload=excluded.payload", "settings"=>"INSERT INTO settings(id,payload) VALUES($id,$p) ON CONFLICT(id) DO UPDATE SET payload=excluded.payload", _=>throw new ArgumentException("Unknown table")};
        Execute(c,t,sql,("$id",id),("$p",payload));
    }
    public static void InsertPoint(SqliteConnection c,SqliteTransaction t,string id,HardwarePoint point)=>Execute(c,t,"INSERT INTO hardware_points(id,at,payload) VALUES($id,$at,$p) ON CONFLICT(id,at) DO UPDATE SET payload=excluded.payload",("$id",id),("$at",Time(point.At)),("$p",Json(point)));
    public static void PutLatest(SqliteConnection c,SqliteTransaction t,string id,HardwareReading reading)=>Execute(c,t,"INSERT INTO hardware_latest(id,at,payload) VALUES($id,$at,$p) ON CONFLICT(id) DO UPDATE SET at=excluded.at,payload=excluded.payload",("$id",id),("$at",Time(reading.At)),("$p",Json(reading)));
    public static void InsertEvent(SqliteConnection c,SqliteTransaction t,string id,EventStore.Row row)=>Execute(c,t,"INSERT OR IGNORE INTO events(pc,source,event_id,received,payload) VALUES($pc,$source,$id,$at,$p)",("$pc",id),("$source",row.Source),("$id",row.Id),("$at",Time(row.Received)),("$p",Json(row)));
    public static void TrimEvents(SqliteConnection c,SqliteTransaction t,string id,long cutoff){Execute(c,t,"DELETE FROM events WHERE pc=$id AND received<$cut",("$id",id),("$cut",cutoff));Execute(c,t,"DELETE FROM events WHERE pc=$id AND (received,seq)<(SELECT received,seq FROM events WHERE pc=$id ORDER BY received DESC,seq DESC LIMIT 1 OFFSET 1999)",("$id",id));}
    public static void TrimPoints(SqliteConnection c,SqliteTransaction t,string id,long cutoff)=>Execute(c,t,"DELETE FROM hardware_points WHERE id=$id AND at<MAX($cut,COALESCE((SELECT at FROM hardware_points WHERE id=$id ORDER BY at DESC LIMIT 1 OFFSET 1439),$cut))",("$id",id),("$cut",cutoff));
    static IEnumerable<(string Id,string Text)> Legacy(string directory,bool server=false){if(!Directory.Exists(directory))yield break;foreach(var path in Directory.EnumerateFiles(directory,"*.json")){var id=Path.GetFileNameWithoutExtension(path);if(!Guid.TryParseExact(id,"N",out _)&&!(server&&id=="server"))continue;yield return(id,File.ReadAllText(path));}}
    static void Import(string root,SqliteConnection c,SqliteTransaction t){
        var agents=Path.Combine(root,"agents.json");
        if(File.Exists(agents))foreach(var a in Decode<List<AgentRecord>>(File.ReadAllText(agents))){if(!Guid.TryParseExact(a.Id,"N",out _)||a.Jobs==null)throw new InvalidDataException("Invalid legacy agent");using var cmd=Command(c,t,"INSERT INTO agents(id,payload) VALUES($id,$p)",("$id",a.Id),("$p",Json(a)));cmd.ExecuteNonQuery();}
        var now=DateTimeOffset.UtcNow;
        foreach(var (id,text) in Legacy(Path.Combine(root,"hardware"))){var view=Decode<HardwareView>(text);if(view.Latest is {} latest)PutLatest(c,t,id,latest);foreach(var p in view.History.Where(x=>x.At>=now.AddHours(-24)).OrderBy(x=>x.At).TakeLast(1440))InsertPoint(c,t,id,p);}
        foreach(var (id,text) in Legacy(Path.Combine(root,"events"),true)){foreach(var row in Decode<List<EventStore.Row>>(text).Where(x=>x.Received>=now.AddDays(-7)).TakeLast(2000))InsertEvent(c,t,id,row);}
        foreach(var (id,text) in Legacy(Path.Combine(root,"software")))Put(c,t,"software",id,Json(Decode<PcSoftware>(text)));
        var baseline=Path.Combine(root,"software-baselines.json");if(File.Exists(baseline))Put(c,t,"settings","software-baselines",Json(Decode<Dictionary<string,string>>(File.ReadAllText(baseline))));
    }
    internal const string Schema="""
        CREATE TABLE agents(id TEXT PRIMARY KEY NOT NULL,payload TEXT NOT NULL);
        CREATE TABLE software(id TEXT PRIMARY KEY NOT NULL,payload TEXT NOT NULL);
        CREATE TABLE settings(id TEXT PRIMARY KEY NOT NULL,payload TEXT NOT NULL);
        CREATE TABLE hardware_latest(id TEXT PRIMARY KEY NOT NULL,at INTEGER NOT NULL,payload TEXT NOT NULL);
        CREATE TABLE hardware_points(id TEXT NOT NULL,at INTEGER NOT NULL,payload TEXT NOT NULL,PRIMARY KEY(id,at)) WITHOUT ROWID;
        CREATE TABLE events(seq INTEGER PRIMARY KEY,pc TEXT NOT NULL,source TEXT NOT NULL,event_id TEXT NOT NULL,received INTEGER NOT NULL,payload TEXT NOT NULL,UNIQUE(pc,source,event_id));
        CREATE INDEX ix_events_pc_received ON events(pc,received DESC,seq DESC);
        CREATE INDEX ix_events_received ON events(received);
        CREATE INDEX ix_hardware_at ON hardware_points(at);
        """;
}
