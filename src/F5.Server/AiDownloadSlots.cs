using F5.Shared;
internal sealed record AiDownloadLease(string Id,string Station,string Club,string Profile,DateTimeOffset Expires);
internal sealed record AiDownloadSlotState(AiDownloadLease[] Leases);
internal sealed record AiDownloadSlotView(int ClubLimit,int GlobalLimit,int ClubActive,int GlobalActive,AiDownloadLease[] Leases);
internal sealed class AiDownloadSlots(Database db){
    const string Key="ai-download-slots";
    const int ClubLimit=1,GlobalLimit=2;
    static AiDownloadLease[] Active(AiDownloadSlotState? state,DateTimeOffset now)=>(state?.Leases??[]).Where(x=>x.Expires>now).ToArray();
    static bool SameClub(string a,string b)=>string.Equals(a.Trim(),b.Trim(),StringComparison.OrdinalIgnoreCase);
    internal AiDownloadGrant? Claim(string station,string club,string profile,DateTimeOffset now){
        if(profile is not ("balanced" or "enhanced"))return null;
        using var c=db.Open();using var t=c.BeginTransaction();
        var leases=Active(EquipmentHistory.Read<AiDownloadSlotState>(c,t,Key),now);
        if(leases.Length>=GlobalLimit||leases.Any(x=>x.Station==station)||leases.Count(x=>SameClub(x.Club,club))>=ClubLimit)return null;
        var lease=new AiDownloadLease(Guid.NewGuid().ToString("N"),station,club,profile,now.AddHours(1));
        Database.Put(c,t,"settings",Key,Database.Json(new AiDownloadSlotState([..leases,lease])));t.Commit();
        return new(lease.Id,lease.Expires);
    }
    internal bool Owns(string station,string club,string id,DateTimeOffset now){using var c=db.Open();return Active(EquipmentHistory.Read<AiDownloadSlotState>(c,null,Key),now).Any(x=>x.Station==station&&x.Id==id&&x.Profile=="enhanced"&&SameClub(x.Club,club));}
    internal bool Finish(string station,string id,DateTimeOffset now){
        using var c=db.Open();using var t=c.BeginTransaction();
        var leases=Active(EquipmentHistory.Read<AiDownloadSlotState>(c,t,Key),now);
        if(!leases.Any(x=>x.Station==station&&x.Id==id))return false;
        Database.Put(c,t,"settings",Key,Database.Json(new AiDownloadSlotState(leases.Where(x=>x.Id!=id).ToArray())));t.Commit();return true;
    }
    internal AiDownloadSlotView View(string club,DateTimeOffset now){
        using var c=db.Open();var leases=Active(EquipmentHistory.Read<AiDownloadSlotState>(c,null,Key),now);
        var local=leases.Where(x=>SameClub(x.Club,club)).ToArray();return new(ClubLimit,GlobalLimit,local.Length,leases.Length,local);
    }
    internal static void PersistenceTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-ai-download-"+Guid.NewGuid().ToString("N"));
        try{
            var now=DateTimeOffset.UtcNow;var s=new AiDownloadSlots(new Database(dir));var a=s.Claim("a","Club A","balanced",now)??throw new Exception("Expected slot");
            if(s.Claim("a","Club B","enhanced",now)!=null||s.Claim("b","club a","enhanced",now)!=null||s.Claim("b","Club B","enhanced",now)==null||s.Claim("c","Club C","enhanced",now)!=null)throw new Exception("AI download concurrency failed");
            s=new AiDownloadSlots(new Database(dir));
            if(s.Owns("b","Club A",a.Id,now)||s.Owns("a","Club A",a.Id,now)||s.View("CLUB A",now).ClubActive!=1||s.View("Club C",now).GlobalActive!=2||s.Finish("b",a.Id,now)||!s.Finish("a",a.Id,now)||s.Finish("a",a.Id,now)||s.Claim("c","Club C","balanced",now)==null||s.View("Club B",now.AddHours(1)).GlobalActive!=0)throw new Exception("AI download reservation persistence failed");
            if(s.Claim("b","Club B","enhanced",now.AddHours(1))==null)throw new Exception("Expired download slot unavailable");
            Console.WriteLine("PASS: persisted AI download slots, club limits, global limit and owner isolation");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
