using System.Runtime.InteropServices;

// The apphost carries the icon; classic Windows console also receives it.
// Windows Terminal owns its tab/taskbar window and may choose its own icon.
internal static class ServerWindowIcon
{
    static IntPtr large, small;
    [DllImport("kernel32.dll")]
    static extern IntPtr GetConsoleWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern uint ExtractIconExW(string file, int index, out IntPtr large, out IntPtr small, uint count);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
    internal static void Apply()
    {
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            _ = SetCurrentProcessExplicitAppUserModelID("F5.DeviceOps.Server");
            var hwnd = GetConsoleWindow();
            var exe = Environment.ProcessPath;
            if (hwnd == IntPtr.Zero || exe == null ||
                !Path.GetFileName(exe).Equals("F5.Server.exe", StringComparison.OrdinalIgnoreCase))
                return;
            if (ExtractIconExW(exe, 0, out large, out small, 1) == 0)
                return;
            if (small != IntPtr.Zero)
                SendMessageW(hwnd, 0x0080, IntPtr.Zero, small);
            if (large != IntPtr.Zero)
                SendMessageW(hwnd, 0x0080, new IntPtr(1), large);
        }
        catch
        { /* Presentation must never prevent the server from starting. */
        }
    }
}
