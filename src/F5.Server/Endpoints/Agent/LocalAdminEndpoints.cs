using F5.Shared;
using static RequestProtocol;

/// <summary>Локальный PIN, сведения о ПО и разрешения на обслуживание игр.</summary>
internal sealed class AgentLocalAdminEndpoints(Store store, SoftwareStore software, VendorCatalog vendorCatalog)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder agent)
    {
        agent.MapGet("/software", GetSoftware);
        agent.MapPost("/admin-pin/logout", PostAdminPinLogout);
        agent.MapPost("/admin-pin/game-update-pilot", (
            HttpContext ctx,
            string id,
            AdminPinSession req) => !store.Auth(id, Bearer(ctx)) ? Results.Unauthorized() : Results.StatusCode(410));
        agent.MapPost("/jobs/{jobId}/game-update-permit", PostJobsGameUpdatePermit);
        agent.MapPost("/admin-pin/game-update-permit/{jobId}", PostAdminPinGameUpdatePermit);
        agent.MapPost("/admin-pin/software", PostAdminPinSoftware);
        agent.MapPost("/admin-pin/peripheral-report", PostAdminPinPeripheralReport);
    }

    /// <summary>Инвентаризация ПО и игр только собственного ПК (токен агента).</summary>
    IResult GetSoftware(
        HttpContext ctx,
        string id) => !store.Auth(id, Bearer(ctx)) ? Results.Unauthorized() : store.PinStatus(id,
            null).Configured ? Results.StatusCode(403) : Results.Ok(software.Read(id, vendorCatalog.View(),
            store.RgbSnapshot(id)));
    /// <summary>Завершить локальный PIN-сеанс.</summary>
    IResult PostAdminPinLogout(HttpContext ctx, string id, AdminPinSession req)
    {
        if (!store.Auth(id, Bearer(ctx)))
            return Results.Unauthorized();
        store.RevokePin(id, req.Session);
        return Results.NoContent();
    }

    /// <summary>Одноразовый допуск доставленного задания обновления игры.</summary>
    IResult PostJobsGameUpdatePermit(HttpContext ctx, string id, string jobId)
    {
        if (!store.Auth(id, Bearer(ctx)))
            return Results.Unauthorized();
        if (!Guid.TryParseExact(jobId, "N", out _))
            return Results.BadRequest();
        return store.ConsumeGameUpdatePermit(id, jobId, null, remote: true) ? Results.NoContent() : Results.StatusCode(403);
    }

    /// <summary>Одноразовое разрешение целевого обновления игры.</summary>
    IResult PostAdminPinGameUpdatePermit(HttpContext ctx, string id, string jobId, AdminPinSession req)
    {
        if (!store.Auth(id, Bearer(ctx)))
            return Results.Unauthorized();
        if (!Guid.TryParseExact(jobId, "N", out _))
            return Results.BadRequest();
        return store.ConsumeGameUpdatePermit(id, jobId, req.Session) ? Results.NoContent() : Results.StatusCode(403);
    }

    /// <summary>Чтение инвентаризации в административном сеансе.</summary>
    IResult PostAdminPinSoftware(
        HttpContext ctx,
        string id,
        AdminPinSession req) => !store.Auth(id, Bearer(ctx)) ? Results.Unauthorized() : !store.PinStatus(id,
            req.Session).SessionValid ? Results.StatusCode(403) : Results.Ok(software.Read(id, vendorCatalog.View(),
            store.RgbSnapshot(id)));
    /// <summary>Сохранить итог локальной проверки периферии.</summary>
    IResult PostAdminPinPeripheralReport(
        HttpContext ctx,
        string id,
        LocalPeripheralReport req) =>
            !store.Auth(id, Bearer(ctx)) ? Results.Unauthorized() : store.SaveLocalPeripheralReport(id,
            req) ? Results.NoContent() : Results.StatusCode(403);
}
