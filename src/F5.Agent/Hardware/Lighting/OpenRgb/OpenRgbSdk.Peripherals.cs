using F5.Shared;

namespace F5.AgentInternal;

internal static partial class OpenRgbSdk
{
    // OpenRGB SDK protocol 4, RGBController device_type (not USB HID usage codes).
    const int KeyboardType = 5, MouseType = 6;

    /// <summary>Summarise the existing Direct-mode LED buffer only for a unique peripheral of each kind.</summary>
    internal static RgbWatch WithPeripheralColors(RgbWatch watch, Device[] devices)
    {
        PeripheralLight? Read(int type)
        {
            var matches = devices.Where(d => d.Public.Type == type).Take(2).ToArray();
            if (matches.Length != 1) return null;
            var device = matches[0];
            var colors = device.Colors;
            if (!device.Public.Direct || colors.Length == 0 || device.Public.Leds != colors.Length) return null;
            var rgb = colors[0] & 0xFFFFFF;
            if (colors.Any(c => (c & 0xFFFFFF) != rgb)) return new("openrgb", null);
            // SDK RGBColor stores red in the low byte.
            return new("openrgb", $"#{rgb & 255:X2}{(rgb >> 8) & 255:X2}{rgb >> 16:X2}");
        }
        return watch with { Mouse = Read(MouseType), Keyboard = Read(KeyboardType) };
    }

    static void PeripheralColorSelfTest(Device mouse)
    {
        var now = DateTimeOffset.UtcNow;
        var empty = new RgbWatch(now, RgbControllers.Keys.Select(k => new RgbProcess(k, "observed")).ToArray());
        var keyboard = mouse with { Public = mouse.Public with { Type = 5, Leds = 2 }, Colors = [0x00FF8012, 0x00FF8012] };
        var report = WithPeripheralColors(empty, [mouse, keyboard]);
        if (report.Mouse?.Color != "#112233" || report.Keyboard?.Color != "#1280FF" ||
            !RgbControllers.Valid(report, now) || !RgbControllers.Valid(empty, now))
            throw new Exception("OpenRGB peripheral types, channel order or legacy report");
        var mixed = keyboard with { Colors = [0, 0x00554433] };
        if (WithPeripheralColors(empty, [mixed]).Keyboard is not { Source: "openrgb", Color: null } ||
            WithPeripheralColors(empty, [mouse, mouse]).Mouse != null ||
            WithPeripheralColors(empty, [keyboard with { Colors = [0] }]).Keyboard != null ||
            WithPeripheralColors(empty, [mouse with { Public = mouse.Public with { Direct = false } }]).Mouse != null)
            throw new Exception("Ambiguous or mixed OpenRGB reading");

        var ack = new PeripheralLight("ghub", "#F12ABC", now, 2);
        var native = RgbLocal.WithNativeColors(report, ack, "#000000");
        if (native.Mouse != ack || native.Keyboard is not { Source: "ucal", Color: "#000000" } ||
            !RgbControllers.Valid(native, now) || RgbControllers.Valid(native with { Keyboard = ack }, now) ||
            RgbControllers.Valid(native with { Mouse = ack with { Zones = 4 } }, now) ||
            RgbControllers.Valid(native with { Mouse = ack with { AcceptedAt = now.AddHours(1) } }, now) ||
            RgbControllers.Valid(native with { Keyboard = new("ucal", "invalid") }, now) ||
            RgbControllers.Valid(native with { Mouse = new("unknown", "#AABBCC") }, now))
            throw new Exception("Invalid peripheral telemetry contract");
        if (RgbLocal.WithNativeColors(empty, null, null) != empty || RgbLocal.WithNativeColors(report, null, null) != report)
            throw new Exception("Native reports must not overwrite the cached sample");
        Console.WriteLine("PASS: peripheral Direct colours, mixed LEDs, SDK and active USB reports");
    }
}
