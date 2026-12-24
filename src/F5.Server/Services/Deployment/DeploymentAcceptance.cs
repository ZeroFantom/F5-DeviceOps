using F5.Shared;

// Evidence from current heartbeats, not a substitute for an interactive acceptance test.
sealed record AcceptanceCheck(string Key,string State,string Detail);
sealed record AcceptanceReport(string Id,string Name,string Club,string ExpectedVersion,DateTimeOffset CheckedAt,string State,AcceptanceCheck[] Checks);
sealed class DeploymentAcceptance(Store store,Releases releases) {
    internal void Map(RouteGroupBuilder admin)=>admin.MapGet("/deployment/acceptance/{id}",(string id)=>Report(id));
    IResult Report(string id){
        var a=store.Views().FirstOrDefault(x=>x.Id==id);if(a==null)return Results.NotFound();
        var target=releases.Target(id);
        var expected=target?.State=="completed"?target.Version:ReleaseVersion.Current;
        var checks=new List<AcceptanceCheck>();
        void Check(string key,bool ok,string detail)=>checks.Add(new(key,ok?"confirmed":"pending",detail));
        Check("service",a.ServiceOnline,a.ServiceOnline?"Служба в сети":"Нет свежего heartbeat службы");
        Check("serviceVersion",a.ServiceOnline&&a.ServiceVersion==expected,a.ServiceVersion??"Версия службы неизвестна");
        Check("agent",a.Online,a.Online?"Интерактивный агент в сети":"Ожидается вход пользователя или heartbeat агента");
        Check("agentVersion",a.Online&&a.Snapshot?.AgentVersion==expected,a.Snapshot?.AgentVersion??"Версия агента неизвестна");
        Check("pin",a.AdminPinConfigured&&a.AdminPinReady,a.AdminPinConfigured?(a.AdminPinReady?"PIN назначен, поддержка подтверждена":"PIN назначен, поддержка не подтверждена"):"PIN не назначен");
        Check("stationTools",a.Online&&a.StationToolsReady,"Поддержка операций рабочего стола и файлового обмена");
        Check("fixes",a.ServiceOnline&&a.FixesReady,"Поддержка каталога фиксов");
        checks.Add(new("updater",target?.State=="completed"?"confirmed":"pending",target==null?"Нет подтверждённого отчёта о применении подписанного релиза":$"Релиз {target.Version}: {target.State}"));
        // Neither the ability to reach sshd nor actual UI behavior is proven by a heartbeat.
        checks.Add(new("ssh","manual","Проверить авторизованное подключение с сервера; существующий SSH может управляться отдельно."));
        checks.Add(new("interactive","manual","Проверить трей, PIN, гостевой AI, сетку и файловый обмен на свободной станции."));
        var state=checks.Any(c=>c.State=="pending")?"pending":"manual-required";
        return Results.Ok(new AcceptanceReport(a.Id,a.Name,a.Club,expected,DateTimeOffset.UtcNow,state,checks.ToArray()));
    }
}
