using F5.Shared;
using static RequestProtocol;

/// <summary>Вход, восстановление и завершение сессии администратора.</summary>
internal sealed class AdminSessionEndpoints(
    AdminSessions adminSessions,
    AdminAccounts accounts,
    EventStore events)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin, WebApplication app)
    {
        admin.MapGet("/session", (HttpContext ctx) => adminSessions.Restore(ctx));
        admin.MapPost("/session", (HttpContext ctx) => adminSessions.Login(ctx, Bearer(ctx)));
        admin.MapDelete("/session", (HttpContext ctx) => adminSessions.Logout(ctx, Bearer(ctx)));
        app.MapPost("/api/v1/auth/session", PostApiV1AuthSession);
    }

    /// <summary>Вход по именованной административной учётной записи.</summary>
    IResult PostApiV1AuthSession(HttpContext ctx, AdminAccounts.Credentials req)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!accounts.AllowAttempt(ctx))
            return Results.StatusCode(429);
        var account = accounts.Authenticate(req);
        if (account == null)
            return Results.Unauthorized();
        events.Audit("admin account login actor=" + account.Id);
        return adminSessions.LoginAccount(ctx, account);
    }
}
