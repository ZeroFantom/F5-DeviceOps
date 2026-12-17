#if F5_LINUX_UNIFIED
using Avalonia.Controls;
using Tmds.DBus.Protocol;

// Avalonia exports the actual icon and native menu through StatusNotifierItem.
// An X11 display alone is not evidence that a shell can show a tray icon.
internal sealed class LinuxTray : IDisposable {
    readonly TrayIcon icon;
    readonly NativeMenuItem panel;
    readonly Action restore;
    internal bool Available { get; private set; }

    internal LinuxTray(WindowIcon logo, Action show, Action openPanel, Action exit) {
        restore = show;
        static NativeMenuItem Item(string title, Action run) {
            var item = new NativeMenuItem(title);
            item.Click += (_, _) => run();
            return item;
        }
        panel = Item("Открыть веб-панель", openPanel);
        panel.IsEnabled = false;
        var menu = new NativeMenu { Items = {
            Item("Открыть F5", show), panel, new NativeMenuItemSeparator(), Item("Выход", exit)
        } };
        icon = new TrayIcon { Icon = logo, ToolTipText = "F5 DeviceOps", Menu = menu, IsVisible = true };
        icon.Clicked += (_, _) => show();
    }

    internal void SetServer(bool ready) => panel.IsEnabled = ready;

    // Wait for the shell AND this process's registration. Re-check after
    // Plasma restarts so that a lost tray never strands a hidden server.
    static Task<string[]> BusNames(Connection bus) {
        using var writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader(destination: "org.freedesktop.DBus", path: "/org/freedesktop/DBus",
            @interface: "org.freedesktop.DBus", member: "ListNames");
        return bus.CallMethodAsync(writer.CreateMessage(),
            static (message, _) => message.GetBodyReader().ReadArrayOfString());
    }

    static Task<bool> HasHost(Connection bus) {
        using var writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader(destination: "org.kde.StatusNotifierWatcher", path: "/StatusNotifierWatcher",
            @interface: "org.freedesktop.DBus.Properties", member: "Get", signature: "ss");
        writer.WriteString("org.kde.StatusNotifierWatcher");
        writer.WriteString("IsStatusNotifierHostRegistered");
        return bus.CallMethodAsync(writer.CreateMessage(), static (message, _) => {
            var reader = message.GetBodyReader();
            return reader.ReadSignatureAsString() == "b" && reader.ReadBool();
        });
    }

    internal async Task Watch(Action changed, CancellationToken stop) {
        var prefix = $"org.kde.StatusNotifierItem-{Environment.ProcessId}-";
        for (int attempt = 0; !stop.IsCancellationRequested; attempt++) {
            bool connected = false;
            try {
                var names = await BusNames(Connection.Session).WaitAsync(TimeSpan.FromSeconds(2), stop);
                connected = names.Contains("org.kde.StatusNotifierWatcher") &&
                    names.Any(name => name.StartsWith(prefix, StringComparison.Ordinal)) &&
                    await HasHost(Connection.Session).WaitAsync(TimeSpan.FromSeconds(2), stop);
            } catch (Exception) when (!stop.IsCancellationRequested) { /* e.g. bare X11 without D-Bus */ }
            if (stop.IsCancellationRequested) return;
            if (Available != connected) {
                Available = connected;
                changed();
                if (!Available) restore();
            }
            await Task.Delay(attempt < 6 && !Available ? 250 : 8000, stop);
        }
    }

    public void Dispose() => icon.Dispose();
}
#endif
