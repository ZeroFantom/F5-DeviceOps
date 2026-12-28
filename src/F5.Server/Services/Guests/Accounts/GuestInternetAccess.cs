using F5.Shared;
using System.Text.Json.Serialization;

/// <summary>Сетевые действия физической консоли до входа. Привязка существует в памяти только у одной станции и одного задания.</summary>
internal sealed class GuestInternetAccess
{
    const string Key = "guest-console-internet:v1";
    static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(6);
    readonly object gate = new();
    readonly Database database;
    readonly Store store;
    readonly GuestAccounts accounts;
    readonly GuestSupport support;
    readonly Dictionary<string, Grant> grants = new(StringComparer.Ordinal);
    readonly Dictionary<Guid, DateTimeOffset> used = new();
    readonly Dictionary<string, DateTimeOffset> issued = new(StringComparer.Ordinal);
    Settings? policy;

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    sealed record Settings(string Club, int Revision, [property: JsonRequired] bool Enabled, Dictionary<string, bool> Overrides);
    readonly record struct Generation(long Profile, long Network);
    sealed record Grant(Guid Console, string JobId, Generation Generation, DateTimeOffset Issued);

    /// <summary>Клубное правило и полный список исключений. Отсутствие станции означает наследование.</summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record Update([property: JsonRequired] int Revision, [property: JsonRequired] bool Enabled,
        Dictionary<string, bool>? Overrides, bool Confirm);

    internal GuestInternetAccess(Database database, Store store, GuestAccounts accounts, GuestSupport support)
    {
        this.database = database;
        this.store = store;
        this.accounts = accounts;
        this.support = support;
        using var c = database.Open();
        try
        {
            var saved = EquipmentHistory.Read<Settings>(c, null, Key);
            if (saved is { Revision: > 0, Overrides: not null } && !string.IsNullOrWhiteSpace(saved.Club))
                policy = saved;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException)
        {
            // A damaged optional setting must not enable access or prevent server startup.
            policy = null;
        }
    }

    /// <summary>Изменения применяются к текущему клубу после проверки версии и принадлежности всех исключений.</summary>
    internal IResult SettingsForClub(bool canEdit, Update? change = null)
    {
        lock (gate)
        {
            if (store.ClubState() is not { Name: { } club, Conflict: false } || policy != null && policy.Club != club)
                return Results.Conflict(new { error = "Проверьте привязку сервера к клубу." });
            var stations = store.ClubStationIds(club);
            var active = policy ?? new Settings(club, 0, false, new());
            if (change != null)
            {
                if (!canEdit) return Results.StatusCode(403);
                if (!change.Confirm || change.Overrides == null || change.Overrides.Keys.Any(id => !stations.Contains(id)))
                    return Results.BadRequest(new { error = "Подтвердите настройку и проверьте список станций клуба." });
                if (active.Revision != change.Revision || active.Revision == int.MaxValue)
                    return Results.Conflict(new { error = "Настройки изменились. Обновите страницу." });
                var next = new Settings(club, active.Revision + 1, change.Enabled, new(change.Overrides, StringComparer.Ordinal));
                using var c = database.Open();
                using var t = c.BeginTransaction();
                Database.Put(c, t, "settings", Key, Database.Json(next));
                t.Commit();
                active = policy = next;
                foreach (var id in grants.Keys.Where(id => !next.Overrides.GetValueOrDefault(id, next.Enabled)).ToArray())
                    grants.Remove(id);
            }
            var overrides = active.Overrides.Where(p => stations.Contains(p.Key)).ToDictionary();
            return Results.Ok(new { active.Revision, active.Enabled, overrides, canEdit });
        }
    }

    // Same lock order as account issuance. A sign-in followed by an immediate logout still expires the old job.
    T Observe<T>(string id, Func<bool, Generation, T> action) =>
        accounts.ObserveConsole(id, (anonymous, profile) =>
            support.ObserveNetwork(id, (network, enabled, revocation) =>
            {
                lock (gate)
                {
                    bool? exception = policy?.Overrides.TryGetValue(id, out var value) == true ? value : null;
                    var allowed = anonymous && policy != null && GuestInternetPolicy.Effective(store.ClubOf(id), policy.Club,
                        network, enabled, policy.Enabled, exception) && store.ConsoleInternetReady(id, policy.Club);
                    return action(allowed, new(profile, revocation));
                }
            }));

    internal bool Visible(string id) => Observe(id, (allowed, _) => allowed);

    internal static Guid? ConsoleKey(HttpContext ctx)
    {
        var header = ctx.Request.Headers[GuestConnection.ConsoleHeader];
        return header.Count == 1 && header[0] is { Length: 32 } raw && Guid.TryParseExact(raw, "N", out var key)
            && key != Guid.Empty ? key : null;
    }

    Grant? Match(string id, Guid? console, Generation generation)
    {
        if (!grants.TryGetValue(id, out var current)) return null;
        if (current.Generation != generation || DateTimeOffset.UtcNow - current.Issued >= Lifetime)
        {
            grants.Remove(id);
            return null;
        }
        return current.Console == console ? current : null;
    }

    /// <summary>Служба получает статус только своей заявки. Неудачный повтор не заменяет действующее разрешение.</summary>
    internal IResult Request(string id, string token, Guid? console, GuestConnectionRequest request)
    {
        if (!store.Auth(id, token, true)) return Results.Unauthorized();
        if (console is not { } marker || marker == Guid.Empty) return Results.StatusCode(403);
        if (request.RequestId != null || request.Confirm ||
            (request.JobId == null ? !GuestConnection.ConsoleTarget(request.Target)
                : request.Target != null || !Guid.TryParseExact(request.JobId, "N", out _)))
            return Results.BadRequest();
        return Observe(id, (allowed, generation) => store.ServiceWrite(id, token, () =>
        {
            if (!allowed) return Results.StatusCode(403);
            if (request.JobId is { } jobId)
            {
                if (Match(id, marker, generation)?.JobId != jobId || store.JobStatus(id, jobId, policy!.Club) is not { } job ||
                    job.Origin != GuestConnection.ConsoleOrigin || !GuestConnection.Valid(job)) return Results.NotFound();
                return GuestNetworkAccess.Status(job);
            }
            var now = DateTimeOffset.UtcNow;
            foreach (var key in used.Where(p => now - p.Value >= Lifetime).Select(p => p.Key).ToArray()) used.Remove(key);
            if (used.ContainsKey(marker)) return Results.Conflict();
            if (issued.TryGetValue(id, out var last) && now - last < TimeSpan.FromSeconds(10)) return Results.StatusCode(429);
            var queued = store.Queue(id, GuestConnection.Command(request.Target)!, origin: GuestConnection.ConsoleOrigin, actor: request.Target);
            if (queued is not { Id.Length: 32 }) return Results.Conflict(new { error = queued?.State ?? "unavailable" });
            grants[id] = new(marker, queued.Id, generation, now);
            used[marker] = issued[id] = now;
            return GuestNetworkAccess.Status(queued);
        }));
    }

    /// <summary>Повторная проверка перед каждым опросом службы. Пропущенный маркер отзывает задание без восстановления старого доступа.</summary>
    internal IResult Dispatch(string id, Guid? console, bool currentService, Func<string?, IResult> poll)
    {
        return Observe(id, (allowed, generation) =>
        {
            var grant = allowed && currentService ? Match(id, console, generation) : null;
            if (grant == null) grants.Remove(id);
            return poll(grant?.JobId);
        });
    }

    internal void Revoke(string id)
    {
        lock (gate) grants.Remove(id);
    }
}
