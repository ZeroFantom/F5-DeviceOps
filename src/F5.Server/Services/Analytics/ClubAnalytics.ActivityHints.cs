using F5.Shared;

sealed partial class ClubAnalytics
{
    const int ActivityPageSize = 25;
    const int ActivityHistoryLimit = 10;
    // These are conservative advisory heuristics, not billing or maintenance gates.
    public sealed record ActivityHint(string Id, string Name, string State, string Reason,
        DateTimeOffset? UsageAt, DateTimeOffset? HardwareAt, DateTimeOffset? ValidUntil,
        int Samples, int SpanSeconds, double? CpuPeak, double? GpuPeak);
    public sealed record ActivityHintPage(DateTimeOffset At, int Page, int Total, int PageSize, ActivityHint[] Rows);

    internal ActivityHintPage ReadStationActivity(AgentView[] agents, string? id, int page, DateTimeOffset now)
    {
        var selected = agents.Where(x => id == null || x.Id == id).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id, StringComparer.Ordinal).ToArray();
        var current = Math.Clamp(page, 0, Math.Max(0, (selected.Length - 1) / ActivityPageSize));
        using var c = db.Open();
        using var t = c.BeginTransaction(deferred: true);
        using var usage = Database.Command(c, t, "SELECT payload FROM analytics_usage_state WHERE id=$id", ("$id", ""));
        using var hardware = Database.Command(c, t,
            "SELECT payload FROM hardware_points WHERE id=$id AND at BETWEEN $cut AND $now ORDER BY at DESC LIMIT 10",
            ("$id", ""), ("$cut", Database.Time(now.AddMinutes(-6))), ("$now", Database.Time(now)));
        var rows = new List<ActivityHint>(ActivityPageSize);
        foreach (var station in selected.Skip(current * ActivityPageSize).Take(ActivityPageSize))
        {
            usage.Parameters["$id"].Value = station.Id;
            var sample = usage.ExecuteScalar() is string json ? Database.Decode<Previous>(json) : null;
            hardware.Parameters["$id"].Value = station.Id;
            var history = new List<HardwarePoint>(ActivityHistoryLimit);
            using (var reader = hardware.ExecuteReader())
                while (reader.Read()) history.Add(Database.Decode<HardwarePoint>(reader.GetString(0)));
            rows.Add(EvaluateActivity(station, sample, history.ToArray(), now));
        }
        t.Commit();
        return new(now, current, selected.Length, ActivityPageSize, rows.ToArray());
    }

    static ActivityHint EvaluateActivity(AgentView a, Previous? usage, HardwarePoint[] history, DateTimeOffset now)
    {
        var points = history.Where(p => p.At >= now.AddMinutes(-6) && p.At <= now).OrderBy(p => p.At).ToArray();
        var last = points.LastOrDefault();
        var span = points.Length > 1 ? (int)(points[^1].At - points[0].At).TotalSeconds : 0;
        static bool Valid(double? value) => value.HasValue && double.IsFinite(value.Value) && value.Value is >= 0 and <= 100;
        var cpuPeak = points.Where(p => Valid(p.CpuLoad)).Select(p => p.CpuLoad).DefaultIfEmpty().Max();
        var gpuPeak = points.Where(p => Valid(p.GpuLoad)).Select(p => p.GpuLoad).DefaultIfEmpty().Max();
        ActivityHint Result(string reason, string state = "unknown") => new(a.Id, a.Name, state, reason, usage?.At, last?.At,
            state == "unknown" ? null : new[] { usage!.At.AddSeconds(25), last!.At.AddSeconds(90) }.Min(),
            points.Length, span, cpuPeak, gpuPeak);
        if (!a.Online || !a.ServiceOnline) return Result("connection-incomplete");
        if (usage?.Running == null || usage.At > now || now - usage.At > TimeSpan.FromSeconds(25)) return Result("usage-stale");
        if (usage.DesktopReady == false) return Result("desktop-unavailable");
        if (last == null) return Result("hardware-missing");
        if (now - last.At > TimeSpan.FromSeconds(90)) return Result("hardware-stale");
        if (!Valid(last.CpuLoad) || !Valid(last.GpuLoad)) return Result("load-missing");
        if (usage.Foreground?.StartsWith("game:", StringComparison.Ordinal) == true && GameObserved(usage))
            return Result("foreground-game", "likely-occupied");
        // A running/AFK game or an active non-game application cannot establish a free seat.
        if (GameObserved(usage)) return Result("game-without-active-foreground");
        if (usage.Foreground != null) return Result("foreground-app");
        if (points.Length < 4 || span < 180 || points.Zip(points.Skip(1)).Any(pair =>
            pair.Second.At - pair.First.At > TimeSpan.FromSeconds(100) || pair.Second.At <= pair.First.At))
            return Result("insufficient-history");
        if (points.Any(p => !Valid(p.CpuLoad) || !Valid(p.GpuLoad))) return Result("load-missing");
        if (cpuPeak > 15 || gpuPeak > 12 || cpuPeak - points.Min(p => p.CpuLoad) > 7 || gpuPeak - points.Min(p => p.GpuLoad) > 7)
            return Result("load-not-low-stable");
        return Result("low-stable-load", "likely-idle");
    }
}
