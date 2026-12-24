using F5.Shared;
using static RequestProtocol;
using System.Collections.Concurrent;

/// <summary>Передача разрешённой части модели с ограничением времени.</summary>
internal sealed class AgentModelStreamEndpoints(
    Store store,
    AiTuning aiTuning,
    GuestSupport guestSupport,
    AiDownloadSlots aiDownloads,
    ConcurrentDictionary<string, byte> modelCacheTransfers,
    ClubStorage clubStorage,
    DependencyDiagnostics dependencyDiagnostics)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder agent)
    {
        agent.MapGet("/ai-model/{lease}/{part:int}", GetAiModel);
    }

    /// <summary>Получить часть AI-модели.</summary>
    async Task GetAiModel(HttpContext ctx, string id, string lease, int part)
    {
        if (!store.Auth(id, Bearer(ctx)))
        {
            ctx.Response.StatusCode = 401;
            return;
        }

        if (!Guid.TryParseExact(lease, "N", out _) || part < 0 || part > AiModelFiles.LicenseIndex)
        {
            ctx.Response.StatusCode = 400;
            return;
        }

        var club = store.ClubOf(id);
        if (club == null)
        {
            ctx.Response.StatusCode = 404;
            return;
        }

        bool Authorized()
        {
            if (!store.Auth(id, Bearer(ctx)) || !string.Equals(store.ClubOf(id), club, StringComparison.OrdinalIgnoreCase))
                return false;
            var policy = aiTuning.Policy(id, guestSupport.State(id));
            return policy.Enabled && policy.AiAutoDownload && policy.AiProfile?.Key == "enhanced" &&
                aiDownloads.Owns(id, club, lease, DateTimeOffset.UtcNow);
        }

        if (!Authorized())
        {
            ctx.Response.StatusCode = 403;
            return;
        }

        if (!modelCacheTransfers.TryAdd(lease, 0))
        {
            ctx.Response.StatusCode = 409;
            return;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromMinutes(40));
            if (!await clubStorage.SendModel(club, part, ctx, Authorized, timeout.Token))
                ctx.Response.StatusCode = 404;
        }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            dependencyDiagnostics.Report(DependencyDiagnostics.Failure.NasStream, e);
            if (ctx.Response.HasStarted)
                ctx.Abort();
            else
                ctx.Response.StatusCode = 502;
        }
        finally
        {
            modelCacheTransfers.TryRemove(lease, out _);
        }
    }
}
