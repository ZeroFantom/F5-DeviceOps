using F5.Shared;
using static RequestProtocol;

/// <summary>Получение и подтверждение пакетов станции и Updater.</summary>
internal sealed class ServiceUpdateEndpoints(
    string? updatePilot,
    Store store,
    UpdaterSelfRelease updaterSelfRelease,
    BootstrapEnrollment bootstrap,
    BundledStationRelease stationRelease,
    Releases releases,
    ReleasePersistenceGate persistence, LegacyTransitionAuthorizations legacyTransitions)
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
        service.MapGet("/release-safety", GetReleaseSafety);
        service.MapPost("/legacy-transition/admission", PostLegacyTransitionAdmission);
    }

    static ReleasePersistenceGate.RequestContext? Context(HttpContext ctx)
    {
        string? Header(string name)=>ctx.Request.Headers.TryGetValue(name,out var values)&&values.Count==1?values[0]:null;
        if(ctx.Request.Headers["X-F5-Update-Boot"].Count!=1||ctx.Request.Headers["X-F5-Update-Volumes"].Count!=1||
           ctx.Request.Headers["X-F5-Update-Session"].Count!=1||ctx.Request.Headers["X-F5-Persistence-Attempt"].Count>1||ctx.Request.Headers["X-F5-Uwf-History-Protocol"].Count>1||ctx.Request.Headers["X-F5-Uwf-History"].Count>1)return null;
        return ReleasePersistenceGate.Parse(Header("X-F5-Update-Boot"),Header("X-F5-Update-Volumes"),Header("X-F5-Update-Session"),Header("X-F5-Persistence-Attempt"),ctx.Request.Headers.ContainsKey("X-F5-Uwf-History-Protocol")||ctx.Request.Headers.ContainsKey("X-F5-Uwf-History"),Header("X-F5-Uwf-History"));
    }
    /// <summary>Одноразовая сверка подписанного помощника миграции по существующей регистрации станции.</summary>
    IResult PostLegacyTransitionAdmission(HttpContext ctx,string id,LegacyTransitionCheck request){
        if(!ctx.Request.IsHttps||!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();
        if(!Releases.Allowed(updatePilot,id))return Results.Conflict();
        var accepted=request.Phase=="deny"?legacyTransitions.Deny(id,request,(context,history)=>persistence.RecordLegacyNegative(id,context,history)):legacyTransitions.Check(id,request);
        if(!accepted)return Results.Conflict();
        return Results.NoContent();
    }

    /// <summary>Повторная проверка допуска до скачивания или записи; не переключает заморозку.</summary>
    IResult GetReleaseSafety(HttpContext ctx,string id,string purpose,string version)
    {
        if(!store.Auth(id,Bearer(ctx),true))return Results.Unauthorized();
        if(!Releases.Allowed(updatePilot,id)||purpose is not ("release" or "updater")||!ReleaseVersion.UpdateCompatible(version))
            return Results.BadRequest();
        if(purpose=="updater"){
            if(version!=ReleaseVersion.Current)return Results.NotFound();
            return Results.Ok(persistence.Check(id,null,Context(ctx),self:true));
        }
        var target=releases.Target(id);
        if(target==null||target.Version!=version||target.State is "completed" or "failed" or "rolled-back")return Results.NotFound();
        return Results.Ok(persistence.Check(id,target,Context(ctx),record:true,requireAttempt:true));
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
        if (key == null || !persistence.Check(id,null,Context(ctx),self:true).Allowed || !updaterSelfRelease.Ready(ReleaseVersion.Current, key))
            return Results.NoContent();
        return Results.Ok(new { version = ReleaseVersion.Current, protocol = 1, busy = store.PcBusy(id) });
    }

    /// <summary>Получение подписанных файлов самообновления Updater.</summary>
    IResult GetUpdaterReleaseById(HttpContext ctx, string id, string version, string name)
    {
        if (!store.Auth(id, Bearer(ctx), true))
            return Results.Unauthorized();
        var key = UpdaterSelfKey(id);
        if (key == null || !persistence.Check(id,null,Context(ctx),self:true).Allowed || version != ReleaseVersion.Current || !updaterSelfRelease.Ready(version, key))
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
        var context = Context(ctx);
        var permit = persistence.Check(id,target,context,record:true);
        if (!permit.Allowed && !Releases.Interrupted(target,now))
        {
            // Old Updaters treat a missing target as idle and may ask for a
            // self-update. Both package routes have their own admission gate.
            if(ctx.Request.Headers["X-F5-Persistence-Protocol"]!="1")return Results.NoContent();
            return Results.Ok(new {target.Version,target.State,busy=true,target.RepairId,target.RepairExpires,target.AttemptId});
        }
        if (permit.Allowed && !permit.Manual && !permit.EventCorroborated && permit.State=="ordinary-declared" && ctx.Request.IsHttps && !busy && target.State == "waiting" && target.RepairId == null &&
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
            if (permit.Allowed && !permit.Manual && !permit.EventCorroborated && permit.State=="ordinary-declared" && protocol.Length == 0 && !busy && Releases.OfferSelfUpdate(target, store.RolloutEvidence(id), now) &&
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
        if(!persistence.Check(id,t,Context(ctx),requireAttempt:true).Allowed)return Results.Conflict();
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
        if(report.RollbackVerified&&(!ctx.Request.IsHttps||ctx.Request.Headers["X-F5-Rollback-Verified"].ToString()!="1"))return Results.Conflict();
        if (report.RepairId != null && report.State is ("waiting" or "downloading" or "applying") &&
            ctx.Request.Headers["X-F5-Repair-Protocol"].ToString() != "2")
            return Results.Conflict();
        if((report.State is "downloading" or "applying")&&
            !persistence.Check(id,releases.Target(id),Context(ctx),requireAttempt:true).Allowed)return Results.Conflict();
        if (report.State == "applying" && store.PcBusy(id))
            return Results.Conflict();
        return releases.Report(id, report) ? Results.NoContent() : Results.Conflict();
    }
}
