using F5.Shared;

internal sealed partial class PeripheralAssets
{
    static void RegistrationTests(Database db, DateTimeOffset now)
    {
        var a = Guid.NewGuid().ToString("N");
        var b = Guid.NewGuid().ToString("N");
        using (var c = db.Open())
        using (var t = c.BeginTransaction())
        {
            Database.Put(c, t, "agents", a, "{}");
            Database.Put(c, t, "agents", b, "{}");
            t.Commit();
        }
        var registry = new PeripheralAssets(db);
        var presence = new PeripheralPresenceStore(db);
        var keyboard = new PeripheralObservation(new string('e', 64), "keyboard", "Gaming Keyboard", 0, new string('a', 64));
        var monitor = new PeripheralObservation(new string('f', 64), "monitor", "Display", 0, new string('b', 64));
        var mouse = new PeripheralObservation(new string('d', 64), "mouse", "Mouse", 0);
        void Send(string station, int elapsed, params PeripheralObservation[] connected)
        {
            var at = now.AddSeconds(elapsed);
            if (presence.Append(station, new(at, connected, RegistrationReady: true), at, "Test") != "ok")
                throw new Exception("Peripheral registration sample");
        }
        Send(a, 0, keyboard, mouse, monitor);
        Send(b, 0);
        var assets = registry.List(a, null);
        var key = assets.Single(x => x.Kind == "keyboard");
        if (assets.Length != 3 || key.Identity != "serial" || !key.Automatic ||
            presence.View(a, now).Devices.Any(x => x.UsbIdentity != null) || Public(key).Fingerprint != null)
            throw new Exception("Registration and redaction");
        var edit = new Assignment(key.Tag, key.Kind, "Redragon ELF", key.Revision, a, null, null, true, keyboard.Instance,
            now, EditLabel: true, NewTag: "ELF-1");
        if (registry.Assign(edit with { ObservedAt = now.AddSeconds(-1) }, now).State != "conflict" ||
            registry.Assign(edit, now).Asset?.Tag != "ELF-1" || registry.List(null, key.Tag).Length != 0)
            throw new Exception("Label freshness or rename");
        Send(a, 5);
        var changed = keyboard with { Instance = new string('1', 64) };
        Send(b, 7, changed, monitor, mouse);
        var moved = registry.List(b, null);
        var dest = moved.Single(x => x.Kind == "keyboard");
        var local = moved.Single(x => x.Kind == "mouse");
        if (dest.Tag != "ELF-1" || dest.Model != edit.Model || dest.History.Last() != new Move(now.AddSeconds(7), a, b, "serial") ||
            moved.Single(x => x.Kind == "monitor").History.Length != 2 || local.Identity != "local" ||
            local.Tag == assets.Single(x => x.Kind == "mouse").Tag || local.PossibleFromStation != a ||
            registry.List(a, null, true).Length != 4)
            throw new Exception("Movement evidence or history");
        Send(a, 9, keyboard);
        Send(b, 11, changed, monitor, mouse);
        Send(a, 13, keyboard);
        if (registry.List(a, null).Single(x => x.Kind == "keyboard").Identity != "duplicate" ||
            registry.List(b, null).Single(x => x.Kind == "keyboard").Identity != "duplicate")
            throw new Exception("Conflicting hardware identifiers");
        var source = assets.Single(x => x.Kind == "mouse");
        var link = new Assignment(source.Tag, "mouse", source.Model, source.Revision, b, null, null, true, mouse.Instance,
            now.AddSeconds(11), ReplaceAutoTag: local.Tag, ReplaceAutoRevision: local.Revision);
        if (registry.Assign(link with { ReplaceAutoRevision = 42 }, now.AddSeconds(14)).State != "conflict" ||
            registry.Assign(link, now.AddSeconds(14)).Asset?.History.Last() != new Move(now.AddSeconds(14), a, b) ||
            registry.List(null, local.Tag).Length != 0)
            throw new Exception("Transfer by physical label");
        var unknown = mouse with { Instance = new string('8', 64), Name = "Mouse in a different club" };
        Send(a, 30, keyboard, unknown);
        Send(a, 32, keyboard);
        var later = now.AddSeconds(35);
        if (presence.Append(b, new(later, [changed, monitor, unknown], RegistrationReady: true), later, "Other") != "ok" ||
            registry.List(b, null).Any(x => x.Instance == unknown.Instance && x.PossibleFromStation != null))
            throw new Exception("Peripheral hint crossed a club boundary");
        var output = new PeripheralObservation(new string('6',64), "audio-endpoint", "USB headset", 0, new string('7',64), true);
        var microphone = new PeripheralObservation(new string('9',64), "audio-endpoint", "USB microphone", 0);
        if (PeripheralPresencePolicy.Valid(new(now, [output with {UsbHeadset=false}], RegistrationReady:true), now) ||
            PeripheralPresencePolicy.Valid(new(now, [output with {Kind="monitor"}], RegistrationReady:true), now))
            throw new Exception("Invalid USB headset metadata");
        Send(a, 40, output, microphone);
        var headset = registry.List(a, null).Single(x => x.Kind == "headset");
        Send(a, 45);
        Send(b, 47, output with {Instance=new string('a',64)}, microphone);
        var destination = registry.List(b, null).Single(x => x.Kind == "headset");
        if (destination.Tag != headset.Tag || destination.History.Last() != new Move(now.AddSeconds(47), a, b, "serial"))
            throw new Exception("USB headset movement without duplicate microphone");
        MovementTests(db, now.AddMinutes(2), a, b);
        Console.WriteLine("PASS: automatic peripheral registration, serial move, duplicate isolation, tentative location and label transfer");
    }

