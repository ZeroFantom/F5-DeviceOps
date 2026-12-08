using Microsoft.Extensions.Logging.Abstractions;

/// <summary>
/// Отслеживает жизненный цикл зарегистрированных фоновых задач сервера.
/// Состояние ограничено набором задач, а не количеством запросов или ошибок.
/// </summary>
internal sealed class WorkerDiagnostics(ILogger logger, Action<string> audit, DiagnosticStore? diagnostics = null)
{
    internal sealed record WorkerState(string Name, string State, DateTimeOffset ChangedAt,
        long FailureCount, DateTimeOffset? LastFailureAt, string? LastCode, string? Recommendation);

    private readonly object gate = new();
    private readonly Dictionary<string, WorkerState> states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> lastWarning = new(StringComparer.Ordinal);

    /// <summary>Регистрирует одну долгоживущую задачу с отменой при остановке хоста.</summary>
    internal void Register(IHostApplicationLifetime lifetime, string name, Func<CancellationToken, Task> work)
    {
        Add(name);
        lifetime.ApplicationStarted.Register(() => { _ = Task.Run(() => RunAsync(name, work, lifetime.ApplicationStopping)); });
    }

    private void Add(string name)
    {
        lock (gate) states.Add(name, new(name, "registered", DateTimeOffset.UtcNow, 0, null, null, null));
    }

    /// <summary>Возвращает копию состояний; наличие running не подтверждает доступность внешней системы.</summary>
    internal WorkerState[] Snapshot()
    {
        lock (gate) return states.Values.OrderBy(x => x.Name, StringComparer.Ordinal).ToArray();
    }

    private void Change(string name, string state)
    {
        lock (gate) states[name] = states[name] with { State = state, ChangedAt = DateTimeOffset.UtcNow };
    }

    /// <summary>Отмечает локальный сбой без завершения цикла и ограничивает частоту предупреждений.</summary>
    internal void Report(string name, Exception exception) => Failure(name, "WORKER_ITERATION_FAILED", exception, false);

    private static string Recommendation(string name) => name switch
    {
        "telegram-health" or "telegram-guest" or "telegram-equipment" or "telegram-notices" =>
            "Проверьте доступность Telegram и конфигурацию бота; сверяйте доставку до повторной отправки.",
        "station-transfer-cleanup" =>
            "Проверьте состояние станций и сервера; не повторяйте незавершённую передачу без сверки.",
        "ai-profile" => "Проверьте телеметрию, доступность базы и профиль AI.",
        "guest-knowledge" => "Проверьте доступность источников и актуальность последнего снимка.",
        _ => "Проверьте журнал сервера и состояние зависимостей."
    };

    private void Failure(string name, string code, Exception? exception, bool terminal)
    {
        var now = DateTimeOffset.UtcNow;
        bool shouldLog;
        lock (gate)
        {
            var old = states[name];
            states[name] = old with
            {
                State = terminal ? "failed" : old.State,
                ChangedAt = terminal ? now : old.ChangedAt,
                FailureCount = old.FailureCount == long.MaxValue ? long.MaxValue : old.FailureCount + 1,
                LastFailureAt = now, LastCode = code, Recommendation = Recommendation(name)
            };
            shouldLog = terminal || !lastWarning.TryGetValue(name, out var previous) || now - previous >= TimeSpan.FromMinutes(1);
            if (shouldLog) lastWarning[name] = now;
        }
        if (!shouldLog) return;
        diagnostics?.Record(code, "worker", name);
        // Only fixed worker names, codes and exception types, never messages or raw exception objects.
        logger.Log(terminal ? LogLevel.Error : LogLevel.Warning,
            "Background worker issue: {Worker} {Code} {ExceptionType}", name, code, exception?.GetType().Name ?? "none");
        // Persist terminal failures to the existing SQLite audit log; failure of audit must not mask the original issue.
        if (terminal)
        {
            try { audit("worker " + name + " " + code); }
            catch (Exception e) { logger.LogError("Worker audit persistence failed: {Worker} {ExceptionType}", name, e.GetType().Name); }
        }
    }

    /// <summary>
    /// Наблюдает завершение задачи и не запускает её повторно автоматически:
    /// внешняя операция могла завершиться до отказа.
    /// </summary>
    private async Task RunAsync(string name, Func<CancellationToken, Task> work, CancellationToken stoppingToken)
    {
        if (stoppingToken.IsCancellationRequested) { Change(name, "stopped"); return; }
        Change(name, "running");
        try
        {
            await work(stoppingToken);
            if (stoppingToken.IsCancellationRequested) Change(name, "stopped");
            else Failure(name, "WORKER_EXITED", null, true);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { Change(name, "stopped"); }
        catch (Exception e) { Failure(name, "WORKER_FAILED", e, true); }
    }

    /// <summary>Проверяет завершение, отмену, отказ аудита и отсутствие автоматического повтора.</summary>
    internal static async Task SelfTestAsync()
    {
        var audits = new List<string>();
        var monitor = new WorkerDiagnostics(NullLogger.Instance, audits.Add);
        monitor.Add("telegram-health");
        int calls = 0;
        await monitor.RunAsync("telegram-health", _ => { calls++; throw new IOException("synthetic-secret"); }, CancellationToken.None);
        var state = monitor.Snapshot().Single();
        if (calls != 1 || state.State != "failed" || state.LastCode != "WORKER_FAILED" ||
            state.FailureCount != 1 || state.Recommendation is null || audits.Count != 1 ||
            audits[0].Contains("synthetic-secret", StringComparison.Ordinal))
            throw new InvalidOperationException("Worker failure diagnostics failed.");

        monitor.Add("ai-profile");
        await monitor.RunAsync("ai-profile", _ => { monitor.Report("ai-profile", new IOException()); return Task.CompletedTask; }, CancellationToken.None);
        state = monitor.Snapshot().Single(x => x.Name == "ai-profile");
        if (state.LastCode != "WORKER_EXITED" || state.FailureCount != 2 || state.State != "failed")
            throw new InvalidOperationException("Unexpected worker exit was not detected.");

        monitor.Add("guest-knowledge");
        using var cts = new CancellationTokenSource();
        await monitor.RunAsync("guest-knowledge", ct => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }, cts.Token);
        state = monitor.Snapshot().Single(x => x.Name == "guest-knowledge");
        if (state.State != "stopped" || state.FailureCount != 0)
            throw new InvalidOperationException("Normal cancellation was treated as a failure.");

        var brokenAudit = new WorkerDiagnostics(NullLogger.Instance, _ => throw new IOException());
        brokenAudit.Add("station-transfer-cleanup");
        await brokenAudit.RunAsync("station-transfer-cleanup", _ => throw new IOException(), CancellationToken.None);
        if (brokenAudit.Snapshot().Single().State != "failed")
            throw new InvalidOperationException("Failed audit masked the original worker failure.");
    }
}
