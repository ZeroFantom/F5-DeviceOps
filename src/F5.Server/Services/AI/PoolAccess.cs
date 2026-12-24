using F5.Shared;
using static RequestProtocol;

/// <summary>Привязывает работу вычислительного пула к клубу, станции и действующему сеансу.</summary>
internal sealed class PoolAccess(Store store, GuestAccounts guestAccounts, GuestSupport guestSupport)
{
    /// <summary>Проверяет, что результат всё ещё принадлежит тому же гостю и клубу.</summary>
    internal bool PoolSourceLive(
        string id,
        string session,
        string club) => guestSupport.State(id).Enabled && guestAccounts.BrowserRequestSession(id) == session &&
            store.ClubOf(id) == club;
    /// <summary>Проверяет готовность станции исполнить фоновую задачу.</summary>
    internal bool PoolHostIdle(
        string id) => guestAccounts.Current(id) == null && !store.PcBusy(id) && store.PcServiceOnline(id);
    /// <summary>Выполняет запрос гостя только после проверки токена и текущей сессии.</summary>
    internal IResult PoolGuest(HttpContext ctx, string id, Func<string, string, IResult> handle)
    {
        if (!store.Auth(id, Bearer(ctx)))
            return Results.Unauthorized();
        if (!guestSupport.State(id).Enabled || guestAccounts.BrowserRequestSession(id) is not { } session ||
            store.ClubOf(id) is not { } club)
            return Results.StatusCode(403);
        return handle(session, club);
    }
}
