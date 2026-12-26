using F5.Shared;
using static RequestProtocol;

/// <summary>Назначение выпусков, восстановление и снятие целей обновления.</summary>
internal sealed class AdminReleaseEndpoints(
    Releases releases,
    BundledStationRelease stationRelease,
    string? updatePilot,
    Store store,
    BootstrapEnrollment bootstrap)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/releases", GetReleases);
        admin.MapPost("/releases/assign", PostReleasesAssign);
        admin.MapPost("/releases/retry", PostReleasesRetry);
        admin.MapPost("/releases/repair/{id}", PostReleasesRepair);
        admin.MapDelete("/releases/targets/{id}", (
            string id) => releases.Cancel(id) ? Results.NoContent() : Results.Conflict());
    }

    /// <summary>Каталог релизов и состояния.</summary>
    object GetReleases() => new
    {
        versions = releases.List(),
        targets = releases.Views(),
        automaticStatus = stationRelease.Status,
        pilotStationId = updatePilot == null ? null : Releases.Allowed(updatePilot, updatePilot) ? updatePilot : "invalid"
    };
    /// <summary>Назначение релиза выбранным ПК.</summary>
    IResult PostReleasesAssign(ReleaseAssignment req)
    {
        if (!Releases.ValidVersion(req.Version) || req.AgentIds is null ||
            req.AgentIds.Length is < 1 or > DeviceOpsDefaults.Server.MaxStationsPerBatch || req.AgentIds.Any(id =>
            !Guid.TryParseExact(id, "N", out _)))
            return Results.BadRequest();
        var ids = req.AgentIds.Distinct().ToArray();
        var known = store.Views();
        if (ids.Any(id => !known.Any(a => a.Id == id)))
            return Results.BadRequest(new { error = "Неизвестный ПК" });
        if (ids.Any(id =>
        {
            var current = known.First(a => a.Id == id).ServiceVersion;
            return !Version.TryParse(current, out var cv) ||
                ((cv >= new Version(0, 9, 5)) != (Version.Parse(req.Version) >= new Version(0, 9, 5)));
        }))
            return Results.Conflict(new { error = "Переход между старым и объединённым комплектом требует отдельной миграции." });
        if (known.Any(a => ids.Contains(a.Id) && Version.TryParse(a.ServiceVersion, out var current) &&
            current > Version.Parse(req.Version)))
            return Results.Conflict(new { error = "Нельзя понизить версию Service. Выберите более новый выпуск или исключите обновлённые станции." });
        if (ids.Any(id => !Releases.Allowed(updatePilot, id)))
            return Results.Conflict(new { error = "Включён пилот обновления одной станции." });
        try
        {
            releases.Assign(req.Version, ids);
            return Results.NoContent();
        }
        catch (InvalidDataException e)
        {
            return Results.Conflict(new { error = e.Message });
        }
    }

    /// <summary>Повтор только выбранных, коррелированных неудачных обычных назначений. Не выполняет установку немедленно.</summary>
    IResult PostReleasesRetry(ReleaseRetryRequest req,HttpContext ctx){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        if(!req.Confirm||req.Targets is not {Length:>=1 and <=DeviceOpsDefaults.Server.MaxStationsPerBatch}||
            req.Targets.Any(x=>x==null||!Guid.TryParseExact(x.Id,"N",out _)||!Guid.TryParseExact(x.AttemptId,"N",out _)||
                !Releases.ValidVersion(x.Version)||x.State is not ("failed" or "rolled-back")))return Results.BadRequest();
        var stations=store.Views().ToDictionary(a=>a.Id,StringComparer.Ordinal);
        if(req.Targets.Any(x=>!Releases.Allowed(updatePilot,x.Id)||!stations.TryGetValue(x.Id,out var s)||
            !s.ServiceOnline||!Version.TryParse(s.ServiceVersion,out var current)||current>Version.Parse(x.Version)||
            (current>=new Version(0,9,5))!=(Version.Parse(x.Version)>=new Version(0,9,5))||store.PcBusy(x.Id)))
            return Results.Conflict(new{error="Проверьте связь службы, активные задания, версию и ограничения пилота."});
        return releases.Retry(req.Targets)?Results.NoContent():Results.Conflict(new{error="Состояние назначения изменилось, выпуск недоступен или Updater не подтвердил идентификатор попытки. Обновите список."});
    }

    /// <summary>Явное назначение восстановления текущей версии.</summary>
    async Task<IResult> PostReleasesRepair(string id, ReleaseRepairRequest req, HttpContext ctx)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!Releases.Allowed(updatePilot, id))
            return Results.Conflict(new { error = "Включён пилот обновления одной станции." });
        if (!req.Confirm || !req.AcceptOriginalRollback || !Guid.TryParseExact(id, "N", out _) ||
            !Releases.ValidVersion(req.Version))
            return Results.BadRequest();
        BootstrapDefaults? Eligible()
        {
            var station = store.Views().FirstOrDefault(a => a.Id == id);
            var policy = bootstrap.ReleaseDefaults();
            return station != null && policy != null &&
                station.Club.Equals(policy.Club, StringComparison.OrdinalIgnoreCase) &&
                Releases.RepairAdmission(req.Version, station.Online, station.ServiceOnline, station.Snapshot?.AgentVersion,
                station.ServiceVersion, req.AllowOffline) && !store.PcBusy(id) ? policy : null;
        }

        var policy = Eligible();
        if (policy == null)
            return Results.Conflict(new { error = "Требуется зарегистрированная станция без активных заданий, известная версия Service, согласованная версия Agent и явное подтверждение офлайн-режима при недоступности компонентов." });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            if (await Task.Run((
                ) => releases.ReadExecutableReference(req.Version, policy.ReleasePublicKey!, timeout.Token),
                    timeout.Token) == null || Eligible() != policy)
                return Results.Conflict(new { error = "Подписанный выпуск или состояние станции не подтверждены." });
            ctx.RequestAborted.ThrowIfCancellationRequested();
            return Results.Ok(releases.AssignRepair(id, req.Version));
        }
        catch (OperationCanceledException) when (!ctx.RequestAborted.IsCancellationRequested)
        {
            return Results.Conflict(new { error = "Истекло время проверки выпуска." });
        }
        catch (InvalidDataException e)
        {
            return Results.Conflict(new { error = e.Message });
        }
    }
}
