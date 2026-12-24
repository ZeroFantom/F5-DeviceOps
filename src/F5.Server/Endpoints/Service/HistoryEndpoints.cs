using F5.Shared;
using static RequestProtocol;

/// <summary>Приём служебных событий и кадров записи.</summary>
internal sealed class ServiceHistoryEndpoints(
    Store store,
    EventStore events,
    Releases releases,
    RecordingSessions recordings)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder service)
    {
        service.MapPost("/events", PostEvents);
        service.MapPost("/component-events/{source}", PostComponentEvents);
        service.MapPost("/recording", PostRecording);
    }

    /// <summary>Пакет событий службы.</summary>
    IResult PostEvents(
        HttpContext ctx,
        string id,
        EventBatch batch) => !store.Auth(id, Bearer(ctx), true) ? Results.Unauthorized() : events.Append(id, "service",
            batch) ? Results.NoContent() : Results.BadRequest();
    /// <summary>Пакет структурированных событий Worker или Updater через службу.</summary>
    IResult PostComponentEvents(
        HttpContext ctx,
        string id,
        string source,
        EventBatch batch) => !store.Auth(id, Bearer(ctx),
            true) ? Results.Unauthorized() : !ComponentEventSpool.SourceValid(source) ? Results.BadRequest() : events.Append(id, source, batch) ? Results.NoContent() : Results.BadRequest();
    /// <summary>Передать состояние видимого редактора записи.</summary>
    IResult PostRecording(
        HttpContext ctx,
        string id,
        RecordingFrame frame) => store.ServiceWrite(id, Bearer(ctx), (
        ) => releases.Target(id)?.State == "applying" ? Results.Conflict() : recordings.Exchange(id, frame));
}