    /// <summary>Проверяет различие между исчезновением станций и устройств, а также повторные возвраты на прежнее место.</summary>
    static void MovementTests(Database db, DateTimeOffset now, string a, string b)
    {
        var registry = new PeripheralAssets(db);
        var presence = new PeripheralPresenceStore(db);
        var monitor = new PeripheralObservation(new string('2', 64), "monitor", "Panel", 0, new string('3', 64));
        var target = monitor with { Instance = new string('4', 64) };
        void Send(string station, int elapsed, params PeripheralObservation[] connected)
        {
            var at = now.AddSeconds(elapsed);
            if (presence.Append(station, new(at, connected, RegistrationReady: true), at, "Test") != "ok")
                throw new Exception("Movement sample");
        }
        Asset Screen(string station, bool history = false) => registry.List(station, null, history).Single(x => x.Model == monitor.Name);
        Send(a, 0, monitor);
        Send(b, 61, target);
        Send(b, 70, target);
        var seen = Screen(b, true);
        if (seen.StationId != a || seen.History.Length != 1 || seen.Hints is not [{ Basis: "seen" }] ||
            Screen(a).Tag != seen.Tag || seen.Hints[0].FromStation != a || seen.Hints[0].ToStation != b)
            throw new Exception("A silent PC must not transfer its monitor");
        Send(a, 71, monitor with { UsbIdentity = null });
        Send(b, 72, target);
        if (Screen(a).History.Length != 1 || Screen(a).Hints?.Length != 1)
            throw new Exception("Missing EDID must not transfer a connected display");
        Send(a, 73);
        Send(b, 141, target);
        if (Screen(b).History.Last() != new Move(now.AddSeconds(141), a, b, "serial") || Screen(b).Tag != seen.Tag)
            throw new Exception("A timely disconnection remains valid when the source goes offline");

        // A sample already stale at receipt cannot prove a disconnection.
        if (presence.Append(b, new(now.AddSeconds(142), [], RegistrationReady: true), now.AddSeconds(202), "Test") != "ok")
            throw new Exception("Late source sample");
        Send(a, 204, monitor);
        if (Screen(b).History.Length != 2 || Screen(b).Hints?.Length != 2)
            throw new Exception("Delayed inventory must not be trusted as proof of unplugging");

        var mouse = new PeripheralObservation(new string('5', 64), "mouse", "Travel Mouse", 0);
        var other = mouse with { Instance = new string('6', 64) };
        Asset Mouse(string station) => registry.List(station, null).Single(x => x.Model == mouse.Name);
        Send(a, 210, mouse);
        Send(b, 210);
        Send(a, 215);
        Send(b, 216, other);
        Send(b, 217);
        if (Mouse(b).PossibleFromStation != null || Mouse(b).PossibleAt != null)
            throw new Exception("An unplugged device must not show an active suggestion");
        Send(a, 218, mouse);
        Send(a, 219);
        Send(b, 220, other);
        Send(b, 221, other);
        if (Mouse(a).Hints is not [{Basis: "possible"}] || Mouse(a).Hints![0].FromStation != b ||
            Mouse(b).Hints?.Length != 2 || Mouse(b).PossibleFromStation != a || Mouse(b).History.Length != 1 ||
            Mouse(a).History.Length != 1 || Mouse(a).Tag == Mouse(b).Tag)
            throw new Exception("Repeated moves must keep distinct local passports and a bidirectional hint journal");
        Send(b, 222);
        var later = now.AddSeconds(223);
        if (presence.Append(a, new(later, [mouse], RegistrationReady: true), later, "Other") != "ok" ||
            Mouse(a).PossibleFromStation != null || Mouse(a).Hints?.Length != 1)
            throw new Exception("Local suggestion crossed the club boundary");
        Console.WriteLine("PASS: source silence, stale EDID, explicit prior detachment, local return trips and club isolation");
    }
}
