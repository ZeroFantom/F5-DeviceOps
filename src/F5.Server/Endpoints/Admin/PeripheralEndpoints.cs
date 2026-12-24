using F5.Shared;
using static RequestProtocol;

/// <summary>Состояние звука и присутствие устройств.</summary>
internal sealed class AdminPeripheralEndpoints(
    Store store,
    AudioStatusStore audioStatus,
    PeripheralPresenceStore peripheralPresence)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/agents/{id}/audio-status", (
            string id) => store.Exists(id) ? Results.Ok(audioStatus.View(id, DateTimeOffset.UtcNow)) : Results.NotFound());
        admin.MapPost("/agents/{id}/audio-status", PostAgentsAudioStatus);
        admin.MapGet("/agents/{id}/peripheral-presence", (
            string id) => store.Exists(id) ? Results.Ok(peripheralPresence.View(id,
                DateTimeOffset.UtcNow)) : Results.NotFound());
    }

    /// <summary>Включить или отключить мониторинг состояния аудио.</summary>
    IResult PostAgentsAudioStatus(HttpContext ctx, string id, AudioStatusRequest req)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!req.Confirmed)
            return Results.BadRequest();
        return audioStatus.Configure(id, req) ? Results.NoContent() : Results.NotFound();
    }
}
