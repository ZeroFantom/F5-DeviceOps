using Microsoft.Data.Sqlite;
using System.Text.Json;
using F5.Shared;

/// <summary>
/// Хранит состояние сервера в локальной базе SQLite. Подключения выдаются из пула
/// на время операции. Транзакции завершаются до сетевых вызовов.
/// </summary>
sealed class Database
{
    readonly string connection;

    /// <summary>Каталог архивов рабочего стола рядом с файлом базы данных.</summary>
    internal string ArchiveDirectory => Path.Combine(
        Path.GetDirectoryName(new SqliteConnectionStringBuilder(connection).DataSource)!,
        F5.Shared.DeviceOpsDefaults.Storage.DesktopArchives);

    /// <summary>Указывает, что этот экземпляр создал схему при первом открытии базы.</summary>
    internal bool FreshSchema { get; }

    /// <summary>Включает журнал WAL и при создании базы импортирует прежние данные в той же транзакции, что и схему.</summary>
    public Database(string directory)
    {
        Directory.CreateDirectory(directory);
        connection = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, F5.Shared.DeviceOpsDefaults.Storage.DatabaseName),
            Pooling = true,
            DefaultTimeout = DeviceOpsDefaults.Storage.BusySeconds
        }.ToString();

        using var c = Open();
        using (var mode = Command(c, null, "PRAGMA journal_mode=WAL"))
            if (!string.Equals(Convert.ToString(mode.ExecuteScalar()), "wal", StringComparison.OrdinalIgnoreCase))
                throw new IOException("SQLite WAL unavailable; use local storage.");

        using var t = c.BeginTransaction();
        using var version = Command(c, t, "PRAGMA user_version");
        var v = Convert.ToInt32(version.ExecuteScalar());
        if (v == 0)
        {
            FreshSchema = true;
            Execute(c, t, Schema);
            Import(directory, c, t);
            Execute(c, t, "PRAGMA user_version=1");
        }
        else if (v != 1)
            throw new InvalidDataException("Unsupported F5 database schema: " + v);

        t.Commit();
    }

    /// <summary>Открывает подключение с полной синхронизацией записи и таймаутом ожидания блокировки. Закрывает его вызывающий код.</summary>
    public SqliteConnection Open()
    {
        var c = new SqliteConnection(connection);
        try
        {
            c.Open();
            Execute(c, null, $"PRAGMA synchronous=FULL; PRAGMA busy_timeout={DeviceOpsDefaults.Storage.BusySeconds * 1000};");
            return c;
        }
        catch
        {
            c.Dispose();
            throw;
        }
    }

    /// <summary>Готовит команду для указанной транзакции и связывает именованные параметры с преобразованием null в SQL NULL.</summary>
    public static SqliteCommand Command(SqliteConnection c, SqliteTransaction? t, string sql,
        params (string Name, object? Value)[] p)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = t;
        cmd.CommandText = sql;
        foreach (var (name, value) in p)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    /// <summary>Выполняет команду без выборки и возвращает число затронутых строк, сообщённое SQLite.</summary>
    public static int Execute(SqliteConnection c, SqliteTransaction? t, string sql,
        params (string Name, object? Value)[] p)
    {
        using var cmd = Command(c, t, sql, p);
        return cmd.ExecuteNonQuery();
    }

    /// <summary>Восстанавливает объект из JSON и отклоняет записи с пустым результатом десериализации.</summary>
    public static T Decode<T>(string text) =>
        JsonSerializer.Deserialize<T>(text) ?? throw new InvalidDataException("Invalid database JSON: " + typeof(T).Name);

    /// <summary>Переводит время события или измерения в миллисекунды с начала эпохи Unix.</summary>
    public static long Time(DateTimeOffset t) => t.ToUnixTimeMilliseconds();

    /// <summary>Сериализует значение для хранения в текстовом поле payload.</summary>
    public static string Json<T>(T value) => JsonSerializer.Serialize(value);

    /// <summary>Добавляет или заменяет JSON по ключу в одной из трёх разрешённых таблиц агентов, ПО и настроек.</summary>
    public static void Put(SqliteConnection c, SqliteTransaction t, string table, string id, string payload)
    {
        var sql = table switch
        {
            "agents" => "INSERT INTO agents(id,payload) VALUES($id,$p) ON CONFLICT(id) DO UPDATE SET payload=excluded.payload",
            "software" => "INSERT INTO software(id,payload) VALUES($id,$p) ON CONFLICT(id) DO UPDATE SET payload=excluded.payload",
            "settings" => "INSERT INTO settings(id,payload) VALUES($id,$p) ON CONFLICT(id) DO UPDATE SET payload=excluded.payload",
            _ => throw new ArgumentException("Unknown table")
        };

        Execute(c, t, sql, ("$id", id), ("$p", payload));
    }

    /// <summary>Записывает точку истории оборудования, заменяя измерение той же станции за ту же миллисекунду.</summary>
    public static void InsertPoint(SqliteConnection c, SqliteTransaction t, string id, HardwarePoint point) =>
        Execute(c, t,
            "INSERT INTO hardware_points(id,at,payload) VALUES($id,$at,$p) ON CONFLICT(id,at) DO UPDATE SET payload=excluded.payload",
            ("$id", id), ("$at", Time(point.At)), ("$p", Json(point)));

    /// <summary>Обновляет текущий снимок оборудования станции независимо от истории измерений.</summary>
    public static void PutLatest(SqliteConnection c, SqliteTransaction t, string id, HardwareReading reading) =>
        Execute(c, t,
            "INSERT INTO hardware_latest(id,at,payload) VALUES($id,$at,$p) ON CONFLICT(id) DO UPDATE SET at=excluded.at,payload=excluded.payload",
            ("$id", id), ("$at", Time(reading.At)), ("$p", Json(reading)));

    /// <summary>Сохраняет событие один раз для каждой комбинации станции, источника и идентификатора.</summary>
    public static void InsertEvent(SqliteConnection c, SqliteTransaction t, string id, EventStore.Row row) =>
        Execute(c, t,
            "INSERT OR IGNORE INTO events(pc,source,event_id,received,payload) VALUES($pc,$source,$id,$at,$p)",
            ("$pc", id), ("$source", row.Source), ("$id", row.Id), ("$at", Time(row.Received)), ("$p", Json(row)));

    /// <summary>Удаляет события станции до заданной границы, затем оставляет до 2000 последних с учётом порядка поступления.</summary>
    public static void TrimEvents(SqliteConnection c, SqliteTransaction t, string id, long cutoff)
    {
        Execute(c, t, "DELETE FROM events WHERE pc=$id AND received<$cut", ("$id", id), ("$cut", cutoff));
        Execute(c, t,
            "DELETE FROM events WHERE pc=$id AND (received,seq)<(SELECT received,seq FROM events WHERE pc=$id ORDER BY received DESC,seq DESC LIMIT 1 OFFSET 1999)",
            ("$id", id));
    }

    /// <summary>Ограничивает историю станции заданной нижней границей времени и 1440 последними измерениями.</summary>
    public static void TrimPoints(SqliteConnection c, SqliteTransaction t, string id, long cutoff) =>
        Execute(c, t,
            "DELETE FROM hardware_points WHERE id=$id AND at<MAX($cut,COALESCE((SELECT at FROM hardware_points WHERE id=$id ORDER BY at DESC LIMIT 1 OFFSET 1439),$cut))",
            ("$id", id), ("$cut", cutoff));

    /// <summary>Читает прежние JSON-файлы с GUID в имени. Для журнала событий дополнительно допускает server.json.</summary>
    static IEnumerable<(string Id, string Text)> Legacy(string directory, bool server = false)
    {
        if (!Directory.Exists(directory))
            yield break;

        foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(path);
            if (!Guid.TryParseExact(id, "N", out _) && !(server && id == "server"))
                continue;
            yield return (id, File.ReadAllText(path));
        }
    }

    /// <summary>Переносит агентов, ПО, эталоны, суточную историю оборудования и события за неделю из прежнего файлового хранилища.</summary>
    static void Import(string root, SqliteConnection c, SqliteTransaction t)
    {
        var agents = Path.Combine(root, "agents.json");
        if (File.Exists(agents))
            foreach (var a in Decode<List<AgentRecord>>(File.ReadAllText(agents)))
            {
                if (!Guid.TryParseExact(a.Id, "N", out _) || a.Jobs == null)
                    throw new InvalidDataException("Invalid legacy agent");
                using var cmd = Command(c, t, "INSERT INTO agents(id,payload) VALUES($id,$p)", ("$id", a.Id), ("$p", Json(a)));
                cmd.ExecuteNonQuery();
            }

        var now = DateTimeOffset.UtcNow;
        foreach (var (id, text) in Legacy(Path.Combine(root, "hardware")))
        {
            var view = Decode<HardwareView>(text);
            if (view.Latest is { } latest)
                PutLatest(c, t, id, latest);

            foreach (var p in view.History
                         .Where(x => x.At >= now.AddHours(-24))
                         .OrderBy(x => x.At)
                         .TakeLast(1440))
                InsertPoint(c, t, id, p);
        }

        foreach (var (id, text) in Legacy(Path.Combine(root, "events"), true))
        {
            foreach (var row in Decode<List<EventStore.Row>>(text)
                         .Where(x => x.Received >= now.AddDays(-7))
                         .TakeLast(2000))
                InsertEvent(c, t, id, row);
        }

        foreach (var (id, text) in Legacy(Path.Combine(root, "software")))
            Put(c, t, "software", id, Json(Decode<PcSoftware>(text)));

        var baseline = Path.Combine(root, "software-baselines.json");
        if (File.Exists(baseline))
            Put(c, t, "settings", "software-baselines", Json(Decode<Dictionary<string, string>>(File.ReadAllText(baseline))));
    }

    /// <summary>Таблицы и индексы первой версии схемы, создаваемые до импорта JSON.</summary>
    internal const string Schema="""
        CREATE TABLE agents(id TEXT PRIMARY KEY NOT NULL,payload TEXT NOT NULL);
        CREATE TABLE software(id TEXT PRIMARY KEY NOT NULL,payload TEXT NOT NULL);
        CREATE TABLE settings(id TEXT PRIMARY KEY NOT NULL,payload TEXT NOT NULL);
        CREATE TABLE hardware_latest(id TEXT PRIMARY KEY NOT NULL,at INTEGER NOT NULL,payload TEXT NOT NULL);
        CREATE TABLE hardware_points(id TEXT NOT NULL,at INTEGER NOT NULL,payload TEXT NOT NULL,PRIMARY KEY(id,at)) WITHOUT ROWID;
        CREATE TABLE events(seq INTEGER PRIMARY KEY,pc TEXT NOT NULL,source TEXT NOT NULL,event_id TEXT NOT NULL,received INTEGER NOT NULL,payload TEXT NOT NULL,UNIQUE(pc,source,event_id));
        CREATE INDEX ix_events_pc_received ON events(pc,received DESC,seq DESC);
        CREATE INDEX ix_events_received ON events(received);
        CREATE INDEX ix_hardware_at ON hardware_points(at);
        """;
}
