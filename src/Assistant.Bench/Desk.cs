using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Assistant.Act.Platform;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace Assistant.Bench;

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
    private bool _statusBarTouched;
    private bool? _nightBefore;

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
        if (Is(w, "explorer") && w.ClassName == "CabinetWClass") return "explorer";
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
            "explorer" => Is(front, "explorer") && front.ClassName == "CabinetWClass",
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
        // 19 Dec 2026 (goal bench: "write a shopping list" pressed Ctrl+S, and later cases started with its
        // words): the scratch file is emptied before every case that opens Notepad.
        await File.WriteAllTextAsync(ScratchPath, "");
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
        // The Chrome of the case before holds its profile for a while after its window has gone, and a second one ends at once.
        var held = Path.Combine(profile, "lockfile");
        for (var i = 0; i < 60 && File.Exists(held); i++) await Task.Delay(250);
        Process.Start(new ProcessStartInfo(exe) { ArgumentList = { $"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check", "--new-window", "about:blank" }, UseShellExecute = false })?.Dispose();
        return await WaitForAsync(() => BenchWindows("chrome").FirstOrDefault(), "Chrome");
    }

    public async Task<TopWindow> OpenCalculatorAsync()
    {
        Process.Start(new ProcessStartInfo("calc.exe") { UseShellExecute = true })?.Dispose();
        var calculator = await WaitForAsync(() => BenchWindows("calculator").FirstOrDefault(), "Calculator");
        // 19 Dec 2026 (goal bench all-on4: Calculator kept Programmer mode from an earlier case, so "15 percent
        // of 80" had no decimal point): every case starts in Standard mode; a case's own setup changes it after.
        for (var attempt = 0; attempt < 3 && CalculatorMode(calculator.Handle) is { } mode && !mode.Contains("Standard", StringComparison.OrdinalIgnoreCase); attempt++)
        {
            if (!await FrontAsync(calculator)) break;
            _input.Press(Key.Alt, Key.D1);
            await Task.Delay(600);
        }
        return calculator;
    }

    /// <summary>
    /// Goal bench (17 Dec 2026): File Explorer on the bench's own sandbox folder (emptied before the
    /// case's setup, not here: the setup's files come first). The person's own Explorer windows are
    /// never touched; this one is closed with the others.
    /// </summary>
    public async Task<TopWindow> OpenExplorerAsync()
    {
        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { SandboxPath }, UseShellExecute = false })?.Dispose();
        return await WaitForAsync(() => BenchWindows("explorer").FirstOrDefault(w => w.Title.Contains(SandboxName, StringComparison.OrdinalIgnoreCase)), "File Explorer on the sandbox folder");
    }

    public const string SandboxName = "bench-sandbox";

    /// <summary>The folder the goal bench's file cases work in (logs/bench/bench-sandbox).</summary>
    public string SandboxPath => Path.Combine(Path.GetDirectoryName(ScratchPath)!, SandboxName);

    /// <summary>The sandbox folder, empty.</summary>
    public void ResetSandbox()
    {
        if (Directory.Exists(SandboxPath)) Directory.Delete(SandboxPath, recursive: true);
        Directory.CreateDirectory(SandboxPath);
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

    /// <summary>Goal bench setup: types characters into a bench window once it is in front (Calculator: "12+30="). False: not typed.</summary>
    public async Task<bool> TypeIntoAsync(TopWindow window, string text)
    {
        if (!IsBench(window.Handle) || !await FrontAsync(window)) return false;
        _input.Type(text, CancellationToken.None);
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

    /// <summary>Calculator's display as a number (its CalculatorResults element: "Display is 42"), or null.</summary>
    public decimal? CalculatorValue(nint window)
    {
        try
        {
            var display = _uia.FromHandle(window).FindFirstDescendant(cf => cf.ByAutomationId("CalculatorResults"));
            if (display is null) return null;
            var name = SafeName(display);
            var at = name.LastIndexOf(" is ", StringComparison.OrdinalIgnoreCase);
            var digits = new string([.. (at >= 0 ? name[(at + 4)..] : name).Where(ch => char.IsDigit(ch) || ch is '.' or '-')]);
            return decimal.TryParse(digits, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Goal and desktop bench setup: Calculator in Standard or Scientific mode (Alt+1 / Alt+2). False: not reached.</summary>
    public async Task<bool> SetCalculatorModeAsync(TopWindow calculator, string mode)
    {
        var key = mode.Equals("scientific", StringComparison.OrdinalIgnoreCase) ? Key.D2 : Key.D1;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (CalculatorMode(calculator.Handle) is { } now && now.Contains(mode, StringComparison.OrdinalIgnoreCase)) return true;
            if (!IsBench(calculator.Handle) || !await FrontAsync(calculator)) return false;
            _input.Press(Key.Alt, key);
            await Task.Delay(600);
        }
        return CalculatorMode(calculator.Handle) is { } last && last.Contains(mode, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Desktop bench setup (19 Dec 2026, all-on4: both status bar cases passed or failed by where the last try
    /// left it): the bench Notepad's status bar shown or hidden, through View > Status bar, clicked only when
    /// it is the other way ("UTF-8" on the window says it shows, as the case's check). False: not reached.
    /// </summary>
    public async Task<bool> SetStatusBarAsync(TopWindow notepad, bool shown)
    {
        if (!IsBench(notepad.Handle)) return false;
        _statusBarTouched = true;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (NotepadText(notepad.Handle) is not null && ShowsText(notepad.Handle, "UTF-8") == shown) return true;
            if (!await FrontAsync(notepad)) return false;
            try
            {
                var root = _uia.FromHandle(notepad.Handle);
                if (MenuItem(root, "View") is not { } view) return false;
                if (view.Patterns.ExpandCollapse.TryGetPattern(out var menu)) menu.Expand();
                else view.Patterns.Invoke.Pattern.Invoke();
                AutomationElement? item = null;
                for (var i = 0; i < 20 && (item = MenuItem(root, "Status bar") ?? MenuItem(_uia.GetDesktop(), "Status bar")) is null; i++) await Task.Delay(100);
                if (item is not null && item.Patterns.Toggle.TryGetPattern(out var toggle)) toggle.Toggle();
                else item?.Patterns.Invoke.PatternOrDefault?.Invoke();
                for (var i = 0; i < 10 && ShowsText(notepad.Handle, "UTF-8") != shown; i++) await Task.Delay(100);
            }
            catch (Exception)
            {
                // the menu closed under us: the next attempt reads the state again
            }
            if (_windows.Foreground() == notepad.Handle) _input.Press(Key.Escape); // the menu, if it is still open
            await Task.Delay(300);
        }
        return NotepadText(notepad.Handle) is not null && ShowsText(notepad.Handle, "UTF-8") == shown;
    }

    /// <summary>
    /// Night light as Windows' own Settings page says it: the page's button reads "Turn off now" while it is
    /// on. 19 Dec 2026: the registry value the bench read before stayed "off" for 40 s after the button had
    /// turned it on, so the page is read instead, opened first when no bench window shows it. Null: not read.
    /// </summary>
    public async Task<bool?> NightLightAsync()
    {
        if (ReadNightLight() is { } shown) return shown;
        if (OpenBefore("settings")) return null;
        Process.Start(new ProcessStartInfo("ms-settings:nightlight") { UseShellExecute = true })?.Dispose();
        for (var i = 0; i < 80; i++)
        {
            await Task.Delay(100);
            if (ReadNightLight() is { } now) return now;
        }
        return null;
    }

    private bool? ReadNightLight() => NightLightButton() is { } button ? SafeName(button) == NightOff : null;

    private const string NightOn = "Turn on now", NightOff = "Turn off now";

    private AutomationElement? NightLightButton()
    {
        foreach (var window in BenchWindows("settings"))
        {
            try
            {
                var root = _uia.FromHandle(window.Handle);
                if (root.FindFirstDescendant(cf => cf.ByControlType(ControlType.Button).And(cf.ByName(NightOn).Or(cf.ByName(NightOff)))) is { } button) return button;
            }
            catch (Exception)
            {
                // the page is changing under us: read again on the next try
            }
        }
        return null;
    }

    /// <summary>
    /// Desktop bench setup (19 Dec 2026): night light on or off before a case, through the Settings page's
    /// button, then that window is closed. What it was the first time is put back at the end of the run
    /// (<see cref="RestoreNightLightAsync"/>). False: not reached.
    /// </summary>
    public async Task<bool> SetNightLightAsync(bool on)
    {
        if (await NightLightAsync() is not { } before) return false;
        _nightBefore ??= before;
        if (before != on)
        {
            if (NightLightButton() is not { } button || SafeName(button) != (on ? NightOn : NightOff) || !button.Patterns.Invoke.TryGetPattern(out var press)) return false;
            press.Invoke();
            for (var i = 0; i < 50 && ReadNightLight() != on; i++) await Task.Delay(100);
        }
        var reached = ReadNightLight() == on;
        foreach (var window in BenchWindows("settings"))
        {
            _windows.PostClose(window.Handle);
            await GoneAsync(window.Handle, 3000);
        }
        return reached;
    }

    /// <summary>Night light as it was before the first case that set it; true when it is (or no case did).</summary>
    public async Task<bool> RestoreNightLightAsync() => _nightBefore is not { } before || await SetNightLightAsync(before);

    private static AutomationElement? MenuItem(AutomationElement root, string name) =>
        root.FindFirstDescendant(cf => cf.ByControlType(ControlType.MenuItem).And(cf.ByName(name)));

    /// <summary>Calculator's mode ("Standard", "Scientific", ...): its Header element, or null.</summary>
    public string? CalculatorMode(nint window)
    {
        try
        {
            return _uia.FromHandle(window).FindFirstDescendant(cf => cf.ByAutomationId("Header")) is { } header ? SafeName(header) : null;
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
        foreach (var app in new[] { "notepad", "calculator", "settings", "chrome", "explorer" })
        {
            foreach (var window in BenchWindows(app))
            {
                if (_windows.IsMaximized(window.Handle) || _windows.IsMinimized(window.Handle))
                {
                    _windows.Restore(window.Handle);
                    await Task.Delay(300);
                }
                if (app == "notepad" && _statusBarTouched)
                {
                    // Notepad remembers it: the person's next Notepad shows its status bar.
                    if (await SetStatusBarAsync(window, shown: true)) _statusBarTouched = false;
                    else problems.Add("Notepad's status bar was not shown again");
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
