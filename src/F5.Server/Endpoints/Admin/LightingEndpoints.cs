using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
using static RequestProtocol;

/// <summary>Цели и профили подсветки для конкретного ПК.</summary>
internal sealed class AdminLightingEndpoints(Store store, ClubRgbProfiles rgbProfiles)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapDelete("/agents/{id}/rgb-targets", (
            string id) => store.ClearColors(id) ? Results.NoContent() : Results.Conflict());
        admin.MapGet("/agents/{id}/rgb-profiles", GetAgentsRgbProfiles);
        admin.MapPost("/agents/{id}/rgb-profiles", PostAgentsRgbProfiles);
        admin.MapPost("/agents/{id}/open-rgb", PostAgentsOpenRgb);
        admin.MapPost("/agents/{id}/signal-rgb", PostAgentsSignalRgb);
    }

    /// <summary>RGB-профили клуба.</summary>
    IResult GetAgentsRgbProfiles(string id)
    {
        var club = store.ClubOf(id);
        return club == null ? Results.NotFound() : Results.Ok(rgbProfiles.Read(club));
    }

    /// <summary>Изменить RGB-профили клуба.</summary>
    IResult PostAgentsRgbProfiles(string id, ClubRgbProfileUpdate req)
    {
        if (!req.Confirm || !ClubRgbProfiles.Valid(req.Profiles) || req.Revision < 0)
            return Results.BadRequest();
        var club = store.ClubOf(id);
        if (club == null)
            return Results.NotFound();
        var updated = rgbProfiles.Replace(club, req.Revision, req.Profiles);
        return updated == null ? Results.Conflict(new { error = "Профили изменены другим администратором; обновите список" }) : Results.Ok(updated);
    }

    /// <summary>Задание OpenRGB.</summary>
    IResult PostAgentsOpenRgb(string id, OpenRgbRequest req)
    {
        if (!req.Confirm || !OpenRgbCommand.ValidTarget(req.Target) || !OpenRgbCommand.ValidColor(req.Color))
            return Results.BadRequest();
        return store.Queue(id, OpenRgbCommand.Kind, req.Target + ":" + req.Color) switch
        {
            null => Results.NotFound(),
            { State: "busy" } => Results.Conflict(new { error = "ПК занят" }),
            { State: "offline" } => Results.Conflict(new { error = "Агент не в сети" }),
            { State: "old-agent" } => Results.Conflict(new { error = "Проверьте версию Agent, устройство и Direct Mode" }),
            var j => Results.Ok(j)};
    }

    /// <summary>Задание SignalRGB.</summary>
    IResult PostAgentsSignalRgb(string id, SignalRgbRequest req)
    {
        var kind = req.Mode switch
        {
            "on" => CommandId.RgbSignalOn,
            "off" => CommandId.RgbSignalOff,
            "brightness" => CommandId.RgbSignalBrightness,
            _ => ""
        };
        var value = req.Brightness?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!req.Confirm || !MaintenanceJobs.SignalRgb(kind) || !MaintenanceJobs.Valid(kind, value))
            return Results.BadRequest();
        return store.Queue(id, kind, value) switch
        {
            null => Results.NotFound(),
            { State: "busy" } => Results.Conflict(new { error = "ПК занят" }),
            { State: "offline" } => Results.Conflict(new { error = "Агент не в сети" }),
            { State: "old-agent" } => Results.Conflict(new { error = "Проверьте версию Agent и состояние SignalRGB" }),
            var j => Results.Ok(j)};
    }
}
