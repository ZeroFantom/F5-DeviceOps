using System.Net;
using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Отправляет уже полученные статусы с UI-потока. Не управляет окном и ограничителем ввода.</summary>
internal sealed class GuestNoticeAcknowledgements
{
    const int ImportantAttempts = 3;
    const int FirstDelayMs = 500;
    readonly CancellationTokenSource shutdown = new();
    readonly Dictionary<GuestNoticeAck, DateTimeOffset> sent = new();

    internal void Stop()
    {
        shutdown.Cancel();
        sent.Clear();
    }

    /// <summary>Повторный heartbeat с тем же объявлением не должен заново выдавать три попытки.</summary>
    internal void Prune(DateTimeOffset now)
    {
        foreach (var ack in sent.Where(pair => pair.Value <= now).Select(pair => pair.Key).ToArray())
            sent.Remove(ack);
    }

    /// <summary>Важные статусы доставляются независимо. Для обычных уведомлений повтором остаётся очередной heartbeat.</summary>
    internal async Task SendAsync(GuestNoticeAck ack, Func<HttpMethod, string, object?, Task<HttpResponseMessage>> send,
        DateTimeOffset? importantUntil = null, Func<int, CancellationToken, Task>? delay = null)
    {
        var stop = shutdown.Token;
        if (stop.IsCancellationRequested || !sent.TryAdd(ack, importantUntil ?? DateTimeOffset.MaxValue)) return;
        try
        {
            var limit = importantUntil.HasValue ? ImportantAttempts : 1;
            for (var attempt = 1; attempt <= limit && !stop.IsCancellationRequested; attempt++)
            {
                try
                {
                    // SendGuest already links the IPC request deadline to the Agent lifetime.
                    using var response = await send(HttpMethod.Post, "guest-notice/ack", ack);
                    if (!Transient(response.StatusCode)) return;
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    if (!Transient(error) || stop.IsCancellationRequested) return;
                }
                if (attempt < limit)
                    await (delay ?? Task.Delay)(FirstDelayMs * attempt, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            if (!importantUntil.HasValue) sent.Remove(ack);
        }
    }

    static bool Transient(HttpStatusCode code) => (int)code is 408 or 429 or >= 500 and <= 599;

    static bool Transient(Exception error) => error switch
    {
        HttpRequestException { StatusCode: { } code } => Transient(code),
        HttpRequestException http => http.HttpRequestError is HttpRequestError.Unknown or HttpRequestError.ConnectionError
            or HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded,
        TimeoutException or OperationCanceledException or System.Net.Sockets.SocketException => true,
        // A pipe disconnect is transient, malformed replies, permissions and configuration errors are terminal.
        EndOfStreamException => true,
        _ => error.GetType() == typeof(IOException)
    };
}
