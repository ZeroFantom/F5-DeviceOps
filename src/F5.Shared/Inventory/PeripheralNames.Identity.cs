using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace F5.Shared;

public static partial class PeripheralNames
{
    [DllImport("hid.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_GetSerialNumberString(SafeFileHandle device, [Out] byte[] value, uint bytes);

    /// <summary>Сопоставляет USB-родителя с HID или аудиовыходом и хеширует серийный номер в области клуба. Сырые дескрипторы не покидают ПК.</summary>
    public static string? UsbIdentity(string club, string instance, string kind)
    {
        bool usbAudio = kind == "headset";
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(club) || kind is not ("keyboard" or "mouse" or "headset") ||
            !instance.StartsWith(usbAudio ? @"USB\VID_" : @"HID\", StringComparison.OrdinalIgnoreCase) ||
            Id(instance) is not { } pair) return null;
        try
        {
            if (CM_Locate_DevNodeW(out var node, instance, 0) != 0) return null;
            for (int level = 0; level < 6; level++)
            {
                // MMDevices supplies the USB function itself. A non-composite device has no MI_ parent.
                if (level != 0 || !usbAudio)
                {
                    if (CM_Get_Parent(out var parent, node, 0) != 0) return null;
                    node = parent;
                }
                var text = new StringBuilder(512);
                if (CM_Get_Device_IDW(node, text, 512, 0) != 0) return null;
                var path = text.ToString().ToUpperInvariant();
                if (Id(path) != pair) return null;
                if (!Regex.IsMatch(path, @"\AUSB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}\\[^\\]+\z")) continue;
                // DEVPKEY_Device_Capabilities / CM_DEVCAP_UNIQUEID. A port-based instance is not a serial.
                var key = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 17);
                byte[] capabilities = new byte[4];
                uint size = 4;
                bool unique = CM_Get_DevNode_PropertyW(node, ref key, out var type, capabilities, ref size, 0) == 0 &&
                    type == 7 && size == 4 && (BitConverter.ToUInt32(capabilities) & 0x10) != 0;
                var usb = unique ? path.Split('\\')[2] : null;
                return Fingerprint(club, kind, pair, usb, usbAudio ? [] : SerialDescriptors(instance, pair));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ExternalException or EntryPointNotFoundException) { }
        return null;
    }

    static IEnumerable<string> SerialDescriptors(string instance, string pair)
    {
        foreach (var path in HidInterfaces(instance))
        {
            using var handle = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            var info = new HidAttributes { Size = (uint)Marshal.SizeOf<HidAttributes>() };
            if (handle.IsInvalid || !HidD_GetAttributes(handle, ref info) || $"{info.Vendor:X4}:{info.Product:X4}" != pair) continue;
            var bytes = new byte[512];
            if (HidD_GetSerialNumberString(handle, bytes, (uint)bytes.Length))
                yield return Encoding.Unicode.GetString(bytes).TrimEnd('\0').Trim().ToUpperInvariant();
        }
    }

    static bool PlausibleSerial(string serial)
    {
        if (!Regex.IsMatch(serial, @"\A[A-Z0-9][A-Z0-9._-]{5,95}\z") || !serial.Any(char.IsAsciiDigit) ||
            serial.Distinct().Count() < 4) return false;
        string stripped = serial.TrimStart('0');
        return stripped.Length >= 5 && !"01234567890123456789".Contains(stripped, StringComparison.Ordinal) &&
            !"98765432109876543210".Contains(stripped, StringComparison.Ordinal) &&
            !Regex.IsMatch(stripped, @"\A(?:ABCDEF|1234ABCD|DEADBEEF|DEFAULT|SERIAL|UNKNOWN|SYSTEM|N/?A|TEST|NONE|DUMMY|TOBEFILLED|VID_)[A-Z0-9._-]*\z");
    }

    static string? Fingerprint(string club, string kind, string pair, string? usb, IEnumerable<string> descriptors)
    {
        var serials = descriptors.Append(usb).OfType<string>().Where(PlausibleSerial).Distinct(StringComparer.Ordinal).ToArray();
        if (serials.Length != 1) return null;
        var key = $"F5-USB-v1:{club.ToUpperInvariant()}:{kind}:{pair}:{serials[0]}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    /// <summary>Обезличивает серийный номер EDID вместе с кодами производителя и модели дисплея.</summary>
    public static string? MonitorIdentity(string club, string manufacturer, string product, string serial)
    {
        if (string.IsNullOrWhiteSpace(club) || !Regex.IsMatch(manufacturer, @"\A[A-Z]{3}\z") ||
            !Regex.IsMatch(product, @"\A[A-Z0-9]{3,8}\z") || !PlausibleSerial(serial)) return null;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"F5-EDID-v1:{club.ToUpperInvariant()}:{manufacturer}:{product}:{serial}")));
    }

    static void UsbIdentityTests()
    {
        const string sample = "REAL-1097-X4";
        var fingerprint = Fingerprint("a", "keyboard", "1234:5678", sample, [sample]);
        if (fingerprint is not { Length: 64 } ||
            MonitorIdentity("a", "AAA", "1234", sample) is not { Length: 64 } ||
            MonitorIdentity("a", "AAA", "1234", sample) == MonitorIdentity("a", "BBB", "1234", sample) ||
            MonitorIdentity("a", "AAA", "1234", "000000000") != null ||
            fingerprint != Fingerprint("a", "keyboard", "1234:5678", null, [sample]) ||
            fingerprint == Fingerprint("b", "keyboard", "1234:5678", sample, []) ||
            fingerprint == Fingerprint("a", "headset", "1234:5678", sample, []) ||
            Fingerprint("a", "headset", "1234:5678", "6&7A2FB01C&0&3", []) != null ||
            Fingerprint("a", "keyboard", "1234:5678", sample, ["OTHER-84902"]) != null ||
            new[] { "6&7A2FB01C&0&3", "0123456789", "FFFFFFFF", "00000001", "TEST12345", "UNKNOWN", "1234567890" }.Any(PlausibleSerial))
            throw new Exception("USB serial, HID conflict and placeholder classification");
    }
}
