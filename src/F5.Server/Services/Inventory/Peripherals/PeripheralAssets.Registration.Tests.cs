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
        Console.WriteLine("PASS: automatic peripheral registration, serial move, duplicate isolation, tentative location and label transfer");
    }
}
