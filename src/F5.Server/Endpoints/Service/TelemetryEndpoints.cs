using F5.Shared;
using static RequestProtocol;

/// <summary>Проверка источника SSH и запись телеметрии оборудования.</summary>
internal sealed class ServiceTelemetryEndpoints(
    Store store,
    BootstrapEnrollment bootstrap,
    InitializationGate initializationGate,
    Releases releases,
    RecordingSessions recordings,
    Database database,
    RealtimeSignals signals,
    HardwareStore hardware)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder service)
    {
        service.MapPost("/ssh-observation", PostSshObservation);
        service.MapPost("/hardware", PostHardware);
    }

    /// <summary>Принимает только адрес прямого HTTPS-соединения авторизованной станции клуба.</summary>
    (string? Source, SshProfile? Policy, bool AutoConfirm) TrustedSshSource(HttpContext ctx, string id)
    {
        // Use the source of the authenticated direct HTTPS request, never a self-reported LAN or public IP.
        if (ctx.Request.IsHttps && ctx.Connection.RemoteIpAddress is { } source &&
            (source.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ||
            source.IsIPv4MappedToIPv6) && SshManagement.OnLink(source.MapToIPv4().ToString()) &&
            store.Auth(id, Bearer(ctx), true) && bootstrap.RemoteDefaults() is { } policy && store.ClubOf(id) is { } club &&
            club.Equals(policy.Club, StringComparison.OrdinalIgnoreCase))
            return (source.MapToIPv4().ToString(), policy.Ssh, policy.AutoRefreshSshLogin);
        return (null, null, false);
    }

    /// <summary>Наблюдение SSH после смены адреса, по расписанию или по запросу.</summary>
    IResult PostSshObservation(HttpContext ctx, string id, StationPreparationReport report)
    {
        if (!store.Auth(id, Bearer(ctx), true))
            return Results.Unauthorized();
        if (report.StationId != id || report.WindowsWakeAction != null || report.SshPolicy != "unknown" ||
            !StationPreparation.Valid(report))
            return Results.BadRequest();
        var(ip, policy, autoConfirm) = TrustedSshSource(ctx, id);
        if (ip == null)
            return Results.StatusCode(403);
        var automatic = ctx.Request.Query["maintenance"] == "1" && initializationGate.Ready && policy != null &&
            releases.Target(id)?.State is not ("queued" or "waiting" or "downloading" or "applying") && !recordings.Busy(id);
        return store.ServiceWrite(id, Bearer(ctx), () =>
        {
            var free = automatic && !store.PcBusy(id);
            using var c = database.Open();
            using var tx = c.BeginTransaction();
            var now = DateTimeOffset.UtcNow;
            var provisioned=autoConfirm&&automatic&&DateTimeOffset.TryParseExact(ctx.Request.Query["provisionedAt"],"O",
                System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var orderAt)&&
                SshMaintenance.AcceptProvisionReceipt(c,tx,id,ip,report,policy!,orderAt,now);
            StationSshTrust.Observe(c, tx, id, ip, report, policy, now, initial: false,managedProvisioned:provisioned,autoReconfirm:autoConfirm);
            var order = automatic ? SshMaintenance.Plan(c, tx, id, ip, report, policy!, now, free) : null;
            tx.Commit();
            signals.Fleet();
            if (order != null)
                return Results.Ok(order);
            return Results.NoContent();
        });
    }

    /// <summary>Приём телеметрии от службы (не чаще 45 секунд).</summary>
    IResult PostHardware(HttpContext ctx, string id, HardwareSample sample)
    {
        // Resolve policy outside the Store lock to preserve the bootstrap lock order.
        (string? sshSource,
            SshProfile? sshPolicy, bool sshAutoConfirm) = (sample.PreparationRecheck ?? sample.Preparation) != null ? TrustedSshSource(ctx,
            id) : (null, null, false);
        return store.ServiceWrite(id, Bearer(ctx), () =>
        {
            if (!HardwareStore.Valid(sample) || sample.Preparation is { } initial && (initial.StationId != id ||
                initial.At > DateTimeOffset.UtcNow.AddMinutes(2)) ||
                sample.PreparationRecheck is { } check && (check.StationId != id ||
                check.At > DateTimeOffset.UtcNow.AddMinutes(2) || check.WindowsWakeAction != null))
                return Results.BadRequest();
            var health = store.HealthContext(id);
            if (!hardware.Append(id, sample, health.Inventory, health.Jobs, sshSource, sshPolicy, sshAutoConfirm))
                return Results.StatusCode(429);
            signals.Fleet();
            return Results.NoContent();
        });
    }
}
