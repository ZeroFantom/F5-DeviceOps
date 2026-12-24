using F5.Shared;
using static RequestProtocol;

/// <summary>Профили ресурсов и состояние загрузок ИИ.</summary>
internal sealed class AdminModelPolicyEndpoints(
    Store store,
    AiDownloadSlots aiDownloads,
    AiTuning aiTuning,
    RealtimeSignals signals)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/guest-support/{id}/ai-downloads", GetGuestSupportAiDownloads);
        admin.MapGet("/guest-support/{id}/ai-profile", GetGuestSupportAiProfile);
        admin.MapPost("/guest-support/{id}/ai-profile", PostGuestSupportAiProfile);
    }

    /// <summary>Слоты скачивания AI.</summary>
    IResult GetGuestSupportAiDownloads(string id)
    {
        var pc = store.Views().FirstOrDefault(a => a.Id == id);
        return pc == null ? Results.NotFound() : Results.Ok(aiDownloads.View(pc.Club, DateTimeOffset.UtcNow));
    }

    /// <summary>Профиль ресурсов AI.</summary>
    IResult GetGuestSupportAiProfile(string id)
    {
        var pc = store.Views().FirstOrDefault(a => a.Id == id);
        return pc == null ? Results.NotFound() : Results.Ok(aiTuning.View(pc));
    }

    /// <summary>Изменить профиль ресурсов AI.</summary>
    IResult PostGuestSupportAiProfile(string id, AiTuningRequest req)
    {
        var pc = store.Views().FirstOrDefault(a => a.Id == id);
        if (pc == null)
            return Results.NotFound();
        if (!req.Confirm)
            return Results.BadRequest();
        try
        {
            var result = aiTuning.Change(pc, req);
            signals.Wake(id, false);
            return Results.Ok(result);
        }
        catch (InvalidDataException e)
        {
            return Results.Conflict(new { error = e.Message });
        }
    }
}
