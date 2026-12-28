using F5.Shared;
using Microsoft.Extensions.Logging;
using System.Net;

internal static partial class ServiceRecovery
{
    /// <summary>Открывает одно окно поиска после трёх ошибок транспорта heartbeat, не чаще раза в минуту.</summary>
    internal sealed class DiscoveryWindow
    {
        const int Threshold = 3;
        int failures;
        long next;

        internal void Reset() => failures = 0;

        internal bool TryBegin(bool heartbeat, Exception error, long now, bool available)
        {
            if (!heartbeat || !ConnectionRetry.MayRediscover(error))
            {
                Reset();
                return false;
            }
            failures = Math.Min(Threshold, failures + 1);
            if (failures < Threshold || !available || now < next) return false;
            next = now + 60_000;
            return true;
        }
    }

    /// <summary>Восстановление адреса допускается только в простое или для доставки уже готового результата той же операции.</summary>
    internal static bool Available(bool locked, bool busy, string? activeId, PendingResult? pending) =>
        locked && !busy && (activeId == null
            ? pending == null
            : pending is { TransportFailure: true } && pending.JobId == activeId);

    /// <summary>Связывает неизменный результат с исходным ID. Повторяется только POST результата, без запуска команды.</summary>
    internal sealed class PendingResult(string jobId, JobResult result)
    {
        readonly ResultRetry retry = new();
        bool settled;
        internal string JobId => jobId;
        internal bool TransportFailure { get; private set; }
        internal bool Due(long now) => retry.Due(now);

        /// <summary>Возвращает true при подтверждении либо окончательном отказе 404. Отказ не записывается как успех.</summary>
        internal async Task<bool> Send(HttpClient http, Uri origin, ServiceSettings cfg, EventJournal journal,
            ILogger log, CancellationToken stop)
        {
            if (settled) return true;
            TransportFailure = false;
            try
            {
                if (!Guid.TryParseExact(jobId, "N", out _)) throw new InvalidDataException("Invalid job ID");
                using var response = await ServiceTransport.Post(http, origin, cfg, $"jobs/{jobId}/result", result, stop);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    settled = true;
                    journal.Add("result-delivery-failed", jobId);
                    log.LogWarning("Job {JobId}: result no longer accepted by server", jobId);
                    return true;
                }
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new HttpRequestException("Unexpected result response", null, response.StatusCode);
                settled = true;
                journal.Add("job-" + result.State, jobId);
                log.LogInformation("Job {JobId}: {State}", jobId, result.State);
                return true;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                TransportFailure = ConnectionRetry.MayRediscover(error);
                retry.Failed(Environment.TickCount64);
                journal.Add("result-delivery-failed", jobId);
                log.LogWarning("Result delivery will retry: {Type}", error.GetType().Name);
                return false;
            }
        }
    }
}
