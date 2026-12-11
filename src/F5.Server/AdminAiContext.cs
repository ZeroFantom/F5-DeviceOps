using F5.Shared;

/// <summary>Минимальный диагностический контекст для будущего Admin AI. Не вызывает модели или исполнителей.</summary>
internal static class AdminAiContext {
    internal sealed record Counts(int Total,int BothOnline,int AgentOnly,int ServiceOnly,int NeitherOnline,
        int HealthGood,int HealthAttention,int HealthPoor,int HealthUnknown,int EquipmentChanged);
    internal sealed record Context(int Schema,DateTimeOffset At,string Source,bool ReadOnly,Counts Stations,string[] Recommendations);
    internal static Context Build(AgentView[] stations,DateTimeOffset now){
        int good=0,attention=0,poor=0,unknown=0;
        foreach(var station in stations){
            var h=station.Health;
            // Do not infer healthy hardware from connection alone or from old readings.
            if(!station.ServiceOnline||h?.MeasuredAt is not {} stamp||stamp>now.AddMinutes(1)||
                now-stamp>TimeSpan.FromMinutes(3)||h.Score is not (>=0 and <=100)||h.Coverage<40){
                unknown++;continue;
            }
            switch(h.State){case "good":good++;break;case "attention":attention++;break;case "poor":poor++;break;default:unknown++;break;}
        }
        var counts=new Counts(stations.Length,stations.Count(s=>s.Online&&s.ServiceOnline),
            stations.Count(s=>s.Online&&!s.ServiceOnline),stations.Count(s=>!s.Online&&s.ServiceOnline),
            stations.Count(s=>!s.Online&&!s.ServiceOnline),good,attention,poor,unknown,
            stations.Count(s=>s.Equipment?.State=="changed"));
        var recommendations=new List<string>();
        if(counts.Total==0)recommendations.Add("Нет зарегистрированных станций.");
        if(counts.AgentOnly+counts.ServiceOnly+counts.NeitherOnline>0)recommendations.Add("Проверьте связь Agent и Service; отсутствие heartbeat не доказывает выключение ПК.");
        if(counts.HealthPoor>0)recommendations.Add("Изучите факторы состояния станций с низким индексом; не запускайте ремонт без проверки причины.");
        if(counts.HealthAttention>0)recommendations.Add("Проверьте предупреждения и актуальность измерений.");
        if(counts.HealthUnknown>0)recommendations.Add("Недостаточно свежих данных по части станций; неизвестное состояние не означает исправность.");
        if(counts.EquipmentChanged>0)recommendations.Add("Сверьте зарегистрированные изменения оборудования с эталоном и журналом обслуживания.");
        return new(1,now,"fleet-health",true,counts,recommendations.ToArray());
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        AgentView Pc(string id,bool agent,bool service,HealthSummary? health=null)=>new(id,"private-name","private-club",now,null,[],agent,service,Health:health);
        var ok=new HealthSummary(95,65,"good",now);
        var view=Build([Pc("a",true,true,ok),Pc("b",true,false,ok),
            Pc("c",false,true,new(35,65,"poor",now)),Pc("d",false,false),
            Pc("e",true,true,ok with{MeasuredAt=now.AddMinutes(-4)}),
            Pc("f",true,true,ok with{Coverage=20}),
            Pc("g",true,true,new(70,65,"attention",now)) with{Equipment=new("changed",[])}],now);
        if(view.Stations!=new Counts(7,4,1,1,1,1,1,1,4,1)||view.Recommendations.Length!=5||
            Build([],now).Stations.Total!=0||Build([],now).Recommendations.Length!=1)
            throw new InvalidOperationException("Admin AI evidence summary");
        var json=System.Text.Json.JsonSerializer.Serialize(view);
        if(json.Contains("private-name")||json.Contains("private-club"))throw new InvalidOperationException("Admin AI raw data leak");
        Console.WriteLine("PASS: read-only Admin AI aggregate, stale/unknown state and minimal disclosure");
    }
}
