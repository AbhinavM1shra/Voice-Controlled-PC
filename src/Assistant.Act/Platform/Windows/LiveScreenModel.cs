using System.ComponentModel;
using System.Diagnostics;
using Assistant.Act.Handlers;
using Assistant.Contracts;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Identifiers;

namespace Assistant.Act.Platform.Windows;

/// <summary>
/// A stand-in for Part 3 (the screen model), for trying Part 2 and Blocks 9 + 10 on the real
/// desktop. Reads the foreground window with UI Automation when <see cref="Capture"/> is called:
/// the app, the focused text field (if any) and the named, enabled, on-screen controls that have
/// an action pattern, nearest the focus first. list_state is always none. Not a full Part 3: no
/// events, no list tracking, and a big web page can take seconds to read.
/// </summary>
public sealed class LiveScreenModel(WindowsPlatform platform, IClock clock) : IScreenModel
{
    private int _nextSnapshotId = 1;

    /// <summary>Controls beyond this many (nearest the focus first) are left out.</summary>
    public int MaxControls { get; init; } = 300;

    public ScreenSnapshot Current { get; private set; } = ScreenReading.Empty(0, clock.NowMs);

    /// <summary>Reads the foreground window now; the result is also <see cref="Current"/>.</summary>
    public ScreenSnapshot Capture() => Capture(withControls: true);

    /// <summary>
    /// The focused app and text field only (no controls): a few milliseconds, for keeping the
    /// listening mode current as focus moves. Also <see cref="Current"/>.
    /// </summary>
    public ScreenSnapshot CaptureFocus() => Capture(withControls: false);

    private ScreenSnapshot Capture(bool withControls)
    {
        var windows = platform.Platform.Windows;
        var handle = windows.Foreground();
        var id = Interlocked.Increment(ref _nextSnapshotId) - 1;
        if (handle == 0)
        {
            return Current = ScreenReading.Empty(id, clock.NowMs);
        }

        var processId = windows.ProcessIdOf(handle);
        var (exe, description) = ProcessFile(processId);
        var processName = windows.ProcessName(processId);
        var title = windows.TopLevelWindows().FirstOrDefault(w => w.Handle == handle)?.Title ?? "";
        var app = new FocusedApp(exe, ScreenReading.AppName(processName, description, title), title);

        var read = platform.Uia.Run(() => Read(handle, processId, withControls), TimeSpan.FromSeconds(20));
        var field = read.Field is { } f && ScreenReading.IsTextField(f.ControlType, f.ReadOnly)
            ? new FocusedField(f.Name, f.ControlType, ScreenReading.GuessKind(processName, f.ClassName, f.ControlType), f.IsPassword)
            : null;
        var window = new ScreenReading.SeenControl(title, "Window", read.WindowAutomationId, read.WindowRect, [ControlPattern.Window], true, false);
        return Current = new ScreenSnapshot
        {
            TMs = clock.NowMs,
            SnapshotId = id,
            FocusedApp = app,
            FocusedField = field,
            ListState = ListState.None,
            Controls = ScreenReading.Choose(window, read.Controls, read.Field?.Rect, MaxControls),
        };
    }

    private sealed record FieldRead(string Name, string ControlType, string ClassName, bool IsPassword, bool ReadOnly, int[] Rect);

    private sealed record WindowRead(int[] WindowRect, string WindowAutomationId, FieldRead? Field, List<ScreenReading.SeenControl> Controls);

