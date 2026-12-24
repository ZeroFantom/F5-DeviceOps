using F5.Shared;
using static RequestProtocol;

/// <summary>Задания пула вычислений и состояние локального мира Minecraft.</summary>
internal sealed class ServicePoolWorkerEndpoints(
    Store store,
    GuestInferencePool inferencePool,
    PoolAccess poolAccess)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder service)
    {
        service.MapPost("/pool-worker/poll", PostPoolWorkerPoll);
        service.MapPost("/pool-worker/result", PostPoolWorkerResult);
        service.MapPost("/pool-worker/minecraft", PostPoolWorkerMinecraft);
    }

    /// <summary>Получить вопрос клуба.</summary>
    IResult PostPoolWorkerPoll(
        HttpContext ctx,
        string id,
        PoolWorker req) => !store.Auth(id, Bearer(ctx),
            true) ? Results.Unauthorized() : store.ClubOf(id) is { } club ? inferencePool.Poll(id, club, req,
            poolAccess.PoolHostIdle(id), poolAccess.PoolSourceLive) : Results.NotFound();
    /// <summary>Передать ответ.</summary>
    IResult PostPoolWorkerResult(
        HttpContext ctx,
        string id,
        PoolResult req) => !store.Auth(id, Bearer(ctx), true) ? Results.Unauthorized() : store.ClubOf(id) is { } club &&
            poolAccess.PoolHostIdle(id) ? inferencePool.Complete(id, club, req, poolAccess.PoolSourceLive) : Results.Conflict();
    /// <summary>Передать статус мира.</summary>
    IResult PostPoolWorkerMinecraft(
        HttpContext ctx,
        string id,
        MinecraftStatus report) => !store.Auth(id, Bearer(ctx),
            true) ? Results.Unauthorized() : store.ClubOf(id) is { } club ? inferencePool.ReportWorld(id, club,
            ctx.Connection.RemoteIpAddress?.MapToIPv4().ToString(), report, poolAccess.PoolHostIdle(id)) : Results.Conflict();
}
