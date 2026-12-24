using F5.Shared;
using static RequestProtocol;

/// <summary>Проверка PIN и заявок на локальные операции.</summary>
internal sealed class AgentLocalApprovalEndpoints(Store store)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder agent)
    {
        agent.MapPost("/admin-pin/local-operation", PostAdminPinLocalOperation);
        agent.MapPost("/admin-pin/verify", (
            HttpContext ctx,
            string id,
            AdminPinAttempt req) => store.Auth(id, Bearer(ctx)) ? store.VerifyPin(id, req.Pin) : Results.Unauthorized());
    }

    /// <summary>Подтверждение одной локальной операции перед UAC.</summary>
    IResult PostAdminPinLocalOperation(HttpContext ctx, string id, LocalApproval req)
    {
        if (!store.Auth(id, Bearer(ctx)))
            return Results.Unauthorized();
        if (!LocalKind(req.Kind))
            return Results.BadRequest();
        return store.ApproveLocal(id, req) ? Results.NoContent() : Results.StatusCode(403);
    }
}
