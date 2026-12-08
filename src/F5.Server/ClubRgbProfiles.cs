using System.Security.Cryptography;
using System.Text;
using F5.Shared;
internal sealed record ClubRgbProfile(string Name,string Color);
internal sealed record ClubRgbProfileState(long Revision,ClubRgbProfile[] Profiles);
internal sealed record ClubRgbProfileUpdate(bool Confirm,long Revision,ClubRgbProfile[] Profiles);
internal sealed class ClubRgbProfiles(Database db){
    static string Key(string club)=>"rgb-profiles:"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(club.Trim().ToUpperInvariant())));
    static ClubRgbProfileState Empty()=>new(0,[]);
    internal static bool Valid(ClubRgbProfile[]? p)=>p is {Length:<=16}&&p.All(x=>x!=null&&x.Name is {Length:>0 and <=40}&&x.Name==x.Name.Trim()&&!x.Name.Any(char.IsControl)&&OpenRgbCommand.ValidColor(x.Color))&&p.Select(x=>x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==p.Length;
    internal ClubRgbProfileState Read(string club){using var c=db.Open();return EquipmentHistory.Read<ClubRgbProfileState>(c,null,Key(club))??Empty();}
    internal ClubRgbProfileState? Replace(string club,long revision,ClubRgbProfile[] profiles){
        if(!Valid(profiles)||revision<0||revision==long.MaxValue)return null;
        using var c=db.Open();using var t=c.BeginTransaction();var key=Key(club);
        var old=EquipmentHistory.Read<ClubRgbProfileState>(c,t,key)??Empty();if(old.Revision!=revision)return null;
        var next=new ClubRgbProfileState(revision+1,profiles.Select(x=>x with{Color=x.Color.ToUpperInvariant()}).ToArray());Database.Put(c,t,"settings",key,Database.Json(next));t.Commit();return next;
    }
    internal static void PersistenceTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-rgb-profiles-"+Guid.NewGuid().ToString("N"));
        try{
            var s=new ClubRgbProfiles(new Database(dir));var a=s.Replace("Club A",0,[new("F5","#f54927")])??throw new Exception("RGB profile create");
            if(a.Revision!=1||a.Profiles[0].Color!="#F54927"||s.Replace("club a",0,[])!=null||s.Read("Club B").Profiles.Length!=0||Valid([new("A","#000000"),new("a","#ffffff")])||Valid([new("A","red")]))throw new Exception("RGB profile scope or validation");
            s=new ClubRgbProfiles(new Database(dir));if(s.Read("club a").Revision!=1||s.Read("club a").Profiles[0].Name!="F5"||s.Replace("Club A",1,[])?.Revision!=2)throw new Exception("RGB profile persistence");
            Console.WriteLine("PASS: RGB club profiles, optimistic revision, validation and persistence");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