    /// <summary>On the UIA thread: the focused element (if it is in this process) and every control, cached in one pass.</summary>
    private WindowRead Read(nint handle, int processId, bool withControls)
    {
        var automation = platform.Uia.Automation;
        var window = automation.FromHandle(handle);

        FieldRead? field = null;
        var focused = automation.FocusedElement();
        if (focused is not null && focused.Properties.ProcessId.ValueOrDefault == processId)
        {
            var value = focused.Patterns.Value.PatternOrDefault;
            field = new FieldRead(
                focused.Properties.Name.ValueOrDefault ?? "",
                focused.Properties.ControlType.ValueOrDefault.ToString(),
                focused.Properties.ClassName.ValueOrDefault ?? "",
                focused.Properties.IsPassword.ValueOrDefault,
                value is not null && value.IsReadOnly.ValueOrDefault,
                Rect(focused.Properties.BoundingRectangle.ValueOrDefault));
        }

        var element = automation.PropertyLibrary.Element;
        var available = automation.PropertyLibrary.PatternAvailability;
        (PropertyId Id, ControlPattern Pattern)[] patterns =
        [
            (available.IsInvokePatternAvailable, ControlPattern.Invoke),
            (available.IsTogglePatternAvailable, ControlPattern.Toggle),
            (available.IsExpandCollapsePatternAvailable, ControlPattern.ExpandCollapse),
            (available.IsValuePatternAvailable, ControlPattern.Value),
            (available.IsScrollPatternAvailable, ControlPattern.Scroll),
            (available.IsSelectionItemPatternAvailable, ControlPattern.SelectionItem),
            (available.IsWindowPatternAvailable, ControlPattern.Window),
        ];
        var cache = new CacheRequest { TreeScope = FlaUI.Core.Definitions.TreeScope.Element }; // FlaUI's default (none) is rejected
        foreach (var property in new[] { element.Name, element.ControlType, element.AutomationId, element.BoundingRectangle, element.IsEnabled, element.IsOffscreen })
        {
            cache.Add(property);
        }
        foreach (var (id, _) in patterns) cache.Add(id);

        var controls = new List<ScreenReading.SeenControl>();
        if (!withControls) return new WindowRead(Rect(window.Properties.BoundingRectangle.ValueOrDefault), window.Properties.AutomationId.ValueOrDefault ?? "", field, controls);
        using (cache.Activate())
        {
            foreach (var e in window.FindAllDescendants())
            {
                var name = e.Properties.Name.ValueOrDefault ?? "";
                if (name.Length == 0) continue;
                var has = patterns.Where(p => e.FrameworkAutomationElement.TryGetPropertyValue<bool>(p.Id, out var yes) && yes).Select(p => p.Pattern).ToList();
                controls.Add(new ScreenReading.SeenControl(
                    name,
                    e.Properties.ControlType.ValueOrDefault.ToString(),
                    e.Properties.AutomationId.ValueOrDefault ?? "",
                    Rect(e.Properties.BoundingRectangle.ValueOrDefault),
                    has,
                    e.Properties.IsEnabled.ValueOrDefault,
                    e.Properties.IsOffscreen.ValueOrDefault));
            }
        }
        return new WindowRead(Rect(window.Properties.BoundingRectangle.ValueOrDefault), window.Properties.AutomationId.ValueOrDefault ?? "", field, controls);
    }

    private static int[] Rect(System.Drawing.Rectangle r) => [r.X, r.Y, r.Width, r.Height];

    /// <summary>"WINWORD.EXE" and "Microsoft Word", as far as this process may read them.</summary>
    private static (string Exe, string? Description) ProcessFile(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            try
            {
                var module = process.MainModule;
                return (Path.GetFileName(module?.FileName) ?? process.ProcessName + ".exe", module?.FileVersionInfo.FileDescription);
            }
            catch (Win32Exception)
            {
                return (process.ProcessName + ".exe", null); // an elevated or protected process
            }
        }
        catch (ArgumentException)
        {
            return ("", null); // gone
        }
    }
}

/// <summary>The decisions <see cref="LiveScreenModel"/> makes about what it read; no UI Automation here.</summary>
public static class ScreenReading
{
    /// <summary>A control as read: rect is [x, y, width, height].</summary>
    public sealed record SeenControl(string Name, string ControlType, string AutomationId, int[] Rect, IReadOnlyList<ControlPattern> Patterns, bool Enabled, bool Offscreen);

