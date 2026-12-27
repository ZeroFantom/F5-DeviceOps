using F5.Shared;
using static RequestProtocol;

/// <summary>Профили ИИ по станциям.</summary>
internal sealed class AdminModelStationsEndpoints(AiTuning aiTuning, Store store, GuestSupport guestSupport)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/guest-support/ai-stations", (
            ) => Results.Ok(aiTuning.Stations(store.Views(), guestSupport.Enabled, guestSupport.AccountsEnabled)));
    }
}
