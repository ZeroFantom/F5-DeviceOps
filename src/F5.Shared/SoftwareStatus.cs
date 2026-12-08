namespace F5.Shared;

// A status is an observation, not permission to install or proof that a package is compatible.
public record SoftwareReference(string Key,string Version,string Source,DateTimeOffset CheckedAt,string Note);
public record SoftwareAssessment(string Key,string State,string Label,string? Available,string? Source,string? SourceUrl,bool Stale);
public static class SoftwareStatus {
    static readonly HashSet<string> LauncherKeys=new(StringComparer.Ordinal){"steam","epic","riot","battlenet","tlauncher"};
    static int? Compare(string? a,string? b){
        if(!Version.TryParse(a,out var x)||!Version.TryParse(b,out var y))return null;
        int[] left=[x.Major,x.Minor,Math.Max(x.Build,0),Math.Max(x.Revision,0)];
        int[] right=[y.Major,y.Minor,Math.Max(y.Build,0),Math.Max(y.Revision,0)];
        for(int i=0;i<4;i++)if(left[i]!=right[i])return left[i].CompareTo(right[i]);return 0;
    }
    static bool SteamBuild(string? v)=>v is {Length:10}&&v.All(c=>c is >= '0' and <= '9');
    public static SoftwareAssessment Assess(InstalledComponent item,DateTimeOffset at,IReadOnlyDictionary<string,string> baselines,IReadOnlyCollection<SoftwareReference> references,DateTimeOffset now){
        var stale=now-at>TimeSpan.FromHours(1)||at-now>TimeSpan.FromMinutes(5);
        var vendor=references.FirstOrDefault(x=>x.Key==item.Key&&now-x.CheckedAt<TimeSpan.FromHours(12)&&x.CheckedAt<=now&& !string.IsNullOrWhiteSpace(x.Version));
        string? available=null,source=null,url=null;int? cmp=null;bool tag=false;
        if(LauncherKeys.Contains(item.Key)){
            if(item.Key=="steam"&&item.Evidence=="Steam client manifest"&&SteamBuild(item.Version)&&SteamBuild(vendor?.Version)){available=vendor!.Version;cmp=string.CompareOrdinal(item.Version,available);}
            if(item.Key=="epic"&&item.Evidence=="Epic Preview registry"&&item.Version?.StartsWith("0.")==true&&vendor?.Version.StartsWith("0.")==true){available=vendor.Version;cmp=Compare(item.Version,available);}
            if(available!=null){source="catalog";url=vendor?.Source;}
        }else if(!string.IsNullOrWhiteSpace(item.Available)){available=item.Available;source="device-catalog";cmp=Compare(item.Version,available);}
        else if(baselines.TryGetValue(item.Key,out var baseline)){available=baseline;source="baseline";cmp=Compare(item.Version,available);}
        else if(vendor!=null&&(item.Key!="zapret"||item.Evidence?.Contains("Flowseal",StringComparison.Ordinal)==true)){
            available=vendor.Version;source="catalog";url=vendor.Source;
            if(item.Key=="zapret"){tag=true;cmp=string.Equals(item.Version,available,StringComparison.Ordinal)?0:null;}else cmp=Compare(item.Version,available);
        }
        string state,label;
        if(stale){state="stale";label="Данные устарели · повторите проверку";}
        else if(item.State=="not-detected"){state="missing";label="Не обнаружено · проверить наличие";}
        else if(item.State!="installed"){state="unknown";label="Наличие не определено";}
        else if(cmp==null){state="review";label=tag?"Релиз Flowseal отличается · проверить":"Актуальность не подтверждена";}
        else if(cmp<0){state="update";label="Требуется обновление";}
        else if(cmp>0){state="newer";label="Версия новее эталона/каталога · проверить канал";}
        else{state="current";label=source=="baseline"?"Соответствует эталону сервера":item.Key=="ghub"?"Соответствует семейству релиза":"Совпадает с каталогом";}
        return new(item.Key,state,label,available,source,url,stale);
    }
    public static bool SelfTest(){
        var now=DateTimeOffset.UtcNow;var refs=new[]{new SoftwareReference("steam","1234567891","https://example.invalid",now,""),new SoftwareReference("epic","0.1.2","https://example.invalid",now,""),new SoftwareReference("zapret","v1.2","https://example.invalid",now,"")};
        var baselines=new Dictionary<string,string>{{"msi","2.0.0"}};
        SoftwareAssessment A(string k,string v,string e="",string state="installed",DateTimeOffset? at=null)=>Assess(new(k,state,v,null,null,e),at??now,baselines,refs,now);
        return A("steam","1234567890","Steam client manifest").State=="update"&&A("steam","1234567890","exe").State=="review"&&A("epic","0.1.1","Epic Preview registry").State=="update"&&A("epic","0.1.1","Legacy").State=="review"&&A("msi","2.0").State=="current"&&A("msi","1.9").State=="update"&&A("msi","2.0",at:now.AddHours(-2)).State=="stale"&&A("msi","1.0",state:"not-detected").State=="missing"&&A("zapret","v1.2","Flowseal").State=="current"&&A("zapret","v1.2","unknown").State=="review";
    }
}
