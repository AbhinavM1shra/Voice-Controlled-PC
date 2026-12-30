using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Assistant.Act.Handlers;
using Assistant.Contracts;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Identifiers;

namespace Assistant.Act.Platform.Windows;

/// <summary>
/// A stand-in for Part 3 (the screen model), for trying Part 2 and Blocks 9 + 10 on the real
/// desktop. Reads the window in front (<see cref="IWindowManager.SeenInFront"/>: the foreground
/// window, or the one the user sees when that is hidden) with UI Automation when <see cref="Capture"/> is called:
/// the app, the focused text field (if any) and the named, enabled, on-screen controls that have
/// an action pattern, nearest the focus first. list_state is always none. Not a full Part 3: no
/// events, no list tracking, and a big web page can take seconds to read.
/// </summary>
public sealed class LiveScreenModel(WindowsPlatform platform, IClock clock) : IScreenModel, IControlSearch
{
    private int _nextSnapshotId = 1;
    private readonly RecentSnapshots _recent = new(16);

    /// <summary>Controls beyond this many (nearest the focus first) are left out.</summary>
    public int MaxControls { get; init; } = 300;

    /// <summary>Text labels kept.</summary>
    public int MaxTextLabels { get; init; } = 40;

    public ScreenSnapshot Current { get; private set; } = ScreenReading.Empty(0, clock.NowMs);

    /// <summary>One of the last 16 snapshots by id: Block 10 checks a queued intent against the app of the one it was made from.</summary>
    public ScreenSnapshot? Find(int snapshotId) => _recent.Find(snapshotId);

    /// <summary>Reads the foreground window now; the result is also <see cref="Current"/>.</summary>
    public ScreenSnapshot Capture() => Capture(withControls: true);

    /// <summary>
    /// The focused app and text field only (no controls): a few milliseconds, for keeping the
    /// listening mode current as focus moves. Also <see cref="Current"/>.
    /// </summary>
    public ScreenSnapshot CaptureFocus() => Capture(withControls: false);

    /// <summary>
    /// Only what Windows itself knows: the app in front, its title, and which apps are open. No controls and no text field, because the app doesn't
    /// answer. 28 Dec 2026: while Explorer emptied the Recycle Bin nine sentences in a row were lost, "open ..." too, which needs nothing of its window.
    /// Also <see cref="Current"/>; <see cref="WasRead"/> is false for it.
    /// </summary>
    public ScreenSnapshot CaptureUnread() => Capture(withControls: true, unread: true);

    /// <summary><see cref="Capture()"/>, or as much of it as an app gives that changes meanwhile or doesn't answer.</summary>
    public ScreenSnapshot CaptureSafely(Action<string>? log = null) => ScreenReading.Safely(Capture, CaptureFocus, CaptureUnread, log);

    /// <summary><see cref="CaptureFocus"/>, or without the text field when the app doesn't answer.</summary>
    public ScreenSnapshot CaptureFocusSafely(Action<string>? log = null) => ScreenReading.Safely(null, CaptureFocus, CaptureUnread, log);

    /// <summary>False: this snapshot is one of <see cref="CaptureUnread"/>, so it says nothing about what is in the window.</summary>
    public bool WasRead(int snapshotId) => !_unread.ContainsKey(snapshotId);

    /// <summary>
    /// So long an app gets for its window, and then for the text field alone. Of 4,955 windows 99 of 100 were read within 1.4 s, and two took longer than 6 s without anything being wrong. It was 20 s for each: Word was
    /// busy with something of its own, and "select everything and make it bigger" waited 40 s, with everything that was said after it (29 Dec 2026).
    /// </summary>
    private static readonly TimeSpan WindowWait = TimeSpan.FromSeconds(6), FocusWait = TimeSpan.FromSeconds(2);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, bool> _unread = new();

    private ScreenSnapshot Capture(bool withControls, bool unread = false)
    {
        var windows = platform.Platform.Windows;
        // The window the user sees: a hidden foreground window (Copilot after its close) is not read.
        var handle = windows.SeenInFront();
        var id = Interlocked.Increment(ref _nextSnapshotId) - 1;
        if (handle == 0)
        {
            return Current = _recent.Add(ScreenReading.Empty(id, clock.NowMs));
        }

        var processId = windows.ProcessIdOf(handle);
        var (exe, description) = ProcessFile(processId);
        var processName = windows.ProcessName(processId);
        var top = windows.TopLevelWindows();
        _history.Update([.. top.Where(w => !SwitchAppHandler.IsShell(w) && !windows.IsOverlay(w.Handle)).Select(w => (w.Handle, windows.IsMinimized(w.Handle)))], handle, clock.NowMs);
        var title = top.FirstOrDefault(w => w.Handle == handle)?.Title ?? "";
        var app = new FocusedApp(exe, OwnName(processId) ?? ScreenReading.AppName(processName, description, title), title);

        if (unread)
        {
            _unread[id] = true;
            return Current = _recent.Add(ScreenReading.Empty(id, clock.NowMs) with
            {
                FocusedApp = app,
                OpenApps = OpenApps(top),
                MinimizedApps = MinimizedApps(top),
                OpenWindows = OpenWindows(top, handle),
                GridShown = platform.Platform.Overlay is { GridShown: true } ? true : null,
            });
        }

        var read = ScreenReading.Whole(() => platform.Uia.Run(() => Read(handle, processId, withControls), withControls ? WindowWait : FocusWait));
        var field = read.Field is { } f && ScreenReading.IsTextField(f.ControlType, f.ReadOnly)
            ? new FocusedField(f.Name, f.ControlType, ScreenReading.GuessKind(processName, f.ClassName, f.ControlType), f.IsPassword) { TextBefore = f.TextBefore }
            : null;
        var window = new ScreenReading.SeenControl(title, "Window", read.WindowAutomationId, read.WindowRect, [ControlPattern.Window], true, false);
        var controls = withControls ? KeepShownNumbers(handle, Landmarks.Choose(window, read.Controls, read.Field?.Rect, MaxControls, MaxTextLabels)) : [];
        if (withControls)
        {
            lock (_numbersGate) _lastWindow = (id, handle, [.. read.Unnamed.Select(u => new ControlInfo("", "", u.ControlType, u.AutomationId, u.Rect, u.Patterns, true) { Landmark = u.Landmark })]);
        }
        return Current = _recent.Add(new ScreenSnapshot
        {
            TMs = clock.NowMs,
            SnapshotId = id,
            FocusedApp = app,
            FocusedField = field,
            ListState = ListState.None,
            Controls = controls,
            OpenApps = withControls ? OpenApps(top) : null,
            MinimizedApps = withControls ? MinimizedApps(top) : null,
            OpenWindows = withControls ? OpenWindows(top, handle) : null,
            GridShown = platform.Platform.Overlay is { GridShown: true } ? true : null,
            NumbersShown = platform.Platform.Overlay is { } overlay ? overlay is { IsShown: true, GridShown: false } : null,
        });
    }

