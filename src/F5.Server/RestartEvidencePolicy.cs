using F5.Shared;
using System.Text.RegularExpressions;

/// <summary>Проверяет границы отчёта, сохраняет свидетельства и сопоставляет только точные ID заданий.</summary>
internal static class RestartEvidencePolicy {
    internal static string Key(string id)=>"restart-evidence:"+id;
    internal static bool Valid(WindowsEventHealth report){
        if(report.RestartEvents==null)return report.RestartEventsCapped==null;
        if(report.RestartEvents.Length>100||report.RestartEventsCapped==null||report.RestartEventsCapped==true&&report.RestartEvents.Length!=100)return false;
        return ValidRows(report.RestartEvents,report.At);
    }
    internal static bool ValidBatch(RestartEvidenceBatch batch,DateTimeOffset now)=>batch.At!=default&&batch.At>=now.AddMinutes(-2)&&batch.At<=now.AddMinutes(2)&&batch.Events is {Length:>=1 and <=100}&&ValidRows(batch.Events,batch.At);
    static bool ValidRows(RestartEvidence[] rows,DateTimeOffset at)=>rows.All(e=>e!=null&&e.RecordId>0&&e.At>=at.AddDays(-7).AddMinutes(-2)&&e.At<=at.AddMinutes(2)&&
            ((e.Provider,e.EventId) is ("Microsoft-Windows-Kernel-Power",41) or ("User32",1074) or ("EventLog",6008) or ("Microsoft-Windows-WER-SystemErrorReporting",1001))&&
            (e.Process==null||e.EventId==1074&&Regex.IsMatch(e.Process,@"\A[a-z0-9_.-]{1,128}\.exe\z",RegexOptions.CultureInvariant))&&
            (e.JobId==null||e.EventId==1074&&e.Process=="shutdown.exe"&&Guid.TryParseExact(e.JobId,"N",out _))&&(e.BugCheckCode==null||e.EventId==41));
    internal static RestartEvidence[] Merge(RestartEvidence[] prior,RestartEvidence[] incoming,DateTimeOffset now)=>
        prior.Concat(incoming).Where(e=>e.At>=now.AddDays(-7)&&e.At<=now.AddMinutes(2))
        .GroupBy(e=>(e.Provider,e.EventId,e.RecordId,e.At)).Select(g=>g.OrderByDescending(e=>e.BugCheckCode.HasValue).ThenByDescending(e=>e.JobId!=null).ThenByDescending(e=>e.Process!=null).First()).OrderByDescending(e=>e.At).ThenByDescending(e=>e.RecordId).Take(500).ToArray();
    internal static RestartEvidenceView Project(RestartEvidence evidence,IEnumerable<Job> jobs){
        // A Windows comment is not cryptographic proof. Only a matching delivered/finished server job is shown.
        var j=evidence.JobId==null?null:jobs.FirstOrDefault(x=>x.Id==evidence.JobId&&MaintenanceJobs.Restart(x.Kind)&&(x.State is "delivered" or "completed" or "failed" or "declined")&&
            evidence.At>=x.Created.AddMinutes(-2)&&evidence.At<=x.Created.AddMinutes(5));
        return new(evidence,j?.Origin,j?.Actor,j?.State,j?.RestartConsent,j?.RestartReason,j?.Result);
    }
    internal static void SelfTest(){
        SmartShellIntegration.SelfTest();
        var now=DateTimeOffset.UtcNow;var id=Guid.NewGuid().ToString("N");
        var e=new RestartEvidence(1,now,"User32",1074,"shutdown.exe",id);
        var report=new WindowsEventHealth(now,null,[],[e],false);
        if(!Valid(report)||Valid(report with{RestartEvents=[e with{Provider="Other"}]})||Valid(report with{RestartEvents=[e with{Process="cmd.exe"}]})||
            Valid(report with{RestartEventsCapped=true})||Merge([e],[e],now).Length!=1||Merge([e with{At=now.AddDays(-8)}],[],now).Length!=0)throw new Exception("Restart evidence validation");
        var kernel=new RestartEvidence(2,now,"Microsoft-Windows-Kernel-Power",41,BugCheckCode:278);
        if(!ValidBatch(new(now,[kernel]),now)||ValidBatch(new(now.AddMinutes(-3),[kernel]),now)||ValidBatch(new(now,[e with{BugCheckCode=278}]),now)||Merge([kernel with{BugCheckCode=null}],[kernel],now).Single().BugCheckCode!=278)throw new Exception("Restart evidence batch");
        var job=new Job(id,"restart-pc",now.AddSeconds(-1),"delivered",Origin:"telegram",Actor:"fixture");
        if(Project(e,[job]).Origin!="telegram"||Project(e,[job with{State="queued"}]).Origin!=null||Project(e,[job with{State="expired"}]).Origin!=null||
            Project(e,[job with{Created=now.AddHours(-1)}]).Origin!=null||Project(e,[job with{Id=Guid.NewGuid().ToString("N")}]).Origin!=null)throw new Exception("Restart evidence correlation");
    }
}
