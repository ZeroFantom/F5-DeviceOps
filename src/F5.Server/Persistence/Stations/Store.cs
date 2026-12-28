using System.Security.Cryptography;
using F5.Shared;

/// <summary>Хранилище зарегистрированных станций, их состояния, разрешений и очередей заданий.</summary>
/// <remarks>Сериализует изменения под локальной блокировкой; сохраняет записи через Database.
/// Не отвечает за HTTP-маршрутизацию, запуск фоновых задач или транспорт.</remarks>
sealed partial class Store
{
    readonly object gate = new();
    readonly Database database;
    readonly List<AgentRecord> records;
    readonly StationRecoveryLedger? recovery;
    /// <summary>Ищет станцию по точному ID. Вызывающая операция удерживает блокировку gate до завершения чтения или записи.</summary>
    AgentRecord? FindStation(string id) => records.Find(station => station.Id == id);

    /// <summary>Сигнал об изменении состояния; подписчик не должен блокировать хранилище.</summary>
    public Action? Changed { get; set; }
    /// <summary>Сигнал нового задания: ID станции и признак привилегированной роли Service.</summary>
    public Action<string, bool>? Queued { get; set; }

    /// <summary>Загружает зарегистрированные станции из SQLite до обслуживания запросов.</summary>
    /// <param name="database">Инициализированное хранилище сервера.</param>
    /// <param name="recovery">Локальная копия идентификаторов для проверки после восстановления базы.</param>
    public Store(Database database, StationRecoveryLedger? recovery = null)
    {
        this.database = database;
        this.recovery = recovery;
        records = [];
        using (var c = database.Open())
        using (var cmd = Database.Command(c, null, "SELECT payload FROM agents ORDER BY rowid"))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
                records.Add(Database.Decode<AgentRecord>(r.GetString(0)));
        clubPin = ReadClubPin();
        if (recovery == null)
        {
            RetireBotWork();
            return;
        }
        var saved = recovery.Read();
        var generation = ReadIdentityGeneration();
        var equal = saved != null && SameIdentities(saved.Stations, records);
        if (saved == null)
        {
            identityGeneration = generation ?? Guid.NewGuid().ToString("N");
            WriteInitialGeneration(identityGeneration);
        }
        else if (database.FreshSchema && records.Count == 0 && ClubState().Name == null)
        {
            if (saved.Pending)
                throw new InvalidDataException("Recovery ledger has an interrupted identity change; restore the original database.");
            // Restore only into a genuinely fresh schema. Legacy imported rows are never silently trusted.
            identityGeneration = saved.Generation ?? Guid.NewGuid().ToString("N");
            var restored = saved.Stations.Select(a => a.Restore()).ToArray();
            using (var c = database.Open())
            using (var t = c.BeginTransaction())
            {
                foreach (var a in restored)
                    Database.Put(c, t, "agents", a.Id, Database.Json(a));
                if (restored.Length > 0)
                    Database.Put(c, t, "settings", ClubSetting, Database.Json(new ServerClubSetting(restored[0].Club)));
                PutIdentityGeneration(c, t, identityGeneration);
                t.Commit();
            }

            records.AddRange(restored);
        }
        else if (saved.Generation == null)
        {
            // One-time upgrade from RC7 ledger v1: only an identical identity set can be adopted.
            if (!equal)
                throw new InvalidDataException("Legacy station recovery ledger differs from SQLite; restore the matching database.");
            identityGeneration = generation ?? Guid.NewGuid().ToString("N");
            WriteInitialGeneration(identityGeneration);
        }
        else
        {
            // The generation is written in the SAME transaction as each identity change.
            // A pending marker allows only the exact old generation with matching identities,
            // or the exact new generation committed by that transaction.
            var committedPending = saved.Pending && saved.NextGeneration != null && generation == saved.NextGeneration;
            if (!committedPending && (generation != saved.Generation || !equal))
                throw new InvalidDataException("Station identity generation mismatch; refusing stale or revoked registrations.");
            identityGeneration = generation!;
        }

        recovery.Complete(records, identityGeneration);
        RetireBotWork();
    }