    /// <summary>
    /// One window read by its handle without bringing it forward (the bench saves real screens with it): its
    /// controls and no text field. Not <see cref="Current"/>, and not kept.
    /// </summary>
    public ScreenSnapshot CaptureWindow(nint handle)
    {
        var windows = platform.Platform.Windows;
        var top = windows.TopLevelWindows();
        var processId = windows.ProcessIdOf(handle);
        var (exe, description) = ProcessFile(processId);
        var title = top.FirstOrDefault(w => w.Handle == handle)?.Title ?? "";
        var read = platform.Uia.Run(() => Read(handle, processId, withControls: true), TimeSpan.FromSeconds(20));
        var window = new ScreenReading.SeenControl(title, "Window", read.WindowAutomationId, read.WindowRect, [ControlPattern.Window], true, false);
        return new ScreenSnapshot
        {
            TMs = clock.NowMs,
            SnapshotId = 0,
            FocusedApp = new FocusedApp(exe, OwnName(processId) ?? ScreenReading.AppName(windows.ProcessName(processId), description, title), title),
            FocusedField = null,
            ListState = ListState.None,
            Controls = Landmarks.Choose(window, read.Controls, null, MaxControls, MaxTextLabels),
        };
    }

    // ---- OCR fusion (screen perception plan, Week 2, 16 Dec 2026) -------------------------------

    /// <summary>The last full read: its snapshot id, window, and the clickable elements that had no name.</summary>
    private (int SnapshotId, nint Window, IReadOnlyList<ControlInfo> Unnamed)? _lastWindow;

    /// <summary>Unnamed elements before this many are kept for OCR to name.</summary>
    public const int MaxUnnamed = 200;

    /// <summary>A window is read up to this many named nodes, and this deep.</summary>
    internal const int MaxNodes = 3000, MaxDepth = 40;

    /// <summary>How many clickable elements had no name in the read that made this snapshot (0 if it is not the last full read).</summary>
    public int UnnamedCount(int snapshotId)
    {
        lock (_numbersGate) return _lastWindow is { } w && w.SnapshotId == snapshotId ? w.Unnamed.Count : 0;
    }

    /// <summary>The window the last full read was of, if it made this snapshot.</summary>
    public nint WindowOf(int snapshotId)
    {
        lock (_numbersGate) return _lastWindow is { } w && w.SnapshotId == snapshotId ? w.Window : 0;
    }

    /// <summary>
    /// Folds an OCR read of the snapshot's window into it (<see cref="PerceptionFusion.Fuse"/>) and
    /// puts the result in place of the snapshot, same id, so Part 2, Block 10 and the numbers all see
    /// one list. Null when the snapshot is gone, was not the last full read, is already fused, or
    /// the OCR was of another window.
    /// </summary>
    public (ScreenSnapshot Snapshot, PerceptionFusion.Fused Fused)? Fuse(int snapshotId, ScreenTextRead read)
    {
        if (_recent.Find(snapshotId) is not { } snapshot || snapshot.Controls.Any(c => c.Source is not null)) return null;
        IReadOnlyList<ControlInfo> unnamed;
        nint window;
        lock (_numbersGate)
        {
            if (_lastWindow is not { } w || w.SnapshotId != snapshotId || (read.Window != 0 && w.Window != read.Window)) return null;
            unnamed = w.Unnamed;
            window = w.Window;
        }
        var fused = PerceptionFusion.Fuse(snapshot.Controls, unnamed, read.Lines);
        var controls = KeepShownNumbers(window, fused.Controls);
        var result = snapshot with { Controls = controls };
        _recent.Add(result);
        if (Current.SnapshotId == snapshotId) Current = result;
        return (result, fused with { Controls = controls });
    }

    // ---- Numbers overlay (screen perception plan, Week 1, 16 Dec 2026) ---------------------------

