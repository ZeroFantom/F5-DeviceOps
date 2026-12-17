using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using F5.Shared;

namespace F5.LinuxAgent;

// The station transport is shared with the heartbeat. A guest token belongs only
// to this signed-in user and never becomes a default header or a model credential.
internal sealed record AiPolicy(AiResourceProfile Profile, bool Pool, bool Navigation) {
    internal static AiPolicy? Read(GuestState? guest) {
        if (guest is not { Enabled: true }) return null;
        var profile = guest.AiProfile ?? AiResourceProfiles.Standard;
        if (!AiResourceProfiles.Valid(profile) || profile == AiResourceProfiles.Balanced) return null;
        return new(profile, guest.PoolEnabled, guest.UiAutomation && guest.WindowExploration);
    }
}

internal sealed record AiLease(AiPolicy Policy, CancellationToken Token);

internal sealed class AiClient(HttpClient station, Credentials credentials) {
    readonly object gate = new();
    CancellationTokenSource? expiry;
    AiLease? lease;
    long freshUntil;
    AiRuntime? activity;

    internal AiLease? Current {
        get {
            lock (gate) return Environment.TickCount64 < freshUntil && lease is { Token.IsCancellationRequested: false }
                ? lease : null;
        }
    }

    internal AiRuntime? Runtime {
        get {
            lock (gate) {
                if (Current == null) return null;
                if (activity is { State: "loaded" } a && DateTimeOffset.UtcNow - a.At > TimeSpan.FromSeconds(60))
                    activity = new(DateTimeOffset.UtcNow, "unknown");
                return activity;
            }
        }
    }

    internal void Update(GuestState? guest, long started) {
        var policy = AiPolicy.Read(guest);
        CancellationTokenSource? previous;
        lock (gate) {
            var now = Environment.TickCount64;
            long left = 30_000 - (now - started);
            if (left is <= 0 or > 30_000) policy = null;
            if (policy != null && Current?.Policy == policy) {
                freshUntil = started + 30_000;
                expiry!.CancelAfter((int)left);
                return;
            }
            previous = expiry;
            expiry = policy == null ? null : new((int)left);
            freshUntil = started + 30_000;
            lease = policy == null ? null : new(policy, expiry!.Token);
            activity = policy == null ? null : new(DateTimeOffset.UtcNow, "unknown");
        }
        // Never run cancellation callbacks while holding the policy lock.
        previous?.Cancel();
        previous?.Dispose();
    }

    internal void Revoke() => Update(null, Environment.TickCount64);

    internal void Report(AiLease current, string state) {
        lock (gate) {
            if (ReferenceEquals(Current, current))
                activity = new(DateTimeOffset.UtcNow, state, state == "loaded" ? current.Policy.Profile.Key : null);
        }
    }

    internal void Check(AiLease current, CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if (!ReferenceEquals(current, Current)) throw new OperationCanceledException();
    }

    async Task<HttpResponseMessage> Send(string path, object? body, string? guestToken, CancellationToken ct) {
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post,
            "/api/v1/agent/" + credentials.Id + "/" + path);
        request.Headers.Authorization = new("Bearer", credentials.Token);
        if (LocalTransport.RequiresGuestSession(path)) {
            if (!LocalTransport.ValidGuestToken(guestToken)) throw new AiSignedOut();
            request.Headers.Add(LocalTransport.GuestSessionHeader, guestToken);
        }
        if (body != null) request.Content = JsonContent.Create(body);
        var response = await station.SendAsync(request, ct);
        if (response.IsSuccessStatusCode) return response;
        var code = response.StatusCode;
        response.Dispose();
        if (guestToken != null && code is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized) throw new AiSignedOut();
        throw new HttpRequestException("F5", null, code);
    }

    internal async Task<GuestAccountGrant> Login(AiLease current, GuestAccountCredentials input, bool create, CancellationToken ct) {
        Check(current, ct);
        using var response = await Send(create ? "guest-account/register" : "guest-account/login", input, null, ct);
        var grant = await response.Content.ReadFromJsonAsync<GuestAccountGrant>(ct);
        if (grant?.Profile?.Nick is not { Length: >= 2 and <= 24 } || grant.Profile.Nick.Any(char.IsControl) ||
            !LocalTransport.ValidGuestToken(grant.Token) || grant.Expires <= DateTimeOffset.UtcNow) throw new JsonException();
        if (!ReferenceEquals(Current, current) || ct.IsCancellationRequested) {
            _ = Logout(grant.Token);
            throw new OperationCanceledException();
        }
        return grant;
    }

    sealed record Renewal(DateTimeOffset Expires);
    internal async Task<DateTimeOffset> Renew(AiLease current, string token, CancellationToken ct) {
        Check(current, ct);
        using var response = await Send("guest-account/renew", new GuestAccountSession(token), token, ct);
        var renewal = await response.Content.ReadFromJsonAsync<Renewal>(ct);
        Check(current, ct);
        return renewal != null && renewal.Expires > DateTimeOffset.UtcNow ? renewal.Expires : throw new AiSignedOut();
    }

    internal async Task Logout(string token) {
        using var timeout = new CancellationTokenSource(3000);
        try { using var response = await Send("guest-account/logout", new GuestAccountSession(token), token, timeout.Token); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or ObjectDisposedException or AiSignedOut) {
            // The grant expires on the server even when the station disconnects.
        }
    }

    internal async Task<GuestKnowledge> Knowledge(string token, CancellationToken ct) {
        using var response = await Send("guest-knowledge", null, token, ct);
        return await response.Content.ReadFromJsonAsync<GuestKnowledge>(ct) ?? new([]);
    }

    internal async Task<string> Pool(string token, string question, string[] materials, CancellationToken ct) {
        var job = new PoolId(Guid.NewGuid().ToString("N"));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(80));
        try {
            using var submitted = await Send("guest-pool/submit", new PoolQuestion(job.Id, question, materials), token, limit.Token);
            while (true) {
                await Task.Delay(1000, limit.Token);
                using var response = await Send("guest-pool/read", job, token, limit.Token);
                var reply = await response.Content.ReadFromJsonAsync<PoolReply>(limit.Token);
                if (reply is { State: "completed", Answer.Length: > 0 and <= 4000 }) return reply.Answer;
                if (reply?.State is not ("queued" or "running")) throw new JsonException();
            }
        } finally {
            using var cleanup = new CancellationTokenSource(2000);
            try { using var response = await Send("guest-pool/cancel", job, token, cleanup.Token); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or ObjectDisposedException or AiSignedOut) { }
        }
    }

    internal async Task<string> Ticket(string token, bool create, CancellationToken ct) {
        var body = create ? new GuestTicketRequest("general", true) : null;
        using var response = await Send("guest-ticket", body, token, ct);
        if (response.StatusCode == HttpStatusCode.NoContent) return "На этой станции обращений нет.";
        var ticket = await response.Content.ReadFromJsonAsync<GuestTicketState>(ct);
        return ticket?.Status switch {
            "new" => "Заявка отправлена администратору.",
            "accepted" => "Администратор принял заявку.",
            "closed" => "Обращение закрыто.",
            _ => "Уточните статус у администратора."
        };
    }
}

internal sealed class AiSignedOut : Exception;
