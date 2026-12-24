using F5.Shared;
using static RequestProtocol;

/// <summary>Учётные записи сотрудников, пароли и настройки рабочего пространства.</summary>
internal sealed class AdminAccountEndpoints(
    AdminAccounts accounts,
    IRequestAccess access,
    AdminSessions adminSessions,
    ServerInitialization initialization,
    EventStore events)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/accounts", () => accounts.List());
        admin.MapGet("/accounts/me", GetAccountsMe);
        admin.MapGet("/accounts/me/events", GetAccountsMeEvents);
        admin.MapPost("/accounts/me/workspace", PostAccountsMeWorkspace);
        admin.MapPost("/accounts/me/password", PostAccountsMePassword);
        admin.MapPost("/accounts/{id}/reset-password", PostAccountsResetPassword);
        admin.MapDelete("/accounts/{id}", DeleteAccounts);
        admin.MapPost("/accounts/{id}/enable", PostAccountsEnable);
        admin.MapPost("/accounts", PostAccounts);
    }

    /// <summary>Профиль текущей сессии.</summary>
    IResult GetAccountsMe(HttpContext ctx)
    {
        var id = access.StaffActor(ctx);
        var a = id == null ? null : accounts.FindActive(id);
        return a == null ? Results.Ok(new { personal = false, owner = false }) : Results.Ok(new { personal = true,
            owner = initialization.IsOwner(a.Id), a.Id, a.Login, a.Name, a.TelegramId, role = "admin" });
    }

    /// <summary>Журнал текущей именованной учётной записи.</summary>
    IResult GetAccountsMeEvents(HttpContext ctx)
    {
        var id = access.StaffActor(ctx);
        if (id == null)
            return Results.Unauthorized();
        return Results.Ok(events.View("server", 2000).Where(x =>
            x.Code.EndsWith("actor=" + id, StringComparison.Ordinal)).Take(100).ToArray());
    }

    /// <summary>Сохранить личный вид панели и расстановку ПК.</summary>
    IResult PostAccountsMeWorkspace(HttpContext ctx, AdminAccounts.Workspace req)
    {
        var id = access.StaffActor(ctx);
        if (id == null)
            return Results.Unauthorized();
        return accounts.SetWorkspace(id,
            req) ? Results.NoContent() : Results.BadRequest(new { error = "Проверьте вид панели и порядок станций." });
    }

    /// <summary>Сменить собственный пароль и отозвать сессии.</summary>
    IResult PostAccountsMePassword(HttpContext ctx, AdminAccounts.PasswordChange req)
    {
        var id = access.StaffActor(ctx);
        if (id == null || !AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!accounts.AllowAttempt(ctx))
            return Results.StatusCode(429);
        if (!accounts.ChangePassword(id, req))
            return Results.BadRequest(new { error = $"Проверьте текущий пароль и новый пароль ({AdminAccounts.PasswordRange})." });
        adminSessions.RevokeAccount(id);
        return Results.NoContent();
    }

    /// <summary>Сбросить пароль и отозвать сессии.</summary>
    IResult PostAccountsResetPassword(HttpContext ctx, string id, AdminAccounts.PasswordReset req)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!access.CanManageStaff(ctx) || initialization.IsOwner(id))
            return Results.StatusCode(403);
        if (!accounts.AllowAttempt(ctx))
            return Results.StatusCode(429);
        if (!accounts.ResetPassword(id, req))
            return Results.BadRequest(new { error = $"Проверьте аккаунт, подтверждение и новый пароль ({AdminAccounts.PasswordRange})." });
        var actor = access.AuditActor(ctx);
        adminSessions.RevokeAccount(id);
        events.Audit("admin password reset target=" + id + " actor=" + actor);
        return Results.NoContent();
    }

    /// <summary>Отключить учётную запись.</summary>
    IResult DeleteAccounts(HttpContext ctx, string id)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!access.CanManageStaff(ctx) || initialization.IsOwner(id))
            return Results.StatusCode(403);
        if (!accounts.SetEnabled(id, false))
            return Results.NotFound();
        adminSessions.RevokeAccount(id);
        return Results.NoContent();
    }

    /// <summary>Включить учётную запись.</summary>
    IResult PostAccountsEnable(HttpContext ctx, string id)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!access.CanManageStaff(ctx) || initialization.IsOwner(id))
            return Results.StatusCode(403);
        return accounts.SetEnabled(id, true) ? Results.NoContent() : Results.NotFound();
    }

    /// <summary>Создать административную учётную запись.</summary>
    IResult PostAccounts(HttpContext ctx, AdminAccounts.Credentials req)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!access.CanManageStaff(ctx))
            return Results.StatusCode(403);
        // Local accounts do not require Telegram; only the personal owner may create them.
        if (!accounts.AllowAttempt(ctx))
            return Results.StatusCode(429);
        var account = accounts.Create(req);
        if (account == null)
            return Results.BadRequest(new { error = $"Проверьте имя, уникальный логин (3–48 латинских символов) и пароль ({AdminAccounts.PasswordRange})." });
        return Results.Ok(new { account.Id, account.Login, account.Name, role = "admin" });
    }
}
