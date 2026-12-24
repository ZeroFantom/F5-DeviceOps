using F5.Shared;
using static RequestProtocol;

/// <summary>Политики станций, локальный PIN и правила браузеров.</summary>
internal sealed class AdminPolicyEndpoints(
    Store store,
    IRequestAccess access,
    EventStore events,
    Releases releases)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/club-admin-pin", () => Results.Ok(store.ClubPinState()));
        admin.MapPost("/club-admin-pin", PostClubAdminPin);
        admin.MapPost("/agents/admin-pin", PostAgentsAdminPin);
        admin.MapPost("/agents/{id}/browser-privacy/rollback", PostAgentsBrowserPrivacyRollback);
        admin.MapGet("/station-policies", () => Results.Ok(store.StationPolicies()));
        admin.MapPost("/station-policies", PostStationPolicies);
        admin.MapPost("/station-policies/cancel", PostStationPoliciesCancel);
    }

    /// <summary>Назначить или изменить единый PIN клуба.</summary>
    IResult PostClubAdminPin(HttpContext ctx, ClubPinChange req)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!req.Confirm || !AdminPins.Valid(req.Pin))
            return Results.BadRequest(new { error = "Подтвердите PIN из 6–10 цифр для всех ПК клуба." });
        try
        {
            store.SetClubPin(req.Pin);
            events.Audit("club admin PIN rotated actor=" + (access.AuditActor(ctx)));
            return Results.NoContent();
        }
        catch (InvalidDataException e)
        {
            return Results.Conflict(new { error = e.Message });
        }
    }

    /// <summary>Назначить или заменить PIN администратора на выбранных ПК.</summary>
    IResult PostAgentsAdminPin(HttpContext ctx, AdminPinSet req)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (store.ClubPinConfigured)
            return Results.Conflict(new { error = "Используйте единый PIN клуба." });
        if (!AdminPins.Valid(req.Pin) || req.AgentIds is not { Length: >= 1 and <= 100 } || req.AgentIds.Any(id =>
            !Guid.TryParseExact(id, "N", out _)))
            return Results.BadRequest(new { error = "Выберите 1–100 ПК и PIN из 6–10 цифр." });
        return store.SetPins(req.AgentIds, req.Pin) ? Results.NoContent() : Results.NotFound();
    }

    /// <summary>Откат политики браузера.</summary>
    IResult PostAgentsBrowserPrivacyRollback(string id, BrowserRollbackRequest req)
    {
        if (!req.Confirm || !Guid.TryParseExact(req.BackupId, "N", out _))
            return Results.BadRequest();
        if (releases.Target(id)?.State == "applying")
            return Results.Conflict(new { error = "На ПК применяется релиз F5" });
        return store.QueueBrowserRollback(id, req.BackupId) switch
        {
            null => Results.NotFound(),
            { State: "busy" } => Results.Conflict(new { error = "ПК занят" }),
            { State: "old-service" } => Results.Conflict(new { error = "Требуется совместимая служба" }),
            { State: "not-ready" } =>
                Results.Conflict(new { error = "Выберите последнюю успешную операцию приватности без последующих изменений или попыток отката" }),
            var j => Results.Ok(j)};
    }

    /// <summary>Назначить настройки браузеров и подсветки.</summary>
    IResult PostStationPolicies(StationPolicyRequest req, HttpContext ctx)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (req.Steps() is not { } steps)
            return Results.BadRequest(new { error = "Проверьте выбранные ПК и параметры. Установку Redragon подтвердите отдельно от браузеров и цветов." });
        return Results.Ok(store.AssignPolicies(req.AgentIds, steps, access.AuditActor(ctx)));
    }

    /// <summary>Отменить ожидающие шаги плана.</summary>
    IResult PostStationPoliciesCancel(CancelStationPolicy req, HttpContext ctx)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!req.Confirm || !Guid.TryParseExact(req.Id, "N", out _) || !Guid.TryParseExact(req.PlanId, "N", out _))
            return Results.BadRequest();
        return store.CancelPolicy(req) ? Results.NoContent() : Results.Conflict(new { error = "Назначение изменилось или уже передано." });
    }
}
