using F5.Shared;
using static RequestProtocol;

/// <summary>Правила контроля загрузок и подтверждение предупреждений.</summary>
internal sealed class AdminDownloadEndpoints(
    DownloadPolicies downloadPolicies,
    EventStore events,
    WebApplication app,
    DownloadAlertStore downloadAlerts,
    Store store)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/download-rules", () => Results.Ok(downloadPolicies.Read()));
        admin.MapPost("/download-rules", PostDownloadRules);
        admin.MapPost("/download-rules/refresh", (Func<HttpContext, Task<IResult>>)PostDownloadRulesRefresh);
        admin.MapGet("/download-alerts", () => downloadAlerts.View(store.Views));
        admin.MapPost("/agents/{id}/download-alerts/dismiss", PostAgentsDownloadAlertsDismiss);
    }

    /// <summary>Сохранить настройки проверки загрузок.</summary>
    IResult PostDownloadRules(HttpContext ctx, DownloadEdit edit)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.StatusCode(403);
        var result = downloadPolicies.Edit(edit);
        if (result is IStatusCodeHttpResult { StatusCode: 200 })
            events.Audit("download-rules-updated");
        return result;
    }

    /// <summary>Обновить списки с GitHub.</summary>
    async Task<IResult> PostDownloadRulesRefresh(HttpContext ctx)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.StatusCode(403);
        if (!await downloadPolicies.Refresh(app.Logger, true, ctx.RequestAborted))
            return Results.Conflict(new { error = "Проверка уже выполняется или GitHub отключён." });
        events.Audit("download-rules-refreshed");
        return Results.Ok(downloadPolicies.Read());
    }

    /// <summary>Снять отметку о подозрительной загрузке.</summary>
    IResult PostAgentsDownloadAlertsDismiss(HttpContext ctx, string id, DownloadAlertStore.Dismissal request)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.StatusCode(403);
        return downloadAlerts.Dismiss(id, request.Evidence);
    }
}
