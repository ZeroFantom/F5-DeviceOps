using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>Ограниченный постоянный журнал диагностических событий сервера.</summary>
/// <remarks>Запись через очередь не блокирует HTTP-ответ; это best-effort диагностика, не журнал транзакций.</remarks>
internal sealed class DiagnosticStore : BackgroundService
{
    internal const int MaxRows = 5000;
    internal const int QueueCapacity = 512;
    private readonly Database database;
    private readonly ILogger<DiagnosticStore> logger;
    private readonly Channel<Entry> pending = Channel.CreateBounded<Entry>(new BoundedChannelOptions(QueueCapacity)
    {
        SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait
    });
    private long dropped;

    internal sealed record Entry(string Id, DateTimeOffset At, string Severity, string Code,
        string Component, string Context, string? ErrorId, int? Status);
    internal sealed record View(Entry[] Entries, long DroppedSinceStart, int RetentionDays, int MaxEntries);

    public DiagnosticStore(Database database, ILogger<DiagnosticStore> logger)
    {
        this.database = database;
        this.logger = logger;
        using var c = database.Open();
        Database.Execute(c, null, """
            CREATE TABLE IF NOT EXISTS diagnostics(seq INTEGER PRIMARY KEY, at INTEGER NOT NULL,
                severity TEXT NOT NULL, error_id TEXT, payload TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_diagnostics_at ON diagnostics(at);
            CREATE INDEX IF NOT EXISTS ix_diagnostics_error ON diagnostics(error_id);
            """);
    }

