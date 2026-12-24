using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using static F5.Shared.DeviceOpsDefaults;

/// <summary>Накапливает только сигналы об изменениях, без содержимого команд и учётных данных.</summary>
sealed class RealtimeSignals(Store store, string adminKey, AdminSessions? sessions = null)
{
    /// <summary>Проверяет браузерную административную сессию без передачи ключа в уведомлении.</summary>
    internal AdminSessions.Entry? Session(
        HttpContext? ctx,
        string? token) => ctx != null && token != null &&
            token.StartsWith(Protocol.SessionMarker, StringComparison.Ordinal) ? sessions?.Find(ctx, token) : null;
    public Store Store { get; } = store;

    /// <summary>Проверяет ключ сервера по отпечатку.</summary>
    public bool Admin(
        string? token) => token is { Length: >= Server.MinimumAdminKeyLength and <= 512 } &&
            Secrets.Match(token, Secrets.Hash(adminKey));
    public const string AdminGroup = Protocol.AdminGroup;
    /// <summary>Разделяет подписки Agent и Service одной станции.</summary>
    public static string PcGroup(
        string id,
        bool service) => $"{Protocol.StationGroupPrefix}{id}:{(service ? "service" : "agent")}";
    readonly ConcurrentDictionary<string, byte> wakes = new();
    /// <summary>Подписка хранит только отпечаток ключа и способ закрыть устаревшее соединение.</summary>
    sealed record PcSubscription(string Id, string Fingerprint, bool Service, Action Abort);
    readonly ConcurrentDictionary<string, PcSubscription> subscriptions = new(StringComparer.Ordinal);
    // Keep only the digest of the already authenticated token; never keep the raw token.
    /// <summary>Привязывает подписку к действующему токену и снимает её при гонке с отзывом доступа.</summary>
    internal bool Track(HubCallerContext context, string id, string token, bool service)
    {
        var entry = new PcSubscription(id, Secrets.Hash(token), service, context.Abort);
        if (!subscriptions.TryAdd(context.ConnectionId, entry))
            return false;
        if (context.ConnectionAborted.IsCancellationRequested || !Store.AuthFingerprint(id, entry.Fingerprint, service))
        {
            Forget(context.ConnectionId);
            return false;
        }

        return true;
    }

    /// <summary>Освобождает ссылку на завершённое соединение.</summary>
    internal void Forget(string connectionId) => subscriptions.TryRemove(connectionId, out _);
    /// <summary>Закрывает соединения удалённых станций и соединения с заменённым токеном.</summary>
    internal void Revalidate()
    {
        foreach (var pair in subscriptions)
            if (!Store.AuthFingerprint(pair.Value.Id, pair.Value.Fingerprint, pair.Value.Service) &&
                subscriptions.TryRemove(pair.Key, out var revoked))
                revoked.Abort();
    }

    int fleet, events;
    /// <summary>Планирует единственное обновление списка станций за следующий такт.</summary>
    public void Fleet() => Interlocked.Exchange(ref fleet, 1);
    /// <summary>Сообщает о новых событиях без передачи текста событий.</summary>
    public void Events() => Interlocked.Exchange(ref events, 1);
    /// <summary>Объединяет уведомления об очереди для одного получателя.</summary>
    public void Wake(string id, bool service) => wakes.TryAdd(PcGroup(id, service), 0);
    /// <summary>Читает и сбрасывает признак изменения станций одной атомарной операцией.</summary>
    public bool TakeFleet() => Interlocked.Exchange(ref fleet, 0) != 0;
    /// <summary>Читает и сбрасывает признак появления событий.</summary>
    public bool TakeEvents() => Interlocked.Exchange(ref events, 0) != 0;
    /// <summary>Снимает из очереди только сигналы, которые попадут в текущую рассылку.</summary>
    public string[] TakeWakes() => wakes.Keys.Where(k => wakes.TryRemove(k, out _)).ToArray();
}
