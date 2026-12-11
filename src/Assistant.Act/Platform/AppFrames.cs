using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Assistant.Act.Platform;

/// <summary>
/// Packaged (Store) apps draw inside an ApplicationFrameHost frame, so the top-level window's
/// process says nothing about the app (Phase 2, 10 Dec 2026). The app is the process of a child
/// window of the frame (its CoreWindow). A minimised packaged app's CoreWindow leaves the frame,
/// so then only the title is left to go on.
/// </summary>
public static class AppFrames
{
    public const string FrameHost = "applicationframehost";

    /// <summary>The process that really owns <paramref name="window"/>: for a frame, the first child process that is not the frame host; else its own.</summary>
    public static string RealProcess(TopWindow window, IEnumerable<string> childProcesses) =>
        !string.Equals(window.ProcessName, FrameHost, StringComparison.OrdinalIgnoreCase)
            ? window.ProcessName
            : childProcesses.FirstOrDefault(p => !string.Equals(p, FrameHost, StringComparison.OrdinalIgnoreCase)) ?? window.ProcessName;

    /// <summary>
    /// Whether the app said ("calculator", "photos") is this window's app: its real process
    /// ("CalculatorApp", "Microsoft.Photos") contains the name, or, for a frame whose app is not
    /// known (minimised), its title starts with it.
    /// </summary>
    public static bool IsApp(string app, TopWindow window, string realProcess)
    {
        var said = Squash(app);
        if (said.Length < 3) return false;
        if (!string.Equals(realProcess, FrameHost, StringComparison.OrdinalIgnoreCase)) return Squash(realProcess).Contains(said, StringComparison.Ordinal);
        return Squash(window.Title).StartsWith(said, StringComparison.Ordinal);
    }

    /// <summary>The first window of <paramref name="windows"/> that is <paramref name="app"/>, packaged apps resolved through their frame.</summary>
    public static TopWindow? Find(IReadOnlyList<TopWindow> windows, string app, Func<TopWindow, IEnumerable<string>> childProcesses) =>
        windows.FirstOrDefault(w => IsApp(app, w, RealProcess(w, childProcesses(w))));

    /// <summary>The process names of the child windows of a real top-level window.</summary>
    public static IEnumerable<string> ChildProcesses(TopWindow window)
    {
        if (!string.Equals(window.ProcessName, FrameHost, StringComparison.OrdinalIgnoreCase)) return [];
        var names = new List<string>();
        EnumChildWindows(window.Handle, (child, _) =>
        {
            GetWindowThreadProcessId(child, out var pid);
            if (pid != (uint)window.ProcessId)
            {
                try
                {
                    using var p = Process.GetProcessById((int)pid);
                    names.Add(p.ProcessName);
                }
                catch (ArgumentException)
                {
                }
            }
            return true;
        }, 0);
        return names;
    }

    private static string Squash(string s) => new([.. s.ToLowerInvariant().Where(char.IsLetterOrDigit)]);

    private delegate bool EnumProc(nint window, nint param);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint parent, EnumProc proc, nint param);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
}
