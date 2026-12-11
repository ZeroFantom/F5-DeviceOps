using F5.Shared;

/// <summary>Read-only planning; does not reserve bandwidth or create jobs.</summary>
internal static class GameUpdatePlanner {
    internal sealed record Request(string Game,string[] AgentIds,int MaxParallel,int BudgetMbps,int PerStationMbps,string? ReferenceStationId=null);
    internal sealed record Input(string Id,string Name,string Club,bool Online,bool ServiceOnline,bool Busy,bool ReviewPending,string Mode,DateTimeOffset? WindowUntil,string Activity,PcSoftware? Sample,bool ReleaseApplying);
    internal sealed record Row(string Id,string Name,string Club,string State,string[] Reasons,int? Wave,string? ProductId=null,string? BuildVersion=null,string BuildComparison="unknown");
    internal sealed record Plan(DateTimeOffset At,string Game,int WaveCapacity,int BudgetMbps,int PerStationMbps,int Eligible,int Blocked,Row[] Stations,bool ExecutionSupported=false,string? ReferenceStationId=null,string? ReferenceBuild=null);
    static readonly string[] Games=["pubg","phasmophobia","fortnite"];
    internal static bool Valid(Request? r)=>r!=null&&Games.Contains(r.Game)&&r.AgentIds is {Length:>=1 and <=100}&&r.AgentIds.All(id=>Guid.TryParseExact(id,"N",out _))&&r.AgentIds.Distinct(StringComparer.Ordinal).Count()==r.AgentIds.Length&&(r.ReferenceStationId==null||r.AgentIds.Contains(r.ReferenceStationId,StringComparer.Ordinal))&&r.MaxParallel is >=1 and <=10&&r.BudgetMbps is >=1 and <=10000&&r.PerStationMbps>=1&&r.PerStationMbps<=r.BudgetMbps;
    internal static Plan Build(Request request,Input[] inputs,DateTimeOffset now){
        if(!Valid(request)||inputs.Length!=request.AgentIds.Length||inputs.Select(x=>x.Id).Distinct().Count()!=inputs.Length||inputs.Any(x=>!request.AgentIds.Contains(x.Id,StringComparer.Ordinal))||inputs.Select(x=>x.Club).Distinct(StringComparer.Ordinal).Count()!=1)throw new InvalidDataException("Invalid update planning scope");
        var capacity=Math.Min(request.MaxParallel,request.BudgetMbps/request.PerStationMbps);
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
            int? wave=reasons.Count==0?eligible++/capacity+1:null;
            return new Row(x.Id,x.Name,x.Club,wave.HasValue?"candidate":"blocked",reasons.ToArray(),wave,evidence?.ProductId,evidence?.BuildVersion,comparison);
        }).ToArray();
        return new(now,request.Game,capacity,request.BudgetMbps,request.PerStationMbps,eligible,rows.Length-eligible,rows,ReferenceStationId:request.ReferenceStationId,ReferenceBuild:reference?.BuildVersion);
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
        Console.WriteLine("PASS: game update planning scope, blocking conditions and bandwidth wave calculation");
    }
}
