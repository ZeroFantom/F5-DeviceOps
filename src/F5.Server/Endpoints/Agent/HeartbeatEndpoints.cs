using F5.Shared;
using static RequestProtocol;

/// <summary>Обновление состояния Agent и выдача ответа очереди в интерактивном сеансе.</summary>
internal sealed class AgentHeartbeatEndpoints(
    Store store,
    Releases releases,
    ClubAnalytics analytics,
    DependencyDiagnostics dependencyDiagnostics,
    RecordingSessions recordings,
    HardwareStore hardware,
    AiTuning aiTuning,
    AudioStatusStore audioStatus,
    WebApplication app,
    NetworkTrafficStore traffic,
    LiveProcesses live,
    GuestInferencePool inferencePool,
    GuestSupport guestSupport,
    GuestAccounts guestAccounts,
    StationGroups stationGroups,
    StationTransfers stationTransfers,
    DeviceUseStore deviceUse,
    GuestInternetAccess guestInternet)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder agent)
    {
        agent.MapPost("/heartbeat", PostHeartbeat);
        agent.MapPost("/guest-warmup/status", GuestWarmup);
    }

    GuestState GuestPolicy(string id)=>(inferencePool.Apply(id,aiTuning.Policy(id,guestSupport.State(id)),store.ClubOf) with {
        Tariff=store.ClubOf(id) is {} club?stationGroups.Context(id,club):null
    });
    // The usual heartbeat claims jobs and offers inspection/recording work. This path does none of those.
    IResult GuestWarmup(HttpContext ctx,string id,GuestWarmupRequest req){
        if(!store.Auth(id,Bearer(ctx)))return Results.Unauthorized();
        if(req==null||!Guid.TryParseExact(req.Attempt,"N",out _))return Results.BadRequest();
        var header=ctx.Request.Headers[LocalTransport.GuestSessionHeader];
        if(header.Count>1)return Results.StatusCode(403);
        // An important blocking notice must not wait behind up to an hour of shader preparation.
        // Observe its presence only; the normal heartbeat remains the sole delivery path.
        var conflict=releases.Target(id)?.State=="applying"||recordings.Busy(id)||live.Busy(id)||guestSupport.State(id).Notices.Any(n=>n.Kind=="center");
        var result="conflict";string? session=null;
        // Serialize guest revocation with liveness publication. Never hold the store gate while acquiring the guest gate.
        var observed=guestAccounts.ObserveWarmupSession(id,header.Count==1?header[0]:null,header.Count==1,activeSession=>{
            session=activeSession;
            if(!guestSupport.AccountsEnabled(id))return Results.StatusCode(403);
            if(!store.AgentWrite(id,Bearer(ctx),()=>result=store.GuestWarmupHeartbeat(id,req.Attempt,DateTimeOffset.UtcNow,conflict,req.Advanced,session)))return Results.Unauthorized();
            return result=="unavailable"?Results.StatusCode(409):Results.Ok();
        });
        if(observed is not IStatusCodeHttpResult{StatusCode:200})return observed;
        // Read the full policy outside the guest/store locks; reconfirm before returning, never expose the session ID.
        var policy=GuestPolicy(id);
        if(policy.AccountsEnabled!=true||!guestSupport.AccountsEnabled(id)||session!=null&&guestAccounts.WarmupSessionId(id,header[0])!=session)return Results.StatusCode(403);
        // Recheck the latest snapshot in case a notice was queued during this request; never forward its payload here.
        return Results.Ok(new GuestWarmupStatus(policy with{Notices=[]},result=="conflict"||policy.Notices.Any(n=>n.Kind=="center")));
    }

    /// <summary>Heartbeat, инвентаризация, получение задания.</summary>
    IResult PostHeartbeat(HttpContext ctx, string id, Heartbeat req)
    {
        if (!store.Auth(id, Bearer(ctx)))
            return Results.Unauthorized();
        if (req.GameBuild != null && !Store.ValidGameDigest(req.GameBuild))
        {
            store.AgentWrite(id, Bearer(ctx), () => store.ForgetGameBuild(id));
            return Results.BadRequest();
        }

        if (req.Snapshot is { } s && (s.Devices is null || s.Devices.Length > 500 || s.Machine is null || s.Os is null ||
            s.Devices.Any(d => d is null || d.Name is null || d.Class is null || d.Status is null || d.Name.Length > 512 ||
            d.Class.Length > 128 || d.Status.Length > 128) || s.Displays is { Length: > 16 } || s.Displays?.Any(d =>
            d == null || d.Name == null || d.Name.Length > 256 || d.Code?.Length > 128 || d.Width is < 1 or > 32768 ||
            d.Height is < 1 or > 32768 || d.Hertz is < 2 or > 1000) == true ||
            s.InventoryAt > DateTimeOffset.UtcNow.AddMinutes(2) || !RgbControllers.Valid(s.Rgb, DateTimeOffset.UtcNow) ||
            !AiRuntimePolicy.Valid(s.Ai, DateTimeOffset.UtcNow) ||
            !ViceLinkMenuReport.Valid(s.ViceLinkMenu, DateTimeOffset.UtcNow)))
            return Results.BadRequest();
        var pause = releases.Target(id)?.State == "applying";
        Job? job = null;
        string? cancelJobId = null, clubGameDigest = null;
        if (!store.AgentWrite(id, Bearer(ctx), () =>
        {
            if (req.Usage is { } usage && UsageCatalog.Valid(usage))
            {
                try
                {
                    analytics.Observe(id, usage, DateTimeOffset.UtcNow);
                }
                catch (Microsoft.Data.Sqlite.SqliteException e)
                {
                    dependencyDiagnostics.Report(DependencyDiagnostics.Failure.Analytics,
                        e); /* Optional analytics must not block heartbeat. */
                }
            }

            job = store.Poll(
                id,
                req.Snapshot,
                false,
                pause: pause || recordings.Busy(id),
                adminSession: req.AdminSession,
                pinProtection: req.PinProtection,
                stationTools: req.StationTools,
                remoteCommands: req.RemoteCommands,
                serviceScmState: req.ServiceScmState);
            clubGameDigest = store.ExchangeGameBuild(id, req.GameBuild);
            cancelJobId = store.PendingCancellation(id, false);
            if (req.Snapshot != null)
            {
                hardware.ObservePeripherals(id, store.HealthContext(id).Inventory);
                aiTuning.Observe(id, req.Snapshot.Ai);
            }

            if (req.AudioStatus is { } audio && AudioStatusPolicy.Valid(audio, DateTimeOffset.UtcNow))
            {
                try
                {
                    audioStatus.Observe(id, audio, DateTimeOffset.UtcNow);
                }
                catch (Microsoft.Data.Sqlite.SqliteException)
                {
                    app.Logger.LogWarning("Optional audio status unavailable");
                }
            }
        }))
            return Results.Unauthorized();
        var badges = traffic.Badges(id);
        return Results.Ok(new PollResponse(
            job,
            pause || recordings.Busy(id) ? null : live.Poll(id),
            store.HasSnapshot(id),
            store.ActiveServiceJob(id),
            GuestPolicy(id),
            store.PinStatus(id, req.AdminSession),
            stationTransfers.PendingFor(id),
            AudioStatusEnabled: audioStatus.Enabled(id),
            DeviceUseEnabled: deviceUse.Enabled(id),
            DesiredRgb: req.RemoteCommands || store.PinStatus(id, req.AdminSession).SessionValid ? store.Colors(id) : null,
            Recording: pause ? null : recordings.Offer(id, req.RecordingDeclined),
            CancelJobId: cancelJobId,
            ZapretAllowed: badges?.CountryCode == "RU",
            NetworkBadges: badges,
            RgbRefresh: store.RgbRefresh(id),
            ClubGameDigest: clubGameDigest,
            DeviceTransitionEnabled: deviceUse.TransitionEnabled(id),
            GuestInternet: ctx.Request.IsHttps && !pause && guestInternet.Visible(id) ? true : null));
    }
}
