using F5.Shared;
using static RequestProtocol;

/// <summary>Привязывает запрос профиля к действующему сеансу гостя на уже аутентифицированной станции.</summary>
internal sealed class GuestSessionFilter(
    Store store,
    GuestSupport guestSupport,
    GuestAccounts guestAccounts) : IEndpointFilter
{
    /// <summary>Для служебных операций оставляет проверку токена обработчику и не требует гостевого входа.</summary>
    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (GuestAccounts.RequiresProfile(http.Request.Path.Value) && http.Request.RouteValues["id"] is string id &&
            store.Auth(id, Bearer(http)))
        {
            if (!guestSupport.AccountsEnabled(id))
                return Results.StatusCode(403);
            var header = http.Request.Headers[LocalTransport.GuestSessionHeader];
            return await guestAccounts.WithGuestSession(id, header.Count == 1 ? header[0] : null, (
                ) => next(context));
        }

        return await next(context);
    }
}
