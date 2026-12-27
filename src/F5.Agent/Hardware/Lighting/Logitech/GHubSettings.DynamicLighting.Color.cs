using System.Drawing;
using System.Runtime.InteropServices;

namespace F5.AgentInternal;

internal static partial class GHubSettings
{
    static partial class DynamicLighting
    {
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr handle, uint flags);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPhysicalPoint(Point point);
        [DllImport("user32.dll")] static extern bool GetPhysicalCursorPos(out Point point);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr handle);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr handle, IntPtr dc);
        [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc, int x, int y);

        // GDI returns COLORREF (0x00BBGGRR). Leave hover, animation, HDR and unexpected colours undecided.
        static State Classify(ReadOnlySpan<uint> colors)
        {
            if (colors.Length != 8) return State.Unknown;
            int blue = 0, dark = 0;
            foreach (var color in colors)
            {
                if (color > 0xffffff) return State.Unknown;
                var r = (int)(color & 255);
                var g = (int)((color >> 8) & 255);
                var b = (int)(color >> 16);
                if (b >= 175 && g >= 85 && g <= 210 && b - g >= 30 && g - r >= 45 && r <= 85) blue++;
                // An empty or blocked capture may return solid black, even without CLR_INVALID.
                if (Math.Min(r, Math.Min(g, b)) >= 10 && Math.Max(r, Math.Max(g, b)) <= 85 &&
                    Math.Abs(b - r) <= 24 && Math.Abs(g - r) <= 24) dark++;
            }
            if (blue >= 7 && dark == 0) return State.On;
            if (dark >= 7 && blue == 0) return State.Off;
            return State.Unknown;
        }

        /// <summary>Sample the inner rim of one verified UIA button in physical pixels. No screenshot or pointer input.</summary>
        static State ReadFill(IntPtr hwnd, Rectangle bounds)
        {
            if (bounds.Width is < 16 or > 192 || bounds.Height is < 16 or > 192 ||
                Math.Abs(bounds.Width - bounds.Height) > bounds.Height / 4 ||
                GetForegroundWindow() != hwnd || !GetPhysicalCursorPos(out var cursor) || bounds.Contains(cursor))
                return State.Unknown;

            var dc = GetDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return State.Unknown;
            try
            {
                // UIA bounding rectangles and the screen DC use device pixels. Avoid the border and central sun glyph.
                ReadOnlySpan<(int X, int Y)> points = [(2, 2), (5, 2), (8, 2), (2, 5), (8, 5), (2, 8), (5, 8), (8, 8)];
                Span<uint> colors = stackalloc uint[8];
                for (int i = 0; i < points.Length; i++)
                {
                    var x = bounds.Left + bounds.Width * points[i].X / 10;
                    var y = bounds.Top + bounds.Height * points[i].Y / 10;
                    if (GetAncestor(WindowFromPhysicalPoint(new Point(x, y)), 2 /* GA_ROOT */) != hwnd)
                        return State.Unknown;
                    colors[i] = GetPixel(dc, x, y);
                }
                return GetForegroundWindow() == hwnd ? Classify(colors) : State.Unknown;
            }
            finally { ReleaseDC(IntPtr.Zero, dc); }
        }
    }
}
