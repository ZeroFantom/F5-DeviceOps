using F5.Shared;
using System.Runtime.InteropServices;
using System.Globalization;

namespace F5.LinuxAgent;

internal static class Inventory {
    static string? Read(string file, string? field = null, bool capability = false) {
        try {
            using var input = File.OpenText(file);
            for (int i = 0; i < 80 && input.ReadLine() is {} line; i++) {
                if (field != null) {
                    var separator = line.IndexOf(':');
                    if (separator <= 0 || line[..separator].Trim() != field) continue;
                    line = line[(separator + 1)..];
                }
                // Linux exports KEY_MAX+1 (768) bits, up to 203 characters. Truncating
                // the right-hand side shifts every low key code to the wrong word.
                if (capability) return line.Length <= 256 ? line : null;
                var value = string.Concat(line.Where(c => !char.IsControl(c)).Take(128)).Trim();
                return value.Length > 0 ? value : null;
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    static string[] Paths(string parent, string pattern, bool requireDevice = false) {
        try {
            return Directory.EnumerateDirectories(parent, pattern)
                .Where(path => !requireDevice || Directory.Exists(Path.Combine(path, "device")))
                .Order(StringComparer.Ordinal).Take(120).ToArray();
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    // Linux x86_64 exports capability maps as 64-bit hex words, highest first.
    internal static bool Bit(string? mask, int bit) {
        if (bit < 0) return false;
        var words = mask?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int index = bit / 64;
        return words != null && words.Length > index
            && ulong.TryParse(words[^(index + 1)], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var word)
            && (word & (1UL << (bit % 64))) != 0;
    }

    // Never use interface names (enx... may contain a MAC address), serials
    // or filesystem labels as hardware names. Keep only the device model.
    static string? NetworkModel(string path) {
        string? ReadDevice(string attr) => Read(Path.Combine(path, "device", attr));
        static bool Id(string? id) => id is { Length: 4 } && id.All(Uri.IsHexDigit);
        var vendor = ReadDevice("vendor");
        var product = ReadDevice("device");
        string bus;
        if (vendor is { Length: 6 } && product is { Length: 6 } && vendor.StartsWith("0x") && product.StartsWith("0x")) {
            bus = "PCI";
            vendor = vendor[2..];
            product = product[2..];
        } else if (ReadDevice("modalias") is { Length: >= 14 } alias && alias.StartsWith("usb:v") && alias[9] == 'p') {
            bus = "USB";
            vendor = alias[5..9];
            product = alias[10..14];
        } else return null;
        if (!Id(vendor) || !Id(product)) return null;
        var maker = vendor.ToLowerInvariant() switch {
            "1af4" or "15ad" or "1ab8" or "80ee" => null,
            "8086" => "Intel", "10ec" or "0bda" => "Realtek", "14e4" => "Broadcom",
            "168c" or "17cb" => "Qualcomm", "14c3" or "0e8d" => "MediaTek", _ => ""
        };
        return maker == null ? null : $"{maker} {bus} {vendor}:{product}".TrimStart();
    }

    internal static Snapshot Capture(string machine, bool desktop = false) => Capture(machine, desktop, "/sys");

    static Snapshot Capture(string machine, bool desktop, string sys) {
        var devices = new List<Device>();
        void Add(string kind, string? name) {
            if (!string.IsNullOrEmpty(name) && devices.Count < 500) devices.Add(new(kind, name, "OK"));
        }
        Add("Processor", Read("/proc/cpuinfo", "model name"));
        if (long.TryParse(Read("/proc/meminfo", "MemTotal")?.Split(' ')[0], out var kb) && kb > 0)
            Add("Memory", $"{kb / 1048576d:0.0} ГиБ");
        Add("BaseBoard", Read(Path.Combine(sys, "class/dmi/id/board_name")));

        // Whole disks only. Loopback devices, software RAID, partitions and
        // device-mapper volumes do not carry the backing drive's device/model.
        foreach (var disk in Paths(Path.Combine(sys, "block"), "*", requireDevice: true)) {
            if (Read(Path.Combine(disk, "device", "model")) is not {} model ||
                Read(Path.Combine(disk, "device", "type")) is not (null or "0") ||
                !long.TryParse(Read(Path.Combine(disk, "size")), NumberStyles.None, CultureInfo.InvariantCulture, out var sectors) ||
                sectors <= 0) continue;
            // Linux always reports size in 512-byte sectors, including 4Kn drives.
            Add("DiskDrive", $"{model} · {sectors / 2097152d:0.##} ГиБ");
        }
        foreach (var nic in Paths(Path.Combine(sys, "class/net"), "*", requireDevice: true))
            Add("Net", NetworkModel(nic));
        foreach (var device in Paths(Path.Combine(sys, "class/input"), "input*")) {
            string? Cap(string key) => Read(Path.Combine(device, "capabilities", key), capability: true);
            var keys = Cap("key");
            var name = Read(Path.Combine(device, "name"));
            if (Bit(keys, 30) && Bit(keys, 44) && Bit(keys, 28)) Add("Keyboard", name); // A, Z, Enter
            if (Bit(keys, 272) && Bit(Cap("rel"), 0)) Add("Mouse", name); // BTN_LEFT and REL_X
            if (Bit(keys, 304)) Add("HIDClass", name); // BTN_GAMEPAD
        }
        foreach (var card in Paths(Path.Combine(sys, "class/sound"), "card*"))
            Add("AudioEndpoint", Read(Path.Combine(card, "id")));
        foreach (var entry in Paths(Path.Combine(sys, "class/drm"), "card*")) {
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
            AgentVersion: ReleaseVersion.Current, InventoryAt: DateTimeOffset.UtcNow, LinuxLightingCommands: true);
    }

    internal static void SelfTest() {
        var root = Directory.CreateTempSubdirectory("f5-inventory-");
        try {
            void Fixture(string file, string value) {
                var path = Path.Combine(root.FullName, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, value + "\n");
            }
            Fixture("class/input/input0/name", "Test Keyboard");
            Fixture("class/input/input0/capabilities/key", string.Concat(Enumerable.Repeat("fffffffffffffffe ", 11)) + "100050000000");
            Fixture("block/nvme0n1/device/model", "Test SSD");
            Fixture("block/nvme0n1/device/serial", "sensitive");
            Fixture("block/nvme0n1/size", "20971520");
            Fixture("block/loop0/size", "10485760");
            Fixture("class/net/enxsensitive/device/modalias", "usb:v0BDAp8153d1234");
            Fixture("class/net/eth1/device/vendor", "0x8086");
            Fixture("class/net/eth1/device/device", "0x125c");
            Fixture("class/net/eth2/device/vendor", "0x1af4");
            Fixture("class/net/eth2/device/device", "0x0001");
            var inventory = Capture("Test", true, root.FullName);
            if (!inventory.LinuxLightingCommands || inventory.MaintenanceAllowed)
                throw new InvalidOperationException("Linux lighting capability must not grant maintenance");
            var devices = inventory.Devices;
            if (devices.Count(d => d.Class == "Keyboard") != 1 ||
                devices.Single(d => d.Class == "DiskDrive").Name != "Test SSD · 10 ГиБ" ||
                devices.Count(d => d.Class == "Net") != 2 || devices.Any(d => d.Name.Contains("sensitive")))
                throw new InvalidOperationException("Linux device inventory fixture");
        } finally { root.Delete(true); }
    }
}
