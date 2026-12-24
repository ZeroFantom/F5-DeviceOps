using F5.Shared;
using static RequestProtocol;
using System.Security.Cryptography;

/// <summary>Доставка утверждённых пакетов и сценариев для выданного задания.</summary>
internal sealed class ServicePackageEndpoints(Store store, NetworkPackages networkPackages, AssetStore assets)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder service)
    {
        service.MapGet("/jobs/{jobId}/network/{product}/{item}", GetJobsNetwork);
        service.MapPost("/jobs/{jobId}/package", PostJobsPackage);
        service.MapGet("/jobs/{jobId}/scenario/{sha}", GetJobsScenario);
    }

    /// <summary>Загрузка манифеста или MSI для активного сетевого задания службы.</summary>
    IResult GetJobsNetwork(HttpContext ctx, string id, string jobId, string product, string item)
    {
        if (!store.Auth(id, Bearer(ctx), true))
            return Results.Unauthorized();
        if (!store.ActiveNetworkJob(id, jobId, product))
            return Results.NotFound();
        return networkPackages.Get(product, item, ctx.Request.IsHttps && ctx.Request.Headers["X-F5-Network-Defaults"] == "1");
    }

    /// <summary>Получение официального пакета через кеш для активного задания.</summary>
    async Task<IResult> PostJobsPackage(HttpContext ctx, string id, string jobId, PackageRequest req)
    {
        if (!store.Auth(id, Bearer(ctx), true))
            return Results.Unauthorized();
        var kind = store.ActiveInstall(id, jobId);
        if (kind == null)
            return Results.NotFound();
        var launcher = req.IsLauncherPackage(kind);
        Uri? uri = null;
        if (!launcher && (req.Sha256 != null || req.Size != null || req.Url is not { Length: > 0 and <= 1024 } ||
            !Uri.TryCreate(req.Url, UriKind.Absolute, out uri) || !CentralAssets.AllowedUrl(kind, uri)))
            return Results.BadRequest(new { error = "Недопустимый URL пакета" });
        try
        {
            var club = store.ClubOf(id);
            if (club == null)
                return Results.NotFound();
            var cached = launcher ? await assets.LauncherPackage(club, kind, req,
                ctx.RequestAborted) : await assets.Get(club, kind, uri!, ctx.RequestAborted);
            if (!store.Auth(id, Bearer(ctx), true) || store.ActiveInstall(id, jobId) != kind)
            {
                await cached.Stream.DisposeAsync();
                return Results.NotFound();
            }

            ctx.Response.Headers["X-F5-SHA256"] = cached.Sha256;
            ctx.Response.Headers["X-F5-Cache"] = cached.Hit ? "HIT" : "MISS";
            return Results.File(cached.Stream, "application/octet-stream");
        }
        catch (Exception e) when (e is IOException or HttpRequestException or OperationCanceledException or InvalidDataException)
        {
            return Results.Problem("Кеш или источник производителя недоступен", statusCode: 502);
        }
    }

    /// <summary>Утверждённый сценарий по SHA-256 для активного задания.</summary>
    IResult GetJobsScenario(HttpContext ctx, string id, string jobId, string sha)
    {
        if (!store.Auth(id, Bearer(ctx), true))
            return Results.Unauthorized();
        var kind = store.ActiveInstall(id, jobId);
        if (kind == null)
            return Results.NotFound();
        if (!CentralAssets.HashValid(sha))
            return Results.BadRequest();
        var scenario = assets.Scenario(kind, sha);
        return scenario == null ? Results.NotFound() : Results.Ok(scenario);
    }
}
