using System.Text.Json;
using F5.Shared;
sealed class HardwareStore(Database database) {
    static bool Text(string? s)=>s==null||s.Length<=256;
    static bool Range(double? v,double min,double max)=>v==null||(double.IsFinite(v.Value)&&v>=min&&v<=max);
    internal static bool ManageabilityValid(ManageabilityHints? h)=>h==null||h.LmsState is ("unknown" or "not-detected" or "running" or "stopped" or "other");
    public static bool Valid(HardwareSample s)=>Text(s.Cpu)&&Text(s.Board)&&Text(s.Bios)&&Text(s.Windows)&&Range(s.CpuLoad,0,100)&&Range(s.CpuTemperature,-20,150)
        &&(s.RamTotal==null||s.RamTotal>0)&&(s.RamFree==null||(s.RamFree>=0&&(s.RamTotal==null||s.RamFree<=s.RamTotal)))
        &&s.Gpus is {Length:<=16}&&s.Gpus.All(g=>g!=null&&Text(g.Name)&&Text(g.Driver)&&Text(g.Bus)&&Range(g.Temperature,-20,150)&&Range(g.Load,0,100)&&Range(g.UsedMiB,0,1048576)&&Range(g.TotalMiB,0,1048576))
        &&s.Disks is {Length:<=16}&&s.Disks.All(d=>d!=null&&Text(d.Name)&&Text(d.Health)&&Range(d.Temperature,-20,150)&&Range(d.Wear,0,100)&&(d.PowerOnHours==null||d.PowerOnHours is >=0 and <=10000000))
        &&s.Volumes is {Length:<=32}&&s.Volumes.All(v=>v!=null&&Text(v.Name)&&v.Total>0&&v.Free>=0&&v.Free<=v.Total)
        &&(s.Monitors==null||s.Monitors.Length<=16&&s.Monitors.All(m=>m!=null&&Text(m.Model)&&Text(m.Code)&&!string.IsNullOrWhiteSpace(m.Model)&&!string.IsNullOrWhiteSpace(m.Code)&&SeatPreferences.ValidSize(m)))
        &&(s.UptimeSeconds==null||s.UptimeSeconds is >=0 and <=3155760000L)
        &&ConfigurationProfiles.Valid(s.Configuration)
        &&AutomaticPassport.Valid(s.Parts)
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
        using var c=database.Open();
        var baseline=EquipmentHistory.Read<PeripheralBaseline>(c,null,BaselineKey(id));
        var state=EquipmentHistory.Read<PeripheralConfirmation.State>(c,null,PeripheralConfirmation.Key(id));
        return PeripheralConfirmation.Project(Compare(baseline,inv,now),state);
    }
    public void ObservePeripherals(string id,StationInventory? inv){
        var now=DateTimeOffset.UtcNow;
        using var c=database.Open();using var t=c.BeginTransaction();
        using(var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",id)))if(check.ExecuteScalar()==null)return;
        var state=EquipmentHistory.Read<PeripheralConfirmation.State>(c,t,PeripheralConfirmation.Key(id));
        if(Models(inv,now)==null){
            // A newer failed scan interrupts a candidate; a repeated heartbeat is not a new scan.
            if(state!=null&&inv?.At is {} badAt&&badAt>state.At&&badAt<=now.AddMinutes(1)){
                Database.Put(c,t,"settings",PeripheralConfirmation.Key(id),Database.Json(state with{At=badAt,Candidate=null}));
                t.Commit();
            }
            return;
        }
        var baseline=EquipmentHistory.Read<PeripheralBaseline>(c,t,BaselineKey(id));
        if(baseline==null){
            var observed=inv!.At!.Value;
            var detected=Models(inv,now)!;
            Database.Put(c,t,"settings",BaselineKey(id),Database.Json(new PeripheralBaseline(now,observed,detected)));
            EquipmentHistory.Reset(c,t,id,"peripheral",observed,now);
            Database.Put(c,t,"settings",PeripheralConfirmation.Key(id),Database.Json(PeripheralConfirmation.Initial(observed)));
            t.Commit();return;
        }
        if(inv!.At!.Value<=baseline.InventoryAt)return;
        var comparison=Compare(baseline,inv,now);
        var observedAt=inv.At.Value;
        var next=PeripheralConfirmation.Advance(state??PeripheralConfirmation.Initial(baseline.InventoryAt),comparison,observedAt);
        if(next==state)return;
        Database.Put(c,t,"settings",PeripheralConfirmation.Key(id),Database.Json(next));
        var confirmed=PeripheralConfirmation.Project(comparison,next);
        var details=confirmed.Missing.Select(m=>"− "+m.Class+": "+m.Name).Concat(confirmed.Added.Select(m=>"+ "+m.Class+": "+m.Name)).ToArray();
        EquipmentHistory.Observe(c,t,id,"peripheral",confirmed.State,details,observedAt,now);
        t.Commit();
    }
    public bool CapturePeripheralBaseline(AgentView a,DateTimeOffset expected){
        var now=DateTimeOffset.UtcNow;var inv=Inventory(a);var models=Models(inv,now);
        if(models==null||inv?.At!=expected)return false;
        using var c=database.Open();using var t=c.BeginTransaction();
        using(var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",a.Id)))if(check.ExecuteScalar()==null)return false;
        Database.Put(c,t,"settings",BaselineKey(a.Id),Database.Json(new PeripheralBaseline(now,expected,models)));EquipmentHistory.Reset(c,t,a.Id,"peripheral",expected,now);Database.Put(c,t,"settings",PeripheralConfirmation.Key(a.Id),Database.Json(PeripheralConfirmation.Initial(expected)));t.Commit();return true;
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
    internal HardwareReading? ReadLatest(string id){
        CheckId(id);using var c=database.Open();
        using var cmd=Database.Command(c,null,"SELECT payload FROM hardware_latest WHERE id=$id",("$id",id));
        return cmd.ExecuteScalar() is string json?Database.Decode<HardwareReading>(json):null;
    }
    internal HardwareView ReadRecommendationInput(AgentView a,DateTimeOffset now){
        using var c=database.Open();using var cmd=Database.Command(c,null,"SELECT payload FROM hardware_latest WHERE id=$id",("$id",a.Id));
        var reading=cmd.ExecuteScalar() is string json?Database.Decode<HardwareReading>(json):null;var inv=Inventory(a);
        return new(reading,[],inv,HealthAssessment.Evaluate(reading,inv,now,a.Jobs),Compare(a.Id,inv,now),CompareComponents(a,reading,now),Maintenance:MaintenanceTrends.Read(c,a,reading,now));
    }
    public HardwareView ReadStation(AgentView a){var data=Read(a.Id);var inv=Inventory(a);var now=DateTimeOffset.UtcNow;return data with{Inventory=inv,Health=HealthAssessment.Evaluate(data.Latest,inv,now,a.Jobs),PeripheralBaseline=Compare(a.Id,inv,now),ComponentBaseline=CompareComponents(a,data.Latest,now),EquipmentHistory=ReadEquipmentHistory(a.Id),Usage=ReadUsage(a.Id),Maintenance=ReadMaintenance(a,data.Latest,now),RestartHistory=ReadRestartHistory(a,now)};}
    MaintenanceReport ReadMaintenance(AgentView a,HardwareReading? latest,DateTimeOffset now){using var c=database.Open();return MaintenanceTrends.Read(c,a,latest,now);}
    EquipmentUsage? ReadUsage(string id){using var c=database.Open();return EquipmentHistory.Read<EquipmentRuntime.State>(c,null,EquipmentRuntime.Key(id))?.Usage;}
    internal sealed record FleetRestartRow(string StationId,string StationName,RestartEvidenceView Detail);
    internal sealed record RestartCoverage(int Stations,int Missing,int Stale,int Limited);
    internal sealed record FleetRestartReport(FleetRestartRow[] Rows,int Total,int Limit,int Offset,DateTimeOffset From,
        RestartCoverage? Coverage=null,int AffectedStations=0,int WmiRequests=0,int LinkedJobs=0);
    // Coverage uses the hardware probe's own time, not the heartbeat or the newest event.
    // An empty array from a current probe differs from a missing report.
    static RestartCoverage ReadCoverage(Microsoft.Data.Sqlite.SqliteConnection c,Microsoft.Data.Sqlite.SqliteTransaction t,
        AgentView[] agents,DateTimeOffset from,DateTimeOffset now){
        int missing=agents.Length,stale=0,limited=0;
        foreach(var chunk in agents.Chunk(100)){
            var args=chunk.Select((a,i)=>(Name:"$id"+i,Value:(object?)a.Id)).ToArray();
            using var cmd=Database.Command(c,t,
                "SELECT json_extract(payload,'$.Sample.EventHealth.At'),json_extract(payload,'$.Sample.EventHealth.Oldest'),"+
                "json_extract(payload,'$.Sample.EventHealth.RestartEventsCapped') FROM hardware_latest WHERE id IN ("+
                string.Join(",",args.Select(x=>x.Name))+")",args);
            using var reader=cmd.ExecuteReader();
            while(reader.Read()){
                if(reader.IsDBNull(0)||reader.IsDBNull(2))continue;
                missing--;
                var at=reader.GetDateTimeOffset(0);
                if(at<now.AddMinutes(-20)||at>now.AddMinutes(2))stale++;
                else if(reader.GetBoolean(2)||reader.IsDBNull(1)||reader.GetDateTimeOffset(1)>from)limited++;
            }
        }
        return new(agents.Length,missing,stale,limited);
    }
    /// <summary>Сводка зарегистрированных станций без загрузки истории аппаратной телеметрии.</summary>
    internal FleetRestartReport ReadFleetRestarts(AgentView[] agents,int days,int limit,int offset,int? eventId,string? origin,DateTimeOffset now,
        string? process=null,uint? reasonCode=null,bool includeCoverage=false){
        var from=now.AddDays(-Math.Clamp(days,1,7));
        limit=Math.Clamp(limit,1,200);offset=Math.Max(0,offset);
        var rows=new List<FleetRestartRow>();
        var affected=new HashSet<string>(StringComparer.Ordinal);
        int wmi=0,linked=0;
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
                    if(process!=null&&e.Process!=process&&e.WmiClientProcess!=process||reasonCode!=null&&e.ReasonCode!=reasonCode)continue;
                    var detail=RestartEvidencePolicy.Project(e,a.Jobs);
                    if(origin!=null&&(origin=="unknown"?detail.Origin!=null:detail.Origin!=origin))continue;
                    affected.Add(a.Id);
                    if(e.Process=="wmiprvse.exe")wmi++;
                    if(detail.JobState!=null)linked++;
                    rows.Add(new(a.Id,a.Name,detail));
                }
            }
        }
        var page=rows.OrderByDescending(x=>x.Detail.Evidence.At).ThenBy(x=>x.StationId,StringComparer.Ordinal).ThenByDescending(x=>x.Detail.Evidence.RecordId).Skip(offset).Take(limit).ToArray();
        var coverage=includeCoverage?ReadCoverage(c,t,agents,from,now):null;
        t.Commit();
        return new(page,rows.Count,limit,offset,from,coverage,affected.Count,wmi,linked);
    }
    /// <summary>Сохраняет отдельный пакет событий вне цикла телеметрии; одинаковые записи не дублируются.</summary>
    internal bool AppendRestartEvidence(string id,RestartEvidenceBatch batch){
        CheckId(id);var now=DateTimeOffset.UtcNow;
        using var c=database.Open();using var t=c.BeginTransaction();
        using(var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",id)))if(check.ExecuteScalar()==null)return false;
        var key=RestartEvidencePolicy.Key(id);
        var prior=EquipmentHistory.Read<RestartEvidence[]>(c,t,key)??[];
        var merged=RestartEvidenceRules.Merge(prior,batch.Events,now);
        if(!prior.SequenceEqual(merged))Database.Put(c,t,"settings",key,Database.Json(merged));
        t.Commit();return true;
    }
    RestartEvidenceView[] ReadRestartHistory(AgentView a,DateTimeOffset now){
        using var c=database.Open();
        var rows=EquipmentHistory.Read<RestartEvidence[]>(c,null,RestartEvidencePolicy.Key(a.Id))??[];
        return rows.Where(e=>e.At>=now.AddDays(-7)).Select(e=>RestartEvidencePolicy.Project(e,a.Jobs)).ToArray();
    }
    EquipmentHistoryEvent[] ReadEquipmentHistory(string id){
        using var c=database.Open();return EquipmentHistory.Read<EquipmentHistoryState>(c,null,EquipmentHistory.Key(id))?.Events??[];
    }
    // A single read transaction for the whole floor. Avoid loading full hardware
    // passports and 24 hours of history for every station on every refresh.
    internal object LiveLoad(AgentView[] agents){
        var now=DateTimeOffset.UtcNow;
        using var c=database.Open();
        using var transaction=c.BeginTransaction(deferred:true);
        using var command=Database.Command(c,transaction,
            "SELECT payload FROM hardware_points WHERE id=$id AND at BETWEEN $cut AND $now ORDER BY at DESC LIMIT 16",
            ("$id",""),("$cut",Database.Time(now.AddMinutes(-12))),("$now",Database.Time(now)));
        var stations=agents.Select(a=>{
            command.Parameters["$id"].Value=a.Id;
            using var reader=command.ExecuteReader();
            var history=new List<HardwarePoint>(16);
            while(reader.Read())history.Add(Database.Decode<HardwarePoint>(reader.GetString(0)));
            history.Reverse();
            return new{a.Id,a.Name,history};
        }).ToArray();
        transaction.Commit();
        return new{at=now,stations};
    }
    internal AgentView[] WithHealth(AgentView[] agents){
        if(agents.Length==0)return agents;
        var links=new Dictionary<string,PeripheralLinkReport>(StringComparer.Ordinal);
        var latest=new Dictionary<string,HardwareReading>(StringComparer.Ordinal);var peripheral=new Dictionary<string,PeripheralBaseline>(StringComparer.Ordinal);var components=new Dictionary<string,ComponentBaseline>(StringComparer.Ordinal);var confirmations=new Dictionary<string,PeripheralConfirmation.State>(StringComparer.Ordinal);var now=DateTimeOffset.UtcNow;
        using var c=database.Open();using var t=c.BeginTransaction(deferred:true);
        foreach(var chunk in agents.Chunk(100)){
            var args=chunk.Select((a,i)=>(Name:"$id"+i,Value:(object?)a.Id)).ToArray();
            using var cmd=Database.Command(c,t,"SELECT id,payload FROM hardware_latest WHERE id IN ("+string.Join(",",args.Select(x=>x.Name))+")",args);
            using(var r=cmd.ExecuteReader())while(r.Read())latest[r.GetString(0)]=Database.Decode<HardwareReading>(r.GetString(1));
            PeripheralPresenceStore.ReadLinks(c,t,chunk,now,links);
            var keys=chunk.SelectMany(a=>new[]{BaselineKey(a.Id),ComponentKey(a.Id),PeripheralConfirmation.Key(a.Id)}).Select((k,i)=>(Name:"$key"+i,Value:(object?)k)).ToArray();
            using var baselineCmd=Database.Command(c,t,"SELECT id,payload FROM settings WHERE id IN ("+string.Join(",",keys.Select(x=>x.Name))+")",keys);
            using var b=baselineCmd.ExecuteReader();while(b.Read()){
                var key=b.GetString(0);var payload=b.GetString(1);
                if(key.StartsWith("peripheral-baseline:",StringComparison.Ordinal))peripheral[key]=Database.Decode<PeripheralBaseline>(payload);
                else if(key.StartsWith("component-baseline:",StringComparison.Ordinal))components[key]=Database.Decode<ComponentBaseline>(payload);
                else confirmations[key]=Database.Decode<PeripheralConfirmation.State>(payload);
            }
        }
        t.Commit();
        return agents.Select(a=>{
            latest.TryGetValue(a.Id,out var reading);var inv=Inventory(a);var h=HealthAssessment.Evaluate(reading,inv,now,a.Jobs);
            peripheral.TryGetValue(BaselineKey(a.Id),out var pb);components.TryGetValue(ComponentKey(a.Id),out var cb);
            var p=PeripheralConfirmation.Project(Compare(pb,inv,now),confirmations.GetValueOrDefault(PeripheralConfirmation.Key(a.Id)));var m=ComponentInventory.Compare(cb,reading,a.ServiceOnline,now);
            EquipmentCategory[] categories=[new("peripheral",p.State),..ComponentInventory.Keys.Select(k=>new EquipmentCategory(k,m.Categories.FirstOrDefault(x=>x.Key==k)?.State??"not-configured"))];
            return a with{Health=new(h.Score,h.Coverage,h.State,reading?.At),Equipment=Summarize(categories),PeripheralLinks=links.GetValueOrDefault(a.Id)};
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
    internal FleetMaintenance.Page ReadFleetMaintenance(AgentView[] stations,string? status,string? query,int page,int size,DateTimeOffset now,string? stationId=null){
        var rows=new List<FleetMaintenance.Row>();
        using var c=database.Open();using var t=c.BeginTransaction(deferred:true);
        foreach(var chunk in stations.Chunk(100)){
            var ids=chunk.Select((a,i)=>(Name:"$id"+i,Value:(object?)a.Id)).ToArray();
            var latest=new Dictionary<string,HardwareReading>(StringComparer.Ordinal);
            using(var cmd=Database.Command(c,t,"SELECT id,payload FROM hardware_latest WHERE id IN ("+string.Join(",",ids.Select(x=>x.Name))+")",ids))
            using(var r=cmd.ExecuteReader())while(r.Read())latest[r.GetString(0)]=Database.Decode<HardwareReading>(r.GetString(1));
            var keys=chunk.SelectMany(a=>new[]{BaselineKey(a.Id),ComponentKey(a.Id),PeripheralConfirmation.Key(a.Id),MaintenanceTrends.Key(a.Id)}).Select((k,i)=>(Name:"$key"+i,Value:(object?)k)).ToArray();
            var values=new Dictionary<string,string>(StringComparer.Ordinal);
            using(var cmd=Database.Command(c,t,"SELECT id,payload FROM settings WHERE id IN ("+string.Join(",",keys.Select(x=>x.Name))+")",keys))
            using(var r=cmd.ExecuteReader())while(r.Read())values[r.GetString(0)]=r.GetString(1);
            T? Get<T>(string key) where T:class=>values.TryGetValue(key,out var json)?Database.Decode<T>(json):null;
            foreach(var a in chunk){
                var reading=latest.GetValueOrDefault(a.Id);var inv=Inventory(a);
                var peripheral=PeripheralConfirmation.Project(Compare(Get<PeripheralBaseline>(BaselineKey(a.Id)),inv,now),Get<PeripheralConfirmation.State>(PeripheralConfirmation.Key(a.Id)));
                var components=ComponentInventory.Compare(Get<ComponentBaseline>(ComponentKey(a.Id)),reading,a.ServiceOnline,now);
                var health=HealthAssessment.Evaluate(reading,inv,now,a.Jobs);
                var trends=MaintenanceTrends.Evaluate(Get<MaintenanceTrends.State>(MaintenanceTrends.Key(a.Id)),a,reading,now);
                rows.Add(FleetMaintenance.Build(a,new(reading,[],inv,health,peripheral,components,Maintenance:trends),now));
            }
        }
        t.Commit();
        return FleetMaintenance.Filter(rows,status,query,page,size,now,stationId);
    }
    internal ConfigurationProfiles.Page ReadConfigurationProfiles(AgentView[] stations,string? status,string? query,int page,int size,DateTimeOffset now,string? stationId=null){
        var readings=new Dictionary<string,HardwareReading>(StringComparer.Ordinal);
        using var c=database.Open();using var t=c.BeginTransaction(deferred:true);
        foreach(var chunk in stations.Chunk(100)){
            var ids=chunk.Select((a,i)=>(Name:"$id"+i,Value:(object?)a.Id)).ToArray();
            using var cmd=Database.Command(c,t,"SELECT id,payload FROM hardware_latest WHERE id IN ("+string.Join(",",ids.Select(x=>x.Name))+")",ids);
            using var r=cmd.ExecuteReader();while(r.Read())readings[r.GetString(0)]=Database.Decode<HardwareReading>(r.GetString(1));
        }
        t.Commit();
        return ConfigurationProfiles.Build(stations,readings,status,query,page,size,now,stationId);
    }
    internal FleetInventory.Page ReadCatalog(AgentView[] stations,string? category,string? query,string? manufacturer,bool freshOnly,int page,int size,DateTimeOffset now,string? stationId=null){
        var readings=new Dictionary<string,HardwareReading>(StringComparer.Ordinal);
        using var c=database.Open();using var t=c.BeginTransaction(deferred:true);
        foreach(var chunk in stations.Chunk(100)){
            var args=chunk.Select((a,i)=>(Name:"$id"+i,Value:(object?)a.Id)).ToArray();
            using var cmd=Database.Command(c,t,"SELECT id,payload FROM hardware_latest WHERE id IN ("+string.Join(",",args.Select(x=>x.Name))+")",args);
            using var r=cmd.ExecuteReader();while(r.Read())readings[r.GetString(0)]=Database.Decode<HardwareReading>(r.GetString(1));
        }
        t.Commit();
        return FleetInventory.Build(stations,readings,category,query,manufacturer,freshOnly,page,size,now,stationId);
    }
    internal SeatPreferences.Row[] ReadSeats(AgentView[] stations,DateTimeOffset now){
        using var c=database.Open();using var t=c.BeginTransaction(deferred:true);
        var readings=new Dictionary<string,HardwareReading>(StringComparer.Ordinal);
        foreach(var chunk in stations.Chunk(100)){
            var ids=chunk.Select((a,i)=>(Name:"$id"+i,Value:(object?)a.Id)).ToArray();
            using var cmd=Database.Command(c,t,"SELECT id,payload FROM hardware_latest WHERE id IN ("+string.Join(",",ids.Select(x=>x.Name))+")",ids);
            using var r=cmd.ExecuteReader();while(r.Read())readings[r.GetString(0)]=Database.Decode<HardwareReading>(r.GetString(1));
        }
        var passports=new Dictionary<string,SeatPreferences.Passport?>(StringComparer.Ordinal);
        var sources=new Dictionary<string,MonitorSources.Lookup[]>(StringComparer.Ordinal);
        var rows=stations.Select(a=>{
            var row=SeatPreferences.Observe(a,readings.GetValueOrDefault(a.Id),Inventory(a),now);
            if(row.Model!=null&&row.Code!=null){
                var key=SeatPreferences.Key(row.Model,row.Code);
                if(!passports.TryGetValue(key,out var passport))passports[key]=passport=EquipmentHistory.Read<SeatPreferences.Passport>(c,t,key);
                if(passport!=null&&SeatPreferences.Key(passport.Model,passport.Code)==key)row=row with{Passport=passport};
                if(!sources.TryGetValue(key,out var lookups))sources[key]=lookups=EquipmentHistory.Read<MonitorSources.Lookup[]>(c,t,key+":sources")??[];
                row=row with{Lookups=lookups};
            }
            return row;
        }).ToArray();
        t.Commit();return rows;
    }
    static readonly SemaphoreSlim MonitorLookupGate=new(1);
    internal async Task<MonitorSources.Lookup?> LookupSeat(AgentView a,MonitorSources.Request req,CancellationToken cancel){
        var now=DateTimeOffset.UtcNow;var row=ObserveSeat(a,now);
        if(row.Model==null||row.Code==null||!MonitorSources.ModelValid(row.Model)||req.Model!=row.Model||req.Code!=row.Code)return null;
        var url=MonitorSources.OfficialUri(req.SourceUrl);if(req.SourceUrl!=null&&url==null)return null;
        var source=url?.AbsoluteUri??MonitorSources.EnergySource;
        var key=SeatPreferences.Key(row.Model,row.Code)+":sources";
        if(!await MonitorLookupGate.WaitAsync(TimeSpan.FromSeconds(2),cancel))throw new HttpRequestException("Monitor lookup busy");
        try{
        using(var c=database.Open()){
            var existing=EquipmentHistory.Read<MonitorSources.Lookup[]>(c,null,key)??[];
            if(!req.Refresh&&existing.FirstOrDefault(x=>x.Source==source) is {} previous)return previous;
            if(existing.Length>=8&&!existing.Any(x=>x.Source==source))throw new InvalidDataException("Max 8 sources per model");
        }
        var result=await MonitorSources.Find(row.Model,url,cancel);
        using(var c=database.Open()){
            using var t=c.BeginTransaction();
            var existing=EquipmentHistory.Read<MonitorSources.Lookup[]>(c,t,key)??[];
            if(!req.Refresh&&existing.FirstOrDefault(x=>x.Source==source) is {} previous)return previous;
            if(existing.Length>=8&&!existing.Any(x=>x.Source==source))throw new InvalidDataException("Max 8 sources per model");
            Database.Put(c,t,"settings",key,Database.Json(existing.Where(x=>x.Source!=source).Append(result).ToArray()));
            t.Commit();
        }
        return result;
        }finally{MonitorLookupGate.Release();}
    }
    SeatPreferences.Row ObserveSeat(AgentView a,DateTimeOffset now)=>SeatPreferences.Observe(a,ReadLatest(a.Id),Inventory(a),now);
    internal bool SaveSeatPassport(AgentView a,SeatPreferences.Update req,DateTimeOffset now){
        using var c=database.Open();using var t=c.BeginTransaction();
        HardwareReading? reading=null;
        using(var cmd=Database.Command(c,t,"SELECT payload FROM hardware_latest WHERE id=$id",("$id",a.Id)))if(cmd.ExecuteScalar() is string json)reading=Database.Decode<HardwareReading>(json);
        var row=SeatPreferences.Observe(a,reading,Inventory(a),now);
        if(row.Model==null||row.Code==null||!SeatPreferences.Valid(req)||SeatPreferences.Key(row.Model,row.Code)!=SeatPreferences.Key(req.Model,req.Code))return false;
        var key=SeatPreferences.Key(row.Model,row.Code);
        var old=EquipmentHistory.Read<SeatPreferences.Passport>(c,t,key);
        if(req.Revision!=(old?.Revision??0))return false;
        Database.Put(c,t,"settings",key,Database.Json(new SeatPreferences.Passport(row.Model,row.Code,req.Diagonal,req.Curvature,req.NativeWidth,req.NativeHeight,req.MaxHz,req.SourceUrl,now,req.Revision+1)));
        t.Commit();return true;
    }
    public HardwareView Read(string id){CheckId(id);using var c=database.Open();using var t=c.BeginTransaction(deferred:true);HardwareReading? latest=null;
        using(var cmd=Database.Command(c,t,"SELECT payload FROM hardware_latest WHERE id=$id",("$id",id)))if(cmd.ExecuteScalar() is string text)latest=Database.Decode<HardwareReading>(text);
        var history=new List<HardwarePoint>();using(var cmd=Database.Command(c,t,"SELECT payload FROM hardware_points WHERE id=$id AND at>=$cut ORDER BY at DESC LIMIT 1440",("$id",id),("$cut",Database.Time(DateTimeOffset.UtcNow.AddHours(-24)))))using(var r=cmd.ExecuteReader())while(r.Read())history.Add(Database.Decode<HardwarePoint>(r.GetString(0)));t.Commit();history.Reverse();return new(latest,history.ToArray());}
    public bool Append(string id,HardwareSample s,StationInventory? inventory=null,Job[]? jobs=null,string? sshSource=null,SshProfile? sshPolicy=null,bool sshAutoConfirm=false){CheckId(id);using var c=database.Open();using var t=c.BeginTransaction();var now=DateTimeOffset.UtcNow;
        using(var cmd=Database.Command(c,t,"SELECT at FROM hardware_latest WHERE id=$id",("$id",id)))if(cmd.ExecuteScalar() is long last&&Database.Time(now)-last<45000)return false;
        double? ram=s.RamTotal is >0&&s.RamFree is {} free?100.0*(s.RamTotal.Value-free)/s.RamTotal.Value:null;
        var h=HealthAssessment.Evaluate(new(now,s),inventory,now,jobs);
        var point=new HardwarePoint(now,s.CpuLoad,s.FreshDetail==false?null:s.CpuTemperature,ram,s.Gpus.Select(g=>g.Load).DefaultIfEmpty().Max(),s.Gpus.Select(g=>g.Temperature).DefaultIfEmpty().Max(),h.Score,h.Coverage,2);
        var baseline=EquipmentHistory.Read<ComponentBaseline>(c,t,ComponentKey(id));
        if(baseline==null&&s.FreshDetail!=false){
            var models=ComponentInventory.Models(new(now,s),true,now);
            if(models.Length==ComponentInventory.Keys.Length){
                Database.Put(c,t,"settings",ComponentKey(id),Database.Json(new ComponentBaseline(now,now,models)));
                EquipmentHistory.Reset(c,t,id,"components",now,now);
            }
        }
        AutomaticPassport.Observe(c,t,id,s,now);
        EquipmentRuntime.Observe(c,t,id,s,now);
        MaintenanceTrends.Observe(c,t,id,s,now);
        if(baseline!=null){
            var cmp=ComponentInventory.Compare(baseline,new(now,s),true,now);
            EquipmentHistory.ObserveBatch(c,t,id,cmp.Categories.Select(category=>("components:"+category.Key,category.State,category.Expected.Select(v=>"− "+v).Concat(category.Current.Select(v=>"+ "+v)).ToArray())),now,now);
        }
        if(s.EventHealth?.RestartEvents is {} restartRows){
            var key=RestartEvidencePolicy.Key(id);
            var prior=EquipmentHistory.Read<RestartEvidence[]>(c,t,key)??[];
            var merged=RestartEvidenceRules.Merge(prior,restartRows,now);
            Database.Put(c,t,"settings",key,Database.Json(merged));
        }
        if(sshSource!=null)StationSshTrust.Observe(c,t,id,sshSource,s.PreparationRecheck??s.Preparation,sshPolicy,now,initial:s.PreparationRecheck==null,autoReconfirm:sshAutoConfirm);
        Database.PutLatest(c,t,id,new(now,s));Database.InsertPoint(c,t,id,point);Database.TrimPoints(c,t,id,Database.Time(now.AddHours(-24)));t.Commit();return true;
    }
}
