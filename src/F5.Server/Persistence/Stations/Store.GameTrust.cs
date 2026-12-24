using System.Text.Json;
using System.Text.Json.Serialization;
using F5.Shared;
using Microsoft.Data.Sqlite;

sealed partial class Store
{
    // Null is meaningful (revocation / no previous approval). Neither property may be omitted.
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record GameTrustChange(
        [property: JsonRequired]
            string? Digest,
        [property: JsonRequired]
            string? Expected);
    internal sealed record GameTrustView(
        bool Owner,
        string? Observed,
        string? Approved,
        string? SourceId,
        bool Configured,
        bool Matched);
    sealed record GameApproval(string Club, string Digest, string SourceId);
    sealed record GameObservation(string Club, string AgentIdentity, string Digest, DateTimeOffset At);
    readonly Dictionary<string, GameObservation> gameObservations = new(StringComparer.Ordinal);
    static string GameTrustKey(string club) => "game-trust:v1:" + club;
    static readonly TimeSpan GameReportLifetime = TimeSpan.FromMinutes(3);
    internal static bool ValidGameDigest(
        string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);
    static bool GameStationReady(AgentRecord a, DateTimeOffset now)
    {
        static bool Fresh(
            DateTimeOffset? at,
            DateTimeOffset now) => at is { } t && t <= now && now - t < TimeSpan.FromSeconds(45);
        return !a.ServerHost && !LinuxStation(a) && a.ServiceVersion == ReleaseVersion.Current &&
            a.Snapshot?.AgentVersion == ReleaseVersion.Current && Fresh(a.LastSeen, now) && Fresh(a.ServiceLastSeen, now);
    }

    // Both keys are server settings. A legacy mixed-club registration must not bridge trust.
    GameApproval? ReadGameApproval(SqliteConnection c, SqliteTransaction? t, string club)
    {
        if (string.IsNullOrWhiteSpace(club) || records.Any(pc => pc.Club != club) ||
            EquipmentHistory.Read<ServerClubSetting>(c, t, ClubSetting)?.Name != club)
            throw new InvalidDataException("Нужно проверить привязку клуба.");
        var approval = EquipmentHistory.Read<GameApproval>(c, t, GameTrustKey(club));
        if (approval != null && (approval.Club != club || !ValidGameDigest(approval.Digest) ||
            !Guid.TryParseExact(approval.SourceId, "N", out _)))
            throw new InvalidDataException("Повреждена запись эталона.");
        return approval;
    }

    internal void ForgetGameBuild(string id)
    {
        lock (gate)
            gameObservations.Remove(id);
    }

    // Only the authenticated AgentWrite callback can exchange data. Never serialize a report
    // into AgentRecord, fleet views, job history, events or a restoration ledger.
    internal string? ExchangeGameBuild(string id, string? digest)
    {
        if (!Monitor.IsEntered(gate))
            throw new InvalidOperationException("Game report outside authenticated poll.");
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in gameObservations)
            if (pair.Value.At > now || now - pair.Value.At >= GameReportLifetime)
                gameObservations.Remove(pair.Key);
        var a = FindStation(id);
        if (a == null || !GameStationReady(a, now) || digest != null && !ValidGameDigest(digest))
        {
            gameObservations.Remove(id);
            return null;
        }

        try
        {
            using var c = database.Open();
            var approval = ReadGameApproval(c, null, a.Club);
            if (digest == null)
                gameObservations.Remove(id);
            else
                gameObservations[id] = new(a.Club, a.TokenHash, digest, now);
            // Return the reference even while the game is loading or the local scan is pending.
            // The Agent must independently check all local files before each launch.
            return approval?.Digest;
        }
        catch (Exception e) when (e is SqliteException or InvalidDataException or JsonException)
        {
            gameObservations.Remove(id);
            return null;
        }
    }

    string? FreshGameObservation(AgentRecord a, DateTimeOffset now)
    {
        if (gameObservations.TryGetValue(a.Id, out var seen) && seen.Club == a.Club && seen.AgentIdentity == a.TokenHash &&
            seen.At <= now && now - seen.At < GameReportLifetime && GameStationReady(a, now))
            return seen.Digest;
        gameObservations.Remove(a.Id);
        return null;
    }

    internal IResult GameTrust(string id, Func<string?> ownerClub, GameTrustChange? change = null)
    {
        lock (gate)
        {
            var a = FindStation(id);
            if (a == null)
                return Results.NotFound();
            try
            {
                using var c = database.Open();
                // A write transaction serializes compare-and-swap with any other settings writer.
                using var t = c.BeginTransaction(deferred: change == null);
                var approved = ReadGameApproval(c, t, a.Club);
                var owner = ownerClub() == a.Club;
                var observed = FreshGameObservation(a, DateTimeOffset.UtcNow);
                if (change != null)
                {
                    if (!owner)
                        return Results.StatusCode(403);
                    if (change.Digest != null && !ValidGameDigest(change.Digest) ||
                        change.Expected != null && !ValidGameDigest(change.Expected))
                        return Results.BadRequest(new { error = "Требуется SHA-256 из 64 символов 0–9 и A–F." });
                    if (change.Expected != approved?.Digest)
                        return Results.Conflict(new { error = "Эталон уже изменён. Обновите данные и повторите проверку." });
                    if (change.Digest is { } next)
                    {
                        if (observed != next)
                            return Results.Conflict(new { error = "ПК не подтвердил эту сборку. Проверьте связь, версии Agent и Service и дождитесь свежего отчёта." });
                        approved = new(a.Club, next, id);
                        Database.Put(c, t, "settings", GameTrustKey(a.Club), Database.Json(approved));
                    }
                    else
                    {
                        Database.Execute(c, t, "DELETE FROM settings WHERE id=$id", ("$id", GameTrustKey(a.Club)));
                        approved = null;
                    }
                }

                t.Commit();
                return Results.Ok(new GameTrustView(
                    owner,
                    owner ? observed : null,
                    owner ? approved?.Digest : null,
                    owner ? approved?.SourceId : null,
                    approved != null,
                    approved != null && approved.Digest == observed));
            }
            catch (InvalidDataException)
            {
                return Results.Conflict(new { error = "Проверьте привязку клуба и сохранённый эталон сборки." });
            }
            catch (Exception e) when (e is SqliteException or JsonException)
            {
                return Results.Json(new { error = "Сервер не смог проверить эталон сборки. Повторите позже." },
                    statusCode: 503);
            }
        }
    }
}
