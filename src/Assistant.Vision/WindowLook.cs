using System.Runtime.InteropServices;

namespace Assistant.Vision;

/// <summary>
/// A coarse grey picture of the window at a point, only to see whether it has changed (<see cref="ScrollEnds"/>). In memory, compared once and gone:
/// it is never kept, logged or sent.
/// </summary>
internal static class WindowLook
{
    private const int Width = 160, Height = 100;

    public static byte[]? At(int x, int y)
    {
        var window = GetAncestor(WindowFromPoint(new Point { X = x, Y = y }), 2);
        if (window == 0 || !GetWindowRect(window, out var r) || r.Right - r.Left < Width || r.Bottom - r.Top < Height) return null;
        var screen = GetDC(0);
        if (screen == 0) return null;
        nint memory = 0, bitmap = 0;
        try
        {
            memory = CreateCompatibleDC(screen);
            // 32 bits a point, from the top.
            var info = new BitmapInfo { Size = 40, Width = Width, Height = -Height, Planes = 1, Bits = 32 };
            bitmap = CreateDIBSection(screen, ref info, 0, out var bits, 0, 0);
            if (memory == 0 || bitmap == 0 || bits == 0) return null;
            var old = SelectObject(memory, bitmap);
            SetStretchBltMode(memory, 3); // one point of many: quick, and enough to see a change
            var done = StretchBlt(memory, 0, 0, Width, Height, screen, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, 0x00CC0020);
            GdiFlush();
            var points = new byte[Width * Height * 4];
            if (done) Marshal.Copy(bits, points, 0, points.Length);
            SelectObject(memory, old);
            if (!done) return null;
            var grey = new byte[Width * Height];
            for (var i = 0; i < grey.Length; i++) grey[i] = (byte)((points[i * 4] + points[i * 4 + 1] * 2 + points[i * 4 + 2]) / 4);
            return grey;
        }
        finally
        {
            if (bitmap != 0) DeleteObject(bitmap);
            if (memory != 0) DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, Bits;
        public int Compression, SizeImage, PerMeterX, PerMeterY, Used, Important, Color;
    }

    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point at);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint which);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint thing);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(nint dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(nint to, int x, int y, int width, int height, nint from, int fromX, int fromY, int fromWidth, int fromHeight, uint how);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint thing);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
}
