using Microsoft.AspNetCore.SignalR;
using static F5.Shared.DeviceOpsDefaults;

/// <summary>Доставляет накопленные уведомления SignalR после завершения настройки клуба.</summary>
sealed class RealtimeDispatch(
    RealtimeSignals signals,
    IHubContext<F5RealtimeHub> hub,
    DependencyDiagnostics diagnostics,
    InitializationGate? initializationGate = null) : BackgroundService
{
    /// <summary>Проверяет активные подписки и рассылает изменения до остановки сервера.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (initializationGate != null)
            await initializationGate.WaitReady(stoppingToken);
        using var tick = new PeriodicTimer(Server.DispatchInterval);
        var online = "";
        var nextCheck = DateTimeOffset.MinValue;
        while (await tick.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var wakes = signals.TakeWakes();
                // Recheck before dispatching wake hints and at least once per online-status cycle.
                if (wakes.Length != 0 || DateTimeOffset.UtcNow >= nextCheck)
                    signals.Revalidate();
                foreach (var group in wakes)
                    await hub.Clients.Group(group).SendAsync(Protocol.Job, stoppingToken);
                if (DateTimeOffset.UtcNow >= nextCheck)
                {
                    var current = signals.Store.OnlineSignature();
                    if (current != online)
                    {
                        online = current;
                        signals.Fleet();
                    }

                    nextCheck = DateTimeOffset.UtcNow + Server.PresenceInterval;
                }

                if (signals.TakeFleet())
                    await hub.Clients.Group(RealtimeSignals.AdminGroup).SendAsync(Protocol.Fleet, stoppingToken);
                if (signals.TakeEvents())
                    await hub.Clients.Group(RealtimeSignals.AdminGroup).SendAsync(Protocol.Events, stoppingToken);
            }
            catch (OperationCanceledException)when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                diagnostics.Report(DependencyDiagnostics.Failure.Realtime, e);
            }
        }
    }
}