    const string IdentityGenerationKey = "station-identity-generation:v1";
    string identityGeneration = "";
    /// <summary>Сверяет идентификаторы станций с журналом восстановления.</summary>
    static bool SameIdentities(
        StationIdentity[] saved,
        IEnumerable<AgentRecord> current) => saved.OrderBy(a =>
            a.Id, StringComparer.Ordinal).SequenceEqual(current.Select(StationIdentity.From).OrderBy(a =>
            a.Id, StringComparer.Ordinal));
    /// <summary>Читает поколение привязок станций из локальной базы.</summary>
    string? ReadIdentityGeneration()
    {
        using var c = database.Open();
        using var cmd = Database.Command(c, null, "SELECT payload FROM settings WHERE id=$id", ("$id", IdentityGenerationKey));
        if (cmd.ExecuteScalar() is not string json)
            return null;
        var value = Database.Decode<string>(json);
        return Guid.TryParseExact(value, "N",
            out _) ? value : throw new InvalidDataException("Invalid SQLite identity generation");
    }

    /// <summary>Записывает поколение в ту же транзакцию, что и привязки.</summary>
    static void PutIdentityGeneration(
        Microsoft.Data.Sqlite.SqliteConnection c,
        Microsoft.Data.Sqlite.SqliteTransaction t,
        string value) => Database.Put(c, t, "settings", IdentityGenerationKey, Database.Json(value));
    /// <summary>Создаёт исходную метку поколения при первом открытии базы.</summary>
    void WriteInitialGeneration(string value)
    {
        using var c = database.Open();
        using var t = c.BeginTransaction();
        PutIdentityGeneration(c, t, value);
        t.Commit();
    }

    /// <summary>Отмечает начало изменения привязок в журнале восстановления.</summary>
    string? BeginRecovery()
    {
        if (recovery == null)
            return null;
        var next = Guid.NewGuid().ToString("N");
        recovery.Begin(records, identityGeneration, next);
        return next;
    }

    // If finalizing the ledger fails, the transaction generation allows safe startup reconciliation.
    /// <summary>Фиксирует согласованное поколение после успешной записи в базу.</summary>
    void FinishRecovery(IEnumerable<AgentRecord> next, string? generation)
    {
        if (recovery == null || generation == null)
            return;
        identityGeneration = generation;
        try
        {
            recovery.Complete(next, generation);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("Station identity ledger pending: " + e.GetType().Name);
        }
    }

    /// <summary>Сохраняет станцию и синхронизирует изменения её идентификаторов с журналом.</summary>
    void Save(AgentRecord a)
    {
        if (a.Policy is { } policy && policy.Steps.Any(s => s.JobId != null && s.State is "queued" or "delivered"))
            a = a with
            {
                Policy = policy with
                {
                    Steps = policy.Status(a, DateTimeOffset.UtcNow)
                }
            };
        SaveMany([a]);
        var i = records.FindIndex(x => x.Id == a.Id);
        if (i >= 0)
            records[i] = a;
    }

    /// <summary>Изолирует изменяемый список заданий от текущей записи.</summary>
    static AgentRecord Copy(AgentRecord a) => a with
    {
        Jobs = new List<Job>(a.Jobs)
    };
    /// <summary>Обновляет истёкшие задания на копии, если это необходимо.</summary>
    AgentRecord ExpiredCopy(AgentRecord a)
    {
        if (!a.Jobs.Any(j => j.State is "queued" or "delivered"))
            return a;
        var copy = Copy(a);
        if (Expire(copy))
        {
            Save(copy);
            return copy;
        }

        return a;
    }

    /// <summary>Сохраняет изменения нескольких станций одной транзакцией.</summary>
    void SaveMany(IEnumerable<AgentRecord> changed)
    {
        var updates = changed.ToArray();
        var identityChange = recovery != null && updates.Any(a => records.Find(x => x.Id == a.Id) is not { } old ||
            StationIdentity.From(old) != StationIdentity.From(a));
        var generation = identityChange ? BeginRecovery() : null;
        using (var c = database.Open())
        using (var t = c.BeginTransaction())
        {
            foreach (var a in updates)
                Database.Put(c, t, "agents", a.Id, Database.Json(a));
            if (generation != null)
                PutIdentityGeneration(c, t, generation);
            t.Commit();
        }

        if (identityChange)
            FinishRecovery(records.Where(a => !updates.Any(x => x.Id == a.Id)).Concat(updates), generation);
    }
}
