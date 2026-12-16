using F5.Shared;
using System.Runtime.InteropServices;
using System.Globalization;

namespace F5.LinuxAgent;

internal static class Inventory {
    static string? Read(string file, string? field = null) {
        try {
            using var input = File.OpenText(file);
            for (int i = 0; i < 80 && input.ReadLine() is {} line; i++) {
                if (field != null) {
                    var separator = line.IndexOf(':');
                    if (separator <= 0 || line[..separator].Trim() != field) continue;
                    line = line[(separator + 1)..];
                }
                var value = string.Concat(line.Where(c => !char.IsControl(c)).Take(128)).Trim();
                return value.Length > 0 ? value : null;
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    static string[] Paths(string parent, string pattern) {
        try {
            return Directory.EnumerateDirectories(parent, pattern).Order(StringComparer.Ordinal).Take(120).ToArray();
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    // Linux x86_64 exports capability maps as 64-bit hex words, highest first.
    internal static bool Bit(string? mask, int bit) {
        var words = mask?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int index = bit / 64;
        return words != null && words.Length > index
            && ulong.TryParse(words[^(index + 1)], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var word)
            && (word & (1UL << (bit % 64))) != 0;
    }

    internal static Snapshot Capture(string machine, bool desktop = false) {
        var devices = new List<Device>();
        void Add(string kind, string? name) {
            if (!string.IsNullOrEmpty(name) && devices.Count < 500) devices.Add(new(kind, name, "OK"));
        }
        Add("Processor", Read("/proc/cpuinfo", "model name"));
        if (long.TryParse(Read("/proc/meminfo", "MemTotal")?.Split(' ')[0], out var kb) && kb > 0)
            Add("Memory", $"{kb / 1048576d:0.0} ГиБ");
        Add("BaseBoard", Read("/sys/class/dmi/id/board_name"));

        foreach (var device in Paths("/sys/class/input", "input*")) {
            string? Cap(string key) => Read(Path.Combine(device, "capabilities", key));
            var keys = Cap("key");
            var name = Read(Path.Combine(device, "name"));
            if (Bit(keys, 30) && Bit(keys, 44) && Bit(keys, 28)) Add("Keyboard", name); // A, Z, Enter
            if (Bit(keys, 272) && Bit(Cap("rel"), 0)) Add("Mouse", name); // BTN_LEFT and REL_X
            if (Bit(keys, 304)) Add("HIDClass", name); // BTN_GAMEPAD
        }
        foreach (var card in Paths("/sys/class/sound", "card*"))
            Add("AudioEndpoint", Read(Path.Combine(card, "id")));
        foreach (var entry in Paths("/sys/class/drm", "card*")) {
            if (Read(Path.Combine(entry, "status")) == "connected") {
                Add("Monitor", Path.GetFileName(entry));
                continue;
            }
            if (!int.TryParse(Path.GetFileName(entry)[4..], out _)) continue;
            var vendor = Read(Path.Combine(entry, "device", "vendor")) switch {
                "0x10de" => "NVIDIA", "0x1002" => "AMD", "0x8086" => "Intel", var id => id
            };
            if (vendor != null && Read(Path.Combine(entry, "device", "device")) is {} model)
                Add("Display", vendor + " · PCI " + model);
        }
        return new(machine, RuntimeInformation.OSDescription + " · Linux " + Environment.OSVersion.Version + (desktop ? "" : " · без окна"),
            devices.ToArray(), devices.Count == 0 ? "Не удалось получить сведения из /proc и /sys." : null,
            AgentVersion: ReleaseVersion.Current, InventoryAt: DateTimeOffset.UtcNow);
    }
}
