using System.Runtime.InteropServices;

namespace Assistant.Act.Platform.Windows;

/// <summary>
/// DPI awareness and the list of monitors (screen perception plan, Week 1, 16 Dec 2026).
/// UI Automation rects, SendInput, screen captures and the numbers overlay only agree on positions
/// when the process is per-monitor DPI aware v2: then all of them are physical pixels. A process that
/// is not DPI aware gets UIA rects scaled to 96 dpi on a 150% screen, and numbers drawn from them
/// land in the wrong place.
/// </summary>
public static partial class Dpi
{
    private static readonly nint PerMonitorAwareV2 = -4;

    /// <summary>
    /// Makes the whole process per-monitor DPI aware v2. Call it first thing in Main, before any
    /// window or UI Automation thread exists. Returns false when the process had already chosen
    /// (a manifest, or an earlier call) or Windows is older than 10 1703.
    /// </summary>
    public static bool UsePerMonitorV2()
    {
        try
        {
            return SetProcessDpiAwarenessContext(PerMonitorAwareV2);
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Makes the calling thread per-monitor DPI aware v2, whatever the process chose (for the overlay's own thread).</summary>
    public static void UsePerMonitorV2OnThisThread()
    {
        try
        {
            _ = SetThreadDpiAwarenessContext(PerMonitorAwareV2);
        }
        catch (EntryPointNotFoundException)
        {
            // Before Windows 10 1607: the process setting applies.
        }
    }

    /// <summary>True when the process is per-monitor aware (v1 or v2), so rects are physical pixels.</summary>
    public static bool ProcessIsPerMonitorAware()
    {
        try
        {
            return GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext()) == 2; // DPI_AWARENESS_PER_MONITOR_AWARE
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessDpiAwarenessContext(nint value);

    [LibraryImport("user32.dll")]
    private static partial nint SetThreadDpiAwarenessContext(nint value);

    [LibraryImport("user32.dll")]
    private static partial nint GetThreadDpiAwarenessContext();

    [LibraryImport("user32.dll")]
    private static partial int GetAwarenessFromDpiAwarenessContext(nint value);
}

/// <summary>The monitors as Windows reports them now, in physical pixels when the caller is per-monitor aware.</summary>
public static partial class Displays
{
    public static IReadOnlyList<ScreenMonitor> All()
    {
        var monitors = new List<ScreenMonitor>();
        EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfoW(handle, ref info))
            {
                var scale = GetDpiForMonitor(handle, 0, out var dpiX, out _) == 0 && dpiX > 0 ? dpiX / 96.0 : 1.0; // MDT_EFFECTIVE_DPI
                var r = info.Monitor;
                monitors.Add(new ScreenMonitor([r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top], scale));
            }
            return true;
        }, 0);
        return monitors;
    }

    private delegate bool MonitorEnumProc(nint monitor, nint dc, nint rect, nint data);

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorEnumProc callback, nint data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);
}