    private readonly Lock _numbersGate = new();
    private (nint Window, IReadOnlyList<ControlInfo> Controls)? _lastRead;
    private (nint Window, IReadOnlyList<ControlInfo> Controls)? _shownNumbers;

    /// <summary>
    /// While the numbers overlay is shown, a new read keeps the numbers already on screen
    /// (<see cref="Numbering.Keep"/>) and the overlay is redrawn from it, so "click 5" always means
    /// the 5 the user sees. Another window in front hides the numbers: they belonged to the last one.
    /// </summary>
    private IReadOnlyList<ControlInfo> KeepShownNumbers(nint window, IReadOnlyList<ControlInfo> fresh)
    {
        var overlay = platform.Platform.Overlay;
        lock (_numbersGate)
        {
            if (overlay is null || !overlay.IsShown || overlay.GridShown)
            {
                _shownNumbers = null;
                _lastRead = (window, fresh);
                return fresh;
            }
            // The numbers on screen were drawn from the read before this one (the "show numbers" utterance's).
            _shownNumbers ??= _lastRead;
            if (_shownNumbers is not { } shown || shown.Window != window)
            {
                overlay.Hide();
                _shownNumbers = null;
                _lastRead = (window, fresh);
                return fresh;
            }
            var kept = Numbering.Keep(fresh, shown.Controls);
            _shownNumbers = (window, kept);
            _lastRead = (window, kept);
            // Week 2: "which one?" shows only the candidates' numbers; a new read keeps it to them.
            var numbers = Handlers.ShowNumbersHandler.Numbered(kept);
            if (overlay.Subset is { } only) numbers = [.. numbers.Where(n => only.Contains(n.Number))];
            if (numbers.Count == 0) overlay.Hide();
            else overlay.Show(numbers, overlay.Subset);
            return kept;
        }
    }

    private sealed record FieldRead(string Name, string ControlType, string ClassName, bool IsPassword, bool ReadOnly, int[] Rect)
    {
        public string? TextBefore { get; init; }
    }

    /// <summary>Characters read before the caret for the dictation formatter (focused_field.text_before).</summary>
    public const int TextBeforeChars = 120;

