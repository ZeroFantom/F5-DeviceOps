using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
using static RequestProtocol;

/// <summary>Задание отдельной станции и отмена ожидающей операции.</summary>
internal sealed class AdminStationJobEndpoints(Store store, IRequestAccess access)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapPost("/agents/{id}/jobs/{kind}", PostAgentsJobs);
        admin.MapPost("/agents/{id}/jobs/{jobId}/cancel", PostAgentsJobsCancel);
    }

    /// <summary>Поставить задание в очередь.</summary>
    IResult PostAgentsJobs(string id, string kind)
    {
        if (kind is not ("inventory" or CommandId.DeviceTest or CommandId.AgentFullscreen))
            return Results.BadRequest(new { error = "Неизвестный тип задачи" });
        return store.Queue(id, kind) switch
        {
            null => Results.NotFound(),
            { State: "busy" } => Results.Conflict(new { error = "У агента уже есть активная задача" }),
            { State: "offline" } =>
                Results.Conflict(new { error = "Агент не в сети: запустите приложение в пользовательском сеансе." }),
            { State: "old-agent" } =>
                Results.Conflict(new { error = "Требуется совместимая версия агента (полноэкранный режим: 0.9.2+)." }),
            var j => Results.Ok(j)};
    }

    /// <summary>Отменить задание в очереди или запросить остановку.</summary>
    IResult PostAgentsJobsCancel(HttpContext ctx, string id, string jobId)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!Guid.TryParseExact(id, "N", out _) || !Guid.TryParseExact(jobId, "N", out _))
            return Results.BadRequest();
        var active = false;
        if (ctx.Request.Query.TryGetValue("active", out var values) && (values.Count != 1 ||
            !bool.TryParse(values[0], out active)))
            return Results.BadRequest();
        return store.CancelJob(id, jobId, access.AuditActor(ctx), active) switch
        {
            null => Results.NotFound(),
            { State: "cancelled" } j => Results.Ok(j),
            { State: "delivered", CancelRequested: true } j when active => Results.Ok(j),
            _ => Results.Conflict(new { error = "Задание уже передано, завершено или истекло. Отмена после доставки не гарантируется." })};
    }
}
