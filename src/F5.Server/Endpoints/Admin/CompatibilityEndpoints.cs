using F5.Shared;
using static RequestProtocol;

/// <summary>Совместимость станций и согласованные окна обслуживания.</summary>
internal sealed class AdminCompatibilityEndpoints(
    ClubCompatibilityMonitor compatibilityMonitor,
    Store store,
    IRequestAccess access,
    ClubCompatibilityPolicy compatibilityPolicy,
    Releases releases,
    ReleasePersistenceGate persistence)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/station-compatibility", (
            ) => Results.Ok(compatibilityMonitor.Read(store.Views().ToArray(), DateTimeOffset.UtcNow)));
        admin.MapGet("/station-compatibility/{id}/policy", GetStationCompatibilityPolicy);
        admin.MapPost("/station-compatibility/{id}/policy", PostStationCompatibilityPolicy);
        admin.MapPost("/station-compatibility/{id}/maintenance", PostStationCompatibilityMaintenance);
        admin.MapDelete("/station-compatibility/{id}/maintenance/{windowId}", DeleteStationCompatibilityMaintenance);
        admin.MapPost("/station-compatibility/{id}/release-safety", ConfirmReleaseSafety);
        admin.MapDelete("/station-compatibility/{id}/release-safety", RevokeReleaseSafety);
    }

    /// <summary>Настроенный режим диска и временное окно.</summary>
    IResult GetStationCompatibilityPolicy(string id)
    {
        if (store.Views().FirstOrDefault(s => s.Id == id) is not { } station)
            return Results.NotFound();
        return Results.Ok(compatibilityPolicy.Read(id) with { ReleaseEvidence = ClubCompatibilityPolicy.CheckRelease(station,
            releases.ObservedTarget(id)), Persistence = persistence.Read(id) });
    }

    /// <summary>Подтвердить режим диска станции.</summary>
    IResult PostStationCompatibilityPolicy(HttpContext ctx, string id, ClubCompatibilityPolicy.Change req)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!store.Exists(id))
            return Results.NotFound();
        if (!ClubCompatibilityPolicy.Valid(req))
            return Results.BadRequest(new { error = "Подтвердите режим диска и актуальную ревизию." });
        var result = compatibilityPolicy.Set(id, req);
        if(result!=null)persistence.Revoke(id);
        return result == null ? Results.Conflict(new { error = "Политика изменена. Обновите данные." }) : Results.Ok(result);
    }

    /// <summary>Объявить временное окно обслуживания.</summary>
    IResult PostStationCompatibilityMaintenance(
        HttpContext ctx,
        string id,
        ClubCompatibilityPolicy.MaintenanceChange req)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!store.Exists(id))
            return Results.NotFound();
        if (!ClubCompatibilityPolicy.Valid(req))
            return Results.BadRequest(new { error = "Подтвердите окно от 5 до 60 минут." });
        if (!store.Views().Any(s => s.Id == id && s.ServiceOnline))
            return Results.Conflict(new { error = "Служба станции не в сети." });
        var result = compatibilityPolicy.Begin(id, req, access.AuditActor(ctx));
        return result == null ? Results.Conflict(new { error = "Уточните режим, ревизию или завершите прежнее окно." }) : Results.Ok(result);
    }

    /// <summary>Отдельное подтверждение администратором технического режима в LANGAME; не измерение разморозки.</summary>
    IResult ConfirmReleaseSafety(HttpContext ctx,string id,ReleasePersistenceGate.ConfirmRequest req)
    {
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        if(!store.Exists(id))return Results.NotFound();
        var result=persistence.Confirm(id,req,access.AuditActor(ctx));
        return result==null?Results.Conflict(new {error="Нужен актуальный Updater, свободная станция, совпадающие загрузка, тома и попытка. Проверьте технический режим."}):Results.Ok(result);
    }

    /// <summary>Отзывает только согласование загрузки обновления, не переключает режим станции.</summary>
    IResult RevokeReleaseSafety(HttpContext ctx,string id)
    {
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        if(!store.Exists(id))return Results.NotFound();
        persistence.Revoke(id);return Results.NoContent();
    }

    /// <summary>Закрыть конкретное окно обслуживания.</summary>
    IResult DeleteStationCompatibilityMaintenance(HttpContext ctx, string id, string windowId)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!store.Exists(id))
            return Results.NotFound();
        return compatibilityPolicy.End(id, windowId) ? Results.NoContent() : Results.NotFound();
    }
}
