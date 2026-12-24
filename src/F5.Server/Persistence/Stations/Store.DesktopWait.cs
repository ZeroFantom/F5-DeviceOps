using F5.Shared;
using Microsoft.Data.Sqlite;

sealed partial class Store
{
    internal Func<string, DateTimeOffset, DateTimeOffset, bool>? DesktopReadyAfter { get; set; }

    const string DesktopWaitProgress = "Ожидаем завершения игры и готовности рабочего стола. Срок ожидания — 30 минут.";
    static string? DesktopWaitBlock(AgentRecord station)
    {
        // Require the same two current, online Windows endpoints as explicit NVIDIA approval.
        if (NvidiaAppTermsBlock(station) is { } reason)
            return reason;
        return station.Snapshot?.Os?.Contains("Windows", StringComparison.OrdinalIgnoreCase) == true ? null : "not-ready";
    }

    // Called under the store lock for queued jobs only. Once delivered the service owns
    // cancellation and completion. A blocked or stale desktop must not retract a live job.
    bool HoldDesktopWait(AgentRecord station, int index, bool service)
    {
        var job = station.Jobs[index];
        var block = DesktopWaitBlock(station);
        if (!service || job.CancelRequested || !MaintenanceJobs.AuthorizedDesktopWait(job) ||
            block is "old-agent" or "old-service" or "not-ready")
        {
            station.Jobs[index] = job with
            {
                State = "declined",
                Progress = null,
                Updated = DateTimeOffset.UtcNow,
                Result = "Обновление не запускалось. Проверьте версии Agent и Service и заново подтвердите команду."
            };
            Changed?.Invoke();
            return true;
        }

        if (block != null || !CanAutomate(station) || station.AppsStatus != "ready" || !station.DesktopAppsReady ||
            RecordingActive?.Invoke(station.Id) == true)
            return true;
        try
        {
            if (DesktopReadyAfter?.Invoke(station.Id, job.Created, DateTimeOffset.UtcNow) != true)
                return true;
        }
        catch (Exception e) when (e is SqliteException or InvalidDataException or System.Text.Json.JsonException)
        {
            return true;
        }

        station.Jobs[index] = job with
        {
            Progress = null
        };
        return false;
    }
}
