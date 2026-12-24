using F5.Shared;
using static RequestProtocol;

/// <summary>Управление пулом и заданиями подтверждённых гостей.</summary>
internal sealed class GuestsPoolEndpoints(
    Store store,
    IRequestAccess access,
    PoolAccess poolAccess,
    GuestInferencePool inferencePool)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin, RouteGroupBuilder agent)
    {
        admin.MapGet("/station-pool/stations", () => store.Views().Select(s => new { s.Id, s.Name, s.Club }));
        admin.MapGet("/station-pool", (
            HttpContext ctx) => Results.Ok(inferencePool.View(access.StaffOwner(ctx))));
        admin.MapPost("/station-pool", PostStationPool);
        agent.MapPost("/guest-pool/submit", (
            HttpContext ctx,
            string id,
            PoolQuestion q) => poolAccess.PoolGuest(ctx, id, (
            session,
            club) => inferencePool.Submit(id, session, club, q, store.ClubOf)));
        agent.MapPost("/guest-pool/read", (
            HttpContext ctx,
            string id,
            PoolId q) => poolAccess.PoolGuest(ctx, id, (
            session,
            club) => inferencePool.Read(id, session, club, q, false)));
        agent.MapPost("/guest-pool/cancel", (
            HttpContext ctx,
            string id,
            PoolId q) => poolAccess.PoolGuest(ctx, id, (
            session,
            club) => inferencePool.Read(id, session, club, q, true)));
        agent.MapPost("/game-rooms/minecraft-host", PostGameRoomsMinecraftHost);
    }

    /// <summary>Настроить пул.</summary>
    IResult PostStationPool(
        HttpContext ctx,
        GuestInferencePool.Policy change) =>
            access.StaffOwner(ctx) && AdminSessions.SameOrigin(ctx) ? inferencePool.Configure(change, id =>
            store.ClubOf(id) != null) : Results.StatusCode(403);
    /// <summary>Подобрать выделенный мир.</summary>
    IResult PostGameRoomsMinecraftHost(
        HttpContext ctx,
        string id) => poolAccess.PoolGuest(ctx, id, (
        session,
        club) => inferencePool.SelectWorld(id, session, club, store.ClubOf, poolAccess.PoolHostIdle));
}
