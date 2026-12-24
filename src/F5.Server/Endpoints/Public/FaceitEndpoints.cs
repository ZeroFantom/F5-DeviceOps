using F5.Shared;
using static RequestProtocol;

/// <summary>Обратный вызов после авторизации FACEIT.</summary>
internal sealed class PublicFaceitEndpoints(
    FaceitLinks faceitLinks,
    GuestAccounts guestAccounts,
    GuestSupport guestSupport)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(WebApplication app)
    {
        app.MapGet("/api/v1/faceit/callback", (Func<HttpContext, Task<IResult>>)GetApiV1FaceitCallback);
    }

    /// <summary>Ответ FACEIT Connect.</summary>
    async Task<IResult> GetApiV1FaceitCallback(HttpContext ctx)
    {
        var q = ctx.Request.Query;
        var ok = q["state"].Count == 1 && q["code"].Count == 1 && q["iss"].Count <= 1 &&
                await faceitLinks.Callback(q["state"], q["code"], q["iss"], (
            station,
            session) => guestAccounts.BrowserRequestSession(station) == session &&
                guestSupport.State(station).Enabled, ctx.RequestAborted);
        return Results.Text(ok ? "FACEIT подтвердил вход. Вернитесь в F5 на своём ПК и подтвердите ник игрока." : "Не удалось подтвердить привязку. Получите новый QR-код в профиле F5.", statusCode: ok ? 200 : 400);
    }
}
