using System.Management;
using F5.Shared;

internal static partial class PeripheralInventory
{
    // WmiMonitorID exposes EDID descriptor strings for the active display path. No monitor serial is sent to F5.
    static Dictionary<string, string?> MonitorIdentities(string club, CancellationToken stop)
    {
        static string Read(object? value) => value is ushort[] data && data.Length is > 0 and <= 128
            ? new string(data.TakeWhile(x => x != 0).Select(x => (char)x).ToArray()).Trim().ToUpperInvariant() : "";
        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var search = new ManagementObjectSearcher(new ManagementScope(@"root\wmi"),
                new ObjectQuery("SELECT InstanceName, ManufacturerName, ProductCodeID, SerialNumberID FROM WmiMonitorID WHERE Active=TRUE"),
                new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(3), ReturnImmediately = true, Rewindable = false });
            using var result = search.Get();
            foreach (ManagementObject item in result)
            {
                using (item)
                {
                    stop.ThrowIfCancellationRequested();
                    if (item["InstanceName"] is not string path || !path.StartsWith(@"DISPLAY\", StringComparison.OrdinalIgnoreCase)) continue;
                    int suffix = path.LastIndexOf('_');
                    if (suffix <= 0 || !uint.TryParse(path.AsSpan(suffix + 1), out _)) continue;
                    var hash = PeripheralNames.MonitorIdentity(club, Read(item["ManufacturerName"]), Read(item["ProductCodeID"]),
                        Read(item["SerialNumberID"]));
                    if (!map.TryAdd(path[..suffix], hash)) map[path[..suffix]] = null;
                }
            }
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException)) { map.Clear(); }
        return map;
    }
}
