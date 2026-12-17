using System.Buffers.Binary;
using System.Text;

namespace F5.LinuxAgent;

internal static partial class Lighting {
    // All identity fields, including serial and location, stay inside this call.
    sealed record Identity(int Type, string Name, string Vendor, string Serial, string Location, int Leds) {
        internal bool Accepts(string kind) => kind switch {
            "rgb-pc" => Type == 0 && Vendor is "MSI" or "MICRO-STAR INTERNATIONAL CO., LTD.",
            "rgb-mouse" => Type == 6 && Vendor is "LOGITECH" or "LOGITECH G",
            _ => false
        };
    }

    sealed record Controller(int Index, Identity Id, int ActiveMode, bool Writable, bool Direct, bool CanSelectDirect, uint[] Colors) {
        internal bool Matches(byte[] rgb) {
            uint packed = (uint)(rgb[0] | rgb[1] << 8 | rgb[2] << 16);
            return Colors.All(c => (c & 0xFFFFFF) == packed);
        }
    }

    sealed class Sdk(Stream stream, CancellationToken ct) {
        // Request the v4 layout also on newer servers. It includes segments but
        // does not include v5 zone flags or v6 controller IDs.
        static readonly byte[] Version = [4, 0, 0, 0];
        const int MaxLeds = 4096;
        int remaining = 4 * 1024 * 1024;

        async Task Send(int index, int packet, byte[] payload) {
            ct.ThrowIfCancellationRequested();
            var data = new byte[16 + payload.Length];
            "ORGB"u8.CopyTo(data);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), index);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), packet);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), payload.Length);
            payload.CopyTo(data, 16);
            await stream.WriteAsync(data, ct);
        }

        async Task<byte[]> Query(int index, int packet, byte[] payload) {
            await Send(index, packet, payload);
            var header = new byte[16];
            await stream.ReadExactlyAsync(header, ct);
            int size = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12));
            if (!header.AsSpan(0, 4).SequenceEqual("ORGB"u8) ||
                BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4)) != index ||
                BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8)) != packet ||
                size is < 4 or > 524288 || size > remaining || packet != 1 && size != 4)
                throw new InvalidDataException();
            remaining -= size;
            var data = new byte[size];
            await stream.ReadExactlyAsync(data, ct);
            return data;
        }

        internal async Task<Controller> Select(string kind, string label) {
            var protocol = BinaryPrimitives.ReadUInt32LittleEndian(await Query(0, 40, Version));
            if (protocol is < 4 or > 6)
                throw new Unsupported("Версия OpenRGB SDK не поддерживается. Нужен протокол 4, 5 или 6.");
            await Send(0, 50, "F5 DeviceOps\0"u8.ToArray());
            int count = BinaryPrimitives.ReadInt32LittleEndian(await Query(0, 0, []));
            if (count is < 0 or > 32) throw new InvalidDataException();
            Controller? selected = null;
            for (int i = 0; i < count; i++) {
                var device = await Describe(i);
                if (!device.Id.Accepts(kind)) continue;
                if (selected != null)
                    throw new Unsupported($"OpenRGB · {label}. Найдено несколько подходящих устройств. Цвет не изменён.");
                selected = device;
            }
            if (selected == null)
                throw new Unsupported($"OpenRGB · {label}. Подходящее устройство не найдено. Проверьте список устройств и права доступа в OpenRGB.");
            if (selected.Id.Leds == 0 || selected.Id.Leds != selected.Colors.Length)
                throw new Unsupported($"OpenRGB · {label}. Проверьте число светодиодов в настройках зон.");
            return selected;
        }

        // OpenRGB's SETCUSTOMMODE prefers Direct. Only use it when the exact
        // compatible Direct mode was advertised and verify it before UPDATELEDS.
        internal Task SelectDirect(int index) => Send(index, 1100, []);

        internal Task SetColor(int index, int leds, byte[] rgb) {
            var payload = new byte[6 + leds * 4];
            BinaryPrimitives.WriteInt32LittleEndian(payload, payload.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4), (ushort)leds);
            for (int i = 0; i < leds; i++) rgb.CopyTo(payload, 6 + i * 4);
            return Send(index, 1050, payload);
        }

        internal async Task<Controller> Describe(int index) {
            var bytes = await Query(index, 1, Version);
            using var reader = new BinaryReader(new MemoryStream(bytes));
            int Count(int max) {
                var n = reader.ReadUInt16();
                return n <= max ? n : throw new InvalidDataException();
            }
            void Skip(int n) {
                if (n > bytes.Length - reader.BaseStream.Position) throw new InvalidDataException();
                reader.BaseStream.Position += n;
            }
            string Text() {
                int n = Count(4096);
                int start = (int)reader.BaseStream.Position;
                Skip(n);
                if (n == 0 || bytes[start + n - 1] != 0) throw new InvalidDataException();
                return Encoding.UTF8.GetString(bytes, start, n - 1);
            }

            if (reader.ReadInt32() != bytes.Length) throw new InvalidDataException();
            int type = reader.ReadInt32();
            string name = Text(), vendor = Text().Trim().ToUpperInvariant();
            Text(); // Description
            Text(); // Firmware
            string serial = Text(), location = Text();
            int modes = Count(128), active = reader.ReadInt32();
            bool writable = false, direct = false, canSelect = false;
            int directModes = 0;
            const uint perLed = 1 << 5, automaticSave = 1 << 9;
            for (int i = 0; i < modes; i++) {
                string mode = Text();
                if (mode == "Direct") directModes++;
                Skip(4); // Native mode value
                uint flags = reader.ReadUInt32();
                Skip(9 * 4); // Speed, brightness, color ranges and direction
                uint colorMode = reader.ReadUInt32();
                Skip(Count(MaxLeds) * 4);
                if ((flags & (perLed | automaticSave)) != perLed || colorMode != 1) continue;
                if (mode == "Direct") canSelect = true;
                if (i == active) {
                    direct = mode == "Direct";
                    writable = direct || mode == "Static";
                }
            }

            int zones = Count(64);
            for (int i = 0; i < zones; i++) {
                Text();
                Skip(16); // Zone type and LED limits
                Skip(reader.ReadUInt16()); // Optional matrix
                int segments = Count(256);
                for (int j = 0; j < segments; j++) { Text(); Skip(12); }
            }
            int leds = Count(MaxLeds);
            for (int i = 0; i < leds; i++) { Text(); Skip(4); }
            var colors = new uint[Count(MaxLeds)];
            for (int i = 0; i < colors.Length; i++) colors[i] = reader.ReadUInt32();
            if (reader.BaseStream.Position != bytes.Length) throw new InvalidDataException();
            var id = new Identity(type, name, vendor, serial, location, leds);
            return new(index, id, active, writable, direct, canSelect && directModes == 1 && active >= 0 && active < modes, colors);
        }
    }
}
