using F5.Shared;
using static RequestProtocol;

/// <summary>Контроль эталонной сборки игры для клуба владельца.</summary>
internal sealed class AdminGameTrustEndpoints(Store store, IRequestAccess access, Releases releases)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        // Legacy game reference endpoints are retired; keep the route contract explicit.
        admin.MapGet("/game-trust/{id}", (string id) => Results.StatusCode(410));
        admin.MapPost("/game-trust/{id}", (string id) => Results.StatusCode(410));
    }

    /// <summary>Состояние доверия клуба к сборке VODKA и GTA 6.</summary>
    IResult GetGameTrust(HttpContext ctx, string id)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        return store.GameTrust(id, () => access.GameOwnerClub(ctx));
    }

    /// <summary>Утверждение или отзыв эталона VODKA и GTA 6 владельцем клуба.</summary>
    IResult PostGameTrust(HttpContext ctx, string id, Store.GameTrustChange req)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        if (!AdminSessions.SameOrigin(ctx) || !access.StaffOwner(ctx))
            return Results.StatusCode(403);
        if (req.Digest != null && releases.Target(id)?.State == "applying")
            return Results.Conflict(new { error = "На ПК применяется выпуск F5." });
        return store.GameTrust(id, () => access.GameOwnerClub(ctx), req);
    }
}
