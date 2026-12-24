using F5.Shared;
using static RequestProtocol;

/// <summary>Карта зала, группы, клуб и список станций.</summary>
internal sealed class AdminFleetEndpoints(
    Store store,
    ClubMap clubMap,
    HardwareStore hardware,
    EventStore events,
    StationGroups stationGroups)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/club-map", () => Results.Ok(clubMap.Read(store.Views())));
        admin.MapGet("/club-map/live", (
            ) => Results.Ok(clubMap.Live(hardware.WithHealth(store.Views()), DateTimeOffset.UtcNow)));
        admin.MapPost("/club-map", PostClubMap);
        admin.MapGet("/station-groups", () => Results.Ok(stationGroups.Read(GroupClubs())));
        admin.MapPost("/station-groups", PostStationGroups);
        admin.MapGet("/server-club", () => Results.Ok(store.ClubState()));
        admin.MapPost("/server-club", PostServerClub);
        admin.MapGet("/agents", () => hardware.WithHealth(store.Views()));
    }

    /// <summary>Фиксирует принадлежность станций к клубам для одной операции.</summary>
    Dictionary<string, string> GroupClubs(
        ) => store.Views().ToDictionary(a => a.Id, a => a.Club, StringComparer.Ordinal);
    /// <summary>Сохранить планировку с проверкой ревизии.</summary>
    IResult PostClubMap(ClubMap.Update req)
    {
        try
        {
            store.RequireClub();
        }
        catch (InvalidDataException e)
        {
            return Results.Conflict(new { error = e.Message });
        }

        var ids = store.Views().Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        if (!req.Confirm || req.Revision < 0 || !ClubMap.Valid(req.Seats, req.Zones, ids))
            return Results.BadRequest(new { error = "Проверьте границы, уникальность мест, названия зон и зарегистрированные ПК." });
        var result = clubMap.Replace(req, ids);
        if (result == null)
            return Results.Conflict(new { error = "Планировка или состав ПК изменились. Обновите карту." });
        events.Audit("club map changed");
        return Results.Ok(result);
    }

    /// <summary>Сохранить состав групп с проверкой ревизии и клуба.</summary>
    IResult PostStationGroups(StationGroupUpdate req)
    {
        try
        {
            store.RequireClub();
        }
        catch (InvalidDataException e)
        {
            return Results.Conflict(new { error = e.Message });
        }

        var clubs = GroupClubs();
        if (!req.Confirm || req.Revision < 0 || !StationGroups.Valid(req.Groups, clubs))
            return Results.BadRequest(new { error = "Проверьте название, клуб, тарифную зону и уникальный состав групп (1–100 ПК)." });
        var next = stationGroups.Replace(req.Revision, req.Groups, clubs);
        if (next == null)
            return Results.Conflict(new { error = "Группы изменены другим администратором. Обновите список." });
        events.Audit("station groups changed");
        return Results.Ok(next);
    }

    /// <summary>Однократно закрепить сервер за клубом.</summary>
    IResult PostServerClub(ServerClubRequest req)
    {
        if (!req.Confirm)
            return Results.BadRequest(new { error = "Подтвердите выбор клуба." });
        try
        {
            var state = store.ConfigureClub(req.Name);
            events.Audit("server club configured");
            return Results.Ok(state);
        }
        catch (InvalidDataException e)
        {
            return Results.Conflict(new { error = e.Message });
        }
    }
}
