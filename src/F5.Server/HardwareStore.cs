using System.Text.Json;
using F5.Shared;
sealed class HardwareStore(Database database) {
    static bool Text(string? s)=>s==null||s.Length<=256;
    static bool Range(double? v,double min,double max)=>v==null||(double.IsFinite(v.Value)&&v>=min&&v<=max);
    internal static bool ManageabilityValid(ManageabilityHints? h)=>h==null||h.LmsState is ("unknown" or "not-detected" or "running" or "stopped" or "other");
    public static bool Valid(HardwareSample s)=>Text(s.Cpu)&&Text(s.Board)&&Text(s.Bios)&&Text(s.Windows)&&Range(s.CpuLoad,0,100)&&Range(s.CpuTemperature,-20,150)
        &&(s.RamTotal==null||s.RamTotal>0)&&(s.RamFree==null||(s.RamFree>=0&&(s.RamTotal==null||s.RamFree<=s.RamTotal)))
        &&s.Gpus is {Length:<=16}&&s.Gpus.All(g=>g!=null&&Text(g.Name)&&Text(g.Driver)&&Text(g.Bus)&&Range(g.Temperature,-20,150)&&Range(g.Load,0,100)&&Range(g.UsedMiB,0,1048576)&&Range(g.TotalMiB,0,1048576))
        &&s.Disks is {Length:<=16}&&s.Disks.All(d=>d!=null&&Text(d.Name)&&Text(d.Health)&&Range(d.Temperature,-20,150)&&Range(d.Wear,0,100))
        &&s.Volumes is {Length:<=32}&&s.Volumes.All(v=>v!=null&&Text(v.Name)&&v.Total>0&&v.Free>=0&&v.Free<=v.Total)
        &&(s.Monitors==null||s.Monitors.Length<=16&&s.Monitors.All(m=>m!=null&&Text(m.Model)&&Text(m.Code)&&!string.IsNullOrWhiteSpace(m.Model)&&!string.IsNullOrWhiteSpace(m.Code)))
        &&EventHealthPolicy.Valid(s.EventHealth,DateTimeOffset.UtcNow)
        &&(s.WiredAdapters==null||s.WiredAdapters.Length<=16&&s.WiredAdapters.All(n=>n!=null&&Text(n.Name)&&!string.IsNullOrWhiteSpace(n.Name)&&n.Mac is {Length:17}&&PowerControl.Mac(n.Mac)!=null))
        &&ManageabilityValid(s.Manageability)
        &&StationPreparation.Valid(s.Preparation)&&StationPreparation.Valid(s.PreparationRecheck)
        &&s.Warnings is {Length:<=32}&&s.Warnings.All(Text)
        &&(s.Software==null||(s.Software.Length<=32&&s.Software.All(x=>x!=null&&Text(x.Name)&&Text(x.Version))))
        &&(s.Processes==null||(s.Processes.Length<=256&&s.Processes.All(x=>x!=null&&Text(x.Name)&&x.Count is >0 and <=10000)));
    static void CheckId(string id){if(!Guid.TryParseExact(id,"N",out _))throw new InvalidDataException("Invalid ID");}
    internal static StationInventory? Inventory(AgentView a)=>a.Snapshot is {} s?new(s.InventoryAt,s.Devices,s.Displays??[],a.Online,s.InventoryError):null;
    static string BaselineKey(string id)=>"peripheral-baseline:"+id;
    static readonly HashSet<string> TrackedClasses=new(StringComparer.OrdinalIgnoreCase){"Keyboard","Mouse","Monitor","Display","AudioEndpoint"};
    static PeripheralModel[]? Models(StationInventory? inv,DateTimeOffset now){
        if(inv is not {Online:true,Error:null,At:{ } at}||at>now.AddMinutes(1)||now-at>TimeSpan.FromMinutes(15)||inv.Devices.Length>=500)return null;
        var models=inv.Devices.Where(d=>TrackedClasses.Contains(d.Class)&&!string.IsNullOrWhiteSpace(d.Name)).Select(d=>new PeripheralModel(d.Class.Trim().ToUpperInvariant(),d.Name.Trim())).DistinctBy(d=>(d.Class,d.Name.ToUpperInvariant())).OrderBy(d=>d.Class,StringComparer.Ordinal).ThenBy(d=>d.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        return models.Length==0?null:models;
    }
    static string ModelKey(PeripheralModel m)=>m.Class+"\u001f"+m.Name.ToUpperInvariant();
    static PeripheralComparison Compare(PeripheralBaseline? baseline,StationInventory? inv,DateTimeOffset now){
        if(baseline==null)return new("not-configured",null,inv?.At,[],[],[]);
        var current=Models(inv,now);
        if(current==null)return new("unknown",baseline.CapturedAt,inv?.At,baseline.Models,[],[]);
        var expected=baseline.Models.Select(ModelKey).ToHashSet(StringComparer.Ordinal);
        var actual=current.Select(ModelKey).ToHashSet(StringComparer.Ordinal);
        var missing=baseline.Models.Where(m=>!actual.Contains(ModelKey(m))).ToArray();
        var added=current.Where(m=>!expected.Contains(ModelKey(m))).ToArray();
        return new(missing.Length+added.Length==0?"match":"changed",baseline.CapturedAt,inv?.At,baseline.Models,missing,added);
    }
    PeripheralComparison Compare(string id,StationInventory? inv,DateTimeOffset now){
        using var c=database.Open();return Compare(EquipmentHistory.Read<PeripheralBaseline>(c,null,BaselineKey(id)),inv,now);
    }
    public void ObservePeripherals(string id,StationInventory? inv){
        var now=DateTimeOffset.UtcNow;
        if(Models(inv,now)==null)return;
        using var c=database.Open();using var t=c.BeginTransaction();
        var baseline=EquipmentHistory.Read<PeripheralBaseline>(c,t,BaselineKey(id));
        if(baseline==null||inv!.At!.Value<=baseline.InventoryAt)return;
        var comparison=Compare(baseline,inv,now);
        var details=comparison.Missing.Select(m=>"− "+m.Class+": "+m.Name).Concat(comparison.Added.Select(m=>"+ "+m.Class+": "+m.Name)).ToArray();
        EquipmentHistory.Observe(c,t,id,"peripheral",comparison.State,details,inv.At.Value,now);
        t.Commit();
    }
    public bool CapturePeripheralBaseline(AgentView a,DateTimeOffset expected){
        var now=DateTimeOffset.UtcNow;var inv=Inventory(a);var models=Models(inv,now);
        if(models==null||inv?.At!=expected)return false;
        using var c=database.Open();using var t=c.BeginTransaction();
        using(var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",a.Id)))if(check.ExecuteScalar()==null)return false;
        Database.Put(c,t,"settings",BaselineKey(a.Id),Database.Json(new PeripheralBaseline(now,expected,models)));EquipmentHistory.Reset(c,t,a.Id,"peripheral",expected,now);t.Commit();return true;
    }
    static string ComponentKey(string id)=>"component-baseline:"+id;
    ComponentComparison CompareComponents(AgentView a,HardwareReading? reading,DateTimeOffset now){
        using var c=database.Open();using var cmd=Database.Command(c,null,"SELECT payload FROM settings WHERE id=$id",("$id",ComponentKey(a.Id)));
        var baseline=cmd.ExecuteScalar() is string json?Database.Decode<ComponentBaseline>(json):null;
        return ComponentInventory.Compare(baseline,reading,a.ServiceOnline,now);
    }
    public bool CaptureComponentBaseline(AgentView a,DateTimeOffset expected){
        if(!a.ServiceOnline)return false;
        using var c=database.Open();using var t=c.BeginTransaction();
        using(var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",a.Id)))if(check.ExecuteScalar()==null)return false;
        HardwareReading? reading=null;
        using(var cmd=Database.Command(c,t,"SELECT payload FROM hardware_latest WHERE id=$id",("$id",a.Id)))if(cmd.ExecuteScalar() is string json)reading=Database.Decode<HardwareReading>(json);
        var now=DateTimeOffset.UtcNow;var models=ComponentInventory.Models(reading,true,now);
        if(reading?.At!=expected||models.Length!=ComponentInventory.Keys.Length)return false;
        Database.Put(c,t,"settings",ComponentKey(a.Id),Database.Json(new ComponentBaseline(now,expected,models)));EquipmentHistory.Reset(c,t,a.Id,"components",expected,now);t.Commit();return true;
    }
    /// <summary>Актуальная диагностика станции без чтения 24-часовой истории.</summary>
    internal HardwareView ReadRecommendationInput(AgentView a,DateTimeOffset now){
        using var c=database.Open();using var cmd=Database.Command(c,null,"SELECT payload FROM hardware_latest WHERE id=$id",("$id",a.Id));
        var reading=cmd.ExecuteScalar() is string json?Database.Decode<HardwareReading>(json):null;var inv=Inventory(a);
        return new(reading,[],inv,HealthAssessment.Evaluate(reading,inv,now,a.Jobs),Compare(a.Id,inv,now),CompareComponents(a,reading,now));
    }
    public HardwareView ReadStation(AgentView a){var data=Read(a.Id);var inv=Inventory(a);var now=DateTimeOffset.UtcNow;return data with{Inventory=inv,Health=HealthAssessment.Evaluate(data.Latest,inv,now,a.Jobs),PeripheralBaseline=Compare(a.Id,inv,now),ComponentBaseline=CompareComponents(a,data.Latest,now),EquipmentHistory=ReadEquipmentHistory(a.Id),RestartHistory=ReadRestartHistory(a,now)};}
    internal sealed record FleetRestartRow(string StationId,string StationName,RestartEvidenceView Detail);
    internal sealed record FleetRestartReport(FleetRestartRow[] Rows,int Total,int Limit,int Offset,DateTimeOffset From);
    /// <summary>Сводка зарегистрированных станций без загрузки истории аппаратной телеметрии.</summary>
    internal FleetRestartReport ReadFleetRestarts(AgentView[] agents,int days,int limit,int offset,int? eventId,string? origin,DateTimeOffset now){
        var from=now.AddDays(-Math.Clamp(days,1,7));
        limit=Math.Clamp(limit,1,200);offset=Math.Max(0,offset);
        var rows=new List<FleetRestartRow>();
        using var c=database.Open();using var t=c.BeginTransaction(deferred:true);
        foreach(var chunk in agents.Chunk(100)){
            var byKey=chunk.ToDictionary(a=>RestartEvidencePolicy.Key(a.Id),StringComparer.Ordinal);
            var args=byKey.Keys.Select((k,i)=>(Name:"$key"+i,Value:(object?)k)).ToArray();
            using var cmd=Database.Command(c,t,"SELECT id,payload FROM settings WHERE id IN ("+string.Join(",",args.Select(x=>x.Name))+")",args);
            using var r=cmd.ExecuteReader();
            while(r.Read()){
                var a=byKey[r.GetString(0)];
                foreach(var e in Database.Decode<RestartEvidence[]>(r.GetString(1))){
                    if(e.At<from||e.At>now.AddMinutes(2)||eventId!=null&&e.EventId!=eventId)continue;
                    var detail=RestartEvidencePolicy.Project(e,a.Jobs);
                    if(origin!=null&&(origin=="unknown"?detail.Origin!=null:detail.Origin!=origin))continue;
                    rows.Add(new(a.Id,a.Name,detail));
                }
            }
        }
        var page=rows.OrderByDescending(x=>x.Detail.Evidence.At).ThenBy(x=>x.StationId,StringComparer.Ordinal).ThenByDescending(x=>x.Detail.Evidence.RecordId).Skip(offset).Take(limit).ToArray();
        var histories=page.Select(x=>x.StationId).Distinct(StringComparer.Ordinal).ToDictionary(id=>id,id=>SmartShellSessionHistory.Read(c,t,id),StringComparer.Ordinal);
        page=page.Select(x=>x with{Detail=x.Detail with{SessionObservation=SmartShellSessionHistory.Match(histories[x.StationId],x.Detail.Evidence.At)}}).ToArray();
        t.Commit();
        return new(page,rows.Count,limit,offset,from);
    }
    /// <summary>Сохраняет отдельный пакет событий вне цикла телеметрии; одинаковые записи не дублируются.</summary>
    internal bool AppendRestartEvidence(string id,RestartEvidenceBatch batch){
        CheckId(id);var now=DateTimeOffset.UtcNow;
        using var c=database.Open();using var t=c.BeginTransaction();
        using(var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",id)))if(check.ExecuteScalar()==null)return false;
        var key=RestartEvidencePolicy.Key(id);
        var prior=EquipmentHistory.Read<RestartEvidence[]>(c,t,key)??[];
        var merged=RestartEvidencePolicy.Merge(prior,batch.Events,now);
        if(!prior.SequenceEqual(merged))Database.Put(c,t,"settings",key,Database.Json(merged));
        t.Commit();return true;
    }
    RestartEvidenceView[] ReadRestartHistory(AgentView a,DateTimeOffset now){
        using var c=database.Open();
        var rows=EquipmentHistory.Read<RestartEvidence[]>(c,null,RestartEvidencePolicy.Key(a.Id))??[];
        var sessions=SmartShellSessionHistory.Read(c,null,a.Id);
        return rows.Where(e=>e.At>=now.AddDays(-7)).Select(e=>RestartEvidencePolicy.Project(e,a.Jobs) with{SessionObservation=SmartShellSessionHistory.Match(sessions,e.At)}).ToArray();
    }
    EquipmentHistoryEvent[] ReadEquipmentHistory(string id){
        using var c=database.Open();return EquipmentHistory.Read<EquipmentHistoryState>(c,null,EquipmentHistory.Key(id))?.Events??[];
    }
    internal AgentView[] WithHealth(AgentView[] agents){
        if(agents.Length==0)return agents;
        var latest=new Dictionary<string,HardwareReading>(StringComparer.Ordinal);var peripheral=new Dictionary<string,PeripheralBaseline>(StringComparer.Ordinal);var components=new Dictionary<string,ComponentBaseline>(StringComparer.Ordinal);var now=DateTimeOffset.UtcNow;
        using var c=database.Open();using var t=c.BeginTransaction(deferred:true);
        foreach(var chunk in agents.Chunk(100)){
            var args=chunk.Select((a,i)=>(Name:"$id"+i,Value:(object?)a.Id)).ToArray();
            using var cmd=Database.Command(c,t,"SELECT id,payload FROM hardware_latest WHERE id IN ("+string.Join(",",args.Select(x=>x.Name))+")",args);
            using(var r=cmd.ExecuteReader())while(r.Read())latest[r.GetString(0)]=Database.Decode<HardwareReading>(r.GetString(1));
            var keys=chunk.SelectMany(a=>new[]{BaselineKey(a.Id),ComponentKey(a.Id)}).Select((k,i)=>(Name:"$key"+i,Value:(object?)k)).ToArray();
            using var baselineCmd=Database.Command(c,t,"SELECT id,payload FROM settings WHERE id IN ("+string.Join(",",keys.Select(x=>x.Name))+")",keys);
            using var b=baselineCmd.ExecuteReader();while(b.Read()){
                var key=b.GetString(0);var payload=b.GetString(1);
                if(key.StartsWith("peripheral-baseline:",StringComparison.Ordinal))peripheral[key]=Database.Decode<PeripheralBaseline>(payload);
                else components[key]=Database.Decode<ComponentBaseline>(payload);
            }
        }
        t.Commit();
        return agents.Select(a=>{
            latest.TryGetValue(a.Id,out var reading);var inv=Inventory(a);var h=HealthAssessment.Evaluate(reading,inv,now,a.Jobs);
            peripheral.TryGetValue(BaselineKey(a.Id),out var pb);components.TryGetValue(ComponentKey(a.Id),out var cb);
            var p=Compare(pb,inv,now);var m=ComponentInventory.Compare(cb,reading,a.ServiceOnline,now);
            EquipmentCategory[] categories=[new("peripheral",p.State),..ComponentInventory.Keys.Select(k=>new EquipmentCategory(k,m.Categories.FirstOrDefault(x=>x.Key==k)?.State??"not-configured"))];
            return a with{Health=new(h.Score,h.Coverage,h.State,reading?.At),Equipment=Summarize(categories)};
        }).ToArray();
    }
    internal static EquipmentSummary Summarize(EquipmentCategory[] categories){
        var state=categories.Any(x=>x.State=="changed")?"changed":categories.All(x=>x.State=="not-configured")?"not-configured":categories.Any(x=>x.State=="unknown")?"unknown":categories.Any(x=>x.State=="not-configured")?"partial":categories.All(x=>x.State=="match")?"match":"unknown";
        return new(state,categories);
    }
    internal static void EquipmentSummaryTest(){
        EquipmentSummary S(params string[] states)=>Summarize(states.Select((s,i)=>new EquipmentCategory(i.ToString(),s)).ToArray());
        if(S("match","match").State!="match"||S("match","not-configured").State!="partial"||S("not-configured","not-configured").State!="not-configured"||S("unknown","match").State!="unknown"||S("changed","unknown","not-configured").State!="changed")throw new Exception("Equipment fleet state failed");
        if(!ManageabilityValid(null)||!ManageabilityValid(new(null,"unknown"))||
            !ManageabilityValid(new(false,"not-detected"))||!ManageabilityValid(new(true,"running"))||
            !ManageabilityValid(new(true,"stopped"))||!ManageabilityValid(new(null,"other"))||
            ManageabilityValid(new(true,"amt-ready"))||ManageabilityValid(new(null,null!)))throw new Exception("Invalid manageability hints");
        Console.WriteLine("PASS: equipment summary and bounded AMT discovery hints");
    }
    public HardwareView Read(string id){CheckId(id);using var c=database.Open();using var t=c.BeginTransaction(deferred:true);HardwareReading? latest=null;
        using(var cmd=Database.Command(c,t,"SELECT payload FROM hardware_latest WHERE id=$id",("$id",id)))if(cmd.ExecuteScalar() is string text)latest=Database.Decode<HardwareReading>(text);
        var history=new List<HardwarePoint>();using(var cmd=Database.Command(c,t,"SELECT payload FROM hardware_points WHERE id=$id AND at>=$cut ORDER BY at DESC LIMIT 1440",("$id",id),("$cut",Database.Time(DateTimeOffset.UtcNow.AddHours(-24)))))using(var r=cmd.ExecuteReader())while(r.Read())history.Add(Database.Decode<HardwarePoint>(r.GetString(0)));t.Commit();history.Reverse();return new(latest,history.ToArray());}
    public bool Append(string id,HardwareSample s,StationInventory? inventory=null,Job[]? jobs=null,string? sshSource=null,SshProfile? sshPolicy=null){CheckId(id);using var c=database.Open();using var t=c.BeginTransaction();var now=DateTimeOffset.UtcNow;
        using(var cmd=Database.Command(c,t,"SELECT at FROM hardware_latest WHERE id=$id",("$id",id)))if(cmd.ExecuteScalar() is long last&&Database.Time(now)-last<45000)return false;
        double? ram=s.RamTotal is >0&&s.RamFree is {} free?100.0*(s.RamTotal.Value-free)/s.RamTotal.Value:null;
        var h=HealthAssessment.Evaluate(new(now,s),inventory,now,jobs);
        var point=new HardwarePoint(now,s.CpuLoad,s.FreshDetail==false?null:s.CpuTemperature,ram,s.Gpus.Select(g=>g.Load).DefaultIfEmpty().Max(),s.Gpus.Select(g=>g.Temperature).DefaultIfEmpty().Max(),h.Score,h.Coverage,2);
        var baseline=EquipmentHistory.Read<ComponentBaseline>(c,t,ComponentKey(id));
        if(baseline!=null){
            var cmp=ComponentInventory.Compare(baseline,new(now,s),true,now);
            EquipmentHistory.ObserveBatch(c,t,id,cmp.Categories.Select(category=>("components:"+category.Key,category.State,category.Expected.Select(v=>"− "+v).Concat(category.Current.Select(v=>"+ "+v)).ToArray())),now,now);
        }
        if(s.EventHealth?.RestartEvents is {} restartRows){
            var key=RestartEvidencePolicy.Key(id);
            var prior=EquipmentHistory.Read<RestartEvidence[]>(c,t,key)??[];
            var merged=RestartEvidencePolicy.Merge(prior,restartRows,now);
            Database.Put(c,t,"settings",key,Database.Json(merged));
        }
        if(sshSource!=null)StationSshTrust.Observe(c,t,id,sshSource,s.PreparationRecheck??s.Preparation,sshPolicy,now,initial:s.PreparationRecheck==null);
        Database.PutLatest(c,t,id,new(now,s));Database.InsertPoint(c,t,id,point);Database.TrimPoints(c,t,id,Database.Time(now.AddHours(-24)));t.Commit();return true;
    }
}
