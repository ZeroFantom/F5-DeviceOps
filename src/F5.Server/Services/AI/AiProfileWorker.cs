using F5.Shared;

/// <summary>Пересматривает профиль локального ИИ для доступных станций с включённым гостевым помощником.</summary>
internal sealed class AiProfileWorker(
    Store store,
    GuestSupport guestSupport,
    AiTuning aiTuning,
    RealtimeSignals signals,
    WorkerDiagnostics workerDiagnostics)
{
    internal const string Name = "ai-profile";
    /// <summary>Запускает первую проверку сразу и будит только станции, профиль которых изменился.</summary>
    internal async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(DeviceOpsDefaults.Server.AiReviewInterval);
        do
        {
            foreach (var pc in store.Views().Where(a => a.ServiceOnline && guestSupport.State(a.Id).Enabled))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (aiTuning.Review(pc))
                        signals.Wake(pc.Id, false);
                }
                catch (Exception e)
                {
                    workerDiagnostics.Report(Name, e);
                }
            }
        }
        while (await timer.WaitForNextTickAsync(ct));
    }
}
