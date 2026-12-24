using F5.Shared;
using static RequestProtocol;

/// <summary>Адрес сервера управления и выполнение одобренной локальной операции.</summary>
internal sealed class ServiceManagementEndpoints(Store store, BootstrapEnrollment bootstrap)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder service)
    {
        service.MapGet("/management-address", GetManagementAddress);
        service.MapPost("/local-job", PostLocalJob);
    }

    /// <summary>Получить адрес управления для зарегистрированной службы.</summary>
    IResult GetManagementAddress(HttpContext ctx, string id, bool? sshRepair)
    {
        if (!store.Auth(id, Bearer(ctx), true))
            return Results.Unauthorized();
        var address = ctx.Request.IsHttps && ctx.Connection.LocalIpAddress is { } ip &&
            SshManagement.PrivateIp(ip.MapToIPv4().ToString()) ? ip.MapToIPv4().ToString() : null;
        SshProfile? ssh = null;
        if (sshRepair == true && address != null && ctx.Connection.RemoteIpAddress is { } source &&
            SshManagement.OnLink(source.MapToIPv4().ToString()) && bootstrap.RemoteDefaults() is { } policy &&
            string.Equals(store.ClubOf(id), policy.Club, StringComparison.OrdinalIgnoreCase))
            ssh = policy.Ssh;
        return Results.Ok(new ManagementAddress(address, ssh));
    }

    /// <summary>Поставить задание текущему ПК через службу.</summary>
    IResult PostLocalJob(
        HttpContext ctx,
        string id,
        LocalJobRequest req) => store.ServiceWrite(id, Bearer(ctx), (
        ) =>
    {
        if (!LocalKind(req.Kind))
            return Results.BadRequest();
        if (!store.ConsumeLocal(id, req))
            return Results.StatusCode(403);
        return Results.Ok(store.Batch(new BatchJob([id], req.Kind, ConfirmRestart: true, ConfirmInstallation: true),
            "local-service"));
    });
}
