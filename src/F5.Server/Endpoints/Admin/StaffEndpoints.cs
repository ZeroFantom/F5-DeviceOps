using F5.Shared;
using static RequestProtocol;

/// <summary>Привязка владельца Telegram и приглашения сотрудников.</summary>
internal sealed class AdminStaffEndpoints(
    TelegramClub telegram,
    InitializationTelegram initializationTelegram,
    IRequestAccess access,
    StaffInvitations staffInvitations,
    AdminAccounts accounts,
    ServerInitialization initialization,
    AdminSessions adminSessions)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapPost("/telegram/owner/link", PostTelegramOwnerLink);
        admin.MapGet("/telegram/owner/link", GetTelegramOwnerLink);
        admin.MapPost("/telegram/owner/confirm", PostTelegramOwnerConfirm);
        admin.MapGet("/accounts/invitations", GetAccountsInvitations);
        admin.MapPost("/accounts/invitations", PostAccountsInvitations);
        admin.MapPost("/accounts/invitations/{id}/confirm", PostAccountsInvitationsConfirm);
        admin.MapDelete("/accounts/invitations/{id}", DeleteAccountsInvitations);
        admin.MapPost("/accounts/{id}/unlink-telegram", PostAccountsUnlinkTelegram);
    }

    /// <summary>Выдать одноразовый challenge владельца.</summary>
    async Task<IResult> PostTelegramOwnerLink(HttpContext ctx, InitializationEndpoints.LinkRequest req)
    {
        if (!AdminSessions.SameOrigin(ctx) || !access.StaffOwner(ctx))
            return Results.StatusCode(403);
        try
        {
            var challenge = await telegram.BeginOwnerLink(initializationTelegram, req.Target, ctx.RequestAborted);
            return challenge == null ? Results.Conflict(new { error = "Проверьте бота и Telegram ID или @username." }) : Results.Ok(challenge);
        }
        catch (InvalidDataException e)
        {
            return Results.BadRequest(new { error = e.Message });
        }
    }

    /// <summary>Получить состояние подтверждения Telegram.</summary>
    IResult GetTelegramOwnerLink(HttpContext ctx)
    {
        if (!access.StaffOwner(ctx))
            return Results.StatusCode(403);
        return telegram.OwnerLinkStatus(initializationTelegram) is { } status ? Results.Ok(status) : Results.NoContent();
    }

    /// <summary>Подтвердить проверенного получателя.</summary>
    async Task<IResult> PostTelegramOwnerConfirm(HttpContext ctx, InitializationEndpoints.LinkConfirm req)
    {
        if (!AdminSessions.SameOrigin(ctx) || !access.StaffOwner(ctx))
            return Results.StatusCode(403);
        if (!req.Confirm)
            return Results.BadRequest();
        return await telegram.ConfirmOwnerLink(initializationTelegram, req.ChallengeId, req.UserId,
            ctx.RequestAborted) ? Results.NoContent() : Results.Conflict(new { error = "Не подтверждена доставка или код истёк." });
    }

    /// <summary>Незавершённые приглашения персонала.</summary>
    IResult GetAccountsInvitations(HttpContext ctx)
    {
        if (!access.StaffOwner(ctx))
            return Results.StatusCode(403);
        return Results.Ok(staffInvitations.List(access.StaffActor(ctx), telegram.StaffBotId()) ?? []);
    }

    /// <summary>Создать приглашение администратора.</summary>
    async Task<IResult> PostAccountsInvitations(HttpContext ctx, StaffInvitations.Request req)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!access.StaffOwner(ctx))
            return Results.StatusCode(403);
        if (telegram.StaffBotId() == 0)
            return Results.Conflict(new { error = "Сначала подключите Telegram-бота клуба." });
        if (!accounts.AllowAttempt(ctx))
            return Results.StatusCode(429);
        var result = await telegram.BeginStaffInvitation(staffInvitations, (
            ) => access.StaffActor(ctx), req, ctx.RequestAborted);
        if (result == null)
            return Results.Conflict(new { error = "Проверьте логин, имя, пароль, Telegram ID или @username, активного бота и существующие приглашения." });
        return Results.Ok(result);
    }

    /// <summary>Активировать подтверждённого администратора.</summary>
    async Task<IResult> PostAccountsInvitationsConfirm(
        HttpContext ctx,
        string id,
        StaffInvitationConfirmation req)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!access.StaffOwner(ctx))
            return Results.StatusCode(403);
        if (!req.Confirm)
            return Results.BadRequest();
        var account = await telegram.ConfirmStaffInvitation(staffInvitations, (
            ) => access.StaffActor(ctx), id, req.UserId, ctx.RequestAborted);
        if (account == null)
            return Results.Conflict(new { error = "Подтверждённое приглашение отсутствует или истекло." });
        return Results.Ok(new { account.Id, account.Login, account.Name, account.TelegramId, role = "admin" });
    }

    /// <summary>Отменить незавершённое приглашение.</summary>
    IResult DeleteAccountsInvitations(HttpContext ctx, string id)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!access.StaffOwner(ctx))
            return Results.StatusCode(403);
        return staffInvitations.Cancel(access.StaffActor(ctx), id) ? Results.NoContent() : Results.NotFound();
    }

    /// <summary>Отвязать Telegram от аккаунта администратора.</summary>
    async Task<IResult> PostAccountsUnlinkTelegram(HttpContext ctx, string id)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (!access.CanManageStaff(ctx) || initialization.RequiresManagedStaff)
            return Results.StatusCode(403);
        return await telegram.UnlinkAccount(id, adminSessions, ctx.RequestAborted);
    }
}