    /// <summary>Принимает только внутренние фиксированные коды, шаблоны маршрутов и идентификаторы.</summary>
    internal void Record(string code, string component, string context, string? errorId = null, int? status = null)
    {
        var severity = code is "API_UNHANDLED" or "AUDIT_WRITE_FAILED" or "WORKER_FAILED" or "WORKER_EXITED" ? "error" : "warning";
        if (errorId != null && !Guid.TryParseExact(errorId, "N", out _)) errorId = null;
        var item = new Entry(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, severity, code, component,
            context.Length <= 200 ? context : context[..200], errorId, status);
        if (!pending.Writer.TryWrite(item)) Interlocked.Increment(ref dropped);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (await pending.Reader.WaitToReadAsync(stoppingToken))
            {
                var batch = new List<Entry>(64);
                while (batch.Count < 64 && pending.Reader.TryRead(out var entry)) batch.Add(entry);
                try { Persist(batch); }
                catch (Exception e)
                {
                    Interlocked.Add(ref dropped, batch.Count);
                    logger.LogWarning("Diagnostic journal write failed: {ExceptionType}", e.GetType().Name);
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private void Persist(IEnumerable<Entry> items)
    {
        using var c = database.Open();
        using var t = c.BeginTransaction();
        foreach (var e in items)
            Database.Execute(c, t, "INSERT INTO diagnostics(at,severity,error_id,payload) VALUES($at,$severity,$error,$payload)",
                ("$at", Database.Time(e.At)), ("$severity", e.Severity), ("$error", e.ErrorId), ("$payload", Database.Json(e)));
        Prune(c, t, DateTimeOffset.UtcNow);
        t.Commit();
    }

    /// <summary>Удаляет записи старше семи дней и сохраняет максимум 5000 последних событий.</summary>
    internal static void Prune(SqliteConnection c, SqliteTransaction t, DateTimeOffset now)
    {
        Database.Execute(c, t, "DELETE FROM diagnostics WHERE at<$cut", ("$cut", Database.Time(now.AddDays(-7))));
        Database.Execute(c, t, "DELETE FROM diagnostics WHERE seq < (SELECT seq FROM diagnostics ORDER BY seq DESC LIMIT 1 OFFSET 4999)");
    }

    /// <summary>Читает ограниченное число записей с фильтром по уровню и идентификатору ошибки.</summary>
    internal static string? FilterError(string? severity,string? errorId)
    {
        if (severity != null && severity is not ("error" or "warning")) return "Неизвестный уровень диагностики.";
        if (errorId != null && !Guid.TryParseExact(errorId, "N", out _)) return "Неверный идентификатор ошибки.";
        return null;
    }

    internal View Read(string? severity, string? errorId, int limit)
    {
        if (FilterError(severity,errorId) is {} error) throw new InvalidDataException(error);
        using var c = database.Open();
        using var cmd = Database.Command(c, null, """
            SELECT payload FROM diagnostics WHERE at >= $cut
            AND ($severity IS NULL OR severity=$severity) AND ($error IS NULL OR error_id=$error)
            ORDER BY seq DESC LIMIT $limit
            """, ("$cut", Database.Time(DateTimeOffset.UtcNow.AddDays(-7))), ("$severity", severity),
            ("$error", errorId?.ToLowerInvariant()), ("$limit", Math.Clamp(limit, 1, 200)));
        using var r = cmd.ExecuteReader();
        var rows = new List<Entry>();
        while (r.Read()) rows.Add(Database.Decode<Entry>(r.GetString(0)));
        return new(rows.ToArray(), Interlocked.Read(ref dropped), 7, MaxRows);
    }

    internal static string Recommendation(string code) => code switch
    {
        "API_UNHANDLED" => "Сопоставьте errorId с журналом сервера. Перед повтором изменения проверьте его результат.",
        "API_RESPONSE_FAILURE" => "Проверьте доступность зависимости, состояние операции и сетевое соединение.",
        "AUDIT_WRITE_FAILED" => "Проверьте SQLite, свободное место и права. Операция могла уже завершиться.",
        "WORKER_FAILED" or "WORKER_EXITED" => "Проверьте зависимость фоновой задачи и её состояние до перезапуска.",
        "WORKER_ITERATION_FAILED" => "Проверьте телеметрию, доступность базы и профиль задачи.",
        "ANALYTICS_WRITE_FAILED" => "Проверьте SQLite и свободное место; статистика использования может быть неполной.",
        "NAS_VERIFY_FAILED" or "NAS_STREAM_FAILED" => "Проверьте хранилище клуба, права, свободное место и целостность модели; не повторяйте незавершённое скачивание без сверки.",
        "NAS_NETWORK_FAILED" => "Проверьте NAS, DNS, TCP 445 и Fixnet. Перед повтором изменения проверьте фактический результат.",
        "NAS_ACCESS_REJECTED" => "Проверьте права SMB и сохранённые реквизиты. Не ослабляйте политику безопасности.",
        "NAS_SESSION_CONFLICT" => "Проверьте конфликт SMB-сеансов с разными учётными данными; не отключайте чужие подключения автоматически.",
        "GEO_LOOKUP_FAILED" => "Геолокация IP недоступна; это не подтверждает обрыв сети станции.",
        "REALTIME_DISPATCH_FAILED" => "Проверьте SignalR и связь; актуальное состояние запросите через REST.",
        "DATABASE_MAINTENANCE_FAILED" => "Проверьте SQLite, WAL, свободное место и права; автоматическая очистка могла не завершиться.",
        _ => "Проверьте журнал и состояние сервера."
    };

    /// <summary>Проверяет сохранение, чтение после повторного открытия, фильтры и ротацию.</summary>
    internal static async Task SelfTestAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "f5-diagnostics-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var database = new Database(root);
            using var store = new DiagnosticStore(database, NullLogger<DiagnosticStore>.Instance);
            var id = Guid.NewGuid().ToString("N");
            var now = DateTimeOffset.UtcNow;
            store.Persist([new(Guid.NewGuid().ToString("N"), now, "error", "API_UNHANDLED", "server", "GET /api/test", id, 500),
                new(Guid.NewGuid().ToString("N"), now.AddDays(-8), "warning", "API_RESPONSE_FAILURE", "server", "GET /api/old", null, 502)]);
            using var reopened = new DiagnosticStore(new Database(root), NullLogger<DiagnosticStore>.Instance);
            if (reopened.Read(null, null, 200).Entries.Length != 1 || reopened.Read("error", id, 1).Entries.Single().ErrorId != id ||
                reopened.Read("warning", null, 200).Entries.Length != 0)
                throw new InvalidOperationException("Diagnostic retention or persistence failed.");
            try { reopened.Read(null, "invalid", 1); throw new InvalidOperationException("Invalid filter accepted."); }
            catch (InvalidDataException) { }
            for (var i = 0; i < QueueCapacity + 1; i++) reopened.Record("API_RESPONSE_FAILURE", "server", "GET /api/test", status: 502);
            if (reopened.Read(null, null, 1).DroppedSinceStart != 1) throw new InvalidOperationException("Diagnostic queue limit failed.");
            await Task.CompletedTask;
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }
}
