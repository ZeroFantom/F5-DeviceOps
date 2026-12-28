using System.Text.Json.Serialization;
using F5.Shared;
using static RequestProtocol;

/// <summary>Настройка владельца клуба и отдельная заявка от зарегистрированной службы своего ПК.</summary>
internal sealed class GuestInternetEndpoints(GuestInternetAccess internet, Store store, IRequestAccess access, RealtimeSignals signals)
{
    internal void Map(RouteGroupBuilder admin, RouteGroupBuilder service)
    {
        admin.MapGet("/guest-support/internet", (HttpContext ctx) => internet.SettingsForClub(access.StaffOwner(ctx)));
        admin.MapPost("/guest-support/internet", Configure);
        service.MapPost("/guest-internet", Request);
    }

    IResult Configure(HttpContext ctx, GuestInternetAccess.Update request)
    {
        if (!AdminSessions.SameOrigin(ctx) || !access.StaffOwner(ctx)) return Results.StatusCode(403);
        var result = internet.SettingsForClub(true, request);
        if (result is IStatusCodeHttpResult { StatusCode: 200 } && store.ClubState() is { Name: { } club, Conflict: false })
            foreach (var id in store.ClubStationIds(club))
            {
                signals.Wake(id, false);
                signals.Wake(id, true);
            }
        return result;
    }

    /// <summary>Только сетевое действие или идентификатор его результата. Станцию определяет токен службы.</summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record ConsoleRequest(string? Target = null, string? JobId = null);

    IResult Request(HttpContext ctx, string id, ConsoleRequest request)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        if (!store.Auth(id, Bearer(ctx), true)) return Results.Unauthorized();
        if (!ctx.Request.IsHttps || ctx.Request.Headers.ContainsKey(LocalTransport.GuestSessionHeader)) return Results.StatusCode(403);
        return internet.Request(id, Bearer(ctx), GuestInternetAccess.ConsoleKey(ctx), new(request.Target, request.JobId));
    }
}
