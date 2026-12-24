using F5.Shared;
using static RequestProtocol;

/// <summary>История операций, события сервера и станции.</summary>
internal sealed class AdminHistoryEndpoints(OperationTracker operations, EventStore events, Store store)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/operations", GetOperations);
        admin.MapGet("/operations/history", GetOperationsHistory);
        admin.MapGet("/operations/{id}", (
            string id) => operations.Get(id) is { } state ? Results.Ok(state) : Results.NotFound());
        admin.MapGet("/events", (
            int? limit) => Results.Ok(events.View("server", limit ?? DeviceOpsDefaults.Server.DefaultEventCount)));
        admin.MapGet("/agents/{id}/events", (
            string id,
            int? limit) => store.Exists(id) ? Results.Ok(events.View(id,
                limit ?? DeviceOpsDefaults.Server.DefaultEventCount)) : Results.NotFound());
    }

    /// <summary>История серверных операций.</summary>
    IResult GetOperations(string? status, int? limit)
    {
        try
        {
            return Results.Ok(operations.List(status, limit ?? 100));
        }
        catch (InvalidDataException e)
        {
            return Results.BadRequest(new { error = e.Message });
        }
    }

    /// <summary>Поиск по истории операций сервера.</summary>
    IResult GetOperationsHistory(string? status, string? kind, string? query, int? limit, int? offset)
    {
        try
        {
            return Results.Ok(operations.History(status, kind, query, limit ?? 50, offset ?? 0));
        }
        catch (InvalidDataException e)
        {
            return Results.BadRequest(new { error = e.Message });
        }
    }
}
