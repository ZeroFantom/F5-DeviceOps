using F5.Shared;
using static RequestProtocol;

/// <summary>Обновление источников и правил доступа к сайтам.</summary>
internal sealed class AdminWebPolicyEndpoints(
    WebsitePolicies websitePolicies,
    WebApplication app,
    EventStore events,
    Store store)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapPost("/website-rules/refresh", (Func<HttpContext, Task<IResult>>)PostWebsiteRulesRefresh);
        admin.MapGet("/website-rules", () => Results.Ok(websitePolicies.Read(WebsiteIds())));
        admin.MapGet("/website-rules/status", () => Results.Ok(websitePolicies.Status(store.Views())));
        admin.MapPost("/website-rules", PostWebsiteRules);
    }

    /// <summary>Обновить домены из GitHub.</summary>
    async Task<IResult> PostWebsiteRulesRefresh(HttpContext ctx)
    {
        var refreshed = await websitePolicies.Refresh(app.Logger, true, ctx.RequestAborted);
        if (refreshed)
            events.Audit("website lists refreshed");
        return refreshed ? Results.NoContent() : Results.Conflict(new { error = "Обновление уже выполняется или недавно завершилось. Повторите позже." });
    }

    /// <summary>Собирает актуальные идентификаторы станций для правил сайтов.</summary>
    HashSet<string> WebsiteIds() => store.Views().Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
    /// <summary>Сохранить категории с подтверждением и ревизией.</summary>
    IResult PostWebsiteRules(WebsiteUpdate req)
    {
        try
        {
            store.RequireClub();
        }
        catch (InvalidDataException e)
        {
            return Results.Conflict(new { error = e.Message });
        }

        var ids = WebsiteIds();
        if (!req.Confirm || !WebsitePolicies.Valid(req.Categories, ids))
            return Results.BadRequest(new { error = "Проверьте домены, названия, назначение и лимит 200 доменов на ПК." });
        var next = websitePolicies.Replace(req, ids);
        if (next == null)
            return Results.Conflict(new { error = "Правила изменены другим администратором. Обновите список." });
        events.Audit("website rules changed");
        return Results.Ok(next);
    }
}
