using F5.Shared;
using Microsoft.Data.Sqlite;

internal sealed partial class PeripheralAssets
{
    static bool Fresh(PeripheralPresenceStore.Saved? reading, DateTimeOffset now) =>
        reading != null && reading.Received >= now.AddSeconds(-45) && reading.Received <= now.AddSeconds(5) &&
        reading.At >= now.AddSeconds(-45) && reading.At <= now.AddSeconds(15);

    /// <summary>Учитывает только полный свежий снимок. Повторный USB/EDID-код остаётся неоднозначным даже после отключения одного экземпляра.</summary>
    internal static bool Register(SqliteConnection c, SqliteTransaction t, string station, PeripheralPresenceStore.Saved current,
        PeripheralPresenceStore.Saved? prior, DateTimeOffset now)
    {
        if (!Fresh(current, now)) return true;
        if (prior is { RegistrationPending: false } && current.Club == prior.Club && current.Devices.SequenceEqual(prior.Devices) && Fresh(prior, now)) return false;
        var devices = current.Devices.Where(d => (d.UsbHeadset || d.Kind is "mouse" or "keyboard" or "monitor") && d.ErrorCode == 0).ToArray();
        if (devices.Length == 0 && prior?.Devices.Length is null or 0) return false;
        var assets = new Dictionary<string, Asset>(StringComparer.Ordinal);
        using (var command = Database.Command(c, t, "SELECT payload FROM settings WHERE id LIKE 'peripheral-asset:%' LIMIT 5001"))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                var asset = Database.Decode<Asset>(reader.GetString(0));
                assets.Add(asset.Tag, asset);
            }
        void Save(Asset asset)
        {
            assets[asset.Tag] = asset;
            Database.Put(c, t, "settings", Prefix + asset.Tag, Database.Json(asset));
        }

        // The active hint is tied to one uninterrupted observation. Its journal entry survives unplugging.
        foreach (var former in assets.Values.Where(x => x.StationId == station && x.PossibleFromStation != null &&
            (!SameClub(prior?.Club, current.Club) || !devices.Any(d => d.Instance == x.Instance && d.UsbIdentity == null))).ToArray())
            Save(former with { PossibleFromStation = null, PossibleAt = null, UpdatedAt = now, Revision = former.Revision + 1 });

