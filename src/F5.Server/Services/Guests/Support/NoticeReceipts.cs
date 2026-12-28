using F5.Shared;

/// <summary>Краткоживущие отчёты о показе без текста объявления. Синхронизацию обеспечивает GuestSupport.</summary>
internal sealed class NoticeReceipts
{
    internal sealed record Row(string Batch, string Id, string Status, DateTimeOffset DeliverBy, DateTimeOffset Until);
    readonly Dictionary<string, Row> rows = new(StringComparer.Ordinal);

    internal void Track(string batch, string station, GuestNotice notice)
    {
        if (rows.Count >= 4096) rows.Remove(rows.MinBy(x => x.Value.Until).Key);
        rows[notice.Id] = new(batch, station, "queued", notice.Expires, notice.Expires.AddMinutes(10));
    }

    internal void Prune(DateTimeOffset now)
    {
        foreach (var key in rows.Where(x => x.Value.Until <= now).Select(x => x.Key).ToArray()) rows.Remove(key);
    }

    // A redelivered ACK or a delayed network response must not erase a later result.
    static int Rank(string? status) => status switch
    {
        "queued" => 0,
        null or "shown" => 1,
        "blocked" => 2,
        "scroll" or "focus" or "desktop" or "denied" or "unavailable" or "timeout" => 3,
        "released" or "release-unknown" => 4,
        _ => -1
    };

    internal bool Accept(string station, GuestNoticeAck ack)
    {
        var next = Rank(ack.Status);
        if (next < 1) return false;
        if (rows.TryGetValue(ack.Id, out var item) && item.Id == station && next > Rank(item.Status))
            rows[ack.Id] = item with { Status = ack.Status ?? "shown" };
        return true;
    }

    internal object[] Read(string batch, DateTimeOffset now) =>
        rows.Values.Where(x => x.Batch == batch && x.Until > now).Select(x => new
        {
            id = x.Id,
            status = x.Status == "queued" && x.DeliverBy <= now ? "expired" :
                x.Status == "blocked" && now >= x.DeliverBy.AddSeconds(30) ? "release-unknown" : x.Status
        }).ToArray();
}
