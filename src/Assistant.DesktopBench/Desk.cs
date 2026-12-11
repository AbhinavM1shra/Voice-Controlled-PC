using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Assistant.Act.Platform;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace Assistant.DesktopBench;

/// <summary>
/// The windows the bench may touch, and how it reads them. Every top-level window that existed
/// when the bench started is someone else's: never brought forward, typed into or closed. A
/// window that appeared during the run is the bench's (it opened it, or the pipeline did on its
/// words). Notepad restores its last session's tabs, which may hold the person's unsaved text, so
/// the bench opens Notepad on its own scratch file and only lets the pipeline type when that tab
/// is the one in front; at the end it closes that tab with Don't save, then the window.
/// </summary>
public sealed class Desk : IDisposable
{
    public const string ScratchName = "desktop-bench-scratch";

    private readonly IWindowManager _windows;
    private readonly IInput _input;
    private readonly HashSet<nint> _before;
    private readonly UIA3Automation _uia = new();

    public Desk(ActPlatform platform, string scratchPath)
    {
        _windows = platform.Windows;
        _input = platform.Input;
        ScratchPath = scratchPath;
        // The visible windows only (10 Dec, Phase 3 run): Windows hands a packaged app such as Settings a
        // hidden frame made in advance, so counting hidden windows made the bench's own Settings look
        // like the person's (skipped, and never closed).
        _before = [.. _windows.TopLevelWindows().Select(w => w.Handle)];
    }

    public string ScratchPath { get; }

    public IReadOnlyList<TopWindow> Windows() => _windows.TopLevelWindows();

    /// <summary>A window that appeared after the bench started.</summary>
    public bool IsBench(nint window) => !_before.Contains(window);

    /// <summary>"notepad", "calculator", "settings" or null.</summary>
    public string? AppOf(TopWindow w)
    {
        if (Is(w, "notepad")) return "notepad";
        if (Is(w, "chrome")) return "chrome";
        if (Is(w, "calculatorapp") || Is(w, "applicationframehost") && (HostsProcess(w.Handle, "calculatorapp") || w.Title == "Calculator")) return "calculator";
        if (Is(w, "systemsettings") || Is(w, "applicationframehost") && (HostsProcess(w.Handle, "systemsettings") || w.Title == "Settings")) return "settings";
        return null;
    }

    /// <summary>
    /// The foreground window really is this app: for a packaged app (Calculator, Settings) the
    /// ApplicationFrameHost frame must host a window of the app's own process, not just carry its title.
    /// </summary>
    public bool ForegroundIs(string app, out TopWindow? front)
    {
        var handle = _windows.Foreground();
        front = Windows().FirstOrDefault(w => w.Handle == handle);
        if (front is null) return false;
        return app switch
        {
            "notepad" => Is(front, "notepad"),
            "chrome" => Is(front, "chrome"),
            "calculator" => Is(front, "calculatorapp") || Is(front, "applicationframehost") && HostsProcess(front.Handle, "calculatorapp"),
            "settings" => Is(front, "systemsettings") || Is(front, "applicationframehost") && HostsProcess(front.Handle, "systemsettings"),
            _ => false,
        };
    }

    public IReadOnlyList<TopWindow> BenchWindows(string app) => [.. Windows().Where(w => IsBench(w.Handle) && AppOf(w) == app)];

