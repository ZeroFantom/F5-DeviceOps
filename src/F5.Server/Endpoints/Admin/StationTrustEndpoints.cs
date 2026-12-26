using F5.Shared;
using static RequestProtocol;

/// <summary>Доверие к SSH станции и подготовка перехода на обновлённый Updater.</summary>
internal sealed class AdminStationTrustEndpoints(
    Store store,
    InitializationGate initializationGate,
    BootstrapEnrollment bootstrap,
    Database database,
    IRequestAccess access,
    string dataDir,
    Releases releases,
    string? updatePilot,
    SemaphoreSlim deploymentGate,
    ReleasePersistenceGate persistence,AutomaticLegacyTransition legacyTransition)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/agents/{id}/ssh-candidate", GetAgentsSshCandidate);
        admin.MapPost("/agents/{id}/ssh-candidate/check", PostAgentsSshCandidateCheck);
        admin.MapPost("/agents/{id}/ssh-candidate/recover", PostAgentsSshCandidateRecover);
        admin.MapPost("/agents/{id}/ssh-candidate/diagnose", PostAgentsSshCandidateDiagnose);
        admin.MapPost("/agents/{id}/updater-transition", PostAgentsUpdaterTransition);
        admin.MapGet("/agents/{id}/legacy-transition", GetLegacyTransition);
        admin.MapPost("/agents/{id}/legacy-transition", PostLegacyTransition);
    }

    sealed record LegacyReset(bool Confirm);
    IResult GetLegacyTransition(string id,HttpContext ctx)=>store.Exists(id)?Results.Ok(legacyTransition.View(id,access.StaffOwner(ctx))):Results.NotFound();
    IResult PostLegacyTransition(string id,LegacyReset request,HttpContext ctx){
        if(!AdminSessions.SameOrigin(ctx)||!access.StaffOwner(ctx))return Results.StatusCode(403);
        if(!store.Exists(id))return Results.NotFound();
        if(!request.Confirm)return Results.BadRequest();
        return legacyTransition.Reset(id)?Results.NoContent():Results.Conflict();
    }

    /// <summary>Кандидат SSH-ключа станции.</summary>
    IResult GetAgentsSshCandidate(string id, HttpContext ctx)
    {
        var station = store.Views().FirstOrDefault(a => a.Id == id);
        if (station == null)
            return Results.NotFound();
        ctx.Response.Headers.CacheControl = "no-store";
        var policy = initializationGate.Ready && station.ServiceOnline ? bootstrap.RemoteDefaults() : null;
        var profile = policy != null && station.Club.Equals(policy.Club, StringComparison.OrdinalIgnoreCase) &&
            SshDeployment.Ready() ? policy.Ssh : null;
        return Results.Ok(StationSshTrust.View(database, id, profile, policy?.AutoRefreshSshLogin==true));
    }

    /// <summary>Проверить вход по кандидату SSH.</summary>
    async Task<IResult> PostAgentsSshCandidateCheck(string id, SshCandidateCheckRequest req, HttpContext ctx)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!req.Confirm)
            return Results.BadRequest(new { error = "Подтвердите проверку SSH выбранного ПК." });
        if (store.Views().FirstOrDefault(a => a.Id == id) is not { } a)
            return Results.NotFound();
        var policy = bootstrap.RemoteDefaults();
        if (!a.ServiceOnline || policy == null || !a.Club.Equals(policy.Club, StringComparison.OrdinalIgnoreCase))
            return Results.Conflict(new { error = "Нужна онлайн-служба и действующая политика SSH клуба." });
        SshProfile? CurrentPolicy()
        {
            var station = store.Views().FirstOrDefault(a => a.Id == id);
            var current = bootstrap.RemoteDefaults();
            return initializationGate.Ready && station != null && station.ServiceOnline && current != null &&
                station.Club.Equals(current.Club, StringComparison.OrdinalIgnoreCase) ? current.Ssh : null;
        }

        return await StationSshTrust.Check(database, dataDir, id, CurrentPolicy, ctx.RequestAborted, corroborate:persistence.ObserveSsh);
    }

    /// <summary>Подтверждённое восстановление конфликтующей SSH-привязки.</summary>
    async Task<IResult> PostAgentsSshCandidateRecover(
        string id,
        StationSshTrust.RecoveryRequest req,
        HttpContext ctx)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!req.Confirm || string.IsNullOrEmpty(req.PreviousFingerprint) || string.IsNullOrEmpty(req.NewFingerprint))
            return Results.BadRequest(new { error = "Подтвердите оба отпечатка и дату наблюдения." });
        if (!store.Exists(id))
            return Results.NotFound();
        SshProfile? CurrentPolicy()
        {
            var station = store.Views().FirstOrDefault(a => a.Id == id);
            var policy = bootstrap.RemoteDefaults();
            return station != null && station.ServiceOnline && policy != null &&
                station.Club.Equals(policy.Club, StringComparison.OrdinalIgnoreCase) ? policy.Ssh : null;
        }

        var actor = access.AuditActor(ctx);
        return await StationSshTrust.Recover(database, dataDir, id, req, CurrentPolicy, actor, ctx.RequestAborted);
    }

    /// <summary>Диагностика зарегистрированной станции через SSH (только чтение).</summary>
    async Task<IResult> PostAgentsSshCandidateDiagnose(
        string id,
        StationSshTrust.DiagnosticRequest req,
        HttpContext ctx)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!store.Exists(id))
            return Results.NotFound();
        SshProfile? CurrentPolicy()
        {
            var station = store.Views().FirstOrDefault(a => a.Id == id);
            var policy = bootstrap.RemoteDefaults();
            return station != null && station.ServiceOnline && policy != null &&
                station.Club.Equals(policy.Club, StringComparison.OrdinalIgnoreCase) ? policy.Ssh : null;
        }

        StationSshTrust.ReleaseContext? ReferenceContext()
        {
            var station = store.Views().FirstOrDefault(a => a.Id == id);
            var policy = bootstrap.RemoteDefaults();
            if (station == null || !station.ServiceOnline || policy == null ||
                !station.Club.Equals(policy.Club, StringComparison.OrdinalIgnoreCase))
                return null;
            return policy.ReleasePublicKey is { } key ? new(station.Online ? station.Snapshot?.AgentVersion : null,
                station.ServiceVersion, key) : null;
        }

        return await StationSshTrust.Diagnose(database, dataDir, id, req, CurrentPolicy, releases, ReferenceContext,
            ctx.RequestAborted);
    }

    /// <summary>Одноразовая замена Updater зарегистрированной станции.</summary>
    async Task<IResult> PostAgentsUpdaterTransition(
        string id,
        StationSshTrust.UpdaterTransitionRequest req,
        HttpContext ctx)
    {
        if (!AdminSessions.SameOrigin(ctx) || !access.StaffOwner(ctx))
            return Results.StatusCode(403);
        if (!Releases.Allowed(updatePilot, id))
            return Results.Conflict(new { error = "Включён пилот обновления одной станции." });
        if (!store.Exists(id))
            return Results.NotFound();
        if (!persistence.OrdinaryAllowed(id))
            return Results.Conflict(new {error="SSH-замена Updater разрешена только подтверждённой обычной конфигурации. Для LANGAME/неизвестной защиты используйте подписанный комплект вручную в проверенном техническом режиме."});
        if (!await deploymentGate.WaitAsync(0, ctx.RequestAborted))
            return Results.Conflict(new { error = "Другое развёртывание выполняется." });
        try
        {
            SshProfile? CurrentPolicy()
            {
                var station = store.Views().FirstOrDefault(a => a.Id == id);
                var policy = bootstrap.RemoteDefaults();
                return station != null && station.ServiceOnline && policy != null && persistence.OrdinaryAllowed(id) &&
                    station.Club.Equals(policy.Club, StringComparison.OrdinalIgnoreCase) && !store.PcBusy(id) &&
                    releases.Target(id)?.State is not ("queued" or "waiting" or "downloading" or
                    "applying") ? policy.Ssh : null;
            }

            string? CurrentKey() => CurrentPolicy() != null ? bootstrap.RemoteDefaults()?.ReleasePublicKey : null;
            return await StationSshTrust.TransitionUpdater(database, dataDir, id, req, CurrentPolicy, CurrentKey,
                ctx.RequestAborted);
        }
        finally
        {
            deploymentGate.Release();
        }
    }
}
