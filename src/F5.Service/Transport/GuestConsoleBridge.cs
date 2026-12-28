using F5.Shared;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

/// <summary>Связывает один запрос с установленным Agent и физическим сеансом. Маркер хранится только в памяти службы и сервера.</summary>
internal sealed partial class GuestConsoleBridge
{
    readonly GuestInternetSessionWitness witness;
    readonly Action signal;
    readonly Func<int, GuestDesktopStamp?> inspect;
    internal GuestConsoleBridge(GuestInternetSessionWitness witness, Action signal) : this(witness, signal, Inspect) { }
    private GuestConsoleBridge(GuestInternetSessionWitness witness, Action signal, Func<int, GuestDesktopStamp?> inspect)
    {
        this.witness = witness;
        this.signal = signal;
        this.inspect = inspect;
    }

    sealed record Client(uint Pid, long Started, string Token, long Generation, long Seen);
    sealed record Grant(string Marker, GuestDesktopStamp Desktop, long Generation, long Issued, string Job, string Target);
    readonly SemaphoreSlim dispatch = new(1, 1);
    Client? client;
    Grant? grant;

    internal long? Generation => witness.CurrentGeneration;

    /// <summary>Принимает только ответ на успешный heartbeat того же процесса и того же поколения консоли.</summary>
    internal void Observe((uint Pid, long Started) process, string token, long? generation, string response)
    {
        if (generation == null || generation != Generation) return;
        bool allowed;
        try
        {
            using var doc = JsonDocument.Parse(response);
            allowed = doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("guestInternet", out var flag) && flag.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { allowed = false; }
        Volatile.Write(ref client, allowed
            ? new Client(process.Pid, process.Started, token, generation.Value, Environment.TickCount64)
            : null);
        if (!allowed) Interlocked.Exchange(ref grant, null);
    }

    static GuestDesktopStamp? Inspect(int pid)
    {
        try
        {
            using var agent = Process.GetProcessById(pid);
            return ClientProcesses.ObserveGuestInternetDesktop(agent);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    bool Live(Grant active)
    {
        var current = Volatile.Read(ref client);
        if (current != null && current.Generation == active.Generation && current.Pid == active.Desktop.Pid &&
            current.Started == active.Desktop.Started && Environment.TickCount64 - current.Seen is >= 0 and < 45000 &&
            Environment.TickCount64 - active.Issued is >= 0 and < 360000 &&
            active.Generation == Generation && inspect(active.Desktop.Pid) == active.Desktop &&
            active.Generation == Generation && ReferenceEquals(active, Volatile.Read(ref grant))) return true;
        Interlocked.CompareExchange(ref grant, null, active);
        return false;
    }

    /// <summary>Заново проверяет консоль при доставке и непосредственно перед локальным сетевым действием.</summary>
    internal bool Permits(Job job) => job.Origin == GuestConnection.ConsoleOrigin && GuestConnection.Valid(job) &&
        Volatile.Read(ref grant) is { } active && active.Job == job.Id && active.Target == job.Actor && Live(active);

    /// <summary>Первую выдачу и опрос службы упорядочиваем, чтобы опрос не потерял только что созданное разрешение.</summary>
    internal async Task<HttpResponseMessage> Heartbeat(HttpClient http, Uri server, ServiceSettings cfg, ServiceHeartbeat body, CancellationToken ct)
    {
        await dispatch.WaitAsync(ct);
        try
        {
            var active = Volatile.Read(ref grant);
            var marker = active != null && Live(active) ? active.Marker : null;
            return await ServiceTransport.Post(http, server, cfg, "heartbeat", body, ct, marker);
        }
        finally { dispatch.Release(); }
    }

    /// <summary>Не пересылает произвольное тело IPC. Адрес станции и токен берутся из регистрации службы.</summary>
    internal async Task<LocalAgentReply> Relay(HttpClient http, Uri server, string station, string serviceToken,
        (uint Pid, long Started) process, LocalAgentRequest request, CancellationToken ct)
    {
        var denied = new LocalAgentReply(403, null);
        if (server.Scheme != Uri.UriSchemeHttps || LocalTransport.InternetRequest(request) is not { } input) return denied;
        if (!await dispatch.WaitAsync(TimeSpan.FromSeconds(4), ct)) return new(409, null);
        try
        {
            var seen = Volatile.Read(ref client);
            if (seen == null || seen.Pid != process.Pid || seen.Started != process.Started || request.Token != seen.Token ||
                seen.Generation != Generation || Environment.TickCount64 - seen.Seen is < 0 or >= 45000) return denied;
            var active = Volatile.Read(ref grant);
            bool start = input.JobId == null;
            Guid? permit = null;
            GuestDesktopStamp? proof = null;
            if (start)
            {
                if (active != null && Live(active)) return new(409, null);
                permit = witness.Issue(() => proof = inspect((int)process.Pid), seen.Generation);
                if (permit == null || proof == null || proof.Started != process.Started || Generation is not long issued || issued != unchecked(seen.Generation + 1)) return denied;
                // Issue advances the generation. Never resurrect an agent whose permission was revoked during observation.
                var renewed = seen with { Generation = issued };
                if (!ReferenceEquals(Interlocked.CompareExchange(ref client, renewed, seen), seen)) return denied;
                seen = renewed;
            }
            else if (active == null || active.Job != input.JobId || !Live(active)) return denied;

            var marker = start ? permit!.Value.ToString("N") : active!.Marker;
            using var message = new HttpRequestMessage(HttpMethod.Post,
                $"{server.GetLeftPart(UriPartial.Authority)}/api/v1/service/{station}/{LocalTransport.GuestInternetPath}");
            message.Headers.Authorization = new("Bearer", serviceToken);
            message.Headers.Add(GuestConnection.ConsoleHeader, marker);
            message.Content = JsonContent.Create(new { input.Target, input.JobId });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            using var response = await http.SendAsync(message, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                if (!start && (int)response.StatusCode is 403 or 404 or 410)
                    Interlocked.CompareExchange(ref grant, null, active);
                return new((int)response.StatusCode, null);
            }
            var status = await response.Content.ReadFromJsonAsync<GuestConnectionStatus>(cancellationToken: timeout.Token);
            if (status == null || !Guid.TryParseExact(status.JobId, "N", out _) ||
                (!start && status.JobId != active!.Job)) return denied;
            if (start)
            {
                if (status.State != "queued" || !witness.Consume(permit!.Value, () => inspect((int)process.Pid))) return denied;
                active = new(marker, proof!, seen.Generation, Environment.TickCount64, status.JobId, input.Target!);
                Volatile.Write(ref grant, active);
            }
            if (!Live(active!)) return denied;
            if (start) signal();
            else if (status.State is not ("queued" or "delivered")) Interlocked.CompareExchange(ref grant, null, active);
            return new(200, JsonSerializer.Serialize(status, JsonSerializerOptions.Web));
        }
        finally { dispatch.Release(); }
    }
}
