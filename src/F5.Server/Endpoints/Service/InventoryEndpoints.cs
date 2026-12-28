using F5.Shared;
using static RequestProtocol;

/// <summary>Инвентаризация программ, сетевой трафик, периферия и сведения о перезагрузке.</summary>
internal sealed class ServiceInventoryEndpoints(
    Store store,
    SoftwareStore software,
    RealtimeSignals signals,
    NetworkTrafficStore traffic,
    PeripheralPresenceStore peripheralPresence,
    HardwareStore hardware)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder service)
    {
        service.MapPost("/software", PostSoftware);
        service.MapPost("/network-traffic", (
            HttpContext ctx,
            string id,
            NetworkSample sample) => store.ServiceWrite(id, Bearer(ctx), (
            ) => traffic.Receive(id, ctx.Connection.RemoteIpAddress, sample)));
        service.MapPost("/peripheral-presence", PostPeripheralPresence);
        service.MapPost("/restart-evidence", PostRestartEvidence);
    }

    /// <summary>Инвентаризация ПО, игр и лаунчеров от службы.</summary>
    IResult PostSoftware(HttpContext ctx, string id, PcSoftware req) => store.ServiceWrite(id, Bearer(ctx), () =>
    {
        if (req.ScanJobId != null && (!Guid.TryParseExact(req.ScanJobId, "N", out _) ||
            store.SoftwareScanJob(id, req.ScanJobId)?.State != "delivered"))
            return Results.BadRequest(new { error = "Идентификатор отчёта не соответствует выданному заданию этой станции." });
        if (!software.Write(id, req))
            return Results.BadRequest();
        signals.Fleet();
        return Results.NoContent();
    });
    /// <summary>Снимок присутствующих PnP-устройств.</summary>
    IResult PostPeripheralPresence(
        HttpContext ctx,
        string id,
        PeripheralPresenceSample sample) => store.ServiceWrite(id, Bearer(ctx), (
        ) =>
    {
        var outcome = peripheralPresence.Append(id, sample, DateTimeOffset.UtcNow, store.ClubOf(id));
        if (outcome == "ok")
            signals.Fleet();
        return outcome switch
        {
            "ok" => Results.NoContent(),
            "missing" => Results.NotFound(),
            "invalid" => Results.BadRequest(),
            _ => Results.Conflict()};
    });
    /// <summary>Доставка свидетельств перезагрузки Windows.</summary>
    IResult PostRestartEvidence(
        HttpContext ctx,
        string id,
        RestartEvidenceBatch batch) => store.ServiceWrite(id, Bearer(ctx), (
        ) =>
    {
        if (!RestartEvidencePolicy.ValidBatch(batch, DateTimeOffset.UtcNow))
            return Results.BadRequest();
        if (!hardware.AppendRestartEvidence(id, batch))
            return Results.NotFound();
        signals.Events();
        return Results.NoContent();
    });
}
