using F5.Shared;
using static RequestProtocol;

/// <summary>Завершение задания службы и обновление состояния станции.</summary>
internal sealed class ServiceJobEndpoints(Store store)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder service)
    {
        service.MapPost("/jobs/{jobId}/result", PostJobsResult);
    }

    /// <summary>Служба: Записать результат задания.</summary>
    IResult PostJobsResult(HttpContext ctx, string id, string jobId, JobResult req)
    {
        if (!store.Auth(id, Bearer(ctx), true))
            return Results.Unauthorized();
        if (req.State is not ("completed" or "failed" or "declined" or "cancelled") || req.Summary is null ||
            req.Summary.Length > 8000)
            return Results.BadRequest();
        return store.Complete(id, jobId, req, true) ? Results.Ok() : Results.NotFound();
    }
}