    /// <summary>
    /// 12 Dec 2026: up to <see cref="TextBeforeChars"/> characters before the caret, through the text
    /// pattern (Word, Notepad, browsers' text areas); for a plain edit with only the value pattern, the
    /// end of its value (the caret is usually there while dictating). Null when neither can be read.
    /// </summary>
    private static string? TextBeforeCaret(AutomationElement focused)
    {
        try
        {
            var text = focused.Patterns.Text.PatternOrDefault;
            if (text is not null)
            {
                var selection = text.GetSelection();
                if (selection.Length > 0)
                {
                    var range = selection[0].Clone();
                    range.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
                    range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -TextBeforeChars);
                    var before = range.GetText(TextBeforeChars);
                    return string.IsNullOrEmpty(before) ? null : before;
                }
            }
            var value = focused.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault;
            if (string.IsNullOrEmpty(value)) return null;
            return value.Length <= TextBeforeChars ? value : value[^TextBeforeChars..];
        }
        catch (Exception e) when (ScreenReading.NoTextToGive(e))
        {
            return null;
        }
    }

    private sealed record WindowRead(int[] WindowRect, string WindowAutomationId, FieldRead? Field, List<ScreenReading.SeenControl> Controls, List<ScreenReading.SeenControl> Unnamed);

    /// <summary>On the UIA thread: the focused element (if it is in this process) and, when asked, every control (<see cref="ReadTree"/>).</summary>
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
                Rect(focused.Properties.BoundingRectangle.ValueOrDefault))
            {
                TextBefore = focused.Properties.IsPassword.ValueOrDefault ? null : TextBeforeCaret(focused),
            };
        }

        var unnamed = new List<ScreenReading.SeenControl>();
        return new WindowRead(Rect(window.Properties.BoundingRectangle.ValueOrDefault), window.Properties.AutomationId.ValueOrDefault ?? "", field,
            withControls ? ReadTree(handle, offscreenToo: false, unnamed) : [], unnamed);
    }

    /// <summary>
    /// The window's whole tree in one cached call (TreeScope subtree), walked with each
    /// node's landmark and state. On the UIA thread. Unnamed nodes are left out (their children stay);
    /// when <paramref name="unnamed"/> is given, the unnamed on-screen ones that can be clicked go
    /// there, for OCR to name (screen perception Week 2). Names lose icon-font glyphs (<see cref="UiText.Clean"/>).
    /// </summary>
    private List<ScreenReading.SeenControl> ReadTree(nint handle, bool offscreenToo, List<ScreenReading.SeenControl>? unnamed = null)
    {
        if (platform.Platform.Host?.Read is { } read && platform.Platform.Windows.ProcessIdOf(handle) == Environment.ProcessId && read(handle) is { } own)
            return ScreenReading.Seen(own, offscreenToo, unnamed);
        var automation = platform.Uia.Automation;
        var lib = automation.PropertyLibrary;
        var element = lib.Element;
        var available = lib.PatternAvailability;
        (PropertyId Id, ControlPattern Pattern)[] patterns =
        [
            (available.IsInvokePatternAvailable, ControlPattern.Invoke),
            (available.IsTogglePatternAvailable, ControlPattern.Toggle),
            (available.IsExpandCollapsePatternAvailable, ControlPattern.ExpandCollapse),
            (available.IsValuePatternAvailable, ControlPattern.Value),
            (available.IsScrollPatternAvailable, ControlPattern.Scroll),
            (available.IsSelectionItemPatternAvailable, ControlPattern.SelectionItem),
            (available.IsWindowPatternAvailable, ControlPattern.Window),
            (available.IsRangeValuePatternAvailable, ControlPattern.RangeValue),
        ];
        var cache = new CacheRequest { TreeScope = FlaUI.Core.Definitions.TreeScope.Subtree };
        foreach (var property in new[] { element.Name, element.ControlType, element.AutomationId, element.BoundingRectangle, element.IsEnabled, element.IsOffscreen, element.IsPassword })
        {
            cache.Add(property);
        }
        foreach (var (id, _) in patterns) cache.Add(id);
        foreach (var property in new[] { lib.Toggle.ToggleState, lib.ExpandCollapse.ExpandCollapseState, lib.SelectionItem.IsSelected, lib.RangeValue.Value, lib.Value.Value })
        {
            cache.Add(property);
        }

        var controls = new List<ScreenReading.SeenControl>();
        using (cache.Activate())
        {
            var root = automation.FromHandle(handle);
            Walk(root, Landmarks.Content, -1, isRoot: true, depth: 0);
        }
        return controls;

        void Walk(AutomationElement e, string landmark, int parent, bool isRoot, int depth)
        {
            if (controls.Count >= MaxNodes || depth > MaxDepth) return;
            var name = UiText.Clean(e.Properties.Name.ValueOrDefault ?? "");
            var type = e.Properties.ControlType.ValueOrDefault.ToString();
            var automationId = e.Properties.AutomationId.ValueOrDefault ?? "";
            var here = Landmarks.Inherit(landmark, Landmarks.Starts(type, name, automationId, isRoot));
            var index = parent;
            if (!isRoot && name.Length > 0)
            {
                var has = patterns.Where(p => e.FrameworkAutomationElement.TryGetPropertyValue<bool>(p.Id, out var yes) && yes).Select(p => p.Pattern).ToList();
                bool? toggled = has.Contains(ControlPattern.Toggle) && e.FrameworkAutomationElement.TryGetPropertyValue<FlaUI.Core.Definitions.ToggleState>(lib.Toggle.ToggleState, out var ts)
                    ? ts switch { FlaUI.Core.Definitions.ToggleState.On => true, FlaUI.Core.Definitions.ToggleState.Off => false, _ => null } : null;
                bool? expanded = has.Contains(ControlPattern.ExpandCollapse) && e.FrameworkAutomationElement.TryGetPropertyValue<FlaUI.Core.Definitions.ExpandCollapseState>(lib.ExpandCollapse.ExpandCollapseState, out var es)
                    ? es switch { FlaUI.Core.Definitions.ExpandCollapseState.Expanded => true, FlaUI.Core.Definitions.ExpandCollapseState.Collapsed => false, _ => null } : null;
                bool? selected = has.Contains(ControlPattern.SelectionItem) && e.FrameworkAutomationElement.TryGetPropertyValue<bool>(lib.SelectionItem.IsSelected, out var sel) ? sel : null;
                double? range = has.Contains(ControlPattern.RangeValue) && e.FrameworkAutomationElement.TryGetPropertyValue<double>(lib.RangeValue.Value, out var rv) ? rv : null;
                string? value = has.Contains(ControlPattern.Value) && e.FrameworkAutomationElement.TryGetPropertyValue<string>(lib.Value.Value, out var v) ? v : null;
                var offscreen = e.Properties.IsOffscreen.ValueOrDefault;
                if (offscreenToo || !offscreen || type == "Text")
                {
                    controls.Add(new ScreenReading.SeenControl(name, type, automationId, Rect(e.Properties.BoundingRectangle.ValueOrDefault), has,
                        e.Properties.IsEnabled.ValueOrDefault, offscreen, here,
                        Landmarks.State(type, toggled, expanded, selected, range, value, e.Properties.IsPassword.ValueOrDefault), parent));
                    index = controls.Count - 1;
                }
            }
            else if (!isRoot && unnamed is not null && unnamed.Count < MaxUnnamed && e.Properties.IsEnabled.ValueOrDefault && !e.Properties.IsOffscreen.ValueOrDefault)
            {
                var has = patterns.Where(p => e.FrameworkAutomationElement.TryGetPropertyValue<bool>(p.Id, out var yes) && yes).Select(p => p.Pattern).ToList();
                if (has.Any(p => p is ControlPattern.Invoke or ControlPattern.Toggle or ControlPattern.SelectionItem or ControlPattern.ExpandCollapse))
                {
                    unnamed.Add(new ScreenReading.SeenControl("", type, automationId, Rect(e.Properties.BoundingRectangle.ValueOrDefault), has,
                        true, false, here, null, parent));
                }
            }
            AutomationElement[] children;
            try
            {
                children = e.CachedChildren;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return;
            }
            foreach (var child in children) Walk(child, here, index, isRoot: false, depth + 1);
        }
    }

    /// <summary>Phase 3: which of the open apps are minimised (names as <see cref="OpenApps"/> gives them).</summary>
    private IReadOnlyList<string> MinimizedApps(IReadOnlyList<TopWindow> top)
    {
        var windows = platform.Platform.Windows;
        var names = new List<string>();
        foreach (var w in top)
        {
            if (SwitchAppHandler.IsShell(w) || windows.IsOverlay(w.Handle) || !windows.IsMinimized(w.Handle)) continue;
            var name = AppOf(w);
            if (name.Length > 0 && !names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
            if (names.Count == 12) break;
        }
        return names;
    }

    /// <summary>
    /// Phase 3, ui_find: the window in front's whole tree (off-screen parts too), the controls whose
    /// names fit <paramref name="query"/> best. Gives up after <paramref name="budget"/>.
    /// </summary>
    public async Task<IReadOnlyList<ControlInfo>> FindAsync(string query, int max, TimeSpan budget, CancellationToken ct)
    {
        var handle = platform.Platform.Windows.SeenInFront();
        if (handle == 0) return [];
        try
        {
            var read = Task.Run(() => platform.Uia.Run(() => ReadTree(handle, offscreenToo: true), budget + TimeSpan.FromSeconds(2)), ct);
            var all = await read.WaitAsync(budget, ct).ConfigureAwait(false);
            return [.. all
                .Where(c => c.Enabled && (c.Patterns.Count > 0 || c.ControlType == "Text"))
                .Select(c => (Control: c, Score: Landmarks.Score(query, c.Name)))
                .Where(x => x.Score >= 0.45)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Control.Offscreen)
                .Take(max)
                .Select((x, i) => new ControlInfo($"f{i + 1}", x.Control.Name, x.Control.ControlType, x.Control.AutomationId, x.Control.Rect, x.Control.Patterns, x.Control.Enabled)
                {
                    Landmark = x.Control.Landmark,
                    State = x.Control.Offscreen ? (x.Control.State is { } s ? s + ", off screen" : "off screen") : x.Control.State,
                })];
        }
        catch (Exception e) when (e is TimeoutException or Execution.ActException or COMException or InvalidOperationException)
        {
            return [];
        }
    }

    private static int[] Rect(System.Drawing.Rectangle r) => [r.X, r.Y, r.Width, r.Height];

    // ---- Vision lane (18 Dec 2026, --gesture only): a second LiveScreenModel, on a WindowsPlatform of its own, keeps
    // the controls current for pointing. These two are used only there.

    /// <summary>
    /// Vision lane: the element at a screen point and its ancestors, innermost first, up to the top-level window
    /// (name, control type, rect): "click this" keeps a control only when this chain holds it, so a control another
    /// window covers is left out. Empty when UI Automation finds nothing there.
    /// </summary>
    public IReadOnlyList<(string Name, string ControlType, int[] Rect)> ElementsAt(int x, int y, TimeSpan wait) =>
        platform.Uia.Run(() =>
        {
            var automation = platform.Uia.Automation;
            var chain = new List<(string, string, int[])>();
            var element = automation.FromPoint(new System.Drawing.Point(x, y));
            var walker = automation.TreeWalkerFactory.GetControlViewWalker();
            var root = automation.GetDesktop();
            while (element is not null && chain.Count < 40)
            {
                try
                {
                    if (element.Equals(root)) break;
                    chain.Add((UiText.Clean(element.Properties.Name.ValueOrDefault ?? ""), element.Properties.ControlType.ValueOrDefault.ToString(),
                        Rect(element.Properties.BoundingRectangle.ValueOrDefault)));
                    element = walker.GetParent(element);
                }
                catch (Exception e) when (e is COMException or InvalidOperationException or TimeoutException)
                {
                    break;
                }
            }
            return (IReadOnlyList<(string, string, int[])>)chain;
        }, wait);

    /// <summary>
    /// Vision lane: calls <paramref name="changed"/> (on UI Automation's own threads: keep it short, no UI Automation
    /// calls) when focus moves, a window opens, or the structure of <paramref name="window"/> changes. Dispose to stop.
    /// </summary>
    public IDisposable WatchChanges(nint window, Action changed) => platform.Uia.Run(() =>
    {
        var automation = platform.Uia.Automation;
        var stops = new List<Action>();
        try
        {
            var focus = automation.RegisterFocusChangedEvent(_ => changed());
            stops.Add(() => automation.UnregisterFocusChangedEvent(focus));
            var desktop = automation.GetDesktop();
            var opened = desktop.RegisterAutomationEvent(automation.EventLibrary.Window.WindowOpenedEvent, TreeScope.Subtree, (_, _) => changed());
            stops.Add(() => desktop.FrameworkAutomationElement.UnregisterAutomationEventHandler(opened));
            if (window != 0 && automation.FromHandle(window) is { } element)
            {
                var structure = element.RegisterStructureChangedEvent(TreeScope.Subtree, (_, _, _) => changed());
                stops.Add(() => element.FrameworkAutomationElement.UnregisterStructureChangedEventHandler(structure));
            }
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or NotSupportedException or TimeoutException)
        {
            // Some windows refuse events: the caller's slower re-read still keeps the controls current.
        }
        return (IDisposable)new Unwatch(platform.Uia, stops);
    }, TimeSpan.FromSeconds(5));

    private sealed class Unwatch(UiaThread uia, List<Action> stops) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 1) return;
            try
            {
                uia.Run<bool>(() =>
                {
                    foreach (var stop in stops)
                    {
                        try
                        {
                            stop();
                        }
                        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
                        {
                        }
                    }
                    return true;
                }, TimeSpan.FromSeconds(5));
            }
            catch (Execution.ActException)
            {
            }
        }
    }

    /// <summary>"WINWORD.EXE" and "Microsoft Word", as far as this process may read them.</summary>

    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, string> _appNames = new();

    /// <summary>
    /// The apps with a visible window, front first (EnumWindows is in z-order), no repeats, at most
    /// 12: for Block 6b's prompt (10 Dec 2026). Names are cached by process id.
    /// </summary>
    private IReadOnlyList<string> OpenApps(IReadOnlyList<TopWindow> top)
    {
        var names = new List<string>();
        foreach (var w in top)
        {
            if (SwitchAppHandler.IsShell(w) || platform.Platform.Windows.IsOverlay(w.Handle)) continue;
            var name = AppOf(w);
            if (name.Length > 0 && !names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
            if (names.Count == 12) break;
        }
        return names;
    }

    /// <summary>The app a window belongs to. One ApplicationFrameHost process holds every packaged app (Calculator, Settings), so its windows are named by their titles, not by process.</summary>
    private string AppOf(TopWindow w) => OwnName(w.ProcessId) ??
        (w.ProcessName.StartsWith("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)
            ? ScreenReading.AppName(w.ProcessName, null, w.Title)
            : _appNames.GetOrAdd(w.ProcessId, pid => ScreenReading.AppName(w.ProcessName, ProcessFile(pid).Description)));

    /// <summary>This program by the name people use, and not by its file's; null for any other program.</summary>
    private string? OwnName(int processId) => processId == Environment.ProcessId ? platform.Platform.Host?.Name : null;

    /// <summary>
    /// The open windows for the planner (19 Dec 2026), front first, at most 10: the app and the title without the
    /// app's name. The window in front always comes first, whatever the z-order says.
    /// </summary>
    private IReadOnlyList<OpenWindow> OpenWindows(IReadOnlyList<TopWindow> top, nint front) =>
    [
        .. top.Where(w => w.Handle == front || !SwitchAppHandler.IsShell(w) && !platform.Platform.Windows.IsOverlay(w.Handle))
            .OrderBy(w => w.Handle == front ? 0 : 1)
            .Select(w => (Window: w, App: AppOf(w))).Where(x => x.App.Length > 0).Take(MaxOpenWindows)
            .Select(x => new OpenWindow(x.App, ScreenReading.ShortTitle(x.Window.Title, x.App)) { Minimized = platform.Platform.Windows.IsMinimized(x.Window.Handle) ? true : null, Recent = x.Window.Handle == front ? null : _history.Rank(x.Window.Handle) }),
    ];

    private readonly WindowHistory _history = new();

    public const int MaxOpenWindows = 10;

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
    /// <summary>A window that its own program has read (<see cref="HostProgram.Read"/>), as LiveScreenModel.ReadTree gives what UI Automation has read.</summary>
    public static List<SeenControl> Seen(HostControl window, bool offscreenToo, List<SeenControl>? unnamed = null)
    {
        var controls = new List<SeenControl>();
        Walk(window, Landmarks.Content, -1, isRoot: true);
        return controls;

        void Walk(HostControl c, string landmark, int parent, bool isRoot)
        {
            var name = UiText.Clean(c.Name);
            var here = Landmarks.Inherit(landmark, Landmarks.Starts(c.ControlType, name, c.AutomationId, isRoot));
            var index = parent;
            if (!isRoot && name.Length > 0)
            {
                if (offscreenToo || !c.Offscreen || c.ControlType == "Text")
                {
                    controls.Add(new SeenControl(name, c.ControlType, c.AutomationId, c.Rect, c.Patterns, c.Enabled, c.Offscreen, here,
                        Landmarks.State(c.ControlType, c.Toggled, c.Expanded, c.Selected, c.Range, c.Value, c.IsPassword), parent));
                    index = controls.Count - 1;
                }
            }
            else if (!isRoot && unnamed is not null && unnamed.Count < LiveScreenModel.MaxUnnamed && c.Enabled && !c.Offscreen
                && c.Patterns.Any(p => p is ControlPattern.Invoke or ControlPattern.Toggle or ControlPattern.SelectionItem or ControlPattern.ExpandCollapse))
            {
                unnamed.Add(new SeenControl("", c.ControlType, c.AutomationId, c.Rect, c.Patterns, true, false, here, null, parent));
            }
            foreach (var child in c.Children) Walk(child, here, index, isRoot: false);
        }
    }

    /// <summary>A control as read: rect is [x, y, width, height].</summary>
    /// <param name="Landmark">Phase 3 (detailed reads only): title_bar, menu, navigation, content or dialog.</param>
    /// <param name="State">Phase 3 (detailed reads only): checked, unchecked, value=..., expanded, collapsed, selected.</param>
    public sealed record SeenControl(string Name, string ControlType, string AutomationId, int[] Rect, IReadOnlyList<ControlPattern> Patterns, bool Enabled, bool Offscreen,
        string? Landmark = null, string? State = null, int Parent = -1);

    /// <summary>
    /// One read of the screen. FlaUI makes a Win32Exception of some of an app's own failures (E_UNEXPECTED, while a page loads): that is the screen changing
    /// while it was read, as when an element has gone, so whoever asked reads it once more. It used to end the command (28 Dec 2026).
    /// </summary>
    public static T Whole<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception e) when (e is Win32Exception or COMException) // COM: its process has ended or hangs, and UiaThread.Map doesn't know the code
        {
            throw Execution.ActException.TargetGone("the window could not be read", e);
        }
    }

    /// <summary>
    /// The best read there is. Something was gone meanwhile: once more. An app that doesn't answer in time is not asked for everything a second time, as
    /// that takes seconds: only for the focused field, and when that fails too there is what is known without the app.
    /// </summary>
    /// <param name="whole">Null: only the focus is wanted.</param>
    public static T Safely<T>(Func<T>? whole, Func<T> focus, Func<T> unread, Action<string>? log = null)
    {
        for (var tries = 0; whole is not null && tries < 2; tries++)
        {
            try
            {
                return whole();
            }
            catch (Execution.ActException e)
            {
                if (e.Error == ActionErrors.TargetGone && tries == 0) continue;
                log?.Invoke($"Block 12: the window could not be read ({e.Message}); the focused app and field only");
                break;
            }
        }
        try
        {
            return focus();
        }
        catch (Execution.ActException e)
        {
            log?.Invoke($"Block 12: the app in front doesn't answer ({e.Message}); only what Windows knows");
            return unread();
        }
    }

    /// <summary>An app that can't give the text before the caret says so in many ways; none of them is a failed read of the screen.</summary>
    public static bool NoTextToGive(Exception e) =>
        e is COMException or Win32Exception or InvalidOperationException or NotSupportedException or ArgumentException or TimeoutException;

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

    /// <summary>A window title without the app's name at its end ("Letter.docx - Word" -> "Letter.docx"), at most 40 characters; "" when the name is all there is.</summary>
    public static string ShortTitle(string title, string app)
    {
        var text = title.Trim();
        if (TitleApp(text) is { } last && last.Length < text.Length && (last.Contains(app, StringComparison.OrdinalIgnoreCase) || app.Contains(last, StringComparison.OrdinalIgnoreCase)))
            text = text[..^last.Length].TrimEnd(' ', '-', '|', '\u2014', '\u2013');
        if (text.Equals(app, StringComparison.OrdinalIgnoreCase)) return "";
        return text.Length <= 40 ? text : text[..39].TrimEnd() + "\u2026";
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
            .Select((c, i) => new ControlInfo($"c{i + 1}", c.Name, c.ControlType, c.AutomationId, c.Rect, c.Patterns, c.Enabled) { Landmark = c.Landmark, State = c.State })
            .ToList();
        return chosen;
    }

    private static (double X, double Y) Centre(int[] r) => (r[0] + (r[2] / 2.0), r[1] + (r[3] / 2.0));

    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
}

