using F5.Shared;
using static RequestProtocol;

/// <summary>Получение и подтверждение пакетов станции и Updater.</summary>
internal sealed class ServiceUpdateEndpoints(
    string? updatePilot,
    Store store,
    UpdaterSelfRelease updaterSelfRelease,
    BootstrapEnrollment bootstrap,
    BundledStationRelease stationRelease,
    Releases releases)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder service)
    {
        service.MapGet("/updater-release", GetUpdaterRelease);
        service.MapGet("/updater-release/{version}/{name}", GetUpdaterReleaseById);
        service.MapGet("/release-key", GetReleaseKey);
        service.MapGet("/release", GetRelease);
        service.MapGet("/release/{version}/{name}", GetReleaseById);
        service.MapPost("/release/report", PostReleaseReport);
    }

    /// <summary>Разрешает ключ самообновления только для выбранного пилотного ПК.</summary>
    string? UpdaterSelfKey(
        string id) => Releases.Allowed(updatePilot, id) && store.Exists(id) ? StationReleaseKey(id) : null;
    /// <summary>Проверка отдельного канала самообновления Updater.</summary>
    IResult GetUpdaterRelease(HttpContext ctx, string id)
    {
        if (!store.Auth(id, Bearer(ctx), true))
            return Results.Unauthorized();
        var key = UpdaterSelfKey(id);
        if (key == null || !updaterSelfRelease.Ready(ReleaseVersion.Current, key))
            return Results.NoContent();
        return Results.Ok(new { version = ReleaseVersion.Current, protocol = 1, busy = store.PcBusy(id) });
    }

    /// <summary>Получение подписанных файлов самообновления Updater.</summary>
    IResult GetUpdaterReleaseById(HttpContext ctx, string id, string version, string name)
    {
        if (!store.Auth(id, Bearer(ctx), true))
            return Results.Unauthorized();
        var key = UpdaterSelfKey(id);
        if (key == null || version != ReleaseVersion.Current || !updaterSelfRelease.Ready(version, key))
            return Results.NotFound();
        var stream = updaterSelfRelease.Open(version, name);
        return stream == null ? Results.NotFound() : Results.File(stream, "application/octet-stream");
    }

    /// <summary>Выбирает ключ поставки с учётом способа регистрации станции.</summary>
    string? StationReleaseKey(string id)
    {
        var policy = bootstrap.ReleaseDefaults();
        return policy == null ? bootstrap.EffectiveReleaseKey() : string.Equals(store.ClubOf(id), policy.Club,
            StringComparison.OrdinalIgnoreCase) ? policy.ReleasePublicKey : null;
    }

    /// <summary>Открытый ключ обновлений для зарегистрированной станции по HTTPS.</summary>
    IResult GetReleaseKey(HttpContext ctx, string id)
    {
        if (!store.Auth(id, Bearer(ctx), true))
            return Results.Unauthorized();
        return ctx.Request.IsHttps && StationReleaseKey(id) is { } key ? Results.Text(key) : Results.NotFound();
    }

    /// <summary>Получение назначенного релиза.</summary>
    IResult GetRelease(HttpContext ctx, string id)
    {
        if (!store.Auth(id, Bearer(ctx), true))
            return Results.Unauthorized();
        if (!Releases.Allowed(updatePilot, id))
            return Results.NoContent();
        if (stationRelease.VerifiedKey is { } key && key == StationReleaseKey(id) && store.AutomaticUpdateCandidate(id))
            releases.QueueAutomatic(id);
        var target = releases.Target(id);
        if (target == null || target.State is "completed" or "failed" or "rolled-back")
            return Results.NoContent();
        if (target.RequireAttempt && ctx.Request.Headers["X-F5-Update-Attempt"] != "1")
            return Results.NoContent();
        if (target.RepairId != null && ctx.Request.Headers["X-F5-Repair-Protocol"].ToString() != "2")
            return Results.NoContent();
        var busy = store.PcBusy(id);
        var now = DateTimeOffset.UtcNow;
        if (ctx.Request.IsHttps && !busy && target.State == "waiting" && target.RepairId == null &&
            ctx.Request.Headers["X-F5-Repair-Protocol"] == "2" && store.WaitingUpdater(id, now) is { } waitingPc &&
            UpdaterSelfKey(id) is { } waitingKey && updaterSelfRelease.Ready(ReleaseVersion.Current, waitingKey) &&
            releases.OfferWaitingUpdate(target, waitingPc, now))
            return Results.NoContent();
        if (ctx.Request.IsHttps && Releases.Interrupted(target, now))
        {
            var protocol = ctx.Request.Headers["X-F5-Rollout-Check"].ToString();
            if (protocol == "1")
                return Results.Ok(new { target.Version, target.State, busy, target.RepairId, target.RepairExpires, target.AttemptId,
                    applyingSince = target.Updated });
            if (protocol.Length == 0 && !busy && Releases.OfferSelfUpdate(target, store.RolloutEvidence(id), now) &&
                UpdaterSelfKey(id) is { } selfKey && updaterSelfRelease.Ready(ReleaseVersion.Current, selfKey))
                return Results.NoContent();
        }

        return Results.Ok(new { target.Version, target.State, busy, target.RepairId, target.RepairExpires, target.AttemptId });
    }

    /// <summary>Получение подписанного файла релиза.</summary>
    IResult GetReleaseById(HttpContext ctx, string id, string version, string name)
    {
        if (!Releases.Allowed(updatePilot, id))
            return Results.NotFound();
        if (!store.Auth(id, Bearer(ctx), true))
            return Results.Unauthorized();
        var t = releases.Target(id);
        if (t == null || t.Version != version ||
            t.RequireAttempt && ctx.Request.Headers["X-F5-Update-Attempt"] != "1" ||
            t.RepairId != null && ctx.Request.Headers["X-F5-Repair-Protocol"].ToString() != "2" ||
            t.State is "completed" or "failed" or "rolled-back")
            return Results.NotFound();
        var path = releases.FilePath(version, name);
        return path == null ? Results.NotFound() : Results.File(path, "application/octet-stream", enableRangeProcessing: true);
    }

    /// <summary>Отчёт Updater.</summary>
    IResult PostReleaseReport(HttpContext ctx, string id, ReleaseReport report)
    {
        if (report.State == "idle-check" || report.IdleCheck != null)
            return store.ServiceWrite(id, Bearer(ctx), (
                ) => ctx.Request.IsHttps && Releases.Allowed(updatePilot, id) &&
                    ctx.Request.Headers["X-F5-Rollout-Check"].ToString() == "1" &&
                    releases.ConfirmIdle(id, report, store.RolloutEvidence(id),
                    DateTimeOffset.UtcNow) ? Results.NoContent() : Results.Conflict());
        if (!store.Auth(id, Bearer(ctx), true))
            return Results.Unauthorized();
        if (report.RepairId != null && report.State is ("waiting" or "downloading" or "applying") &&
            ctx.Request.Headers["X-F5-Repair-Protocol"].ToString() != "2")
            return Results.Conflict();
        if (report.State == "applying" && store.PcBusy(id))
            return Results.Conflict();
        return releases.Report(id, report) ? Results.NoContent() : Results.Conflict();
    }
}
