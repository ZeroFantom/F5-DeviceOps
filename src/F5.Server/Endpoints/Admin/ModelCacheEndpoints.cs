using F5.Shared;
using static RequestProtocol;
using System.Collections.Concurrent;
using System.Text.Json;

/// <summary>Проверка и подготовка локального кеша моделей.</summary>
internal sealed class AdminModelCacheEndpoints(
    Store store,
    ClubStorage clubStorage,
    ConcurrentDictionary<string, (string Revision, ModelCacheReport Report)> modelCacheReports,
    ModelCacheJobs modelCacheJobs,
    DependencyDiagnostics dependencyDiagnostics)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/guest-support/{id}/model-cache", GetGuestSupportModelCache);
        admin.MapPost("/guest-support/{id}/model-cache/verify", PostGuestSupportModelCacheVerify);
        admin.MapPost("/guest-support/{id}/model-cache/fill", PostGuestSupportModelCacheFill);
        admin.MapPost("/guest-support/{id}/model-cache/cancel", PostGuestSupportModelCacheCancel);
    }

    /// <summary>Состояние кеша AI-модели.</summary>
    IResult GetGuestSupportModelCache(string id)
    {
        var club = store.ClubOf(id);
        if (club == null)
            return Results.NotFound();
        var revision = clubStorage.Revision(club);
        var last = modelCacheReports.GetValueOrDefault(club.Trim().ToUpperInvariant());
        var job = modelCacheJobs.View(club);
        return Results.Ok(new { configured = revision != null, parts = ModelCacheCatalog.Parts,
            report = last.Revision == revision ? last.Report : null, job = job?.Revision == revision ? job : null });
    }

    /// <summary>Проверить кеш AI-модели.</summary>
    async Task<IResult> PostGuestSupportModelCacheVerify(HttpContext ctx, string id)
    {
        var club = store.ClubOf(id);
        if (club == null)
            return Results.NotFound();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            limit.CancelAfter(TimeSpan.FromMinutes(10));
            var revision = clubStorage.Revision(club);
            var report = await clubStorage.VerifyModels(club, limit.Token);
            if (revision == null || revision != clubStorage.Revision(club))
                return Results.Conflict(new { error = "Хранилище изменилось. Повторите проверку." });
            modelCacheReports[club.Trim().ToUpperInvariant()] = (revision, report);
            return Results.Ok(report);
        }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            dependencyDiagnostics.Report(DependencyDiagnostics.Failure.NasVerify, e);
            return Results.Json(new { error = "Хранилище недоступно или проверка не завершена" }, statusCode: 502);
        }
    }

    /// <summary>Заполнить кеш AI-модели.</summary>
    IResult PostGuestSupportModelCacheFill(string id, ModelCacheFillRequest req)
    {
        if (!req.Confirm)
            return Results.BadRequest();
        var club = store.ClubOf(id);
        if (club == null)
            return Results.NotFound();
        if (clubStorage.Revision(club) == null)
            return Results.Conflict(new { error = "Хранилище клуба недоступно" });
        var job = modelCacheJobs.Start(club);
        return job == null ? Results.Conflict(new { error = "Уже заполняется кеш модели" }) : Results.Json(job,
            statusCode: 202);
    }

    /// <summary>Отменить заполнение кеша.</summary>
    IResult PostGuestSupportModelCacheCancel(string id, ModelCacheFillRequest req)
    {
        if (!req.Confirm)
            return Results.BadRequest();
        var club = store.ClubOf(id);
        if (club == null)
            return Results.NotFound();
        return modelCacheJobs.Cancel(club) ? Results.Accepted() : Results.Conflict(new { error = "Нет активной операции этого клуба" });
    }
}
