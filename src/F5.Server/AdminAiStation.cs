using F5.Shared;

/// <summary>Ограниченный снимок свидетельств для одной выбранной станции, без персональных данных.</summary>
internal static class AdminAiStation {
    internal sealed record Game(string Key,string State);
    internal sealed record RestartCounts(int Sampled,int TotalRetained,int UnexpectedShutdownSignals,int KernelPowerSignals,int BugcheckSignals,int PlannedSignals,int JobCorrelations,bool MayBeIncomplete);
    internal sealed record Context(int Schema,DateTimeOffset At,bool AgentOnline,bool ServiceOnline,string HealthState,int? HealthScore,int? Coverage,
        RestartCounts Restarts,Game[] Games,string[] Limitations);
    internal static Context Build(AgentView pc,HardwareView hardware,HardwareStore.FleetRestartReport restarts,PcSoftware? software,DateTimeOffset now){
        var h=hardware.Health;
        bool fresh=pc.ServiceOnline&&hardware.Latest?.At is {} at&&at<=now.AddMinutes(1)&&now-at<=TimeSpan.FromMinutes(3);
        bool known=fresh&&h?.Score is >=0 and <=100&&h.Coverage>=40&&h.State is "good" or "attention" or "poor";
        var rows=restarts.Rows.Select(x=>x.Detail).ToArray();
        return new(1,now,pc.Online,pc.ServiceOnline,known?h!.State:"unknown",known?h!.Score:null,fresh?h?.Coverage:null,
            new(rows.Length,restarts.Total,rows.Count(x=>x.Evidence.EventId==6008),rows.Count(x=>x.Evidence.EventId==41),
                rows.Count(x=>x.Evidence.EventId==1001),rows.Count(x=>x.Evidence.EventId==1074),rows.Count(x=>x.Origin!=null),true),
            GameDiagnostics.Assess(software,now).Select(x=>new Game(x.Key,x.State)).ToArray(),
            ["События Windows за семь дней: до 200 последних записей; несколько событий могут относиться к одной перезагрузке.",
             "Kernel-Power и EventLog не устанавливают причину отказа; совпадение задания не является криптографическим доказательством.",
             "Манифест игры не доказывает её работоспособность; отсутствие в отчёте не доказывает отсутствие установки."]);
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;var pc=new AgentView("a","secret-name","secret-club",now,null,[],true,false);
        var evidence=new RestartEvidence(1,now,"Microsoft-Windows-Kernel-Power",41);
        var row=new HardwareStore.FleetRestartRow("a","secret-name",new(evidence,Actor:"secret-actor"));
        var result=Build(pc,new(null,[]),new([row],201,200,0,now.AddDays(-7)),null,now);
        if(result.HealthState!="unknown"||result.HealthScore!=null||result.Restarts is not {Sampled:1,TotalRetained:201,KernelPowerSignals:1,MayBeIncomplete:true}||
            result.Games.Any(x=>x.State!="unknown")||System.Text.Json.JsonSerializer.Serialize(result).Contains("secret"))
            throw new InvalidOperationException("Admin AI station evidence boundaries");
    }
}
