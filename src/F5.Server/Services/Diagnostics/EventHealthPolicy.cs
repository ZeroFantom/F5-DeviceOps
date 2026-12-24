using F5.Shared;
internal static class EventHealthPolicy {
    internal static readonly string[] Keys=["whea","display","storage","controller","restart"];
    internal static bool Valid(WindowsEventHealth? e,DateTimeOffset now){
        if(e==null)return true;
        if(e.At<now.AddDays(-8)||e.At>now.AddMinutes(2)||e.Oldest>e.At.AddMinutes(2)||e.Groups is not {Length:5}||e.Groups.Any(g=>g==null||!Keys.Contains(g.Key)))return false;
        if(e.Groups.Select(g=>g.Key).Distinct().Count()!=Keys.Length)return false;
        foreach(var g in e.Groups){
            if(g.Count24h is <0 or >201||g.Count7d is <0 or >201||g.Count24h>g.Count7d||g.Latest>e.At.AddMinutes(2)||g.Latest<e.At.AddDays(-7).AddMinutes(-2))return false;
            if((g.Count24h==null)!=(g.Count7d==null)||(g.Count7d==null||g.Count7d==0)!=(g.Latest==null)||g.Capped!=(g.Count7d==201))return false;
        }
        return RestartEvidencePolicy.Valid(e);
    }
    internal static int? Score(WindowsEventHealth? e,WindowsEventGroup g,DateTimeOffset now){
        if(e==null||!Valid(e,now)||now-e.At>TimeSpan.FromMinutes(20)||g.Count7d==null)return null;
        if(g.Count24h>0)return g.Count24h>=3?25:60;
        if(g.Count7d>0)return 80;
        // Zero records only count when the retained System log spans the complete interval.
        return e.Oldest<=e.At.AddDays(-7)?100:null;
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        var report=new WindowsEventHealth(now,now.AddDays(-8),Keys.Select(k=>new WindowsEventGroup(k,0,0,null,false)).ToArray());
        if(!Valid(report,now)||Score(report,report.Groups[0],now)!=100||Score(report with{Oldest=now.AddDays(-1)},report.Groups[0],now)!=null||Score(report,report.Groups[0],now.AddMinutes(21))!=null)throw new Exception("Event log coverage failed");
        var bad=new WindowsEventGroup("whea",3,3,now,false);
        if(Score(report with{Groups=[bad,..report.Groups.Skip(1)]},bad,now)!=25||Valid(report with{Groups=[bad,bad,..report.Groups.Skip(2)]},now))throw new Exception("Event policy failed");
        RestartEvidencePolicy.SelfTest();
        Console.WriteLine("PASS: event counts, retention coverage, freshness and repeated errors");
    }
}
