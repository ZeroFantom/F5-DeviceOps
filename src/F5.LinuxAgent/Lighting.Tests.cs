using F5.Shared;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace F5.LinuxAgent;

internal static partial class Lighting {
    sealed record Fixture(int Type, string Vendor, string Mode = "Direct", bool CanSwitch = false, uint Flags = 32);

    // Independent v4 descriptor fixture. Include a segment so an incorrect v3
    // zone parser cannot accidentally interpret this controller as writable.
    static byte[] DescribeFixture(Fixture device, string serial, uint color, bool switched, bool mismatch) {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        void Text(string s) {
            var bytes = Encoding.UTF8.GetBytes(s + "\0");
            writer.Write((ushort)bytes.Length);
            writer.Write(bytes);
        }
        writer.Write(0);
        writer.Write(device.Type);
        foreach (var s in new[] { "Lab", device.Vendor, "Fixture", "1.0", serial, "USB" }) Text(s);
        var modes = device.CanSwitch ? new[] { device.Mode, "Direct" } : [device.Mode];
        writer.Write((ushort)modes.Length);
        writer.Write(switched ? 1 : 0);
        foreach (var mode in modes) {
            Text(mode);
            writer.Write(0);
            writer.Write(device.Flags);
            for (int i = 0; i < 9; i++) writer.Write(0);
            writer.Write(1); // Per LED
            writer.Write((ushort)0);
        }
        writer.Write((ushort)1);
        Text("Zone");
        foreach (int i in new[] { 1, 2, 2, 2 }) writer.Write(i);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        Text("Segment");
        foreach (int i in new[] { 1, 0, 2 }) writer.Write(i);
        writer.Write((ushort)2);
        for (int i = 0; i < 2; i++) { Text("LED"); writer.Write(i); }
        writer.Write((ushort)2);
        writer.Write(color);
        writer.Write(mismatch ? 0x112233u : color);
        var result = buffer.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(result, result.Length);
        return result;
    }

    static void Check(bool value, string step) {
        if (!value) throw new InvalidOperationException("Linux lighting check failed: " + step);
    }

    // Only the test can choose an ephemeral port. No real OpenRGB or hardware is touched.
    static async Task Simulate(string kind, Fixture[] devices, string state, int expected = -1,
        string color = "#1234ab", string fault = "", bool switchMode = false) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        int writes = 0, switches = 0, reads = 0;
        var client = Apply(kind, color, port, TimeSpan.FromMilliseconds(fault == "timeout" ? 300 : 3000), ct);
        using var peer = await listener.AcceptTcpClientAsync(ct);
        using var stream = peer.GetStream();
        var header = new byte[16];
        while (await stream.ReadAsync(header.AsMemory(0, 1), ct) != 0) {
            await stream.ReadExactlyAsync(header.AsMemory(1), ct);
            int index = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            int packet = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8));
            int size = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12));
            Check(header.AsSpan(0, 4).SequenceEqual("ORGB"u8) && size is >= 0 and <= 128, "packet header");
            var data = new byte[size];
            await stream.ReadExactlyAsync(data, ct);
            if (fault == "timeout") continue;
            byte[] reply;
            switch (packet) {
                case 40:
                    Check(index == 0 && data.SequenceEqual(BitConverter.GetBytes(4)), "v4 handshake");
                    reply = BitConverter.GetBytes(fault == "old" ? 3 : 6);
                    break;
                case 50:
                    Check(index == 0 && Encoding.UTF8.GetString(data) == "F5 DeviceOps\0", "client name");
                    continue;
                case 0:
                    Check(index == 0 && size == 0, "controller count");
                    reply = BitConverter.GetBytes(devices.Length);
                    break;
                case 1:
                    Check(data.SequenceEqual(BitConverter.GetBytes(4)), "descriptor request");
                    bool changed = fault == "replaced" && reads >= devices.Length;
                    bool updated = writes == 1 && (fault != "delayed" || reads > devices.Length + 1);
                    uint value = !updated ? 0xFFFFFFu : color == "#000000" ? 0u : 0xAB3412u;
                    reply = DescribeFixture(devices[index], changed ? "replacement" : "private", value,
                        switches == 1 && fault != "mode", fault == "partial");
                    reads++;
                    if (fault == "truncated") reply = reply[..^1];
                    if (fault == "no-colors" && writes == 1) {
                        reply = reply[..^8];
                        BinaryPrimitives.WriteInt32LittleEndian(reply, reply.Length);
                        BinaryPrimitives.WriteInt16LittleEndian(reply.AsSpan(reply.Length - 2), 0);
                    }
                    if (fault == "list") BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), 100);
                    break;
                case 1100:
                    Check(switchMode && switches++ == 0 && index == expected && size == 0, "select Direct");
                    continue;
                case 1050:
                    Check(index == expected && writes++ == 0, "write only one controller once");
                    byte[] led = color == "#000000" ? [0, 0, 0, 0] : [0x12, 0x34, 0xAB, 0];
                    Check(data.SequenceEqual(new byte[] { 14, 0, 0, 0, 2, 0 }.Concat(led).Concat(led)), "LED color order");
                    continue;
                default: throw new InvalidOperationException("Unexpected OpenRGB SDK command");
            }
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), fault == "size" ? int.MaxValue : reply.Length);
            await stream.WriteAsync(header, ct);
            if (fault != "size") await stream.WriteAsync(reply, ct);
        }
        JobResult result = await client;
        Check(result.State == state && !result.Summary.Contains("private"), $"result {kind} {fault} {result.State}");
        Check(writes == (expected >= 0 && fault != "mode" ? 1 : 0) && switches == (switchMode ? 1 : 0), "exact writes");
    }

    internal static async Task SelfTest() {
        var board = new Fixture(0, "MSI");
        var mouse = new Fixture(6, "Logitech", "Static");
        var effects = new Fixture(0, "MSI", "Rainbow", true);
        Fixture[] mixed = [new(5, "Logitech"), mouse, new(1, "MSI"), board, new(6, "Other")];
        await Simulate("rgb-pc", mixed, "completed", 3, "#000000");
        await Simulate("rgb-mouse", mixed, "completed", 1, fault: "delayed");
        await Simulate("rgb-pc", [effects], "completed", 0, switchMode: true);
        await Simulate("rgb-pc", [effects], "failed", 0, fault: "mode", switchMode: true);
        await Simulate("rgb-mouse", [mouse, mouse], "declined");
        await Simulate("rgb-mouse", [board, new(5, "Logitech"), new(6, "Other")], "declined");
        await Simulate("rgb-pc", [board with { Flags = 32 | 512 }], "declined");
        await Simulate("rgb-pc", [board], "declined", fault: "old");
        await Simulate("rgb-mouse", [mouse], "failed", 0, fault: "partial");
        foreach (string fault in new[] { "replaced", "truncated", "size", "list", "timeout" })
            await Simulate("rgb-pc", [board], "failed", fault: fault);
        await Simulate("rgb-pc", [board], "failed", 0, fault: "no-colors");
        try {
            await Apply("rgb-pc", "#112233", new CancellationToken(true));
            Check(false, "cancel before connect");
        } catch (OperationCanceledException) { }
        Check((await Apply("rgb-pc", "#ffffff;bad", default)).State == "declined", "color validation");
        Check((await Apply("rgb-other", "#123456", default)).State == "declined", "target validation");
        Console.WriteLine("PASS Linux OpenRGB loopback, targeted colors, Direct, readback, device changes, timeout and malformed packets");
    }
}
