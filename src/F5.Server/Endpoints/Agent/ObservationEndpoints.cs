using F5.Shared;
using static RequestProtocol;

/// <summary>Получение правил и отправка событий, использования устройств и предупреждений.</summary>
internal sealed class AgentObservationEndpoints(
    Store store,
    DownloadPolicies downloadPolicies,
    DownloadAlertStore downloadAlerts,
    RealtimeSignals signals,
    DeviceUseStore deviceUse,
    EventStore events)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder agent)
    {
        agent.MapGet("/download-rules", (
            HttpContext ctx,
            string id) => store.Auth(id, Bearer(ctx)) ? Results.Ok(downloadPolicies.ForAgent()) : Results.Unauthorized());
        agent.MapPost("/download-alert", (
            HttpContext ctx,
            string id,
            DownloadMatch report) => store.Auth(id, Bearer(ctx)) ? downloadAlerts.Record(id, report,
                signals.Events) : Results.Unauthorized());
        agent.MapPost("/device-use/record", (
            HttpContext ctx,
            string id,
            DeviceUseMinute report) => store.Auth(id, Bearer(ctx)) ? deviceUse.Record(id, report,
                DateTimeOffset.UtcNow) : Results.Unauthorized());
        agent.MapPost("/events", PostEvents);
    }

    /// <summary>Пакет событий агента.</summary>
    IResult PostEvents(
        HttpContext ctx,
        string id,
        EventBatch batch) => !store.Auth(id, Bearer(ctx)) ? Results.Unauthorized() : events.Append(id, "agent",
            batch) ? Results.NoContent() : Results.BadRequest();
}
