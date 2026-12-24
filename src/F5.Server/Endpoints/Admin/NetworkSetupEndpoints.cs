using F5.Shared;
using static RequestProtocol;

/// <summary>Параметры подключения к этому серверу.</summary>
internal sealed class AdminNetworkSetupEndpoints(string? advertisedOrigin)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/network-setup", (
            HttpContext ctx,
            Microsoft.AspNetCore.Hosting.Server.IServer server) =>
                Results.Ok(SetupNetwork.Read(ctx, server, advertisedOrigin)));
    }
}
