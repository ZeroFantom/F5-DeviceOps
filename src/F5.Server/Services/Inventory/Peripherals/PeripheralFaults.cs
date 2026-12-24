using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;

/// <summary>Подтверждённое повторным наблюдением состояние PnP и оценка оператора. Не диагноз физического дефекта.</summary>
internal static class PeripheralFaults {
    internal record Active(string Instance,int Code,DateTimeOffset First,bool Confirmed);
    internal record Fault(DateTimeOffset At,string Kind,string? Device,int? ErrorCode,string? JobId,DiagnosticFinding[]? Findings=null,string? OperatorNote=null);
    internal record Row(string StationId,string StationName,Fault Evidence);
    internal record Report(Row[] Rows,int Total,int Limit,int Offset,DateTimeOffset From);
    const string OperatorIssue=DiagnosticFindings.PeripheralIssue;
    internal static (Active[] Active,Fault[] History) Observe(PeripheralPresenceStore.Saved? old,PeripheralPresenceSample sample,DateTimeOffset now){
        var history=(old?.Faults??[]).Where(x=>x.At>=now.AddDays(-7)).ToList();
        var active=new List<Active>();
        foreach(var d in sample.Devices.Where(d=>d.ErrorCode is >0)){
            int code=d.ErrorCode!.Value;
            var prior=old?.ActiveFaults?.FirstOrDefault(x=>x.Instance==d.Instance&&x.Code==code);
            if(prior?.Confirmed==true){active.Add(prior);continue;}
            if(prior!=null&&old!=null&&now-old.Received<=TimeSpan.FromSeconds(120)&&now>=old.Received){
                if(now-prior.First>=TimeSpan.FromSeconds(15)){
                    history.Add(new(now,"pnp-repeated-error",d.Name,code,null));active.Add(prior with{Confirmed=true});
                }else active.Add(prior);
            }else active.Add(new(d.Instance,code,now,false));
        }
        // Missing or changed code ends the observation sequence, but does not prove a repair.
        return (active.ToArray(),history.TakeLast(200).ToArray());
    }
    internal static Row[] Collect(Database db,AgentView[] stations,DateTimeOffset from,DateTimeOffset until){
        var rows=new List<Row>();
        using var c=db.Open();using var t=c.BeginTransaction(deferred:true);
        foreach(var chunk in stations.Chunk(100)){
            var byKey=chunk.ToDictionary(a=>PeripheralPresenceStore.Key(a.Id),a=>a,StringComparer.Ordinal);
            var args=byKey.Keys.Select((k,i)=>(Name:"$id"+i,Value:(object?)k)).ToArray();
            using var cmd=Database.Command(c,t,"SELECT id,payload FROM settings WHERE id IN ("+string.Join(",",args.Select(x=>x.Name))+")",args);
            using var reader=cmd.ExecuteReader();
            while(reader.Read()){
                var a=byKey[reader.GetString(0)];
                var saved=Database.Decode<PeripheralPresenceStore.Saved>(reader.GetString(1));
                rows.AddRange((saved.Faults??[]).Where(x=>x.At>=from&&x.At<=until).Select(x=>new Row(a.Id,a.Name,x)));
            }
        }
        t.Commit();
        foreach(var a in stations)
            foreach(var j in a.Jobs.Where(j=>j.Kind==CommandId.DeviceTestLocal&&j.State=="completed"&&j.Result==OperatorIssue&&j.Updated>=from&&j.Updated<=until))
                rows.Add(new(a.Id,a.Name,new(j.Updated!.Value,"operator-issue",null,null,j.Id,j.Findings,j.OperatorNote)));
        return rows.OrderByDescending(x=>x.Evidence.At).ThenBy(x=>x.StationId,StringComparer.Ordinal).ToArray();
    }
    internal static Report Read(Database db,AgentView[] stations,int days,int limit,int offset,DateTimeOffset now){
        var from=now.AddDays(-Math.Clamp(days,1,7));limit=Math.Clamp(limit,1,200);
        var rows=Collect(db,stations,from,now);
        return new(rows.Skip(offset).Take(limit).ToArray(),rows.Length,limit,offset,from);
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;var d=new PeripheralObservation(new string('a',64),"mouse","Mouse",10);
        PeripheralPresenceStore.Saved Sample(PeripheralPresenceStore.Saved? previous,int seconds,params PeripheralObservation[] devices)=>PeripheralPresenceStore.Merge(previous,new(now.AddSeconds(seconds),devices),now.AddSeconds(seconds));
        var first=Sample(null,0,d);var tooEarly=Sample(first,1,d);var confirmed=Sample(tooEarly,30,d);var repeated=Sample(confirmed,60,d);
        if(first.Faults!.Length!=0||tooEarly.Faults!.Length!=0||confirmed.Faults!.Length!=1||repeated.Faults!.Length!=1)throw new Exception("Peripheral fault confirmation");
        var gap=Sample(first,150,d);if(gap.Faults!.Length!=0)throw new Exception("Peripheral fault gap");
        var recovered=Sample(repeated,90,d with{ErrorCode=0});var again=Sample(recovered,120,d);var newEpisode=Sample(again,150,d);
        if(again.Faults!.Length!=1||newEpisode.Faults!.Length!=2)throw new Exception("Peripheral fault episode");
        Console.WriteLine("PASS: peripheral PnP error confirmation, duplicate suppression and observation gaps");
    }
}
