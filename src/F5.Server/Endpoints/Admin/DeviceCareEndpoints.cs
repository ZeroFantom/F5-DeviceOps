using F5.Shared;
using static RequestProtocol;

/// <summary>Статистика использования и инциденты периферии.</summary>
internal sealed class AdminDeviceCareEndpoints(
    DeviceUseStore deviceUse,
    Store store,
    RealtimeSignals signals,
    Database database)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/device-care", () => deviceUse.View(store.Views(), DateTimeOffset.UtcNow));
        admin.MapPost("/agents/{id}/device-use", PostAgentsDeviceUse);
        admin.MapPost("/agents/{id}/device-care/dismiss", PostAgentsDeviceCareDismiss);
        admin.MapGet("/peripheral-incidents", GetPeripheralIncidents);
    }

    /// <summary>Настроить сбор суточных показателей.</summary>
    IResult PostAgentsDeviceUse(HttpContext ctx, string id, DeviceUseStore.Switch request)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.StatusCode(403);
        if (!store.Exists(id))
            return Results.NotFound();
        if(request.Transitions&&!request.Enabled)return Results.BadRequest();
        deviceUse.Configure(id, request.Enabled, DateTimeOffset.UtcNow,request.Transitions);
        signals.Wake(id, false);
        return Results.NoContent();
    }

    /// <summary>Снять предупреждение.</summary>
    IResult PostAgentsDeviceCareDismiss(HttpContext ctx, string id, DeviceUseStore.Acknowledge request)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.StatusCode(403);
        var pc = store.Views().FirstOrDefault(a => a.Id == id);
        return pc == null ? Results.NotFound() : deviceUse.Dismiss(pc, request, DateTimeOffset.UtcNow);
    }

    /// <summary>Свидетельства неисправностей периферии.</summary>
    IResult GetPeripheralIncidents(string? id, int? days, int? limit, int? offset)
    {
        if (offset < 0)
            return Results.BadRequest();
        var stations = store.Views();
        if (id != null && !stations.Any(a => a.Id == id))
            return Results.NotFound();
        return Results.Ok(PeripheralFaults.Read(database, id == null ? stations : stations.Where(a =>
            a.Id == id).ToArray(), days ?? 7, limit ?? 50, offset ?? 0, DateTimeOffset.UtcNow));
    }
}
