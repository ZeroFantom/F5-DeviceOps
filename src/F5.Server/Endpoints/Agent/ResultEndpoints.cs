using F5.Shared;
using static RequestProtocol;

/// <summary>Запись результата задания и снимка процессов Agent.</summary>
internal sealed class AgentResultEndpoints(Store store, LiveProcesses live)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder agent)
    {
        agent.MapPost("/process-view", PostProcessView);
        agent.MapPost("/jobs/{jobId}/result", PostJobsResult);
    }

    /// <summary>Снимок процессов текущего сеанса.</summary>
    IResult PostProcessView(
        HttpContext ctx,
        string id,
        ProcessReport req) => !store.Auth(id, Bearer(ctx)) ? Results.Unauthorized() : live.Report(id,
            req) ? Results.NoContent() : Results.Conflict();
    /// <summary>Записать результат задания.</summary>
    IResult PostJobsResult(HttpContext ctx, string id, string jobId, JobResult req)
    {
        if (!store.Auth(id, Bearer(ctx)))
            return Results.Unauthorized();
        if (req.State is not ("completed" or "failed" or "declined" or "cancelled") || req.Summary is null ||
            req.Summary.Length > 8000)
            return Results.BadRequest();
        return store.Complete(id, jobId, req, false) ? Results.Ok() : Results.NotFound();
    }
}
