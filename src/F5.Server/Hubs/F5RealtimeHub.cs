using Microsoft.AspNetCore.SignalR;

/// <summary>Проверяет роль соединения и подписывает его только на доступные ему сигналы.</summary>
internal sealed class F5RealtimeHub(RealtimeSignals signals) : Hub
{
    private const string Role = "role";

    /// <summary>Подписывает оператора до отзыва сессии или отключения от сервера.</summary>
    public async Task<bool> SubscribeAdmin(string? token)
    {
        var session = signals.Session(Context.GetHttpContext(), token);
        if (Context.Items.ContainsKey(Role) || (!signals.Admin(token) && session is null))
            return Reject();

        if (session is not null)
        {
            var connection = Context;
            var registration = session.End.Token.Register(connection.Abort);
            connection.ConnectionAborted.Register(registration.Dispose);
        }

        Context.Items[Role] = "admin";
        await Join(RealtimeSignals.AdminGroup);
        return true;
    }

    /// <summary>Разрешает проверенной службе передавать уведомления интерактивному агенту того же ПК.</summary>
    public Task<bool> SubscribeRelay(string id, string token) =>
        SubscribeStation(id, token, service: true, relay: true);

    /// <summary>Подписывает станцию на сигналы ровно одной роли.</summary>
    public Task<bool> SubscribePc(string id, string token, bool service) =>
        SubscribeStation(id, token, service, relay: false);

    /// <summary>Один раз устанавливает роль и проверяет, не был ли токен заменён между авторизацией и подпиской.</summary>
    private async Task<bool> SubscribeStation(string id, string token, bool service, bool relay)
    {
        if (Context.Items.ContainsKey(Role) || !Guid.TryParseExact(id, "N", out _) || token is not { Length: 64 } ||
            !signals.Store.Auth(id, token, service) || !signals.Track(Context, id, token, service))
            return Reject();

        Context.Items[Role] = relay ? "relay" : "pc";
        await Join(RealtimeSignals.PcGroup(id, service));
        if (relay) await Join(RealtimeSignals.PcGroup(id, false));
        return true;
    }

    /// <summary>Прерывает добавление в группу при отключении клиента.</summary>
    private Task Join(string group) =>
        Groups.AddToGroupAsync(Context.ConnectionId, group, Context.ConnectionAborted);

    /// <summary>Завершает соединение без раскрытия причины отказа в доступе.</summary>
    private bool Reject()
    {
        Context.Abort();
        return false;
    }

    /// <inheritdoc/>
    public override Task OnDisconnectedAsync(Exception? exception)
    {
        signals.Forget(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}
