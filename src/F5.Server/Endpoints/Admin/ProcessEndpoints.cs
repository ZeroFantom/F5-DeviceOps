using F5.Shared;
using static RequestProtocol;

/// <summary>Состояние процессов и запись сценария на выбранной станции.</summary>
internal sealed class AdminProcessEndpoints(
    Releases releases,
    Store store,
    RecordingSessions recordings,
    LiveProcesses live,
    RealtimeSignals signals)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapPost("/agents/{id}/recording", PostAgentsRecording);
        admin.MapPost("/agents/{id}/process-view", PostAgentsProcessView);
        admin.MapPost("/agents/{id}/process-view/stop", PostAgentsProcessViewStop);
        admin.MapPost("/agents/{id}/process-view/startup", PostAgentsProcessViewStartup);
        admin.MapPost("/agents/{id}/process-view/close", PostAgentsProcessViewClose);
    }

    /// <summary>Управление записью действий на одной станции.</summary>
    IResult PostAgentsRecording(HttpContext ctx, string id, RecordingControl req)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (req.Command == "read")
            ctx.Items["recording-poll"] = true;
        bool eligible = req.Command is "start" or "play" && releases.Target(id)?.State != "applying" && store.CanRecord(id);
        if (req.Command == "play" && !store.PcServiceOnline(id, ReleaseVersion.Current))
            return Results.Conflict(new { error = "Для воспроизведения обновите станцию." });
        return recordings.Control(id, Secrets.Hash(Bearer(ctx)), req, eligible);
    }

    /// <summary>Открыть или продлить просмотр процессов.</summary>
    IResult PostAgentsProcessView(string id, LeaseRequest req)
    {
        if (!store.Exists(id))
            return Results.NotFound();
        try
        {
            return Results.Ok(live.Renew(id, req.LeaseId, req.StudioDialog, req.Startup, (
                ) => signals.Wake(id, false)));
        }
        catch (InvalidDataException e)
        {
            return Results.Conflict(new { error = e.Message });
        }
    }

    /// <summary>Закрыть просмотр процессов.</summary>
    IResult PostAgentsProcessViewStop(string id, LeaseRequest req)
    {
        live.Stop(id, req.LeaseId);
        return Results.NoContent();
    }

    /// <summary>Изменить состояние существующей записи автозагрузки текущего пользователя.</summary>
    IResult PostAgentsProcessViewStartup(string id, StartupRequest req)
    {
        if (!store.Exists(id))
            return Results.NotFound();
        try
        {
            live.ChangeStartup(id, req);
            signals.Wake(id, false);
            return Results.NoContent();
        }
        catch (InvalidDataException e)
        {
            return Results.Conflict(new { error = e.Message });
        }
    }

    /// <summary>Запросить штатное закрытие окна.</summary>
    IResult PostAgentsProcessViewClose(string id, CloseRequest req)
    {
        if (!store.Exists(id))
            return Results.NotFound();
        try
        {
            live.Close(id, req);
            signals.Wake(id, false);
            return Results.NoContent();
        }
        catch (InvalidDataException e)
        {
            return Results.Conflict(new { error = e.Message });
        }
    }
}
