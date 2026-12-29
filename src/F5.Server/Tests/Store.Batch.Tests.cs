using F5.Shared;
using static F5.Shared.DeviceOpsDefaults.Server;

sealed partial class Store
{
    /// <summary>Проверяет обновление сервера с ранее выданной командой, очередью и ожидающей политикой.</summary>
    static void CheckRetiredJobs(Store store, Database database, string id, ServiceHeartbeat ready)
    {
        var now = DateTimeOffset.UtcNow;
        const string kind = "update-software-scan";
        const string channel = "telegram";
        var completed = new Job(Guid.NewGuid().ToString("N"), kind, now, "completed", "ok", Origin: channel);
        var pending = new Job(Guid.NewGuid().ToString("N"), kind, now, Origin: channel);
        var sent = new Job(Guid.NewGuid().ToString("N"), kind, now, "delivered", Origin: channel);
        var policy = new StationPolicyPlan(Guid.NewGuid().ToString("N"), now, "prior",
            [new("rgb-mouse", "#123456")], Telegram: true);
        store.Save(store.FindStation(id)! with { Jobs = [completed, pending, sent], Policy = policy });
        var migrated = new Store(database);
        if (migrated.Poll(id, null, true, ready) != null || migrated.PendingCancellation(id, true) != sent.Id ||
            migrated.PendingCancellation(id, false) != null)
            throw new Exception("Retired job redelivery or missing cancellation");
        var recorded = migrated.FindStation(id)!;
        if (recorded.Jobs[0] != completed || recorded.Jobs[1].State != "cancelled" ||
            recorded.Policy?.Steps.Single().State != "cancelled")
            throw new Exception("Retired channel history or policy lost");
        var restarted = new Store(database);
        if (restarted.FindStation(id)!.Jobs[2] != recorded.Jobs[2] ||
            !restarted.Complete(id, sent.Id, new("completed", "finished before cancellation"), true) ||
            restarted.Queue(id, kind, origin: channel)?.State != "not-ready" ||
            restarted.Batch(new BatchJob([id], kind), channel).Single().Status != "not-ready" ||
            restarted.Poll(id, null, true, ready) != null)
            throw new Exception("Retired channel accepted new work or lost a late receipt");
    }

    /// <summary>Потеря ответа и повторный опрос после перезапуска не разрешают запуск второй копии Roblox Player.</summary>
    static void CheckRobloxLaunch(Database database)
    {
        var store = new Store(database);
        var id = store.CreateBatch([new("PC-GAME", "PC-GAME", "TEST")])[0].Id;
        var ready = new ServiceHeartbeat(ReleaseVersion.Current, DesktopAppsReady: true, AppsStatus: "ready");
        store.Poll(id, new Snapshot("PC-GAME", "Windows", [], null, ReleaseVersion.Current), false, remoteCommands: true);
        store.Poll(id, null, true, ready);
        var request = new BatchJob([id], RobloxLaunch.Command, ConfirmInstallation: true);
        if (store.Queue(id, request.Kind, origin: AdminJobOrigin)?.State != "not-ready" ||
            store.Batch(request, "local-service").Single().Status != "not-ready" ||
            store.Batch(request, AdminJobOrigin).Single().JobId is not string jobId ||
            store.Poll(id, null, true, ready)?.Id != jobId)
            throw new Exception("Roblox launch did not require a confirmed administrator batch");
        var restarted = new Store(database);
        if (restarted.Poll(id, null, true, ready) != null ||
            restarted.Poll(id, null, true, ready with { JobId = jobId }) != null ||
            restarted.CancelJob(id, jobId, "fixture", active: true)?.CancelRequested != true ||
            restarted.PendingCancellation(id, service: true) != jobId ||
            restarted.PendingCancellation(id, service: false) != null)
            throw new Exception("Roblox was redelivered or cancellation was lost");
        var station = Copy(restarted.records.Single(pc => pc.Id == id));
        if (station.Jobs is not [{ GameDeliveredAt: not null }]) throw new Exception("Missing Roblox delivery time");
        station.Jobs[0] = station.Jobs[0] with { GameDeliveredAt = DateTimeOffset.UtcNow - RobloxResultWindow - TimeSpan.FromSeconds(1) };
        if (!Expire(station) || station.Jobs[0] is not { State: "expired", Progress: null, CancelRequested: false })
            throw new Exception("Roblox launch did not expire after a missing result");
        Console.WriteLine("PASS: Roblox one-shot delivery, restart, cancellation and result timeout");
    }

