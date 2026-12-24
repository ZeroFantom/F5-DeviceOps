using F5.Shared;
using static RequestProtocol;

/// <summary>Обслуживание лаунчеров, проверка и восстановление игр.</summary>
internal sealed class AdminGameEndpoints(
    Store store,
    LauncherMaintenance launcherMaintenance,
    IRequestAccess access,
    GameAvailability availability,
    Releases releases,
    ClubCompatibilityPolicy compatibilityPolicy,
    ClubAnalytics analytics)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/agents/{id}/launcher-maintenance/{launcher}", GetAgentsLauncherMaintenance);
        admin.MapPost("/agents/{id}/launcher-maintenance/{launcher}/{action}", PostAgentsLauncherMaintenance);
        admin.MapGet("/agents/{id}/game-maintenance", GetAgentsGameMaintenance);
        admin.MapGet("/agents/{id}/game-recovery-jobs", (
            string id) => store.GameRecoveryJobs(id) is { } jobs ? Results.Ok(jobs) : Results.NotFound());
        admin.MapPost("/agents/{id}/game-recovery-jobs/{jobId}/review", PostAgentsGameRecoveryJobsReview);
        admin.MapPost("/agents/{id}/game-recovery/{game}", PostAgentsGameRecovery);
        admin.MapPost("/agents/{id}/launcher-review/{launcher}", PostAgentsLauncherReview);
        admin.MapPost("/agents/{id}/software-review/{component}", PostAgentsSoftwareReview);
    }

    /// <summary>Прочитать запись ручного обслуживания лаунчера.</summary>
    IResult GetAgentsLauncherMaintenance(string id, string launcher)
    {
        if (!store.Exists(id))
            return Results.NotFound();
        if (LauncherWorkflow.Find(launcher) == null)
            return Results.BadRequest(new { error = "Неизвестный лаунчер." });
        return Results.Ok(new { entry = launcherMaintenance.Read(id, launcher) });
    }

    /// <summary>Зафиксировать исходную версию, сравнить свежую опись или завершить без подтверждения.</summary>
    IResult PostAgentsLauncherMaintenance(
        HttpContext ctx,
        string id,
        string launcher,
        string action,
        LauncherMaintenance.Request req)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!store.Exists(id))
            return Results.NotFound();
        if (LauncherWorkflow.Find(launcher) == null || action is not ("start" or "finish" or "cancel") || !req.Confirm)
            return Results.BadRequest(new { error = "Подтвердите допустимое действие." });
        if (action == "start" && (availability.GameWindow(id) == null || store.PcBusy(id) || store.GameReviewPending(id) ||
            releases.Target(id)?.State == "applying"))
            return Results.Conflict(new { error = "Проверьте доступность рабочего стола, подключение станции и текущие задания." });
        try
        {
            var actor = access.AuditActor(ctx);
            return Results.Ok(new { entry = launcherMaintenance.Change(id, launcher, action, req, actor,
                DateTimeOffset.UtcNow) });
        }
        catch (InvalidDataException e)
        {
            return Results.BadRequest(new { error = e.Message });
        }
    }

    /// <summary>Предварительная готовность к обслуживанию игр.</summary>
    IResult GetAgentsGameMaintenance(string id)
    {
        if (!store.Exists(id))
            return Results.NotFound();
        var policy = compatibilityPolicy.Read(id);
        var activity = analytics.GameActivity(id, DateTimeOffset.UtcNow);
        var reviewPending = store.GameReviewPending(id);
        var station = store.Views().FirstOrDefault(a => a.Id == id);
        var reason = station?.ServiceOnline != true ? "service" : !station.Online ? "agent" : reviewPending ? "review" : station.Snapshot?.GameRecoveryReady != true || !(station.RemoteCommands || station.AdminPinReady) ? "unsupported" : store.PcBusy(id) ? "busy" : activity == "unknown" ? "unknown" : availability.GameWindow(id) == null ? "idle" : null;
        return Results.Ok(new { mode = policy.Policy.Mode, windowUntil = policy.Maintenance?.Until, activity,
            ready = reason == null, reason, reviewPending, sessionState = policy.SessionState });
    }

    /// <summary>Подтверждение фактического итога сотрудником.</summary>
    IResult PostAgentsGameRecoveryJobsReview(
        HttpContext ctx,
        string id,
        string jobId,
        GameRecoveryReviewRequest req)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!store.Exists(id))
            return Results.NotFound();
        if (!GameRecoveryEvidence.Valid(req))
            return Results.BadRequest(new { error = "Подтвердите проверку результата или остановку операции и укажите примечание (1–500 символов)." });
        var actor = access.AuditActor(ctx);
        var result = store.ReviewGameRecovery(id, jobId, req, actor);
        return result == null ? Results.Conflict(new { error = "Задание ещё не завершено, уже проверено или не принадлежит станции." }) : Results.Ok(result);
    }

    /// <summary>Целевое обслуживание игры.</summary>
    IResult PostAgentsGameRecovery(HttpContext ctx, string id, string game, GameRecoveryRequest req)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (req.Action is not (null or "repair" or "update"))
            return Results.BadRequest(new { error = "Неизвестная операция." });
        var kind = (req.Action == "update" ? "game-update-" : "game-recovery-") + game;
        if (!req.Confirm || GameRecovery.Guide(kind) == null)
            return Results.BadRequest(new { error = "Требуется подтверждение и поддерживаемая игра." });
        return store.Queue(id, kind, origin: F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,
            actor: access.AuditActor(ctx)) switch
        {
            null => Results.NotFound(),
            { State: "not-ready" } =>
                Results.Conflict(new { error = "Пилот обновления игры не допущен: проверьте новую версию агента и свежий однозначный манифест." }),
            { State: "busy" } => Results.Conflict(new { error = "ПК занят" }),
            { State: "offline" } => Results.Conflict(new { error = "Агент не в сети" }),
            { State: "old-agent" } => Results.Conflict(new { error = "Обновите Agent для удалённого обслуживания" }),
            { State: "review-required" } =>
                Results.Conflict(new { error = "Сначала зафиксируйте фактический итог предыдущего восстановления." }),
            { State: "maintenance-blocked" } =>
                Results.Conflict(new { error = "Для обслуживания нужен свежий отчёт от агента о доступности рабочего стола." }),
            var j => Results.Ok(j)};
    }

    /// <summary>Подтверждённое открытие официальной страницы лаунчера на ПК (без установки).</summary>
    IResult PostAgentsLauncherReview(string id, string launcher)
    {
        var kind = "launcher-review-" + launcher;
        if (!LauncherReview.Valid(kind))
            return Results.BadRequest(new { error = "Неизвестный лаунчер" });
        return store.Queue(id, kind) switch
        {
            null => Results.NotFound(),
            { State: "busy" } => Results.Conflict(new { error = "ПК занят" }),
            { State: "offline" } => Results.Conflict(new { error = "Агент не в сети" }),
            { State: "old-agent" } => Results.Conflict(new { error = "Требуется агент 0.7.4+ (серии 0.7–0.8)" }),
            var j => Results.Ok(j)};
    }

    /// <summary>Открыть официальный источник ПО на игровом ПК.</summary>
    IResult PostAgentsSoftwareReview(string id, string component)
    {
        var kind = "software-review-" + component;
        if (!LauncherReview.Valid(kind))
            return Results.BadRequest(new { error = "Неизвестный компонент" });
        return store.Queue(id, kind) switch
        {
            null => Results.NotFound(),
            { State: "busy" } => Results.Conflict(new { error = "ПК занят" }),
            { State: "offline" } => Results.Conflict(new { error = "Агент не в сети" }),
            { State: "old-agent" } => Results.Conflict(new { error = "Требуется агент 0.8.3+" }),
            var j => Results.Ok(j)};
    }
}