        bool pending = false;
        foreach (var device in devices)
        {
            string kind = device.UsbHeadset ? "headset" : device.Kind;
            var local = assets.Values.FirstOrDefault(x => x.StationId == station && x.Instance == device.Instance && x.Kind == kind);
            var fingerprint = device.UsbIdentity;
            var known = fingerprint == null ? [] : assets.Values.Where(x => x.Fingerprint == fingerprint && x.Kind == kind).ToArray();
            bool duplicate = known.Length > 1 || known.Any(x => x.Identity == "duplicate") ||
                fingerprint != null && current.Devices.Count(d => d.UsbIdentity == fingerprint) > 1;
            var origin = !duplicate && known.Length == 1 ? known[0] : null;
            if (origin != null && origin.StationId != station && origin.StationId is { } from)
            {
                var old = EquipmentHistory.Read<PeripheralPresenceStore.Saved>(c, t, PeripheralPresenceStore.Key(from));
                if (old == null || !SameClub(current.Club, old.Club))
                {
                    // A matching fingerprint alone grants no permission to move a passport between clubs.
                    duplicate = true;
                    origin = null;
                }
                else if (!Detached(origin, old))
                {
                    // Never infer unplugging from silence or a temporary failure to read a USB or EDID descriptor.
                    bool sameObservation = prior is { CompleteAtReceipt: true } && SameClub(current.Club, prior.Club) &&
                        prior.Devices.Any(d => d.Instance == device.Instance && d.UsbIdentity == fingerprint);
                    bool overlap = old.CompleteAtReceipt && Fresh(old, now) && old.Devices.Any(x => x.UsbIdentity == fingerprint);
                    if (!overlap || !sameObservation || old.Received <= prior!.Received)
                    {
                        pending = true;
                        bool alreadySeen = sameObservation && prior!.RegistrationPending &&
                            origin.Hints?.LastOrDefault(h => h.ToStation == station && h.FromStation == from) is { Basis: "seen" };
                        if (!overlap && !alreadySeen)
                            Save(origin with { Hints = AppendHint(origin, new(now, from, station, "seen")),
                                UpdatedAt = now, Revision = origin.Revision + 1 });
                        continue;
                    }
                    duplicate = true;
                    origin = null;
                }
            }
            if (duplicate)
            {
                foreach (var previous in known.Where(x => x.Identity != "duplicate"))
                    Save(previous with { Identity = "duplicate", Revision = previous.Revision + 1, UpdatedAt = now });
                if (local != null) local = assets[local.Tag];
            }

            var identity = duplicate ? "duplicate" : fingerprint != null ? "serial" : "local";
            bool arrived = !device.UsbHeadset && identity == "local" && prior is { CompleteAtReceipt: true } && Fresh(prior, now) &&
                SameClub(current.Club, prior.Club) && current.Changes.Count(x => x.At == now && x.Device.Kind == device.Kind) == 1 &&
                !prior.Devices.Any(d => d.Instance == device.Instance);
            var possible = arrived ? PossibleSource(c, t, station, current.Club, device, now) : null;
            // A reused port cannot silently inherit a different serial or transfer its wear history.
            if (local != null && (local.Fingerprint != null && fingerprint != null && local.Fingerprint != fingerprint ||
                origin != null && origin.Tag != local.Tag))
            {
                Save(local with { Instance = null, LinkedAt = null, Revision = local.Revision + 1, UpdatedAt = now });
                local = null;
            }
            if (local != null)
            {
                if (local.Fingerprint != null && fingerprint == null) continue;
                if (local.Identity != identity || local.Fingerprint != fingerprint || local.Automatic && local.Model != device.Name ||
                    arrived && (possible != null || local.PossibleFromStation != null))
                    Save(local with { Identity = identity, Fingerprint = fingerprint, Model = local.Automatic ? device.Name : local.Model,
                        PossibleFromStation = possible, PossibleAt = possible == null ? null : now,
                        Hints = possible == null ? local.Hints : AppendHint(local, new(now, possible, station, "possible")),
                        Revision = local.Revision + 1, UpdatedAt = now });
                continue;
            }

            if (origin != null)
            {
                var history = origin.StationId == station ? origin.History :
                    origin.History.Append(new Move(now, origin.StationId, station, "serial")).TakeLast(100).ToArray();
                Save(origin with { StationId = station, Instance = device.Instance, Identity = "serial", History = history,
                    Revision = origin.Revision + 1, UpdatedAt = now, LinkedAt = now, PossibleFromStation = null, PossibleAt = null });
                continue;
            }
            if (assets.Count >= Capacity) continue;
            var prefix = kind switch { "headset" => "F5-H-", "keyboard" => "F5-K-", "mouse" => "F5-M-", _ => "F5-D-" };
            string tag;
            do tag = prefix + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(); while (assets.ContainsKey(tag));
            Save(new Asset(tag, kind, device.Name, 1, station, now, null, null, [new(now, null, station, "observed")],
                device.Instance, now, Identity: identity, Automatic: true, Fingerprint: fingerprint,
                PossibleFromStation: possible, PossibleAt: possible == null ? null : now,
                Hints: possible == null ? null : [new(now, possible, station, "possible")]));
        }
        return pending;
    }

    static bool SameClub(string? first, string? second) => !string.IsNullOrWhiteSpace(first) &&
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    static bool Detached(Asset origin, PeripheralPresenceStore.Saved source) =>
        source.CompleteAtReceipt && (origin.LinkedAt == null || source.Received >= origin.LinkedAt) &&
        !source.Devices.Any(d => d.UsbIdentity == origin.Fingerprint || d.Instance == origin.Instance && d.UsbIdentity == null);

    static Move[] AppendHint(Asset asset, Move hint) =>
        (asset.Hints ?? []).Append(hint).TakeLast(100).ToArray();

    // Only a hint. An identical model and timing never alter ownership, the label, counters or confirmed history.
    static string? PossibleSource(SqliteConnection c, SqliteTransaction t, string station, string? club, PeripheralObservation current, DateTimeOffset now)
    {
        using var command = Database.Command(c, t, "SELECT id,payload FROM settings WHERE id LIKE 'peripheral-presence:%'");
        using var reader = command.ExecuteReader();
        string? match = null;
        while (reader.Read())
        {
            var id = reader.GetString(0)["peripheral-presence:".Length..];
            var snapshot = Database.Decode<PeripheralPresenceStore.Saved>(reader.GetString(1));
            if (id == station || !snapshot.CompleteAtReceipt || !Fresh(snapshot, now) || !SameClub(snapshot.Club, club)) continue;
            // Pair only the latest transition for each matching instance. A quick A → B → A return must not
            // be vetoed by the older arrival on B or by A's own earlier departure.
            var changes = snapshot.Changes.Where(x => x.At >= now.AddSeconds(-60) && x.Device.Kind == current.Kind &&
                x.Device.Name == current.Name && x.Kind is "newly-observed" or "no-longer-observed" or "absent-after-gap" or "present-after-gap")
                .GroupBy(x => x.Device.Instance).Select(group => group.Last());
            foreach (var change in changes)
            {
                if (match != null || change.Kind != "no-longer-observed" || change.Device.UsbIdentity != null ||
                    change.Device.ErrorCode != 0 || snapshot.Devices.Any(d => d.Instance == change.Device.Instance)) return null;
                match = id;
            }
        }
        return match;
    }
}
