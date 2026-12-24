using F5.Shared;
using static RequestProtocol;

/// <summary>Проверка возможностей питания и отправка подтверждённой команды.</summary>
internal sealed class AdminPowerEndpoints(Store store, PowerControl powerControl, IRequestAccess access)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/agents/{id}/power-control", GetAgentsPowerControl);
        admin.MapPost("/agents/{id}/power-control", PostAgentsPowerControl);
    }

    /// <summary>Состояние аппаратного управления питанием.</summary>
    async Task<IResult> GetAgentsPowerControl(HttpContext ctx, string id)
    {
        var station = store.Views().FirstOrDefault(a => a.Id == id);
        return station == null ? Results.NotFound() : Results.Ok(await powerControl.Read(station, ctx.RequestAborted));
    }

    /// <summary>Подтверждённая однократная операция аппаратного питания.</summary>
    async Task<IResult> PostAgentsPowerControl(HttpContext ctx, string id, PowerControl.Request req)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!store.Exists(id))
            return Results.NotFound();
        return await powerControl.Execute(id, req, F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,
            access.AuditActor(ctx), ctx.RequestAborted);
    }
}
