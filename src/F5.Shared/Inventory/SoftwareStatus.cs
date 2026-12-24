namespace F5.Shared;

// A status is an observation, not permission to install or proof that a package is compatible.
/// <summary>Версия из справочного источника с отметкой времени последней проверки и примечанием.</summary>
public record SoftwareReference(string Key,string Version,string Source,DateTimeOffset CheckedAt,string Note);
/// <summary>Статус установленной программы, доступная версия, источник сравнения и признак устаревшей описи.</summary>
public record SoftwareAssessment(string Key,string State,string Label,string? Available,string? Source,string? SourceUrl,bool Stale);
/// <summary>Сопоставляет наблюдения станции с каталогами и эталонными версиями для оценки актуальности ПО.</summary>
public static class SoftwareStatus {
    static readonly HashSet<string> LauncherKeys=new(StringComparer.Ordinal){"steam","epic","riot","battlenet","tlauncher"};
    /// <summary>Определяет, входит ли продукт в дополнительную группу EA app, Ubisoft Connect и GOG.</summary>
    public static bool IsAdditionalLauncher(string key)=>key is "ea-app" or "ubisoft" or "gog";
    static int? Compare(string? a,string? b){
        if(!Version.TryParse(a,out var x)||!Version.TryParse(b,out var y))return null;
        int[] left=[x.Major,x.Minor,Math.Max(x.Build,0),Math.Max(x.Revision,0)];
        int[] right=[y.Major,y.Minor,Math.Max(y.Build,0),Math.Max(y.Revision,0)];
        for(int i=0;i<4;i++)if(left[i]!=right[i])return left[i].CompareTo(right[i]);return 0;
    }
    // Match the actual product, not an SDK, helper, installer or unrelated product sharing its prefix.
    /// <summary>Сопоставляет имя продукта в реестре точно либо с числовым суффиксом версии, исключая вспомогательные пакеты.</summary>
    public static bool MatchesRegistryName(string? actual,string product){
        if(string.IsNullOrWhiteSpace(actual)||string.IsNullOrWhiteSpace(product))return false;
        actual=actual.Trim();
        if(actual.Equals(product,StringComparison.OrdinalIgnoreCase))return true;
        if(!actual.StartsWith(product+" ",StringComparison.OrdinalIgnoreCase))return false;
        var suffix=actual[(product.Length+1)..].Trim();
        return suffix.Length is >0 and <=40&&suffix.All(c=>c is >= '0' and <= '9'||c=='.')&&Version.TryParse(suffix,out _);
    }
    // Vendor catalogue supplies the minimum build of a G HUB release family, not a single exact build.
    /// <summary>Проверяет, отстаёт ли установленная версия G HUB от минимальной сборки семейства из каталога.</summary>
    public static bool GHubUpdateAvailable(Version? installed,Version? minimum)=>GHubFamily(installed?.ToString(),minimum?.ToString())<0;
    static int? GHubFamily(string? installed,string? minimum){
        if(!Version.TryParse(installed,out var a)||!Version.TryParse(minimum,out var b)||a.Build<0||b.Build<0||a.Major<2000||b.Major<2000||a.Minor is <1 or >12||b.Minor is <1 or >12)return null;
        var family=a.Major.CompareTo(b.Major);if(family==0)family=a.Minor.CompareTo(b.Minor);
        if(family!=0)return family;
        return a.Build>=b.Build?0:-1;
    }
    static bool SteamBuild(string? v)=>v is {Length:10}&&v.All(c=>c is >= '0' and <= '9');
    /// <summary>Выбирает применимый источник версии и формирует статус с учётом возраста описи и надёжности признаков установки.</summary>
    public static SoftwareAssessment Assess(InstalledComponent item,DateTimeOffset at,IReadOnlyDictionary<string,string> baselines,IReadOnlyCollection<SoftwareReference> references,DateTimeOffset now){
        var stale=now-at>TimeSpan.FromHours(1)||at-now>TimeSpan.FromMinutes(5);
        var reference=references.Where(x=>x.Key==item.Key&&now-x.CheckedAt<TimeSpan.FromHours(12)&&x.CheckedAt<=now).OrderByDescending(x=>x.CheckedAt).FirstOrDefault();
        var vendor=reference!=null&&!string.IsNullOrWhiteSpace(reference.Version)?reference:null;
        string? available=null,source=null,url=null;int? cmp=null;bool tag=false;
        if(LauncherKeys.Contains(item.Key)||IsAdditionalLauncher(item.Key)){
            if(item.Key=="steam"&&item.Evidence=="Steam client manifest"&&SteamBuild(item.Version)&&SteamBuild(vendor?.Version)){available=vendor!.Version;cmp=string.CompareOrdinal(item.Version,available);}
            if(item.Key=="epic"&&item.Evidence=="Epic Preview registry"&&item.Version?.StartsWith("0.")==true&&vendor?.Version.StartsWith("0.")==true){available=vendor.Version;cmp=Compare(item.Version,available);}
            if(available!=null){source="catalog";url=vendor?.Source;}
        }else if(!string.IsNullOrWhiteSpace(item.Available)){available=item.Available;source="device-catalog";cmp=Compare(item.Version,available);}
        else if(baselines.TryGetValue(item.Key,out var baseline)){available=baseline;source="baseline";cmp=Compare(item.Version,available);}
        else if(vendor!=null&&(item.Key!="zapret"||item.Evidence?.Contains("Flowseal",StringComparison.Ordinal)==true)){
            available=vendor.Version;source="catalog";url=vendor.Source;
            if(item.Key=="zapret"){tag=true;cmp=string.Equals(item.Version,available,StringComparison.Ordinal)?0:null;}else cmp=item.Key=="ghub"?GHubFamily(item.Version,available):Compare(item.Version,available);
        }
        if(url==null&&source==null&&reference!=null&&Uri.TryCreate(reference.Source,UriKind.Absolute,out var manual)&&manual.Scheme=="https"&&string.IsNullOrEmpty(manual.UserInfo))url=reference.Source;
        string state,label;
        if(stale){state="stale";label="Данные устарели · повторите проверку";}
        else if(item.State=="not-detected"){state="missing";label="Не обнаружено · проверить наличие";}
        else if(item.State!="installed"){state="unknown";label="Наличие не определено";}
        else if(cmp==null){state="review";label=tag?"Релиз Flowseal отличается · проверить":"Актуальность не подтверждена";}
        else if(cmp<0){state="update";label="Требуется обновление";}
        else if(cmp>0){state="newer";label="Версия новее эталона/каталога · проверить канал";}
        else if(item.Key=="ghub"&&source=="catalog"){state="review";label="Сборка из каталога · проверьте обновления в G HUB";}
        else{state="current";label=source=="baseline"?"Соответствует эталону сервера":"Совпадает с каталогом";}
        return new(item.Key,state,label,available,source,url,stale);
    }
    /// <summary>Проверяет правила распознавания названий, приоритеты источников и сравнение версий разных продуктов.</summary>
    public static bool SelfTest(){
        var now=DateTimeOffset.UtcNow;var refs=new[]{new SoftwareReference("steam","1234567891","https://example.invalid",now,""),new SoftwareReference("epic","0.1.2","https://example.invalid",now,""),new SoftwareReference("zapret","v1.2","https://example.invalid",now,""),new SoftwareReference("ghub","2026.4.100000","https://example.invalid",now,""),new SoftwareReference("riot","","https://example.invalid",now,"")};
        var baselines=new Dictionary<string,string>{{"msi","2.0.0"}};
        SoftwareAssessment A(string k,string v,string e="",string state="installed",DateTimeOffset? at=null)=>Assess(new(k,state,v,null,null,e),at??now,baselines,refs,now);
        return MatchesRegistryName("MSI Center","MSI Center")&&!MatchesRegistryName("MSI Center SDK","MSI Center")&&!MatchesRegistryName("NVIDIA App Installer","NVIDIA App")&&MatchesRegistryName("NVIDIA Graphics Driver 580.88","NVIDIA Graphics Driver")&&A("ghub","2026.4.100200").State=="review"&&A("ghub","2026.4.100000.0").State=="review"&&A("ghub","2026.4.99999").State=="update"&&A("ghub","2026.5.100000").State=="newer"&&A("ghub","2026.4").State=="review"&&A("ea-app","2.0").State=="review"&&A("ubisoft","2.0").State=="review"&&A("gog","2.0").State=="review"&&A("riot","2.0").State=="review"&&A("riot","2.0").SourceUrl=="https://example.invalid"&&A("steam","1234567890","Steam client manifest").State=="update"&&A("steam","1234567890","exe").State=="review"&&A("epic","0.1.1","Epic Preview registry").State=="update"&&A("epic","0.1.1","Legacy").State=="review"&&A("msi","2.0").State=="current"&&A("msi","1.9").State=="update"&&A("msi","2.0",at:now.AddHours(-2)).State=="stale"&&A("msi","1.0",state:"not-detected").State=="missing"&&A("zapret","v1.2","Flowseal").State=="current"&&A("zapret","v1.2","unknown").State=="review";
    }
}
