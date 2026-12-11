using F5.Shared;

/// <summary>Read-only planning; does not reserve bandwidth or create jobs.</summary>
internal static class GameUpdatePlanner {
    internal sealed record Request(string Game,string[] AgentIds,int MaxParallel,int BudgetMbps,int PerStationMbps,string? ReferenceStationId=null,int? MinFreeGiB=null,bool UseObservedLoad=false);
    internal sealed record Input(string Id,string Name,string Club,bool Online,bool ServiceOnline,bool Busy,bool ReviewPending,string Mode,DateTimeOffset? WindowUntil,string Activity,PcSoftware? Sample,bool ReleaseApplying,HardwareReading? Hardware=null);
    internal sealed record Row(string Id,string Name,string Club,string State,string[] Reasons,int? Wave,string? ProductId=null,string? BuildVersion=null,string BuildComparison="unknown",string? InstallDrive=null,long? FreeBytes=null,string StorageState="not-requested");
    internal sealed record Plan(DateTimeOffset At,string Game,int WaveCapacity,int BudgetMbps,int PerStationMbps,int Eligible,int Blocked,Row[] Stations,bool ExecutionSupported=false,string? ReferenceStationId=null,string? ReferenceBuild=null,int? MinFreeGiB=null,Load? NetworkLoad=null,int? AvailableBudgetMbps=null);
    internal sealed record Load(int StationCount,int FreshCount,double? ObservedDownloadMbps,double? ObservedUploadMbps);
    internal static Load Measure(NetworkTrafficStore.Station[] stations,DateTimeOffset now){
        var fresh=stations.Where(s=>s.Fresh&&s.Latest is {} e&&e.At<=now&&now-e.At<=TimeSpan.FromSeconds(45)&&e.Sample.DownloadMbps is {} rx&&double.IsFinite(rx)&&rx>=0&&e.Sample.UploadMbps is {} tx&&double.IsFinite(tx)&&tx>=0).ToArray();
        return new(stations.Length,fresh.Length,fresh.Length==0?null:fresh.Sum(s=>s.Latest!.Sample.DownloadMbps!.Value),fresh.Length==0?null:fresh.Sum(s=>s.Latest!.Sample.UploadMbps!.Value));
    }
    static string? Drive(string? value){
        if(value is {Length:3}&&value[2]=='\\')value=value[..2];
        return value is {Length:2}&&char.IsAsciiLetter(value[0])&&value[1]==':'?value.ToUpperInvariant():null;
    }
    static (string? Drive,long? Free) Storage(InstalledGame? game,HardwareReading? hardware,DateTimeOffset now){
        var drive=Drive(game?.Drive);
        if(drive==null||hardware==null||hardware.At>now||now-hardware.At>TimeSpan.FromMinutes(3))return (drive,null);
        var volumes=hardware.Sample.Volumes.Where(v=>Drive(v.Name)==drive).ToArray();
        return volumes.Length==1&&volumes[0].Free>=0&&volumes[0].Free<=volumes[0].Total?(drive,volumes[0].Free):(drive,null);
    }
    static readonly string[] Games=["pubg","phasmophobia","fortnite"];
    internal static bool Valid(Request? r)=>r!=null&&Games.Contains(r.Game)&&r.AgentIds is {Length:>=1 and <=100}&&r.AgentIds.All(id=>Guid.TryParseExact(id,"N",out _))&&r.AgentIds.Distinct(StringComparer.Ordinal).Count()==r.AgentIds.Length&&(r.ReferenceStationId==null||r.AgentIds.Contains(r.ReferenceStationId,StringComparer.Ordinal))&&r.MaxParallel is >=1 and <=10&&r.BudgetMbps is >=1 and <=10000&&r.PerStationMbps>=1&&r.PerStationMbps<=r.BudgetMbps&&(r.MinFreeGiB==null||r.MinFreeGiB is >=1 and <=4096);
    internal static Plan Build(Request request,Input[] inputs,DateTimeOffset now,Load? load=null){
        if(!Valid(request)||inputs.Length!=request.AgentIds.Length||inputs.Select(x=>x.Id).Distinct().Count()!=inputs.Length||inputs.Any(x=>!request.AgentIds.Contains(x.Id,StringComparer.Ordinal))||inputs.Select(x=>x.Club).Distinct(StringComparer.Ordinal).Count()!=1)throw new InvalidDataException("Invalid update planning scope");
        int? available=request.BudgetMbps;
        if(request.UseObservedLoad){
            available=load is {StationCount:>0}&&load.FreshCount==load.StationCount&&load.ObservedDownloadMbps is {} measured&&double.IsFinite(measured)&&measured>=0
                ?(int)Math.Floor(Math.Max(0,request.BudgetMbps-measured)):null;
        }
        var capacity=available.HasValue?Math.Min(request.MaxParallel,available.Value/request.PerStationMbps):0;
        var reference=request.ReferenceStationId==null?null:GameDiagnostics.VersionEvidence(request.Game,inputs.Single(x=>x.Id==request.ReferenceStationId).Sample,now);
        var eligible=0;
        var rows=inputs.OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Id,StringComparer.Ordinal).Select(x=>{
            var reasons=new List<string>();
            if(!x.Online||!x.ServiceOnline)reasons.Add("offline");
            if(x.Busy)reasons.Add("active-job");
            if(x.ReviewPending)reasons.Add("review-pending");
            if(x.ReleaseApplying)reasons.Add("release-applying");
            if(x.Mode!="ordinary")reasons.Add("disk-mode");
            if(x.WindowUntil==null||x.WindowUntil<=now)reasons.Add("maintenance-window");
            if(x.Activity!="no-known-game")reasons.Add(x.Activity=="game-observed"?"game-observed":"activity-unknown");
            var diagnostic=GameDiagnostics.Assess(x.Sample,now).Single(d=>d.Key==request.Game);
            var expected=request.Game=="fortnite"?"Epic Games":"Steam";
            if(diagnostic.State=="unknown")reasons.Add("inventory-unknown");
            else if(diagnostic.State!="manifest"||!diagnostic.Evidence.Any(e=>e.Split(" · ").ElementAtOrDefault(1)==expected))reasons.Add("manifest-unconfirmed");
            var evidence=GameDiagnostics.VersionEvidence(request.Game,x.Sample,now);
            var comparison="unknown";
            if(request.ReferenceStationId!=null){
                if(reference==null)reasons.Add("reference-unknown");
                else if(evidence==null)reasons.Add("build-unknown");
                else if(evidence.ProductId!=reference.ProductId){comparison="identity-mismatch";reasons.Add("identity-mismatch");}
                else if(evidence.BuildVersion==reference.BuildVersion){comparison="matches-reference";reasons.Add("matches-reference");}
                else comparison="differs-reference";
            }
            // A build comparison may agree across multiple installations; space requires one unambiguous volume.
            var installs=evidence==null?Array.Empty<string?>():x.Sample!.Games.Where(g=>g.Launcher==evidence.Launcher&&g.ProductId==evidence.ProductId).Select(g=>Drive(g.Drive)).Distinct().ToArray();
            var storage=Storage(installs.Length==1&&installs[0]!=null?evidence:null,x.Hardware,now);
            var storageState="not-requested";
            if(request.MinFreeGiB is {} minimum){
                storageState=storage.Free==null?"unknown":storage.Free.Value<minimum*1073741824L?"insufficient":"meets-threshold";
                if(storageState!="meets-threshold")reasons.Add(storageState=="unknown"?"storage-unknown":"storage-insufficient");
            }
            if(request.UseObservedLoad&&capacity==0)reasons.Add(available==null?"network-unknown":"network-budget");
            int? wave=reasons.Count==0&&capacity>0?eligible++/capacity+1:null;
            return new Row(x.Id,x.Name,x.Club,wave.HasValue?"candidate":"blocked",reasons.ToArray(),wave,evidence?.ProductId,evidence?.BuildVersion,comparison,storage.Drive,storage.Free,storageState);
        }).ToArray();
        return new(now,request.Game,capacity,request.BudgetMbps,request.PerStationMbps,eligible,rows.Length-eligible,rows,ReferenceStationId:request.ReferenceStationId,ReferenceBuild:reference?.BuildVersion,MinFreeGiB:request.MinFreeGiB,NetworkLoad:load,AvailableBudgetMbps:available);
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;var ids=Enumerable.Range(0,5).Select(_=>Guid.NewGuid().ToString("N")).ToArray();
        var request=new Request("pubg",ids,3,200,90);
        var sample=new PcSoftware(now,[],[new("PUBG: BATTLEGROUNDS","Steam","D:","578080","123")],[]);
        var inputs=ids.Select((id,i)=>new Input(id,"PC-"+i,"LAB",true,true,false,false,"ordinary",now.AddMinutes(15),"no-known-game",sample,false)).ToArray();
        inputs[3]=inputs[3] with{Activity="game-observed"};
        inputs[4]=inputs[4] with{Sample=sample with{At=now.AddHours(-2)},ReviewPending=true};
        var plan=Build(request,inputs,now);
        if(plan.ExecutionSupported||plan.WaveCapacity!=2||plan.Eligible!=3||plan.Blocked!=2||plan.Stations[2].Wave!=2||plan.Stations[3].Wave!=null||!plan.Stations[4].Reasons.Contains("inventory-unknown")||!plan.Stations[4].Reasons.Contains("review-pending")||Valid(request with{PerStationMbps=201})||Valid(request with{AgentIds=[ids[0],ids[0]]})||Valid(request with{Game="unknown"}))throw new InvalidOperationException("Game update planning policy");
        inputs[1]=inputs[1] with{Sample=sample with{Games=[new("PUBG: BATTLEGROUNDS","Steam","D:","578080","124")]}};
        var compared=Build(request with{ReferenceStationId=ids[0]},inputs,now);
        if(compared.ReferenceBuild!="123"||compared.Stations[0].BuildComparison!="matches-reference"||compared.Stations[0].Wave!=null||compared.Stations[1].BuildComparison!="differs-reference"||compared.Stations[1].Wave!=1||compared.Eligible!=1||compared.Stations[4].BuildComparison!="unknown"||Valid(request with{ReferenceStationId=Guid.NewGuid().ToString("N")}))
            throw new InvalidOperationException("Reference station comparison failed");
        var hardware=new HardwareReading(now,new HardwareSample(null,null,null,null,null,null,null,null,[],[],[new("D:",200L*1073741824,60L*1073741824)],[]));
        inputs[0]=inputs[0] with{Hardware=hardware};inputs[1]=inputs[1] with{Hardware=hardware with{At=now.AddMinutes(-4)}};inputs[2]=inputs[2] with{Hardware=hardware};
        var constrained=Build(request with{MinFreeGiB=50,UseObservedLoad=true},inputs,now,new Load(5,5,100,10));
        if(constrained.WaveCapacity!=1||constrained.Eligible!=2||constrained.Stations[1].StorageState!="unknown"||constrained.Stations[0].FreeBytes!=60L*1073741824)throw new InvalidOperationException("Resource planning failed");
        var unknown=Build(request with{UseObservedLoad=true},inputs,now,new Load(5,4,0,0));
        if(unknown.WaveCapacity!=0||unknown.Eligible!=0||unknown.AvailableBudgetMbps!=null)throw new InvalidOperationException("Partial network evidence accepted");
        var full=Build(request with{UseObservedLoad=true,MinFreeGiB=70},inputs,now,new Load(5,5,200,0));
        if(full.WaveCapacity!=0||full.Eligible!=0||full.Stations[0].StorageState!="insufficient")throw new InvalidOperationException("Resource limit failed");
        Console.WriteLine("PASS: game update planning scope, blocking conditions and bandwidth wave calculation");
    }
}
