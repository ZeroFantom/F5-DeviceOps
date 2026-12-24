using F5.Shared;
using static RequestProtocol;

/// <summary>Поиск, маркировка и утверждение найденных устройств.</summary>
internal sealed class AdminDiscoveryEndpoints(
    LanDiscovery discovery,
    LanLabels lanLabels,
    NetworkTrafficStore traffic,
    Store store)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/lan", () => discovery.View(lanLabels.All(), traffic.StationNames(store.LanStations())));
        admin.MapPost("/lan/label", PostLanLabel);
        admin.MapPost("/lan/scan", PostLanScan);
        admin.MapPost("/lan/approvals/batch", PostLanApprovalsBatch);
        admin.MapPost("/lan/approvals", PostLanApprovals);
        admin.MapDelete("/lan/approvals/{id}", (
            string id) => discovery.Revoke(id) ? Results.NoContent() : Results.NotFound());
    }

    /// <summary>Изменить подпись обнаруженного IP-адреса.</summary>
    IResult PostLanLabel(
        LanLabels.Edit req) => lanLabels.Change(req,
            discovery.Observed) ? Results.Ok(new { ok = true }) : Results.BadRequest(new { error = "Выберите обнаруженный адрес и укажите подпись до 80 символов. Для удаления нажмите «Сбросить подпись»." });
    /// <summary>Запросить новый цикл обнаружения.</summary>
    IResult PostLanScan(
        ) => discovery.RequestScan() ? Results.Accepted() : Results.Conflict(new { error = "Обнаружение LAN отключено на сервере." });
    /// <summary>Пакетное одобрение LAN-узлов.</summary>
    IResult PostLanApprovalsBatch(ApproveHostBatch req)
    {
        try
        {
            if (req.Hosts == null || req.Hosts.Any(h => h == null))
                return Results.BadRequest();
            return Results.Ok(discovery.ApproveBatch(req with { Hosts = req.Hosts.Select(h =>
                h with { Club = store.RequireClub(h.Club) }).ToArray() }));
        }
        catch (InvalidDataException e)
        {
            return Results.BadRequest(new { error = e.Message });
        }
    }

    /// <summary>Одобрить план развёртывания (без запуска).</summary>
    IResult PostLanApprovals(ApproveHost req)
    {
        try
        {
            return Results.Ok(discovery.Approve(req with { Club = store.RequireClub(req.Club) }));
        }
        catch (InvalidDataException e)
        {
            return Results.BadRequest(new { error = e.Message });
        }
    }
}