/// <summary>
/// Phase 3 (10 Dec 2026): the landmark a control is in, its state in words, and
/// the merging of a web page's per-word text nodes. No UI Automation here, so it can be tested.
/// </summary>
public static class Landmarks
{
    public const string TitleBar = "title_bar";
    public const string Menu = "menu";
    public const string Navigation = "navigation";
    public const string Content = "content";
    public const string Dialog = "dialog";

    /// <summary>
    /// The landmark a node starts, or null when it stays in its parent's. A window inside the
    /// window is a dialog; menus, menu bars, toolbars and ribbons are menu; trees, tab strips and
    /// panes called navigation are navigation.
    /// </summary>
    public static string? Starts(string controlType, string name, string automationId, bool isRoot)
    {
        if (isRoot) return Content;
        var label = (name + " " + automationId).ToLowerInvariant();
        return controlType switch
        {
            "TitleBar" => TitleBar,
            "Window" => Dialog,
            "MenuBar" or "Menu" or "ToolBar" => Menu,
            "Tree" or "Tab" => Navigation,
            _ when label.Contains("ribbon", StringComparison.Ordinal) || label.Contains("toolbar", StringComparison.Ordinal) => Menu,
            _ when controlType is "Pane" or "Group" or "List" or "Custom"
                && (label.Contains("navigation", StringComparison.Ordinal) || label.Contains("navpane", StringComparison.Ordinal)
                    || label.Contains("sidebar", StringComparison.Ordinal) || label.Contains("folder pane", StringComparison.Ordinal)) => Navigation,
            _ => null,
        };
    }

