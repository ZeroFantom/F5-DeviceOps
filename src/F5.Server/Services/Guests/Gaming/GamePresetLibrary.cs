using F5.Shared;
using Microsoft.Data.Sqlite;

sealed record SavedGamePreset(string Id,string Name,string Game,GuestGamePreset Preset,int Port,int DurationMinutes,DateTimeOffset Updated);
sealed record SaveGamePreset(string Name,string Game,GuestGamePreset Preset,int Port,int DurationMinutes,bool Confirmed);
sealed record DeleteGamePreset(string Id,bool Confirmed);
// Stored in the existing settings table; no player identities or credentials in reusable presets.
sealed class GamePresetLibrary(Database db){
    const string Key="game-room-presets:v1";
    readonly object gate=new();
    static SavedGamePreset[] Load(SqliteConnection c,SqliteTransaction? t){
        using var cmd=Database.Command(c,t,"SELECT payload FROM settings WHERE id=$id",("$id",Key));
        return cmd.ExecuteScalar() is string json?Database.Decode<SavedGamePreset[]>(json):[];
    }
    public SavedGamePreset[] List(){lock(gate){using var c=db.Open();return Load(c,null).OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToArray();}}
    public IResult Save(SaveGamePreset req){
        if(req.Game=="gta6"||!req.Confirmed||!GuestGamePresets.SafeName(req.Name,48)||!GuestGamePresets.Valid(req.Game,req.Preset)||
            !GuestLanGames.Valid(req.Game,req.Port)||!GuestLanGames.ValidDuration(req.DurationMinutes))return Results.BadRequest(new{error="Проверьте название и параметры пресета."});
        lock(gate){using var c=db.Open();using var t=c.BeginTransaction();var rows=Load(c,t);
            if(rows.Any(x=>x.Game==req.Game&&string.Equals(x.Name,req.Name,StringComparison.OrdinalIgnoreCase)))return Results.Conflict(new{error="Пресет с таким именем уже существует."});
            if(rows.Length>=100)return Results.StatusCode(429);
            var row=new SavedGamePreset(Guid.NewGuid().ToString("N"),req.Name,req.Game,req.Preset,req.Port,req.DurationMinutes,DateTimeOffset.UtcNow);
            Database.Put(c,t,"settings",Key,Database.Json(rows.Append(row).ToArray()));t.Commit();return Results.Ok(row);
        }
    }
    public IResult Delete(DeleteGamePreset req){
        if(!req.Confirmed||!Guid.TryParseExact(req.Id,"N",out _))return Results.BadRequest();
        lock(gate){using var c=db.Open();using var t=c.BeginTransaction();var rows=Load(c,t);var next=rows.Where(x=>x.Id!=req.Id).ToArray();
            if(rows.Length==next.Length)return Results.NotFound();
            Database.Put(c,t,"settings",Key,Database.Json(next));t.Commit();return Results.NoContent();
        }
    }
    internal static void SelfTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-game-presets-"+Guid.NewGuid().ToString("N"));
        try{
            var l=new GamePresetLibrary(new Database(dir));var req=new SaveGamePreset("Test","cs2",GuestGamePresets.Default("cs2"),27015,60,true);
            if(l.Save(req) is not IStatusCodeHttpResult{StatusCode:200}||l.Save(req) is not IStatusCodeHttpResult{StatusCode:409})throw new InvalidOperationException("Preset save");
            var again=new GamePresetLibrary(new Database(dir));var row=again.List().Single();
            if(row.Name!="Test"||!GuestGamePresets.Valid(row.Game,row.Preset)||again.Delete(new(row.Id,false)) is not IStatusCodeHttpResult{StatusCode:400}||
                again.Delete(new(row.Id,true)) is not IStatusCodeHttpResult{StatusCode:204}||l.List().Length!=0)throw new InvalidOperationException("Preset persistence");
            Console.WriteLine("PASS: reusable game preset persistence, duplicate and delete checks");
        }finally{SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
    }
}