    /// <summary>A window of this app that was open before the bench started.</summary>
    public bool OpenBefore(string app) => Windows().Any(w => !IsBench(w.Handle) && (AppOf(w) == app
        // A minimised Settings frame has lost its hosted process: its title is all that is left (Phase 2 run, 10 Dec).
        || (app == "settings" && w.ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) && w.Title.StartsWith("Settings", StringComparison.Ordinal))));

    /// <summary>New windows of apps the bench does not know: reported, never touched.</summary>
    public IReadOnlyList<TopWindow> OtherNewWindows() => [.. Windows().Where(w => IsBench(w.Handle) && AppOf(w) is null)];

    // ---- Opening -------------------------------------------------------------------------------

    public async Task<TopWindow> OpenNotepadAsync()
    {
        if (!File.Exists(ScratchPath)) await File.WriteAllTextAsync(ScratchPath, "");
        Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { ScratchPath }, UseShellExecute = false })?.Dispose();
        return await WaitForAsync(() => BenchWindows("notepad").FirstOrDefault(w => w.Title.Contains(ScratchName, StringComparison.OrdinalIgnoreCase)), "Notepad on the scratch file");
    }

    /// <summary>
    /// Chrome (Phase 3, an app in front that is not the one spoken about), on a throwaway profile in
    /// the bench's folder: the person's own profile, tabs and session are never opened or closed.
    /// </summary>
    public async Task<TopWindow> OpenChromeAsync()
    {
        var exe = new[] { @"C:\Program Files\Google\Chrome\Application\chrome.exe", @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe" }.FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException("Chrome is not installed");
        var profile = Path.Combine(Path.GetDirectoryName(ScratchPath)!, "desktop-bench-chrome");
        Process.Start(new ProcessStartInfo(exe) { ArgumentList = { $"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check", "--new-window", "about:blank" }, UseShellExecute = false })?.Dispose();
        return await WaitForAsync(() => BenchWindows("chrome").FirstOrDefault(), "Chrome");
    }

    public async Task<TopWindow> OpenCalculatorAsync()
    {
        Process.Start(new ProcessStartInfo("calc.exe") { UseShellExecute = true })?.Dispose();
        return await WaitForAsync(() => BenchWindows("calculator").FirstOrDefault(), "Calculator");
    }

    private static async Task<TopWindow> WaitForAsync(Func<TopWindow?> find, string what)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (find() is { } found)
            {
                await Task.Delay(600); // let it draw and take its first focus
                return find() ?? found;
            }
            await Task.Delay(150);
        }
        throw new InvalidOperationException($"{what} did not open within 10 s");
    }

    public async Task<bool> FrontAsync(TopWindow window)
    {
        if (!IsBench(window.Handle)) throw new InvalidOperationException("not a bench window");
        if (_windows.IsMinimized(window.Handle)) _windows.Restore(window.Handle);
        _windows.BringToFront(window.Handle);
        for (var i = 0; i < 20 && _windows.Foreground() != window.Handle; i++) await Task.Delay(100);
        await Task.Delay(250);
        return _windows.Foreground() == window.Handle;
    }

    public void Minimize(TopWindow window)
    {
        if (IsBench(window.Handle)) _windows.Minimize(window.Handle);
    }

    public void Maximize(TopWindow window)
    {
        if (IsBench(window.Handle)) _windows.Maximize(window.Handle);
    }

    public bool IsMinimized(nint window) => _windows.IsMinimized(window);

    public bool IsMaximized(nint window) => _windows.IsMaximized(window);

    public bool Exists(nint window) => _windows.Exists(window);

    public nint Foreground() => _windows.Foreground();

    /// <summary>
    /// Phase 4 setup: types the words into the bench's own Notepad scratch tab (it is then unsaved),
    /// only when that window is in front on the scratch tab. False: not typed.
    /// </summary>
    public async Task<bool> TypeIntoScratchAsync(TopWindow notepad, string words)
    {
        if (!IsBench(notepad.Handle) || !await FrontAsync(notepad)) return false;
        if (Windows().FirstOrDefault(w => w.Handle == notepad.Handle) is not { } front || !OnScratchTab(front)) return false;
        _input.Type(words, CancellationToken.None);
        await Task.Delay(300);
        return true;
    }

    /// <summary>The scratch tab is the one in front in this Notepad window (its title names the scratch file).</summary>
    public static bool OnScratchTab(TopWindow window) => window.Title.Contains(ScratchName, StringComparison.OrdinalIgnoreCase);

    // ---- Reading -------------------------------------------------------------------------------

    /// <summary>The text of Notepad's editor (its Value pattern), or null.</summary>
    public string? NotepadText(nint window)
    {
        try
        {
            var root = _uia.FromHandle(window);
            var editor = root.FindFirstDescendant(cf => cf.ByControlType(ControlType.Document))
                ?? root.FindFirstDescendant(cf => cf.ByControlType(ControlType.Edit));
            if (editor is null) return null;
            if (editor.Patterns.Value.TryGetPattern(out var value)) return value.Value.Value;
            if (editor.Patterns.Text.TryGetPattern(out var text)) return text.DocumentRange.GetText(-1);
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Whether some text in the window contains <paramref name="words"/> (Settings' page header).</summary>
    public bool ShowsText(nint window, string words)
    {
        try
        {
            var root = _uia.FromHandle(window);
            return root.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
                .Take(200)
                .Any(e => SafeName(e).Contains(words, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Every visible window with its state, and the foreground: equal strings mean nothing changed.</summary>
    public string Fingerprint()
    {
        var sb = new StringBuilder();
        sb.Append("front ").Append(_windows.Foreground()).Append(';');
        foreach (var w in Windows().OrderBy(w => w.Handle))
        {
            sb.Append(w.Handle).Append(_windows.IsMinimized(w.Handle) ? "m" : _windows.IsMaximized(w.Handle) ? "M" : "n").Append(',');
        }
        return sb.ToString();
    }

    // ---- Closing -------------------------------------------------------------------------------

    /// <summary>
    /// Closes every window the bench (or the pipeline on its words) opened: Notepad's scratch tab
    /// first, with Don't save, then the window; Calculator and Settings by WM_CLOSE. A window
    /// left maximised or minimised is put back to normal first, so the app does not remember it.
    /// </summary>
    public async Task<IReadOnlyList<string>> CloseAllAsync()
    {
        var problems = new List<string>();
        foreach (var app in new[] { "notepad", "calculator", "settings", "chrome" })
        {
            foreach (var window in BenchWindows(app))
            {
                if (_windows.IsMaximized(window.Handle) || _windows.IsMinimized(window.Handle))
                {
                    _windows.Restore(window.Handle);
                    await Task.Delay(300);
                }
                if (app == "notepad") await CloseScratchTabAsync(window.Handle);
                if (!_windows.Exists(window.Handle)) continue;
                _windows.PostClose(window.Handle);
                if (await GoneAsync(window.Handle, 3000)) continue;
                if (app == "notepad" && DontSave(window.Handle) && await GoneAsync(window.Handle, 3000)) continue;
                problems.Add($"{app} window \"{window.Title}\" did not close");
            }
        }
        return problems;
    }

    /// <summary>
    /// Selects the scratch tab and closes it with Ctrl+W (Notepad's tab close button is only in
    /// the UIA tree while the pointer is over the tab), then answers Don't save. The keys go only
    /// when this bench window is in front with the scratch tab showing.
    /// </summary>
    private async Task CloseScratchTabAsync(nint window)
    {
        try
        {
            var root = _uia.FromHandle(window);
            var tab = root.FindAllDescendants(cf => cf.ByControlType(ControlType.TabItem))
                .FirstOrDefault(t => SafeName(t).Contains(ScratchName, StringComparison.OrdinalIgnoreCase));
            if (tab is null) return;
            if (tab.Patterns.SelectionItem.TryGetPattern(out var select)) select.Select();
            await Task.Delay(400);
            if (Windows().FirstOrDefault(w => w.Handle == window) is not { } front) return;
            if (!await FrontAsync(front)) return;
            front = Windows().FirstOrDefault(w => w.Handle == window);
            if (front is null || _windows.Foreground() != window || !OnScratchTab(front)) return;
            _input.Press(Key.Ctrl, Key.W);
            await Task.Delay(800);
            if (_windows.Exists(window)) DontSave(window);
            await Task.Delay(500);
        }
        catch (Exception)
        {
            // the window may have closed with its last tab
        }
    }

    /// <summary>Presses Notepad's "Don't save" (SecondaryButton) when its save question is up.</summary>
    private bool DontSave(nint window)
    {
        try
        {
            var root = _uia.FromHandle(window);
            var button = root.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
                .FirstOrDefault(b => SafeName(b).Replace('’', '\'').Equals("Don't save", StringComparison.OrdinalIgnoreCase)
                    && b.Properties.AutomationId.ValueOrDefault == "SecondaryButton");
            if (button is null || !button.Patterns.Invoke.TryGetPattern(out var invoke)) return false;
            invoke.Invoke();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task<bool> GoneAsync(nint window, int ms)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < ms)
        {
            if (!_windows.Exists(window)) return true;
            await Task.Delay(100);
        }
        return !_windows.Exists(window);
    }

    private static string SafeName(AutomationElement e)
    {
        try
        {
            return e.Name ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static bool Is(TopWindow w, string process) => string.Equals(w.ProcessName, process, StringComparison.OrdinalIgnoreCase);

    // ---- Win32 ---------------------------------------------------------------------------------

    /// <summary>Whether a child window of <paramref name="frame"/> belongs to <paramref name="process"/> (a packaged app inside ApplicationFrameHost).</summary>
    private static bool HostsProcess(nint frame, string process)
    {
        var found = false;
        EnumChildWindows(frame, (child, _) =>
        {
            GetWindowThreadProcessId(child, out var pid);
            try
            {
                using var p = Process.GetProcessById((int)pid);
                if (string.Equals(p.ProcessName, process, StringComparison.OrdinalIgnoreCase))
                {
                    found = true;
                    return false;
                }
            }
            catch (ArgumentException)
            {
            }
            return true;
        }, 0);
        return found;
    }

    private static HashSet<nint> AllWindows()
    {
        var all = new HashSet<nint>();
        EnumWindows((w, _) =>
        {
            all.Add(w);
            return true;
        }, 0);
        return all;
    }

    private delegate bool EnumProc(nint window, nint param);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc proc, nint param);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint parent, EnumProc proc, nint param);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    public void Dispose() => _uia.Dispose();
}
