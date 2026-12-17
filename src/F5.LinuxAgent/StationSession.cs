using F5.Shared;
using F5.AgentInternal;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace F5.LinuxAgent;

internal sealed record Events(
    Action<string, bool> Status,
    Action<Snapshot> Devices,
    Func<Task<bool>>? Show = null,
    Func<GuestNotice, Task<bool>>? Toast = null,
    Action<AiClient>? Ai = null);

internal sealed class StationSession(HttpClient http, Credentials credentials, Events events) {
    readonly GuestNoticeInbox inbox = new();
    readonly AiClient? assistant = events.Ai == null ? null : new(http, credentials);
    Snapshot? inventory;
    AiRuntime? reported;
    long reportedAt;
    readonly string prefix = "/api/v1/agent/" + credentials.Id + "/";
    long? scannedAt;
    (string Id, JobResult Result)? pending;

    async Task<HttpResponseMessage> Post<T>(string route, T payload, CancellationToken ct) {
        using var request = new HttpRequestMessage(HttpMethod.Post, prefix + route) { Content = JsonContent.Create(payload) };
        request.Headers.Authorization = new("Bearer", credentials.Token);
        var response = await http.SendAsync(request, ct);
        try { return response.EnsureSuccessStatusCode(); }
        catch { response.Dispose(); throw; }
    }

    Snapshot Scan() {
        var devices = Inventory.Capture(credentials.Machine, events.Show != null);
        events.Devices(devices);
        return devices;
    }

    async Task<PollResponse> Poll(Snapshot? snapshot, CancellationToken ct) {
        var started = Environment.TickCount64;
        var runtime = assistant?.Runtime;
        bool freshInventory = snapshot != null;
        if (freshInventory) inventory = snapshot;
        // A model status update must not become a fresh hardware observation.
        if (runtime != null && (reported != runtime || started - reportedAt >= 45_000))
            snapshot ??= inventory;
        if (snapshot != null && runtime != null)
            snapshot = snapshot with { Ai = runtime with { At = DateTimeOffset.UtcNow } };
        using var response = await Post("heartbeat", new Heartbeat(snapshot), ct);
        var poll = await response.Content.ReadFromJsonAsync<PollResponse>(cancellationToken: ct)
            ?? throw new JsonException();
        if (poll.SnapshotStored == false) scannedAt = null;
        else if (freshInventory) scannedAt = Environment.TickCount64;
        if (assistant != null) {
            if (snapshot != null) { reported = runtime; reportedAt = started; }
            assistant.Update(poll.Guest, started);
            events.Ai?.Invoke(assistant);
        }
        return poll;
    }

    async Task Notices(GuestNotice[] batch, CancellationToken ct) {
        if (events.Toast == null) return;
        var now = DateTimeOffset.UtcNow;
        var ack = inbox.Receive(batch.Where(n => n?.Kind == "toast").ToArray(), now).ToList();
        if (inbox.Next(now, true, false) is {} next && await events.Toast(next)) {
            inbox.Displayed(next);
            ack.Add(next.Id);
        }
        foreach (var id in ack.Take(10)) {
            try {
                using var response = await Post("guest-notice/ack", new GuestNoticeAck(id), ct);
            } catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) {
                // Expired or already acknowledged in a previous poll.
            }
        }
    }

    internal async Task Tick(CancellationToken ct) {
        var poll = await Poll(scannedAt == null || Environment.TickCount64 - scannedAt >= 300_000 ? Scan() : null, ct);
        if (poll.Job is { State: "delivered" } job && Guid.TryParseExact(job.Id, "N", out _)) {
            bool Cancelled(PollResponse snapshot) => snapshot.CancelJobId == job.Id || snapshot.Job?.CancelRequested == true;
            if (pending?.Id != job.Id) {
                JobResult result;
                if (Cancelled(poll)) {
                    result = new("cancelled", "Задание отменено до запуска.");
                } else if (job.Kind == "inventory") {
                    // Confirm that the server received the fresh inventory before reporting completion.
                    var report = Scan();
                    poll = await Poll(report, ct);
                    if (poll.Job?.Id != job.Id) {
                        pending = null;
                        if (poll.Guest?.Notices is {} notices) await Notices(notices, ct);
                        return;
                    }
                    result = Cancelled(poll) ? new("cancelled", "Обновление инвентаризации отменено.")
                        : report.InventoryError != null ? new("failed", report.InventoryError)
                        : poll.SnapshotStored != true ? new("failed", "Сервер не подтвердил инвентаризацию.")
                        : new("completed", $"Инвентаризация Linux обновлена. Устройств — {report.Devices.Length}.");
                } else if (job.Kind is "rgb-pc" or "rgb-mouse") {
                    result = await Lighting.Apply(job.Kind, job.Color, ct);
                } else if (job.Kind == "agent-fullscreen" && events.Show != null) {
                    result = await events.Show() ? new("completed", "Окно агента открыто.")
                        : new("failed", "Не удалось показать окно агента.");
                } else {
                    result = new("declined", job.Kind == "agent-fullscreen" ? "Агент Linux работает без графического интерфейса."
                        : "Эта команда недоступна в агенте Linux.");
                }
                pending = (job.Id, result);
            }
            try {
                using var response = await Post("jobs/" + job.Id + "/result", pending.Value.Result, ct);
            } catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) {
                // A delivered job can expire while the window manager is handling it.
                // Keep its ID to suppress a possible replay until a fresh heartbeat arrives.
            }
        } else pending = null;
        if (poll.Guest?.Notices is {} batch) await Notices(batch, ct);
    }

    internal async Task Run(bool once, CancellationToken ct) {
        using var revoke = ct.Register(() => assistant?.Revoke());
        try { await RunLoop(once, ct); }
        finally { assistant?.Revoke(); }
    }

    async Task RunLoop(bool once, CancellationToken ct) {
        var retry = new ConnectionRetry();
        while (true) {
            ct.ThrowIfCancellationRequested();
            try {
                await Tick(ct);
                retry.Reset();
                events.Status("На связи", true);
                if (once) return;
                await Task.Delay(TimeSpan.FromSeconds(8), ct);
            } catch (Exception ex) when (!ct.IsCancellationRequested && !once &&
                ex is HttpRequestException or TaskCanceledException or JsonException) {
                if (ex is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }) throw;
                retry.Failed(Environment.TickCount64, Random.Shared.Next(1001));
                var wait = retry.Remaining(Environment.TickCount64);
                events.Status(Program.Explain(ex) + $" Повтор через {Math.Ceiling(wait.TotalSeconds)} с.", false);
                await Task.Delay(wait, ct);
            }
        }
    }
}
