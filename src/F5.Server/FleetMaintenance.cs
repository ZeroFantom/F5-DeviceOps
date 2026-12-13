using F5.Shared;

internal static class FleetMaintenance {
    internal sealed record Row(string Id,string Name,string Status,bool AgentOnline,bool ServiceOnline,DateTimeOffset? MeasuredAt,int? Score,int Coverage,int Errors,int Warnings,int Infos,StationRecommendations.Recommendation[] Issues);
    internal sealed record Page(DateTimeOffset EvaluatedAt,int Stations,int Urgent,int Attention,int Insufficient,int NoSignals,int Total,int PageIndex,int PageSize,Row[] Rows);
    internal static bool Valid(string? status,string? query)=>
        (status is null or "urgent" or "attention" or "insufficient" or "no-signals")&&
        (query==null||query.Length<=128&&!query.Any(char.IsControl));
    static int Order(string status)=>status switch{"urgent"=>0,"attention"=>1,"insufficient"=>2,_=>3};
    internal static Row Build(AgentView a,HardwareView hardware,DateTimeOffset now){
        var items=StationRecommendations.HardwareItems(a,hardware,now).ToList();
        if(hardware.PeripheralBaseline?.State is "unknown" or "not-configured"||hardware.PeripheralBaseline==null)
            items.Add(new("peripheral-coverage","hardware","info","Эталон периферии или повторная проверка не подтверждены","Дождитесь актуальной автоматической инвентаризации.",hardware.PeripheralBaseline?.InventoryAt));
        if(hardware.ComponentBaseline?.State is "unknown" or "not-configured"||hardware.ComponentBaseline==null)
            items.Add(new("component-coverage","hardware","info","Эталон комплектующих или его сравнение не подтверждены","Дождитесь полного актуального снимка Service.",hardware.ComponentBaseline?.ReadingAt));
        var issues=items.OrderBy(x=>x.Severity=="error"?0:x.Severity=="warning"?1:2).ThenBy(x=>x.Code,StringComparer.Ordinal).ThenBy(x=>x.Evidence,StringComparer.Ordinal).Take(64).ToArray();
        int errors=issues.Count(x=>x.Severity=="error"),warnings=issues.Count(x=>x.Severity=="warning"),infos=issues.Count(x=>x.Severity=="info");
        var fresh=a.ServiceOnline&&hardware.Latest is {} reading&&reading.At<=now.AddMinutes(1)&&now-reading.At<=TimeSpan.FromMinutes(3);
        var coverage=fresh?hardware.Health?.Coverage??0:0;
        var score=fresh?hardware.Health?.Score:null;
        var status=errors>0?"urgent":warnings>0?"attention":infos>0||coverage<100||score==null?"insufficient":"no-signals";
        return new(a.Id,a.Name,status,a.Online,a.ServiceOnline,hardware.Latest?.At,score,coverage,errors,warnings,infos,issues);
    }
    internal static Page Filter(IEnumerable<Row> source,string? status,string? query,int page,int size,DateTimeOffset now,string? stationId=null){
        var all=source.ToArray();query=query?.Trim();
        var rows=all.Where(r=>(stationId==null||r.Id==stationId)&&(status==null||r.Status==status)&&(string.IsNullOrEmpty(query)||r.Name.Contains(query,StringComparison.OrdinalIgnoreCase)||r.Issues.Any(x=>x.Code.Contains(query,StringComparison.OrdinalIgnoreCase)||x.Evidence.Contains(query,StringComparison.OrdinalIgnoreCase))))
            .OrderBy(x=>Order(x.Status)).ThenByDescending(x=>x.Errors).ThenByDescending(x=>x.Warnings).ThenBy(x=>x.Score??101).ThenBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Id,StringComparer.Ordinal).ToArray();
        size=Math.Clamp(size,1,100);page=Math.Clamp(page,0,Math.Max(0,(rows.Length-1)/size));
        return new(now,all.Length,all.Count(x=>x.Status=="urgent"),all.Count(x=>x.Status=="attention"),all.Count(x=>x.Status=="insufficient"),all.Count(x=>x.Status=="no-signals"),rows.Length,page,size,rows.Skip(page*size).Take(size).ToArray());
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        var pc=new AgentView("a","PC-A","Club",now,null,[],true,true);
        var sample=new HardwareSample("CPU",90,70,100,50,null,null,null,[],[],[],[],DetailedAt:now);
        HardwareView View(string? state,int coverage=100)=>new(new(now,sample),[],Health:new(100,coverage,"good",state==null?[]:[new("disk","Disk",13,state=="urgent"?0:50,100,"fixture")]),PeripheralBaseline:new("match",now,now,[],[],[]),ComponentBaseline:new("match",now,now,[]));
        var a=Build(pc,View("urgent"),now);
        var b=Build(pc with{Id="b",Name="PC-B"},View("attention"),now);
        var c=Build(pc with{Id="c",Name="PC-C"},View(null,60),now);
        var d=Build(pc with{Id="d",Name="PC-D"},View(null),now);
        var offline=Build(pc with{Id="e",Name="PC-E",Online=false,ServiceOnline=false},View("urgent"),now);
        if(a.Status!="urgent"||b.Status!="attention"||c.Status!="insufficient"||d.Status!="no-signals"||offline.Status!="attention"||offline.Score!=null||offline.Errors!=0)throw new Exception("Fleet maintenance severity or freshness");
        var page=Filter([d,c,b,a,offline],null,null,0,2,now);
        if(page.Stations!=5||page.Urgent!=1||page.Attention!=2||page.Insufficient!=1||page.NoSignals!=1||page.Rows[0].Id!="a"||page.Total!=5)throw new Exception("Fleet maintenance order and counts");
        if(Filter([a,b,c,d],null,"health-disk",0,25,now).Total!=2||Filter([a,b,c,d],"insufficient",null,100,25,now).Rows.Single().Id!="c"||Valid("bad",null))throw new Exception("Fleet maintenance filters");
        Console.WriteLine("PASS: fleet maintenance severity, freshness, ordering, counts and filters");
    }
}
