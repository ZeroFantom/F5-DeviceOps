using Microsoft.Data.Sqlite;
using F5.Shared;
internal sealed record StationGroup(string Id,string Name,string Club,string[] AgentIds,string? TariffZone=null);
internal sealed record StationGroupState(long Revision,StationGroup[] Groups);
internal sealed record StationGroupUpdate(bool Confirm,long Revision,StationGroup[] Groups);
internal sealed class StationGroups(Database db){
    const string Key="station-groups:v1";
    static StationGroupState Load(SqliteConnection c,SqliteTransaction? t)=>EquipmentHistory.Read<StationGroupState>(c,t,Key)??new(0,[]);
    static bool Label(string? s,int max)=>s!=null&&s.Length>0&&s.Length<=max&&s==s.Trim()&&!s.Any(char.IsControl);
    internal static bool Valid(StationGroup[]? groups,IReadOnlyDictionary<string,string> clubs){
        if(groups is not {Length:<=200})return false;
        var ids=new HashSet<string>(StringComparer.Ordinal);var members=new HashSet<string>(StringComparer.Ordinal);var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var g in groups){
            if(g==null||!Guid.TryParseExact(g.Id,"N",out _)||!ids.Add(g.Id)||!Label(g.Name,60)||!Label(g.Club,80)||!names.Add(g.Club+"\u001f"+g.Name)||g.AgentIds is not {Length:>=1 and <=100}||g.TariffZone!=null&&!GuestTariffZones.Valid(g.TariffZone))return false;
            foreach(var id in g.AgentIds)if(id==null||!members.Add(id)||!clubs.TryGetValue(id,out var club)||club!=g.Club)return false;
        }
        return true;
    }
    internal StationGroupState Read(IReadOnlyDictionary<string,string> clubs){
        using var c=db.Open();var state=Load(c,null);
        return state with{Groups=state.Groups.Select(g=>g with{AgentIds=g.AgentIds.Where(id=>clubs.TryGetValue(id,out var club)&&club==g.Club).ToArray()}).Where(g=>g.AgentIds.Length>0).ToArray()};
    }
    internal GuestStationTariff Context(string id,string club){
        using var c=db.Open();var state=Load(c,null);var g=state.Groups.FirstOrDefault(g=>g.Club==club&&g.AgentIds.Contains(id,StringComparer.Ordinal));
        return new(club,g?.Name,g?.TariffZone is {} z&&GuestTariffZones.Valid(z)?z:null,state.Revision);
    }
    internal StationGroupState? Replace(long revision,StationGroup[] groups,IReadOnlyDictionary<string,string> clubs){
        if(revision<0||revision==long.MaxValue||!Valid(groups,clubs))return null;
        using var c=db.Open();using var t=c.BeginTransaction();var old=Load(c,t);if(old.Revision!=revision)return null;
        var next=new StationGroupState(revision+1,groups);Database.Put(c,t,"settings",Key,Database.Json(next));t.Commit();return next;
    }
    internal static void SelfTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-groups-"+Guid.NewGuid().ToString("N"));
        try{
            var a=Guid.NewGuid().ToString("N");var b=Guid.NewGuid().ToString("N");var c=Guid.NewGuid().ToString("N");
            var clubs=new Dictionary<string,string>{{a,"Club A"},{b,"Club A"},{c,"Club B"}};
            var g=new StationGroup(Guid.NewGuid().ToString("N"),"Room A","Club A",[a,b],"vip");
            var s=new StationGroups(new Database(dir));if(s.Replace(0,[g],clubs)?.Revision!=1||s.Replace(0,[],clubs)!=null)throw new Exception("Group revision");
            if(Valid([g with{TariffZone="unknown"}],clubs)||Valid([g with{AgentIds=[a,c]}],clubs)||Valid([g,g with{Id=Guid.NewGuid().ToString("N"),Name="Other"}],clubs))throw new Exception("Group scope");
            s=new StationGroups(new Database(dir));if(s.Read(clubs).Groups.Single().AgentIds.Length!=2||s.Context(a,"Club A").Zone!="vip"||s.Context(c,"Club B").Zone!=null||s.Context(a,"Club B").Zone!=null||!Valid([g with{TariffZone=null}],clubs))throw new Exception("Group persistence");
            clubs.Remove(b);if(s.Read(clubs).Groups.Single().AgentIds.Single()!=a||s.Replace(1,[],clubs)?.Revision!=2)throw new Exception("Group deletion");
            Console.WriteLine("PASS: named station groups, persistence, revision, club scope and unique membership");
        }finally{SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
