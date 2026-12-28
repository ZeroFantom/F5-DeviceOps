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
        var devices = current.Devices.Where(d => d.Kind is "mouse" or "keyboard" or "monitor" && d.ErrorCode == 0).ToArray();
        if (devices.Length == 0) return false;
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

        bool pending = false;
        foreach (var device in devices)
        {
            var local = assets.Values.FirstOrDefault(x => x.StationId == station && x.Instance == device.Instance && x.Kind == device.Kind);
            var fingerprint = device.UsbIdentity;
            var known = fingerprint == null ? [] : assets.Values.Where(x => x.Fingerprint == fingerprint && x.Kind == device.Kind).ToArray();
            bool duplicate = known.Length > 1 || known.Any(x => x.Identity == "duplicate") ||
                fingerprint != null && current.Devices.Count(d => d.UsbIdentity == fingerprint) > 1;
            var origin = !duplicate && known.Length == 1 ? known[0] : null;
            if (origin != null && origin.StationId != station && origin.StationId is { } from)
            {
                var old = EquipmentHistory.Read<PeripheralPresenceStore.Saved>(c, t, PeripheralPresenceStore.Key(from));
                if (old == null || !string.Equals(current.Club, old.Club, StringComparison.OrdinalIgnoreCase))
                {
                    // A matching fingerprint alone grants no permission to move a passport between clubs.
                    duplicate = true;
                    origin = null;
                }
                else if (Fresh(old, now) && old.Devices.Any(x => x.UsbIdentity == fingerprint))
                {
                    // A change report can arrive on the target before the source reports disconnection.
                    // Wait for a second, overlapping report before classifying a real duplicate.
                    if (prior == null || !prior.Devices.Any(d => d.UsbIdentity == fingerprint) || old.Received <= prior.Received)
                    {
                        pending = true;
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
                if (local.Identity != identity || local.Fingerprint != fingerprint || local.Automatic && local.Model != device.Name)
                    Save(local with { Identity = identity, Fingerprint = fingerprint, Model = local.Automatic ? device.Name : local.Model,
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
            var prefix = device.Kind switch { "keyboard" => "F5-K-", "mouse" => "F5-M-", _ => "F5-D-" };
            string tag;
            do tag = prefix + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(); while (assets.ContainsKey(tag));
            var possible = identity == "local" && Fresh(prior, now) &&
                current.Changes.Count(x => x.At == now && x.Device.Kind == device.Kind) == 1 &&
                !prior!.Devices.Any(d => d.Instance == device.Instance) ? PossibleSource(c, t, station, current.Club, device, now) : null;
            Save(new Asset(tag, device.Kind, device.Name, 1, station, now, null, null, [new(now, null, station, "observed")],
                device.Instance, now, Identity: identity, Automatic: true, Fingerprint: fingerprint,
                PossibleFromStation: possible, PossibleAt: possible == null ? null : now));
        }
        return pending;
    }

    // Only a hint. An identical model and timing never alter ownership, the label, counters or history.
    static string? PossibleSource(SqliteConnection c, SqliteTransaction t, string station, string? club, PeripheralObservation current, DateTimeOffset now)
    {
        using var command = Database.Command(c, t, "SELECT id,payload FROM settings WHERE id LIKE 'peripheral-presence:%'");
        using var reader = command.ExecuteReader();
        string? match = null;
        while (reader.Read())
        {
            var id = reader.GetString(0)["peripheral-presence:".Length..];
            var snapshot = Database.Decode<PeripheralPresenceStore.Saved>(reader.GetString(1));
            if (!Fresh(snapshot, now) || !string.Equals(snapshot.Club, club, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var change in snapshot.Changes.Where(x => x.At >= now.AddSeconds(-60) && x.Device.Kind == current.Kind &&
                x.Kind is "newly-observed" or "no-longer-observed" or "absent-after-gap" or "present-after-gap"))
            {
                if (change.Device.Name != current.Name) continue;
                if (match != null || id == station || change.Kind != "no-longer-observed" || change.Device.UsbIdentity != null ||
                    snapshot.Devices.Any(d => d.Instance == change.Device.Instance)) return null;
                match = id;
            }
        }
        return match;
    }
}
