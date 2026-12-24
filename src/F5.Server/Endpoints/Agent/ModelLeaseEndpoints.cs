using F5.Shared;
using static RequestProtocol;

/// <summary>Выдача и завершение разрешений на загрузку моделей.</summary>
internal sealed class AgentModelLeaseEndpoints(
    Store store,
    AiTuning aiTuning,
    GuestSupport guestSupport,
    AiDownloadSlots aiDownloads,
    ClubStorage clubStorage)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder agent)
    {
        agent.MapPost("/ai-download/claim", PostAiDownloadClaim);
        agent.MapPost("/ai-download/finish", PostAiDownloadFinish);
    }

    /// <summary>Получить слот скачивания AI.</summary>
    IResult PostAiDownloadClaim(HttpContext ctx, string id, AiDownloadClaim req)
    {
        if (req.Profile != "enhanced")
            return Results.BadRequest();
        IResult result = Results.Conflict();
        if (!store.AgentWrite(id, Bearer(ctx), () =>
        {
            var pc = store.Views().FirstOrDefault(a => a.Id == id);
            var policy = aiTuning.Policy(id, guestSupport.State(id));
            if (pc == null || !pc.Online || !pc.ServiceOnline || !policy.Enabled || !policy.AiAutoDownload ||
                policy.AiProfile?.Key != req.Profile || pc.Jobs.Any(j => j.State is "queued" or "delivered"))
            {
                result = Results.StatusCode(403);
                return;
            }

            var grant = aiDownloads.Claim(id, pc.Club, req.Profile, DateTimeOffset.UtcNow);
            result = grant == null ? Results.Conflict(new { error = "Все слоты заняты" }) : Results.Ok(grant with { UseCache = req.Profile == "enhanced" && clubStorage.UseModelCache(pc.Club) });
        }))
            return Results.Unauthorized();
        return result;
    }

    /// <summary>Освободить слот AI.</summary>
    IResult PostAiDownloadFinish(HttpContext ctx, string id, AiDownloadFinish req)
    {
        if (!Guid.TryParseExact(req.Id, "N", out _))
            return Results.BadRequest();
        bool removed = false;
        if (!store.AgentWrite(id, Bearer(ctx), (
            ) => removed = aiDownloads.Finish(id, req.Id, DateTimeOffset.UtcNow)))
            return Results.Unauthorized();
        return removed ? Results.NoContent() : Results.NotFound();
    }
}
