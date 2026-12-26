using System.Text.Json;
using F5.Shared;
sealed class SoftwareStore(Database database){
    static readonly string[] Keys=["nvidia","ghub","msi","zapret","warp","fixnet","nvidia-app","signalrgb","fury-ctrl","openrgb"];
    static readonly string[] LauncherKeys=["steam","epic","riot","battlenet","tlauncher"];
    static bool ValidLauncherFields(InstalledComponent x)=>x!=null&&x.State is ("installed" or "not-detected" or "unknown")&&Text(x.Version)&&x.Available==null&&Text(x.Activity)&&Text(x.Evidence)&&LauncherLocation.Valid(x.InstallDrive)&&(x.InstallPath==null||LauncherLocation.PublicPath(x.InstallDrive,x.InstallPath))&&(!LauncherLocation.ObservedDrive(x.InstallDrive)||x.State=="installed");
    static bool ValidLauncher(InstalledComponent x)=>ValidLauncherFields(x)&&LauncherKeys.Contains(x.Key);
    static bool ValidAdditionalLaunchers(InstalledComponent[]? rows)=>rows==null||rows.Length==3&&rows.All(x=>ValidLauncherFields(x)&&SoftwareStatus.IsAdditionalLauncher(x.Key))&&rows.Select(x=>x.Key).Distinct().Count()==3;
    static bool ValidAntiCheats(AntiCheatObservation[]? rows)=>rows==null||rows.Length==AntiCheatCatalog.Count&&rows.All(x=>x!=null&&AntiCheatCatalog.IsKnownKey(x.Key)&&AntiCheatCatalog.IsKnownState(x.State))&&rows.Select(x=>x.Key).Distinct().Count()==AntiCheatCatalog.Count;
    public Dictionary<string,string> Baselines(){using var c=database.Open();using var cmd=Database.Command(c,null,"SELECT payload FROM settings WHERE id='software-baselines'");return cmd.ExecuteScalar() is string text?Database.Decode<Dictionary<string,string>>(text):new();}
    public void Set(Dictionary<string,string> req){if(req==null||req.Count>Keys.Length||req.Any(x=>!Keys.Contains(x.Key)||!Version.TryParse(x.Value,out _)||x.Value.Length>40))throw new InvalidDataException("Укажите числовую версию (например 1.2.3)");using var c=database.Open();using var t=c.BeginTransaction();Database.Put(c,t,"settings","software-baselines",Database.Json(req));t.Commit();}
    static void CheckId(string id){if(!Guid.TryParseExact(id,"N",out _))throw new InvalidDataException("Invalid ID");}
    static bool Text(string? s)=>s==null||s.Length<=256;
    public bool Write(string id,PcSoftware req){CheckId(id);if(!ValidAntiCheats(req.AntiCheats)||!ValidAdditionalLaunchers(req.AdditionalLaunchers)||(req.Launchers!=null&&(req.Launchers.Length!=5||!req.Launchers.All(ValidLauncher)||req.Launchers.Select(x=>x.Key).Distinct().Count()!=5))||req.Components is not {Length:>=6 and <=10}||req.Components.Any(x=>x==null||!Keys.Contains(x.Key)||x.State is not ("installed" or "not-detected" or "unknown")||!Text(x.Version)||!Text(x.Available)||!Text(x.Activity)||!Text(x.Evidence)||x.InstallDrive!=null||x.InstallPath!=null)||req.Components.Select(x=>x.Key).Distinct().Count()!=req.Components.Length||!Keys.Take(6).All(k=>req.Components.Any(x=>x.Key==k))||req.Games is not {Length:<=1000}||req.Games.Any(x=>x==null||!Text(x.Name)||!Text(x.Launcher)||!Text(x.Drive)||(!GameManifestIdentity.Valid(x)||!GameEvidence.Valid(x)))||req.Notes is not {Length:<=20}||!req.Notes.All(Text))return false;using var c=database.Open();using var t=c.BeginTransaction();Database.Put(c,t,"software",id,Database.Json(req with{At=DateTimeOffset.UtcNow}));t.Commit();return true;}
    internal PcSoftware? ReadSample(string id){
        CheckId(id);using var c=database.Open();
        using var cmd=Database.Command(c,null,"SELECT payload FROM software WHERE id=$id",("$id",id));
        return cmd.ExecuteScalar() is string json?Database.Decode<PcSoftware>(json):null;
    }
    internal GameInventoryCatalog.Catalog ReadGameCatalog(AgentView[] stations,string? query,int page,int size,DateTimeOffset now){
        var ids=stations.Select(s=>s.Id).ToHashSet(StringComparer.Ordinal);
        // Read a single snapshot of the software table; do not invoke per-PC diagnostic or vendor queries.
        using var c=database.Open();
        using var cmd=Database.Command(c,null,"SELECT id,payload FROM software");
        using var reader=cmd.ExecuteReader();
        var samples=new Dictionary<string,PcSoftware>(StringComparer.Ordinal);
        while(reader.Read()){
            var id=reader.GetString(0);
            if(ids.Contains(id))samples[id]=Database.Decode<PcSoftware>(reader.GetString(1));
        }
        return GameInventoryCatalog.Build(stations.Select(s=>(s,samples.GetValueOrDefault(s.Id))),query,page,size,now);
    }

    private (PcSoftware? Sample,Dictionary<string,string> Baselines,SoftwareAssessment[] Assessments)
        ReadVersionInputs(string id,VendorVersion[] catalog,DateTimeOffset now)
    {
        CheckId(id);
        using var c=database.Open();
        using var cmd=Database.Command(c,null,"SELECT payload FROM software WHERE id=$id",("$id",id));
        var sample=cmd.ExecuteScalar() is string text?Database.Decode<PcSoftware>(text):null;
        var baselines=Baselines();
        var refs=catalog.Select(x=>new SoftwareReference(x.Key,x.Version,x.Source,x.CheckedAt,x.Note)).ToArray();
        var assessments=sample==null?Array.Empty<SoftwareAssessment>():sample.Components.Concat(sample.Launchers??[]).Concat(sample.AdditionalLaunchers??[])
            .Select(x=>SoftwareStatus.Assess(x,sample.At,baselines,refs,now)).ToArray();
        return (sample,baselines,assessments);
    }

    /// <summary>Возвращает только измерение ПО и оценки версий, без вычисления дополнительных представлений.</summary>
    internal (PcSoftware? Sample,SoftwareAssessment[] Assessments) ReadAssessments(string id,VendorVersion[] catalog,DateTimeOffset now)
    {
        var input=ReadVersionInputs(id,catalog,now);
        return (input.Sample,input.Assessments);
    }

    /// <summary>Возвращает полное представление ПО станции с диагностикой игр и рекомендациями RGB.</summary>
    public object Read(string id,VendorVersion[] catalog,Snapshot? snapshot=null)
    {
        var now=DateTimeOffset.UtcNow;
        var (sample,baselines,assessments)=ReadVersionInputs(id,catalog,now);
        using var c=database.Open();
        using var h=Database.Command(c,null,"SELECT payload FROM hardware_latest WHERE id=$id",("$id",id));
        HardwareReading? hw=h.ExecuteScalar() is string json?Database.Decode<HardwareReading>(json):null;
        return new {sample,baselines,catalog,assessments,repairGuides=GameRepairCatalog.Read(),repairPreconditions=GameRepairCatalog.Preconditions,repairCompletion=GameRepairCatalog.Completion,gameDiagnostics=GameDiagnostics.Assess(sample,now),rgbRecommendations=RgbRecommendation.Assess(sample,snapshot,hw,now)};
    }
}
