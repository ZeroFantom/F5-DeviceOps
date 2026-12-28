using F5.Shared;
using static RequestProtocol;

/// <summary>Выдача задания службы, применяемых политик и признаков отмены.</summary>
internal sealed class ServiceHeartbeatEndpoints(
    Store store,
    RecordingSessions recordings,
    NetworkPackages networkPackages,
    WebsitePolicies websitePolicies,
    ClubCompatibilityMonitor compatibilityMonitor,
    Releases releases,
    LanDiscovery discovery,
    NetworkTrafficStore traffic,
    GuestNetworkAccess guestNetwork,
    GuestInternetAccess guestInternet,
    GuestAccounts guestAccounts,
    GuestSupport guestSupport,
    AltHistory altHistory)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder service)
    {
        service.MapPost("/heartbeat", PostHeartbeat);
    }

    /// <summary>Служба: Heartbeat, инвентаризация, получение задания.</summary>
    IResult PostHeartbeat(HttpContext ctx, string id, ServiceHeartbeat req)
    {
        if (!store.Auth(id, Bearer(ctx), true))
            return Results.Unauthorized();
        if (req.Version?.Length > 20 || req.Progress?.Length > 500 || req.JobId?.Length > 32)
            return Results.BadRequest();
        if (recordings.Busy(id))
            req = req with
            {
                AutomationReady = false,
                AutomationStatus = "recording",
                MaintenancePaused = true
            };
        if (req.AltChecks is { } checks && (checks.Length > 32 || checks.Any(c => c == null ||
            !AltCheck.Profiles.Contains(c.Profile) || !AltCheck.Goal(c.Target))))
            return Results.BadRequest();
        req = networkPackages.Capabilities(req);
        websitePolicies.Report(id, req.WebsitePolicyReport);
        compatibilityMonitor.Observe(id, req.Compatibility, DateTimeOffset.UtcNow);
        var pause = req.MaintenancePaused || releases.Target(id)?.State == "applying";
        var websites = websitePolicies.ForStation(id, req.ExtendedWebsiteRules);
        Dictionary<string, LanLabels.Station>? stationIps = null;
        var relays = ctx.Request.IsHttps ? discovery.CabinetRelays(id, ip =>
            (stationIps ??= traffic.StationNames(store.LanStations())).ContainsKey(ip)) : null;
        if (ctx.Request.Headers.ContainsKey(GuestConnection.ConsoleHeader))
            return guestInternet.Dispatch(id, GuestInternetAccess.ConsoleKey(ctx),
                ctx.Request.IsHttps && !pause && req.Version == ReleaseVersion.Current, Poll);

        guestInternet.Revoke(id);
        return guestNetwork.Dispatch(id, guestAccounts.BrowserRequestSession(id), guestSupport.State(id).NetworkTools, Poll);

        IResult Poll(string? guestPermit) => store.ServiceWrite(id, Bearer(ctx), () =>
        {
            var job = store.Poll(id, null, true, req, pause, fromServerHost: ctx.Request.IsHttps &&
                BootstrapBundles.SameHost(ctx), guestPermit: guestPermit);
            if (req.Version != ReleaseVersion.Current)
                store.ForgetGameBuild(id);
            var hints = altHistory.Exchange(store, id, req, job, store.ZapretAllowed(id));
            return Results.Ok(new PollResponse(
                job,
                WebsitePolicy: websites,
                CancelJobId: store.PendingCancellation(id, true),
                ZapretAllowed: store.ZapretAllowed(id),
                CabinetRelays: relays,
                AltHints: hints));
        });
    }
}
