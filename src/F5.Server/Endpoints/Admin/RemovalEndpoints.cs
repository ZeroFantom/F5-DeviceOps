using F5.Shared;
using static RequestProtocol;

/// <summary>Снятие станции с учёта и очистка связанных данных.</summary>
internal sealed class AdminRemovalEndpoints(
    GuestAccounts guestAccounts,
    Store store,
    WebsitePolicies websitePolicies,
    NetworkTrafficStore traffic,
    AltHistory altHistory,
    ClubCompatibilityPolicy compatibilityPolicy,
    ClubCompatibilityMonitor compatibilityMonitor)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapDelete("/agents/{id}", DeleteAgents);
    }

    /// <summary>Удалить агента и отозвать токен.</summary>
    IResult DeleteAgents(string id)
    {
        if (!guestAccounts.RemoveStation(id, () => store.Remove(id)))
            return Results.NotFound();
        websitePolicies.Remove(id);
        traffic.Remove(id);
        altHistory.Forget(id);
        compatibilityPolicy.Forget(id);
        compatibilityMonitor.Forget(id);
        return Results.NoContent();
    }
}
