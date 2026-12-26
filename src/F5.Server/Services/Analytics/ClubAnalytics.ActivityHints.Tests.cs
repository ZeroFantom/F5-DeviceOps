using F5.Shared;

sealed partial class ClubAnalytics
{
    internal static void ActivityHintsTest()
    {
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var station = new AgentView("test", "LAB-01", "LAB", now, null, [], true, true);
        Previous Usage(DateTimeOffset? at = null, string? foreground = null, bool game = false, bool? desktop = true) =>
            new(at ?? now, "test", 1, game ? ["game:Counter-Strike 2"] : [], foreground, DesktopReady: desktop, GameObserved: game);
        HardwarePoint Point(int minutes, double? cpu = 7, double? gpu = 5) => new(now.AddMinutes(-minutes), cpu, null, null, gpu, null);
        var low = new[] { Point(4), Point(3), Point(2), Point(1), Point(0) };
        void Expect(string status, string reason, AgentView a, Previous? usage, HardwarePoint[] points)
        {
            var actual = EvaluateActivity(a, usage, points, now);
            if (actual.State != status || actual.Reason != reason) throw new Exception($"Activity hint: {reason}, got {actual.State}/{actual.Reason}");
        }
        Expect("likely-idle", "low-stable-load", station, Usage(), low);
        Expect("likely-occupied", "foreground-game", station, Usage(foreground: "game:Counter-Strike 2", game: true), low);
        Expect("unknown", "game-without-active-foreground", station, Usage(game: true), low);
        Expect("unknown", "foreground-app", station, Usage(foreground: "app:chrome"), low);
        Expect("unknown", "usage-stale", station, Usage(now.AddSeconds(-26)), low);
        Expect("unknown", "usage-stale", station, Usage(now.AddSeconds(1)), low);
        Expect("unknown", "usage-stale", station, null, low);
        Expect("unknown", "connection-incomplete", station with { Online = false }, Usage(), low);
        Expect("unknown", "desktop-unavailable", station, Usage(desktop: false), low);
        Expect("unknown", "hardware-stale", station, Usage(), [Point(4), Point(3), Point(2)]);
        Expect("unknown", "hardware-missing", station, Usage(), []);
        Expect("unknown", "load-missing", station, Usage(), [..low[..4], Point(0, gpu: null)]);
        Expect("unknown", "insufficient-history", station, Usage(), [Point(4), Point(2), Point(1), Point(0)]);
        Expect("unknown", "load-not-low-stable", station, Usage(), [..low[..4], Point(0, 65, 75)]);
        Expect("unknown", "load-not-low-stable", station, Usage(), [..low[..4], Point(0, 15, 5)]);
        var dir = Path.Combine(Path.GetTempPath(), "f5-activity-hints-" + Guid.NewGuid().ToString("N"));
        try
        {
            var db = new Database(dir);
            var analytics = new ClubAnalytics(db);
            var id = Guid.NewGuid().ToString("N");
            analytics.Observe(id, new(Guid.NewGuid().ToString("N"), 1, [], null, true, GameRecoveryAvailable: true), now);
            using (var c = db.Open()) using (var t = c.BeginTransaction())
            {
                foreach (var point in low) Database.InsertPoint(c, t, id, point);
                // The old point must be outside the bounded read window.
                Database.InsertPoint(c, t, id, Point(10, 99, 99));
                t.Commit();
            }
            var fleet = Enumerable.Range(1, 26).Select(i => station with { Id = i == 1 ? id : Guid.NewGuid().ToString("N"), Name = $"LAB-{i:00}" }).ToArray();
            var first = analytics.ReadStationActivity(fleet, null, 0, now);
            var second = analytics.ReadStationActivity(fleet, null, 1, now);
            var single = analytics.ReadStationActivity(fleet, id, 99, now);
            if (first.Rows.Length != 25 || first.Total != 26 || second.Rows.Length != 1 || second.Rows[0].State != "unknown" ||
                single.Rows.Length != 1 || single.Rows[0].State != "likely-idle" || single.Rows[0].Samples != 5 || single.Rows[0].CpuPeak != 7)
                throw new Exception("Activity hint database range, page or station scope");
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        Console.WriteLine("PASS: advisory station activity states, freshness, AFK and incomplete evidence");
    }
}