    /// <summary>The landmark of a child: a dialog stays a dialog; otherwise what the child starts, else its parent's.</summary>
    public static string Inherit(string parent, string? starts) => parent == Dialog ? Dialog : starts ?? parent;

    /// <summary>
    /// The state worth telling the model, or null: toggle on/off, expanded/collapsed (not leaves),
    /// selected, a slider's value, a short value of a combo box or a one-line edit (never a
    /// password, never a document's text).
    /// </summary>
    public static string? State(string controlType, bool? toggled, bool? expanded, bool? selected, double? range, string? value, bool isPassword)
    {
        var parts = new List<string>();
        if (toggled is { } t) parts.Add(t ? "checked" : "unchecked");
        if (expanded is { } e) parts.Add(e ? "expanded" : "collapsed");
        if (selected == true) parts.Add("selected");
        if (range is { } r) parts.Add($"value={Math.Round(r, 1).ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        else if (!isPassword && controlType is "Edit" or "ComboBox" or "Spinner" && value is { Length: > 0 and <= 40 } v && !v.Contains('\n'))
            parts.Add($"value=\"{v}\"");
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// <summary>
    /// Runs of text nodes with the same parent and landmark become one (Chromium gives a node per
    /// word or link run): "Turn on", "night", "light" -> "Turn on night light". At most 80 characters.
    /// </summary>
    public static List<ScreenReading.SeenControl> MergeText(IReadOnlyList<ScreenReading.SeenControl> controls)
    {
        var result = new List<ScreenReading.SeenControl>();
        foreach (var c in controls)
        {
            if (c.ControlType == "Text" && c.Patterns.Count == 0 && result.Count > 0 && result[^1] is { ControlType: "Text" } last
                && last.Patterns.Count == 0 && last.Parent == c.Parent && last.Parent >= 0 && last.Landmark == c.Landmark && last.Offscreen == c.Offscreen
                && last.Name.Length + c.Name.Length < 80)
            {
                result[^1] = last with { Name = last.Name + " " + c.Name.Trim() };
                continue;
            }
            result.Add(c);
        }
        return result;
    }

    /// <summary>
    /// The controls for a snapshot: the actionable controls as <see cref="ScreenReading.Choose"/>
    /// picks them, plus up to <paramref name="maxText"/> named text labels (merged). First no two alike
    /// (same name, type and landmark), then the others with a name that is there already, a "Delete" in
    /// every row: each has a number of its own (25 Dec 2026). They come last, so that a name means the
    /// nearest one, and what the language model is told stays as short as it was.
    /// </summary>
    public static IReadOnlyList<ControlInfo> Choose(ScreenReading.SeenControl window, IReadOnlyList<ScreenReading.SeenControl> seen, int[]? focus, int max, int maxText)
    {
        var merged = MergeText(seen);
        var labels = merged.Where(c => c.ControlType == "Text" && c.Patterns.Count == 0 && !c.Offscreen && c.Name.Trim().Length > 1 && c.Rect is [_, _, > 0, > 0])
            .Take(maxText)
            .Select(c => c with { Patterns = [], Enabled = true });
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var actionable = ScreenReading.Choose(window, merged, focus, max);
        var result = new List<ControlInfo>();
        var more = new List<ControlInfo>();
        foreach (var c in actionable)
        {
            if (result.FindIndex(r => PressedTheSame(r, c)) is >= 0 and var there)
            {
                if (WaysToPress(c) > WaysToPress(result[there])) result[there] = c with { Id = result[there].Id };
                continue;
            }
            if (unique.Add($"{c.Name}|{c.ControlType}|{c.Landmark}")) result.Add(c with { Id = $"c{result.Count + 1}" });
            else more.Add(c);
        }
        foreach (var c in labels)
        {
            // 28 Dec 2026: a browser reports a link and, inside it, its words as a label of the same name; "click pricing"
            // then asked "Which Pricing? There are 2". The words of a control that is listed are not listed again.
            var (x, y) = ScreenRect.Centre(c.Rect);
            if (result.Any(r => string.Equals(r.Name.Trim(), c.Name.Trim(), StringComparison.OrdinalIgnoreCase) && ScreenRect.Contains(r.Rect, x, y))) continue;
            if (unique.Add($"{c.Name}|{c.ControlType}|{c.Landmark}"))
                result.Add(new ControlInfo($"c{result.Count + 1}", c.Name, c.ControlType, c.AutomationId, c.Rect, [], true) { Landmark = c.Landmark, State = c.State });
        }
        foreach (var c in more)
        {
            // Some apps have the same thing twice at the same place: one number is enough there.
            if (!result.Any(r => r.Patterns.Count > 0 && r.ControlType == c.ControlType && r.Name.Equals(c.Name, StringComparison.OrdinalIgnoreCase) && SameName.IsThere(r.Rect, c.Rect)))
                result.Add(c with { Id = $"c{result.Count + 1}" });
        }
        return result;
    }

    /// <summary>
    /// 28 Dec 2026: one thing on the screen that Windows lists as two types. The menus of the new Notepad are each a menu
    /// item with a button of the same name in the same spot, so "click file" asked "Which File? There are 2". Two things
    /// to press, or two boxes to write in (a combo box and its edit box); a box and a button there stay two.
    /// </summary>
    private static bool PressedTheSame(ControlInfo a, ControlInfo b) =>
        string.Equals(a.Name.Trim(), b.Name.Trim(), StringComparison.OrdinalIgnoreCase)
        && (WaysToPress(a) > 0 && WaysToPress(b) > 0 && IsBox(a) == IsBox(b) || IsBox(a) && IsBox(b))
        && ScreenRect.IsUsable(a.Rect) && ScreenRect.IsUsable(b.Rect) && SameName.IsThere(a.Rect, b.Rect);

    private static bool IsBox(ControlInfo c) => c.ControlType is "Edit" or "ComboBox";

    /// <summary>Of two that are one, the one that can do more is kept: pressing or switching it comes before opening or selecting it.</summary>
    private static int WaysToPress(ControlInfo c) => c.Patterns.Sum(p => p switch
    {
        ControlPattern.Invoke or ControlPattern.Toggle => 2,
        ControlPattern.ExpandCollapse or ControlPattern.SelectionItem => 1,
        _ => 0,
    });

    /// <summary>ui_find's scoring: the share of the query's words found in the name (any order), whole name first.</summary>
    public static double Score(string query, string name)
    {
        static string[] Words(string s) => s.ToLowerInvariant().Split([' ', '-', '_', ',', '.', '&', '/', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
        var q = Words(query);
        var n = Words(name);
        if (q.Length == 0 || n.Length == 0) return 0;
        if (string.Join(' ', q) == string.Join(' ', n)) return 1;
        var hits = q.Count(w => n.Any(x => x == w || (w.Length > 3 && x.StartsWith(w, StringComparison.Ordinal))));
        return 0.9 * hits / q.Length;
    }
}
