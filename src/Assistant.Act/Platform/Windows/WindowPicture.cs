using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Assistant.Act.Platform.Windows;

/// <summary>
/// The small picture of the window in front, from a copy of the screen (23 Dec 2026). The numbers overlay is left out
/// of captures by Windows; the bar is not (it should show in a screen share), so the cells it draws on are hidden.
/// </summary>
internal sealed class WindowPicture(IWindowManager windows, IPointer pointer) : IWindowPicture
{
    public ScreenThumbnail? Take()
    {
        try
        {
            var front = windows.Foreground();
            if (front == 0 || windows.IsMinimized(front) || pointer.VisibleRect(front) is not { } area || !ScreenRect.IsUsable(area)) return null;
            using var shot = new Bitmap(area[2], area[3], PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(shot))
            {
                g.CopyFromScreen(area[0], area[1], 0, 0, new Size(area[2], area[3]), CopyPixelOperation.SourceCopy);
            }
            var data = shot.LockBits(new Rectangle(0, 0, area[2], area[3]), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            ScreenThumbnail picture;
            try
            {
                unsafe
                {
                    picture = ScreenThumbnail.Of(new ReadOnlySpan<byte>((void*)data.Scan0, data.Stride * data.Height), area[2], area[3], data.Stride);
                }
            }
            finally
            {
                shot.UnlockBits(data);
            }
            HideOwn(picture, area, front);
            return picture;
        }
        catch (Exception e) when (e is Win32Exception or ExternalException or ArgumentException or InvalidOperationException)
        {
            return null; // the window went away, or the secure desktop is up
        }
    }

    /// <summary>
    /// Hides the cells this process draws on. The bar's window is much bigger than what it shows, and Windows' hit test
    /// passes through its clear parts, so each cell under it is asked for.
    /// </summary>
    private void HideOwn(ScreenThumbnail picture, IReadOnlyList<int> area, nint front)
    {
        foreach (var own in OwnParts.Windows(front))
        {
            for (var row = 0; row < ScreenThumbnail.Down; row++)
            {
                var y = area[1] + (int)((row + 0.5) * area[3] / ScreenThumbnail.Down);
                if (y < own[1] || y >= own[1] + own[3]) continue;
                for (var column = 0; column < ScreenThumbnail.Across; column++)
                {
                    var x = area[0] + (int)((column + 0.5) * area[2] / ScreenThumbnail.Across);
                    if (x < own[0] || x >= own[0] + own[2]) continue;
                    if (pointer.WindowAt(x, y) is var at && at != 0 && at != front && windows.ProcessIdOf(at) == Environment.ProcessId) picture.Hide(column, row);
                }
            }
        }
    }
}

/// <summary>What this process itself shows on the screen: the bar and its panels, which a copy of the screen has too.</summary>
public static class OwnParts
{
    /// <summary>A square this many pixels a side is asked about at once: less than twice the space between the bar's edge and its words.</summary>
    public const int Step = 12;

    /// <summary>
    /// The parts of <paramref name="area"/> they cover (28 Dec 2026), so that nobody reads the bar's words, which are often
    /// the very command, as words of the app under it. None when Windows does not say.
    /// </summary>
    public static IReadOnlyList<int[]> Over(IReadOnlyList<int> area, nint front)
    {
        try
        {
            var windows = Windows(front);
            if (windows.Count == 0) return [];
            var pointer = new Win32Pointer();
            return ScreenRect.Strips(area, windows, (x, y) => pointer.WindowAt(x, y) is var at && at != 0 && at != front && IsOwn(at), Step);
        }
        catch (Exception e) when (e is Win32Exception or ExternalException)
        {
            return [];
        }
    }

    private static bool IsOwn(nint window) => GetWindowThreadProcessId(window, out var process) != 0 && process == Environment.ProcessId;

    /// <summary>The rects of this process's visible windows that show up in a screen copy, the window in front aside.</summary>
    internal static List<int[]> Windows(nint front)
    {
        var rects = new List<int[]>();
        _ = EnumWindows((window, state) =>
        {
            if (window == front || !IsOwn(window) || !IsWindowVisible(window)) return true;
            if (GetWindowDisplayAffinity(window, out var affinity) && affinity == ExcludedFromCapture) return true;
            if (GetWindowRect(window, out var r) && r.Right > r.Left && r.Bottom > r.Top) rects.Add([r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top]);
            return true;
        }, 0);
        return rects;
    }

    private const uint ExcludedFromCapture = 0x11; // WDA_EXCLUDEFROMCAPTURE

    private delegate bool WindowVisitor(nint window, nint state);

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(WindowVisitor visit, nint state);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out int process);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Bounds rect);
}