    /// <summary>Проверяет границы явного пилота и независимую обработку отказов внутри одного пакета.</summary>
    internal static void BatchSelfTest()
    {
        var root = Directory.CreateTempSubdirectory("f5-station-batch-");
        try
        {
            var database = new Database(root.FullName);
            var store = new Store(database);
            new RecordingSessions(database).CapacitySelfTest();
            store.ConfigureClub("TEST");
            var ids = store.CreateBatch(Enumerable.Range(1, 4)
                .Select(i => new EnrollmentRow($"PC-{i}", $"PC-{i}", "TEST")).ToArray())
                .Select(pc => pc.Id).ToArray();
            var allowed = $"{ids[0]}, {ids[2]}, {ids[3]}";
            if (!GameAvailability.PilotIncludes(ids[0], ids[0]) || !GameAvailability.PilotIncludes(allowed, ids[2]) ||
                GameAvailability.PilotIncludes(allowed, ids[1]) || GameAvailability.PilotIncludes(null, ids[2]) ||
                GameAvailability.PilotIncludes(allowed + ",*", ids[0]) ||
                GameAvailability.PilotIncludes(allowed + ",", ids[0]))
                throw new Exception("Invalid pilot inclusion");
            var ready = new ServiceHeartbeat(ReleaseVersion.Current, AutomationReady: true, LauncherWorkflowReady: true);
            foreach (var id in ids)
                store.Poll(id, null, true, ready);
            store.LauncherClientPilotReady = (id, _) => GameAvailability.PilotIncludes(allowed, id);
            var request = new BatchJob(ids, "update-launcher-epic", ConfirmInstallation: true);
            var rows = store.Batch(request, AdminJobOrigin, "test", id => id == ids[2]);
            if (rows is not [{ Status: "queued" }, { Status: "not-ready", JobId: null },
                { Status: "release-applying", JobId: null }, { Status: "queued" }] ||
                rows[0].JobId == rows[3].JobId || !ids.SequenceEqual(rows.Select(row => row.Id)))
                throw new Exception("A pilot rejection or pending rollout blocked the remaining stations");
            if (store.Poll(ids[0], null, true, ready)?.Id != rows[0].JobId ||
                store.Poll(ids[3], null, true, ready)?.Id != rows[3].JobId)
                throw new Exception("Incorrect station delivery");
            // Internal callers cannot bypass the administrator confirmation by calling Queue directly.
            if (store.Queue(ids[2], "app-close-msi", origin: AdminJobOrigin)?.State != "not-ready" ||
                store.Batch(new BatchJob([ids[2]], "app-close-ghub", ConfirmServicing: true), "telegram")
                    is not [{ Status: "not-ready" }])
                throw new Exception("Managed command authorization");
            var repeated = store.Batch(new BatchJob([ids[2], ids[2]], "update-software-scan"), AdminJobOrigin);
            if (repeated is not [{ Status: "queued" }] ||
                store.Views().Single(station => station.Id == ids[2]).Jobs.Length != 1)
                throw new Exception("Duplicate station dispatch");
            CheckRetiredJobs(store, database, ids[1], ready);
            CheckRobloxLaunch(database);
            Console.WriteLine("PASS: retired channel queue cancellation and history");
            Console.WriteLine("PASS: explicit pilot scope, independent station failures, duplicate and origin guards");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(true);
        }
    }
}

internal sealed partial class RecordingSessions
{
    /// <summary>Проверяет независимые лимиты живой записи и повтора подтверждённого плана.</summary>
    internal void CapacitySelfTest()
    {
        var key = Guid.NewGuid().ToString("N");
        StoreFlows([new(key, 1, "Fixture", "application", "Fixture", null, [new(10, "button", "Next")], DateTimeOffset.UtcNow)]);
        foreach (var command in new[] { "play", "start" })
        {
            var limit = command == "play" ? MaxStationsPerBatch : MaxConcurrentRecordings;
            for (var index = 0; index <= limit; index++)
            {
                var control = new RecordingControl(Guid.NewGuid().ToString("N"), command, "application", key, 1);
                var result = Control(Guid.NewGuid().ToString("N"), "fixture", control, true);
                if ((result as IStatusCodeHttpResult)?.StatusCode != (index < limit ? 200 : 409))
                    throw new Exception($"Recording limit {command} at index {index}");
            }
        }
        Console.WriteLine("PASS: independent limits for playback and live recording");
    }
}
