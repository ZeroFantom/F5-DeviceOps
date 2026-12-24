using F5.Shared;
using static RequestProtocol;

/// <summary>Просмотр каталога и публикация записанных сценариев.</summary>
internal sealed class AdminScenarioEndpoints(AssetStore assets)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/assets", () => assets.Stats());
        admin.MapGet("/scenarios", () => assets.List());
        admin.MapGet("/guest-scenarios", GetGuestScenarios);
        admin.MapPost("/scenarios", PostScenarios);
        admin.MapDelete("/scenarios/{kind}/{sha}", DeleteScenarios);
    }

    /// <summary>Встроенный каталог безопасной навигации FlaUI.</summary>
    IResult GetGuestScenarios(
        ) => Results.Ok(new { revision = GuestScenarioCatalog.Revision, maxSteps = GuestScenarioCatalog.MaxSteps,
            maxNodes = GuestScenarioCatalog.MaxNodes, maxDepth = GuestScenarioCatalog.MaxDepth,
            maxCandidates = GuestScenarioCatalog.MaxCandidates, guestConfirmationRequired = true, source = "built-in",
            dialogs = GuestScenarioCatalog.List() });
    /// <summary>Публикация сценария для точного SHA-256.</summary>
    IResult PostScenarios(RecordedScenario req)
    {
        try
        {
            assets.Publish(req);
            return Results.NoContent();
        }
        catch (InvalidDataException e)
        {
            return Results.BadRequest(new { error = e.Message });
        }
    }

    /// <summary>Отзыв центрального сценария.</summary>
    IResult DeleteScenarios(string kind, string sha)
    {
        try
        {
            return assets.Delete(kind, sha) ? Results.NoContent() : Results.NotFound();
        }
        catch (InvalidDataException)
        {
            return Results.BadRequest();
        }
    }
}
