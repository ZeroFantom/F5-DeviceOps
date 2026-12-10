using F5.Shared;
using Microsoft.Data.Sqlite;

internal sealed class ClubMap(Database db){
    const string Key="club-map:v1";
    internal sealed record Seat(string StationId,int X,int Y);
    internal sealed record Zone(string Name,int X,int Y,int Width,int Height);
    internal sealed record Layout(long Revision,Seat[] Seats,Zone[] Zones);
    internal sealed record Update(bool Confirm,long Revision,Seat[] Seats,Zone[] Zones);
    internal sealed record LiveStation(string Id,string Name,bool AgentOnline,bool ServiceOnline,int? HealthScore,int HealthCoverage,string Equipment,DateTimeOffset? MeasuredAt,double? CpuTemperature,double? GpuTemperature,double? CpuLoad,double? GpuLoad,double? Fps,string? Game,DateTimeOffset? FpsAt);
    internal sealed record LiveView(DateTimeOffset EvaluatedAt,LiveStation[] Stations);
    static Layout Load(SqliteConnection c,SqliteTransaction? t)=>EquipmentHistory.Read<Layout>(c,t,Key)??new(0,[],[]);
    internal static bool Valid(Seat[]? seats,Zone[]? zones,IReadOnlySet<string> ids){
        if(seats is not {Length:<=432}||zones is not {Length:<=32})return false;
        var positions=new HashSet<(int,int)>();var used=new HashSet<string>(StringComparer.Ordinal);
        foreach(var s in seats)if(s==null||s.StationId==null||!ids.Contains(s.StationId)||!used.Add(s.StationId)||s.X is <0 or >=24||s.Y is <0 or >=18||!positions.Add((s.X,s.Y)))return false;
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cells=new HashSet<(int,int)>();
        foreach(var z in zones){
            if(z==null||string.IsNullOrWhiteSpace(z.Name)||z.Name.Length>60||z.Name!=z.Name.Trim()||z.Name.Any(char.IsControl)||!names.Add(z.Name)||z.X is <0 or >=24||z.Y is <0 or >=18||z.Width<1||z.Width>24-z.X||z.Height<1||z.Height>18-z.Y)return false;
            for(var x=z.X;x<z.X+z.Width;x++)for(var y=z.Y;y<z.Y+z.Height;y++)if(!cells.Add((x,y)))return false;
        }
        return true;
    }
    internal Layout Read(AgentView[] stations){
        var ids=stations.Select(a=>a.Id).ToHashSet(StringComparer.Ordinal);using var c=db.Open();var l=Load(c,null);
        return l with{Seats=l.Seats.Where(s=>ids.Contains(s.StationId)).ToArray()};
    }
    internal Layout? Replace(Update req,IReadOnlySet<string> ids){
        if(!req.Confirm||req.Revision<0||req.Revision==long.MaxValue||!Valid(req.Seats,req.Zones,ids))return null;
        using var c=db.Open();using var t=c.BeginTransaction();var old=Load(c,t);
        if(old.Revision!=req.Revision)return null;
        foreach(var seat in req.Seats){
            using var cmd=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",seat.StationId));
            if(cmd.ExecuteScalar()==null)return null;
        }
        var result=new Layout(old.Revision+1,req.Seats,req.Zones);Database.Put(c,t,"settings",Key,Database.Json(result));t.Commit();return result;
    }
    static bool Fresh(DateTimeOffset? at,DateTimeOffset now,int minutes)=>at is {} v&&v<=now&&now-v<=TimeSpan.FromMinutes(minutes);
    internal LiveView Live(AgentView[] stations,DateTimeOffset now){
        var rows=new List<LiveStation>();using var c=db.Open();using var t=c.BeginTransaction(deferred:true);
        foreach(var chunk in stations.Chunk(100)){
            var ids=Database.Json(chunk.Select(a=>a.Id).ToArray());
            var latest=new Dictionary<string,HardwareReading>(StringComparer.Ordinal);
            using(var cmd=Database.Command(c,t,"SELECT id,payload FROM hardware_latest WHERE id IN (SELECT value FROM json_each($ids))",("$ids",ids)))
            using(var r=cmd.ExecuteReader())while(r.Read())latest[r.GetString(0)]=Database.Decode<HardwareReading>(r.GetString(1));
            var frames=new Dictionary<string,(FrameSample Sample,DateTimeOffset At)>(StringComparer.Ordinal);
            using(var cmd=Database.Command(c,t,"SELECT id,at,payload FROM analytics_frames WHERE at BETWEEN $from AND $now AND id IN (SELECT value FROM json_each($ids)) ORDER BY at DESC,id,app",("$ids",ids),("$from",Database.Time(now.AddMinutes(-5))),("$now",Database.Time(now))))
            using(var r=cmd.ExecuteReader())while(r.Read()){
                var id=r.GetString(0);if(frames.ContainsKey(id))continue;
                var frame=Database.Decode<FrameSample>(r.GetString(2));if(UsageCatalog.ValidFrame(frame))frames[id]=(frame,DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)));
            }
            foreach(var a in chunk){
                var reading=latest.GetValueOrDefault(a.Id);var fresh=a.ServiceOnline&&Fresh(reading?.At,now,3);var s=fresh?reading!.Sample:null;
                var detail=s!=null&&Fresh(s.DetailedAt,now,15)&&!s.Warnings.Any(x=>x?.StartsWith("Detailed inventory refresh pending",StringComparison.OrdinalIgnoreCase)==true);
                var hasFrame=frames.TryGetValue(a.Id,out var frame)&&a.Online;
                rows.Add(new(a.Id,a.Name,a.Online,a.ServiceOnline,fresh?a.Health?.Score:null,fresh?a.Health?.Coverage??0:0,a.Equipment?.State??"unknown",reading?.At,
                    detail?s!.CpuTemperature:null,s?.Gpus.Select(g=>g.Temperature).DefaultIfEmpty().Max(),s?.CpuLoad,s?.Gpus.Select(g=>g.Load).DefaultIfEmpty().Max(),
                    hasFrame?1000/frame.Sample.MeanFrameMs:null,hasFrame?frame.Sample.Name:null,hasFrame?frame.At:null));
            }
        }
        t.Commit();return new(now,rows.OrderBy(r=>r.Name,StringComparer.OrdinalIgnoreCase).ThenBy(r=>r.Id,StringComparer.Ordinal).ToArray());
    }
    internal static void SelfTest(){
        var ids=new HashSet<string>{"a","b"};Seat[] seats=[new("a",0,0),new("b",23,17)];Zone[] zones=[new("VIP",0,0,6,6),new("Main",6,0,18,18)];
        if(!Valid(seats,zones,ids)||Valid([new("a",0,0),new("b",0,0)],zones,ids)||Valid([new("a",0,0),new("a",1,1)],zones,ids)||Valid([new("c",0,0)],zones,ids)||Valid([new("a",24,0)],zones,ids)||Valid(seats,[new("A",0,0,2,2),new("B",1,1,2,2)],ids)||Valid(seats,[new("A",23,17,2,1)],ids))throw new Exception("Club map validation");
        var dir=Path.Combine(Path.GetTempPath(),"f5-map-"+Guid.NewGuid().ToString("N"));
        try{
            var db=new Database(dir);var map=new ClubMap(db);
            // Empty map and zones exercise optimistic persistence without fake registration rows.
            if(map.Read([]).Revision!=0||map.Replace(new(true,0,[],zones),ids)?.Revision!=1||map.Replace(new(true,0,[],[]),ids)!=null||map.Replace(new(true,1,seats,zones),ids)!=null)throw new Exception("Club map revision or registration");
            map=new ClubMap(new Database(dir));if(map.Read([]).Zones.Length!=2||map.Read([]).Revision!=1)throw new Exception("Club map persistence");
        }finally{SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
        Console.WriteLine("PASS: club map bounds, collisions, registered stations, revision and persistence");
    }
}
