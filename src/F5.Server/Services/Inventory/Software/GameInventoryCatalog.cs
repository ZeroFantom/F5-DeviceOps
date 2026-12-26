using F5.Shared;

/// <summary>Постраничный поиск наблюдений игр по зарегистрированным станциям без интерпретации лицензии или готовности к запуску.</summary>
internal static class GameInventoryCatalog {
    internal sealed record Row(string Id,string Station,string Club,DateTimeOffset At,bool Fresh,bool ServiceOnline,InstalledGame Game);
    internal sealed record Catalog(int Total,int Page,int Size,int MatchingStations,int FreshStations,int StaleStations,int MissingStations,Row[] Rows);
    static readonly Dictionary<string,string[]> Aliases=new(StringComparer.OrdinalIgnoreCase){
        ["Counter-Strike 2"]=["CS2","КС2"],["League of Legends"]=["LoL","Лига легенд"],
        ["Grand Theft Auto V"]=["GTA5","GTA V","GTA 5"],["GTA V"]=["GTA5","Grand Theft Auto V","GTA 5"],
        ["PUBG: BATTLEGROUNDS"]=["PUBG","ПАБГ"],["World of Warcraft"]=["WoW"],
        ["Honkai: Star Rail"]=["HSR","Honkai Star Rail"]
    };
    internal static bool Valid(string? query,int? page,int? size)=>(query is null or {Length:<=120})&&
        (query==null||!query.Any(char.IsControl))&&(page is null or >=0 and <=10000)&&(size is null or 25 or 50 or 100);
    static bool Matches(InstalledGame game,string query){
        if(query.Length==0)return true;
        var name=game.Name.Replace("®","").Replace("™","").Trim();
        return new[]{name,game.Launcher,game.ProductId??""}.Concat(Aliases.GetValueOrDefault(name)??[])
            .Any(s=>s.Contains(query,StringComparison.OrdinalIgnoreCase));
    }
    internal static Catalog Build(IEnumerable<(AgentView Station,PcSoftware? Sample)> inputs,string? query,int page,int size,DateTimeOffset now){
        if(!Valid(query,page,size))throw new InvalidDataException("Invalid game catalog filter");
        var search=query?.Trim()??"";var rows=new List<Row>(size);
        int total=0,fresh=0,stale=0,missing=0,matching=0;
        foreach(var (pc,sample) in inputs.OrderBy(x=>x.Station.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Station.Id,StringComparer.Ordinal)){
            if(sample==null){missing++;continue;}
            var current=sample.At<=now.AddMinutes(1)&&now-sample.At<=TimeSpan.FromHours(1);
            if(current)fresh++;else stale++;
            bool found=false;
            foreach(var game in sample.Games.Where(g=>g!=null&&!string.IsNullOrWhiteSpace(g.Name)&&Matches(g,search))
                .OrderBy(g=>g.Name,StringComparer.OrdinalIgnoreCase).ThenBy(g=>g.Launcher,StringComparer.Ordinal)
                .ThenBy(g=>g.ProductId,StringComparer.Ordinal).ThenBy(g=>g.Drive,StringComparer.Ordinal)){
                found=true;
                if(total>=page*size&&rows.Count<size)rows.Add(new(pc.Id,pc.Name,pc.Club,sample.At,current,pc.ServiceOnline,game));
                total++;
            }
            if(found)matching++;
        }
        return new(total,page,size,matching,fresh,stale,missing,rows.ToArray());
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        AgentView Pc(string name)=>new(Guid.NewGuid().ToString("N"),name,"Fixture",null,null,[],false);
        var fresh=Pc("PC-A");var stale=Pc("PC-B");var missing=Pc("PC-C");
        var a=new PcSoftware(now,[],[new("Counter-Strike 2","Steam","D:","730","1","manifest"),new("Counter-Strike 2","Steam","D:","730",Evidence:"partial"),new("Counter-Strike 2","Local","D:",Evidence:"folder")],[]);
        var b=new PcSoftware(now.AddHours(-2),[],[new("Counter-Strike 2","Steam","D:","730")],[]);
        var inputs=new (AgentView,PcSoftware?)[]{(fresh,a),(stale,b),(missing,null)};
        var result=Build(inputs,"cs2",0,25,now);
        if(result.Total!=4||result.MatchingStations!=2||result.FreshStations!=1||result.StaleStations!=1||result.MissingStations!=1||
           result.Rows.Count(x=>x.Fresh)!=3||result.Rows.Count(x=>x.Game.ProductId=="730")!=3||
           Build(inputs,"missing fixture",0,25,now).Total!=0||Valid("x\n",0,25)||Valid(null,-1,25)||Valid(null,0,500))
            throw new Exception("Fleet game catalog coverage, alias or provider identity failed");
        Console.WriteLine("PASS: fleet game search, legacy/fresh/stale/missing coverage and provider evidence preservation");
    }
}
