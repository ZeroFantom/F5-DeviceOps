using F5.Shared;

internal sealed partial class GuestInferencePool {
    sealed record World(string Club,string Address,MinecraftStatus Report,DateTimeOffset Seen);
    sealed record Seat(string Host,DateTimeOffset Until);
    readonly Dictionary<string,World> worlds=new();
    readonly Dictionary<string,Seat> seats=new();
    bool Fresh(World world)=>utcNow()-world.Seen<TimeSpan.FromSeconds(25);

    internal IResult ReportWorld(string host,string club,string? address,MinecraftStatus report,bool available){
        lock(gate){
            if(!policy.GameHosts.Contains(host))return Results.StatusCode(403);
            worlds.Remove(host);
            if(!available||!GuestLanGames.PrivateIPv4(address)||report.Capacity==0)return Results.NoContent();
            if(report.Version is not {Length:>0 and <=64}||report.Version.Any(char.IsControl)||
                report.Capacity is <1 or >10000||report.Players<0||report.Players>report.Capacity)return Results.BadRequest();
            worlds[host]=new(club,address!,report,utcNow());
            return Results.NoContent();
        }
    }

    internal IResult SelectWorld(string source,string session,string club,Func<string,string?> clubOf,Func<string,bool> available){
        lock(gate){
            var now=utcNow();
            foreach(var key in seats.Where(x=>x.Value.Until<=now).Select(x=>x.Key).ToArray())seats.Remove(key);
            seats.TryGetValue(session,out var prior);
            var candidates=worlds.Where(x=>x.Key!=source&&x.Value.Club==club&&Fresh(x.Value)&&clubOf(x.Key)==club&&available(x.Key))
                .Select(x=>new{Host=x.Key,World=x.Value,Load=x.Value.Report.Players+seats.Count(s=>s.Key!=session&&s.Value.Host==x.Key)})
                .Where(x=>x.Load<x.World.Report.Capacity)
                .OrderByDescending(x=>prior?.Host==x.Host).ThenBy(x=>(double)x.Load/x.World.Report.Capacity).ThenBy(x=>x.Host,StringComparer.Ordinal);
            var pick=candidates.FirstOrDefault();
            if(pick==null)return Results.Conflict(new{error="В клубе сейчас нет доступного мира со свободным местом."});
            seats[session]=new(pick.Host,now.AddSeconds(30));
            return Results.Ok(new MinecraftWorld(pick.Host,pick.World.Address,pick.World.Report.Version,pick.World.Report.Players,pick.World.Report.Capacity));
        }
    }
}
