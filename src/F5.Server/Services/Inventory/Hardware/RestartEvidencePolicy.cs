using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
using static F5.Shared.RestartEvidenceRules;

/// <summary>Проверяет границы отчёта, сохраняет свидетельства и сопоставляет только точные ID заданий.</summary>
internal static class RestartEvidencePolicy {
    internal static string Key(string id)=>"restart-evidence:"+id;
    internal static bool Valid(WindowsEventHealth report){
        if(report.RestartEvents==null)return report.RestartEventsCapped==null;
        if(report.RestartEvents.Length>100||report.RestartEventsCapped==null||report.RestartEventsCapped==true&&report.RestartEvents.Length!=100)return false;
        return ValidRows(report.RestartEvents,report.At);
    }
    internal static bool ValidBatch(RestartEvidenceBatch batch,DateTimeOffset now)=>batch.At!=default&&batch.At>=now.AddMinutes(-2)&&batch.At<=now.AddMinutes(2)&&batch.Events is {Length:>=1 and <=100}&&ValidRows(batch.Events,batch.At);
    static bool ValidRows(RestartEvidence[] rows,DateTimeOffset at)=>
        rows.All(e=>RestartEvidenceRules.Valid(e,at.AddDays(-7).AddMinutes(-2),at.AddMinutes(2)));
    internal static RestartEvidenceView Project(RestartEvidence evidence,IEnumerable<Job> jobs){
        // A Windows comment is not cryptographic proof. Only a matching delivered/finished server job is shown.
        var j=evidence.JobId==null?null:jobs.FirstOrDefault(x=>x.Id==evidence.JobId&&MaintenanceJobs.Restart(x.Kind)&&(x.State is "delivered" or "completed" or "failed" or "declined")&&
            evidence.At>=x.Created.AddMinutes(-2)&&evidence.At<=x.Created.AddMinutes(5));
        return new(evidence,j?.Origin,j?.Actor,j?.State,j?.RestartConsent,j?.RestartReason,j?.Result);
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;var id=Guid.NewGuid().ToString("N");
        var e=new RestartEvidence(1,now,"User32",1074,"shutdown.exe",id);
        var report=new WindowsEventHealth(now,null,[],[e],false);
        if(!Valid(report)||Valid(report with{RestartEvents=[e with{Provider="Other"}]})||Valid(report with{RestartEvents=[e with{Process="cmd.exe"}]})||
            Valid(report with{RestartEventsCapped=true})||Merge([e],[e],now).Length!=1||Merge([e with{At=now.AddDays(-8)}],[],now).Length!=0)throw new Exception("Restart evidence validation");
        var kernel=new RestartEvidence(2,now,"Microsoft-Windows-Kernel-Power",41,BugCheckCode:278);
        var wmi=e with{Process="wmiprvse.exe",JobId=null,ReasonCode=0x50001,BootAt=now.AddHours(-2)};
        if(!ValidBatch(new(now,[wmi]),now)||ValidBatch(new(now,[kernel with{ReasonCode=1}]),now)||
           ValidBatch(new(now,[wmi with{BootAt=now.AddSeconds(1)}]),now)||ValidBatch(new(now,[wmi with{JobId=id}]),now)||
           ValidBatch(new(now,[wmi with{BootAt=now.AddDays(-8)}]),now)||
           Merge([wmi with{BootAt=null}],[wmi with{Process=null,ReasonCode=null}],now).Single()!=wmi||
           Merge([wmi with{Process=null,ReasonCode=null}],[wmi with{BootAt=null}],now).Single()!=wmi)
            throw new Exception("Restart evidence enrichment");
        if(!ValidBatch(new(now,[kernel]),now)||ValidBatch(new(now.AddMinutes(-3),[kernel]),now)||ValidBatch(new(now,[e with{BugCheckCode=278}]),now)||Merge([kernel with{BugCheckCode=null}],[kernel],now).Single().BugCheckCode!=278)throw new Exception("Restart evidence batch");
        var job=new Job(id,CommandId.RestartPc,now.AddSeconds(-1),"delivered",Origin:"telegram",Actor:"fixture");
        if(Project(e,[job]).Origin!="telegram"||Project(e,[job with{State="queued"}]).Origin!=null||Project(e,[job with{State="expired"}]).Origin!=null||
            Project(e,[job with{Created=now.AddHours(-1)}]).Origin!=null||Project(e,[job with{Id=Guid.NewGuid().ToString("N")}]).Origin!=null)throw new Exception("Restart evidence correlation");
    }
}
