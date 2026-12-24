using F5.Shared;
using Microsoft.Data.Sqlite;

// Latest outcome per PC, target and approved profile. Never count retries as votes.
// Keep one bounded settings row per station and version, under the authenticated station ID.
internal sealed class AltHistory(Database db) {
    const string Prefix="media-alt:"+AltCheck.Catalog+":";
    sealed record Evidence(string Club,AltCheck[] Checks);
    readonly object gate=new();
    static bool Fresh(AltCheck c,DateTimeOffset now)=>c.At>now.AddHours(-48)&&c.At<=now.AddSeconds(15);

    internal void Record(string id,string club,AltCheck[] incoming,DateTimeOffset now){
        if(incoming.Length is <1 or >32||incoming.Any(x=>!AltCheck.Valid(x,now)))return;
        lock(gate){
            using var c=db.Open();
            using var t=c.BeginTransaction();
            var old=EquipmentHistory.Read<Evidence>(c,t,Prefix+id);
            var prior=old?.Club==club?old.Checks:[];
            var latest=prior.Where(x=>Fresh(x,now)).Concat(incoming)
                .GroupBy(x=>(x.Target,x.Profile)).Select(g=>g.MaxBy(x=>x.At)!).ToArray();
            if(!prior.SequenceEqual(latest)){
                Database.Put(c,t,"settings",Prefix+id,Database.Json(new Evidence(club,latest)));
                t.Commit();
            }
        }
    }

    internal void Forget(string id){
        lock(gate){using var c=db.Open();Database.Execute(c,null,"DELETE FROM settings WHERE id=$id",("$id",Prefix+id));}
    }

    internal AltHints? Suggest(string id,string club,HashSet<string> members,DateTimeOffset now){
        var rows=new List<AltCheck>();
        lock(gate){
            using var c=db.Open();
            using var cmd=Database.Command(c,null,"SELECT id,payload FROM settings WHERE id GLOB $key",("$key",Prefix+"*"));
            using var reader=cmd.ExecuteReader();
            while(reader.Read()){
                var source=reader.GetString(0)[Prefix.Length..];
                if(source==id||!members.Contains(source))continue;
                var entry=Database.Decode<Evidence>(reader.GetString(1));
                if(entry.Club==club)rows.AddRange(entry.Checks.Where(x=>Fresh(x,now)));
            }
        }
        // Recent successes from distinct peers outweigh isolated old matches.
        // Failures lower the score and a profile with no wins cannot be promoted.
        string[] Best(string target)=>rows.Where(x=>x.Target==target).GroupBy(x=>x.Profile)
            .Select(g=>new{Name=g.Key,Score=g.Sum(x=>(x.Ok?1d:-1d)*Math.Pow(0.5,Math.Max(0,(now-x.At).TotalHours)/12)),
                Last=g.Where(x=>x.Ok).Select(x=>x.At).DefaultIfEmpty().Max()})
            .Where(x=>x.Score>0.001).OrderByDescending(x=>x.Score).ThenByDescending(x=>x.Last)
            .ThenBy(x=>x.Name,StringComparer.Ordinal).Take(3).Select(x=>x.Name).ToArray();
        var hints=new AltHints(AltCheck.Catalog,Best("discord"),Best("youtube"),Best("warp"));
        return hints.Discord.Length+hints.Youtube.Length+hints.Warp.Length==0?null:hints;
    }

    internal AltHints? Exchange(Store store,string id,ServiceHeartbeat req,Job? job,bool allowed){
        if(req.Version!=ReleaseVersion.Current||req.AltCatalog!=AltCheck.Catalog||
            req.AltChecks==null&&!MaintenanceJobs.StartsZapret(job?.Kind)||store.ClubOf(id) is not {} club)return null;
        try{
            var now=DateTimeOffset.UtcNow;
            if(req.AltChecks!=null)Record(id,club,req.AltChecks,now);
            if(!allowed||!MaintenanceJobs.StartsZapret(job?.Kind)||req.JobId==job?.Id)return null;
            return Suggest(id,club,store.ClubStationIds(club),now);
        }catch(Exception e) when(e is SqliteException or InvalidDataException or System.Text.Json.JsonException){
            // An optional preference cannot prevent the workstation from taking a job.
            return null;
        }
    }

    internal static void SelfTest(){
        var dir=Directory.CreateTempSubdirectory("f5-alt-");
        try{
            var database=new Database(dir.FullName);
            var history=new AltHistory(database);
            var now=DateTimeOffset.UtcNow;
            AltCheck Check(string name,string target="discord",bool works=true)=>new(name,target,works,true,now);
            history.Record("a","lab",[Check("ALT3"),Check("ALT3"),Check("ALT4","warp"),Check("ALT5","youtube")],now);
            history.Record("b","lab",[Check("ALT2")],now);
            history.Record("c","lab",[Check("ALT2")],now);
            history.Record("d","other",[Check("ALT7")],now);
            history.Record("e","lab",[Check("../ALT")],now);
            var reopened=new AltHistory(database);
            AltHints? Read(DateTimeOffset t)=>reopened.Suggest("target","lab",["a","b","c","d","e"],t);
            if(Read(now) is not {Discord:["ALT2","ALT3"],Youtube:["ALT5"],Warp:["ALT4"]}||
                reopened.Suggest("a","lab",["a","d","e"],now)!=null||Read(now.AddDays(2))!=null)
                throw new Exception("ALT persistence, peer or target isolation");
            reopened.Record("b","lab",[Check("ALT2","discord",false) with{At=now.AddMinutes(1)}],now.AddMinutes(1));
            reopened.Record("b","lab",[Check("ALT2")],now.AddMinutes(1));
            if(Read(now.AddMinutes(1)) is not {Discord:["ALT3"]})throw new Exception("ALT stale success overrode failure");
            reopened.Forget("a");
            if(Read(now.AddMinutes(1))!=null)throw new Exception("Orphan ALT results");
            Console.WriteLine("PASS: persisted ALT rank, manual observations, deduplication, failure, expiry and club isolation");
        }finally{SqliteConnection.ClearAllPools();dir.Delete(true);}
    }
}