    public static ScreenSnapshot Empty(int snapshotId, long tMs) => new()
    {
        TMs = tMs,
        SnapshotId = snapshotId,
        FocusedApp = new FocusedApp("", "", ""),
        FocusedField = null,
        ListState = ListState.None,
        Controls = [],
    };

    /// <summary>
    /// What Part 2 calls the app: the app table's name, else the file description without
    /// "Microsoft ", else the app the window title ends with when the process name holds it, else
    /// the process. The title case is for packaged apps, whose file description cannot be read:
    /// Paint was "mspaint.exe", so "close ms paint" in Paint named "another" app (2026-12-10);
    /// from "Untitled - Paint" it is "Paint". A title that does not match the process ("Artist -
    /// Song" in Spotify) is not used. ApplicationFrameHost hosts packaged apps (Calculator,
    /// Photos): its own description is "Application Frame Host", so the title names the app.
    /// </summary>
    public static string AppName(string processName, string? description, string? title = null)
    {
        if (AppTable.ForProcess(processName) is { } entry) return entry.Name;
        if (processName.StartsWith("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) && TitleApp(title) is { } hosted) return hosted;
        if (description is { Length: > 0 } d) return d.StartsWith("Microsoft ", StringComparison.Ordinal) ? d["Microsoft ".Length..] : d;
        var process = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processName[..^4] : processName;
        if (TitleApp(title) is { } named && Squash(named) is { Length: >= 3 } squashed && Squash(process).Contains(squashed, StringComparison.Ordinal))
            return named;
        return processName;
    }

    /// <summary>The last part of a window title, where Windows apps put their name: "Report.docx - Word" -> "Word", "Chat | Microsoft Teams" -> "Microsoft Teams".</summary>
    public static string? TitleApp(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var last = title.Split([" - ", " \u2014 ", " \u2013 ", " | "], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return last.Length == 0 ? null : last[^1];
    }

    private static string Squash(string text) => new([.. text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    /// <summary>The focus is in a text field: an edit or a document that is not read-only.</summary>
    public static bool IsTextField(string controlType, bool readOnly) => !readOnly && controlType is "Edit" or "Document";

    /// <summary>Terminals and code editors by process or class; Notepad is plain text; other documents and rich edits are rich text.</summary>
    public static FieldKind GuessKind(string processName, string className, string controlType)
    {
        var process = processName.ToLowerInvariant();
        if (process is "windowsterminal" or "cmd" or "powershell" or "pwsh" or "conhost" or "openconsole"
            || className is "TermControl" or "ConsoleWindowClass")
        {
            return FieldKind.Terminal;
        }
        if (process is "code" or "devenv") return FieldKind.Code;
        if (process == "notepad") return FieldKind.PlainText;
        return controlType == "Document" || className.Contains("RichEdit", StringComparison.OrdinalIgnoreCase)
            ? FieldKind.RichText
            : FieldKind.PlainText;
    }

    /// <summary>
    /// The window first, then the named, enabled, on-screen controls with an action pattern,
    /// nearest <paramref name="focus"/> (else the window's centre) first, at most
    /// <paramref name="max"/> in all. Ids are c1, c2, ...
    /// </summary>
    public static IReadOnlyList<ControlInfo> Choose(SeenControl window, IEnumerable<SeenControl> seen, int[]? focus, int max)
    {
        var centre = Centre(focus is { Length: 4 } && focus[2] > 0 ? focus : window.Rect);
        var chosen = seen
            .Where(c => c.Enabled && !c.Offscreen && c.Name.Length > 0 && c.Rect is [_, _, > 0, > 0] && c.Patterns.Count > 0)
            .OrderBy(c => Distance(Centre(c.Rect), centre))
            .Take(Math.Max(0, max - 1))
            .Prepend(window)
            .Select((c, i) => new ControlInfo($"c{i + 1}", c.Name, c.ControlType, c.AutomationId, c.Rect, c.Patterns, c.Enabled))
            .ToList();
        return chosen;
    }

    private static (double X, double Y) Centre(int[] r) => (r[0] + (r[2] / 2.0), r[1] + (r[3] / 2.0));

    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
}
