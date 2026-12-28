using F5.Shared;
using static RequestProtocol;

/// <summary>Сетевые заявки из активного профиля гостя.</summary>
internal sealed class AgentGuestNetworkEndpoints(
    Store store,
    GuestSupport guestSupport,
    GuestAccounts guestAccounts,
    GuestNetworkAccess guestNetwork)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder agent)
    {
        agent.MapPost("/guest-network", PostGuestNetwork);
    }

    /// <summary>Запросить подключение в гостевом профиле или узнать результат.</summary>
    IResult PostGuestNetwork(HttpContext ctx, string id, GuestConnectionRequest request)
    {
        if (!store.Auth(id, Bearer(ctx)))
            return Results.Unauthorized();
        if (!guestSupport.State(id).NetworkTools || guestAccounts.RequestProfile(id) == null || guestAccounts.BrowserRequestSession(id) is not { } session)
            return Results.StatusCode(403);
        if (request.Target == "langame-vpn")
            return Results.StatusCode(StatusCodes.Status410Gone);
        return guestNetwork.Request(store, id, session, request);
    }
}
