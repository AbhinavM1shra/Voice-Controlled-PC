using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Act.Resolve;
using Assistant.Contracts;

namespace Assistant.Act.Handlers;

/// <summary>
/// press_keys (2026-12-09, review issue 5; CONTRACT-CHANGES.md): args.keys pressed together as
/// one chord of marked input, modifiers first ("ctrl", "s" is Ctrl+S). Block 9 has already asked
/// about the risky ones (Alt+F4, Ctrl+Enter, Delete, ...). Not verifiable, no undo. An unknown or
/// missing key name is not_supported, and nothing is pressed.
/// </summary>
public sealed class PressKeysHandler(ActPlatform platform) : OsHandler(platform)
{
    protected override ActOutcome? Refuse(ActContext context) =>
        Keys(context) is null ? ActOutcome.NotSupported(IntentAction.PressKeys) : null;

    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        // Ctrl+C or Ctrl+V right after a pasted dictation: the clipboard must be the user's own again first.
        if (Keys(context)!.Value.Chord.Contains(Key.Ctrl) && Platform.Insertion is { } insertion) await insertion.SettledAsync().ConfigureAwait(false);
        return await PressAsync(context, cancel).ConfigureAwait(false);
    }

    private Task<ActOutcome> PressAsync(ActContext context, CancellationToken cancel)
    {
        var (names, chord) = Keys(context)!.Value;
        // args.times (10 Dec 2026): "volume up 25 times" is one chord held, its last key tapped; 1 to 50.
        var times = context.Intent.Args["times"] is JsonValue t && t.TryGetValue<int>(out var n) ? Math.Clamp(n, 1, MaxTimes) : 1;
        if (times > 1)
        {
            var pressed = Platform.Input.Repeat(times, cancel, chord);
            return Task.FromResult(ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.KeysPressed, ("keys", $"{KeyWireNames.Display(names)} x{pressed}"))));
        }
        // Phase 4: a chord that opens a tab or a window can be checked: the window in front, its title or the windows change.
        var chordName = string.Join('+', names);
        // 18 Dec 2026 (goal bench, recipes): in File Explorer Ctrl+Shift+N makes a new folder, not a
        // window; checking for a window failed every "new folder". There it is read like any chord.
        if (chordName == "ctrl+shift+n" && InExplorer()) context.CheckState = Platform.CheckKeys ? Look() : null;
        else if (chordName == "win+d") context.CheckState = Desktop();
        else if (Opens.Contains(chordName) || MustOpen(context.Intent)) context.CheckState = Seen(chordName);
        else if (Platform.CheckKeys) context.CheckState = Look();
        Platform.Input.Press(chord);
        return Task.FromResult(ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.KeysPressed, ("keys", KeyWireNames.Display(names)))));
    }

    private bool InExplorer()
    {
        var front = Windows.Foreground();
        var window = Windows.TopLevelWindows().FirstOrDefault(w => w.Handle == front);
        return window is not null && (window.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)
            || window.ClassName is "CabinetWClass" or "ExploreWClass");
    }

    /// <summary>
    /// args.opens true (29 Dec 2026): what comes next is typed into the window these keys bring up (the search of Windows, Excel's
    /// "Go To"). If none comes, the plan ends here, and nothing is typed into the window that was in front.
    /// </summary>
    public const string OpensArg = "opens";

    private static bool MustOpen(Intent intent) => intent.Args[OpensArg] is JsonValue v && v.TryGetValue<bool>(out var opens) && opens;

    /// <summary>Chords that open a tab or a window: their result shows on screen. Other keys cannot be checked here.</summary>
    public static IReadOnlySet<string> Opens { get; } = new HashSet<string>(StringComparer.Ordinal) { "ctrl+t", "ctrl+n", "ctrl+shift+t", "ctrl+shift+n" };

    private sealed record ScreenSeen(nint Front, string Title, int Windows, string Chord = "");

    private ScreenSeen Seen(string chord = "")
    {
        var front = Windows.Foreground();
        var all = Windows.TopLevelWindows();
        return new ScreenSeen(front, all.FirstOrDefault(w => w.Handle == front)?.Title ?? "", all.Count, chord);
    }

    /// <summary>19 Dec 2026: Win+D puts every window away, or brings them back: another window is in front, or a different number of them shows.</summary>
    private sealed record DesktopSeen(nint Front, int Showing);

    private DesktopSeen Desktop() => new(Windows.Foreground(), Windows.TopLevelWindows().Count(w => !Windows.IsMinimized(w.Handle)));

    /// <summary>Phase 1 (act.check_keys): what any chord can change that can be read back.</summary>
    private sealed record KeysSeen(nint Front, string Title, int Windows, string Focus, string? Value, uint Clipboard);

    private KeysSeen Look()
    {
        var front = Windows.Foreground();
        var all = Windows.TopLevelWindows();
        var focused = FocusedOrNull();
        string focus;
        string? value = null;
        try
        {
            focus = focused is null ? "" : $"{focused.ControlType}:{focused.Name}";
            if (focused is not null && !focused.IsPassword) value = TypeTextHandler.ReadValue(focused);
        }
        catch (ActException)
        {
            focus = "";
        }
        return new KeysSeen(front, all.FirstOrDefault(w => w.Handle == front)?.Title ?? "", all.Count, focus, value, Windows.ClipboardSequence());
    }

    protected override async Task<PostCheck?> CheckAsync(ActContext context, CancellationToken cancel)
    {
        if (context.CheckState is KeysSeen seen)
        {
            // Never a failure: many chords change nothing that can be read (Ctrl+S on a saved file).
            if (await WaitForAsync(() => Look() != seen, Timings.ChangeWait * 2, cancel).ConfigureAwait(false)) return PostCheck.Pass;
            context.Note("no change seen in the window, focus, value or clipboard");
            return null;
        }
        if (context.CheckState is DesktopSeen desk)
        {
            if (await WaitForAsync(() => Desktop() != desk, Timings.ChangeWait * 2, cancel).ConfigureAwait(false)) return PostCheck.Pass;
            return desk.Showing == 0 ? null : PostCheck.Fail("the windows did not change"); // nothing was open: nothing to see
        }
        if (context.CheckState is not ScreenSeen before) return null;
        var changed = await WaitForAsync(() => Seen(before.Chord) != before, Timings.ChangeWait * 2, cancel).ConfigureAwait(false);
        if (changed) return PostCheck.Pass;
        // 16 and 17 Dec 2026 (log and live run: Ctrl+T on Chrome's "New Tab" failed the check three times, and
        // stopped a plan): a new tab opened from a new tab has the same title and window, and so has a new window
        // opened from an untitled one, so nothing here can tell. Unchecked, not a failure.
        if ((before.Chord == "ctrl+t" && LooksLikeNewTab(before.Title)) || LooksNew(before.Title))
        {
            context.Note(before.Chord == "ctrl+t" ? "a new tab looks just like this one: not checked" : "a new window looks just like this one: not checked");
            return null;
        }
        return PostCheck.Fail("no new tab or window appeared");
    }

    /// <summary>A title a new tab or window has anyway: an empty tab's, or "Untitled - Notepad".</summary>
    private static bool LooksNew(string title) =>
        LooksLikeNewTab(title) || title.StartsWith("New InPrivate", StringComparison.OrdinalIgnoreCase)
        || title.StartsWith("New Incognito", StringComparison.OrdinalIgnoreCase) || title.StartsWith("Untitled", StringComparison.OrdinalIgnoreCase);

    /// <summary>The title of a browser's empty new tab (Chrome "New Tab", Edge "New tab", private and incognito ones).</summary>
    public static bool LooksLikeNewTab(string title) =>
        title.StartsWith("New Tab", StringComparison.OrdinalIgnoreCase) || title.StartsWith("New Incognito Tab", StringComparison.OrdinalIgnoreCase)
        || title.StartsWith("New InPrivate tab", StringComparison.OrdinalIgnoreCase) || title.StartsWith("InPrivate", StringComparison.OrdinalIgnoreCase);

    /// <summary>The most taps of one press_keys (args.times).</summary>
    public const int MaxTimes = 50;

    /// <summary>The wire names, modifiers first, and the chord; null if any name is unknown.</summary>
    public static (IReadOnlyList<string> Names, Key[] Chord)? Keys(ActContext context)
    {
        if (context.Intent.Args["keys"] is not JsonArray array || array.Count == 0) return null;
        var names = new List<string>();
        foreach (var node in array)
        {
            if (node is not JsonValue value || !value.TryGetValue<string>(out var name) || !KeyWireNames.IsKnown(name)) return null;
            names.Add(name);
        }
        var ordered = names.Where(KeyWireNames.Modifiers.Contains).OrderBy(n => KeyWireNames.Modifiers.ToList().IndexOf(n))
            .Concat(names.Where(n => !KeyWireNames.Modifiers.Contains(n)))
            .ToList();
        return (ordered, [.. ordered.Select(ToKey)]);
    }

    private static Key ToKey(string name) => name switch
    {
        "ctrl" => Key.Ctrl,
        "alt" => Key.Alt,
        "shift" => Key.Shift,
        "win" => Key.Win,
        "enter" => Key.Enter,
        "escape" => Key.Escape,
        "tab" => Key.Tab,
        "space" => Key.Space,
        "backspace" => Key.Backspace,
        "delete" => Key.Delete,
        "insert" => Key.Insert,
        "home" => Key.Home,
        "end" => Key.End,
        "page_up" => Key.PageUp,
        "page_down" => Key.PageDown,
        "caps_lock" => Key.CapsLock,
        "volume_up" => Key.VolumeUp,
        "volume_down" => Key.VolumeDown,
        "volume_mute" => Key.VolumeMute,
        "play_pause" => Key.MediaPlayPause,
        "next_track" => Key.MediaNext,
        "previous_track" => Key.MediaPrevious,
        "brightness_up" => Key.BrightnessUp,
        "brightness_down" => Key.BrightnessDown,
        "plus" => Key.Plus,
        "minus" => Key.Minus,
        "period" => Key.Period,
        "comma" => Key.Comma,
        "slash" => Key.Slash,
        "equals" => Key.EqualSign,
        "print_screen" => Key.PrintScreen,
        "up" => Key.Up,
        "down" => Key.Down,
        "left" => Key.Left,
        "right" => Key.Right,
        _ when name.Length == 1 && char.IsDigit(name[0]) => Enum.Parse<Key>("D" + name),
        _ when name.Length == 1 => Enum.Parse<Key>(name.ToUpperInvariant()),
        _ => Enum.Parse<Key>(name.ToUpperInvariant()), // f1..f12
    };
}

/// <summary>
/// show_numbers (2026-12-09, review issue 5): args.state on draws number N on control "cN" of the
/// current snapshot (the numbering "click N" uses); off hides them. Needs
/// <see cref="ActPlatform.Overlay"/>: without one (none is built yet) it is not_supported, while
/// "click N" still works against the same numbering. No pre-flight: it acts on no app.
/// </summary>
public sealed class ShowNumbersHandler(ActPlatform platform) : OsHandler(platform, preFlight: false)
{
    protected override ActOutcome? Refuse(ActContext context) =>
        Platform.Overlay is null ? ActOutcome.NotSupported(IntentAction.ShowNumbers) : null;

    protected override Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var overlay = Platform.Overlay!;
        context.KeepTyped(context.LastTyped); // drawing numbers types nothing
        if (context.Arg("state") == "off")
        {
            Platform.Grid?.Stop();
            if (!overlay.IsShown) return Task.FromResult(ActOutcome.Already(ExecMethod.Internal, Say.Of(SayKeys.NumbersHidden), "off"));
            overlay.Hide();
            return Task.FromResult(ActOutcome.Done(ExecMethod.Internal, Say.Of(SayKeys.NumbersHidden)) with { StateBefore = "on", StateAfter = "off" });
        }
        if (context.Arg("style") == "grid") return Task.FromResult(ShowGrid(context, overlay));
        Platform.Grid?.Stop();
        var numbers = Numbered(context.Screen);
        overlay.Show(numbers);
        return Task.FromResult(ActOutcome.Done(ExecMethod.Internal, Say.Of(SayKeys.NumbersShown, ("count", numbers.Count))) with
        {
            StateAfter = "on",
            Undo = Undo.Of(IntentAction.ShowNumbers, ("state", "off")),
        });
    }

    /// <summary>Week 3: the mouse grid over the visible part of the window in front.</summary>
    private ActOutcome ShowGrid(ActContext context, INumberOverlay overlay)
    {
        if (Platform.Grid is not { } grid || Platform.Pointer is not { } pointer) return ActOutcome.NotSupported(IntentAction.ShowNumbers);
        var window = Windows.Foreground();
        if (window == 0 || pointer.VisibleRect(window) is not { } area || !ScreenRect.IsUsable(area))
        {
            return ActOutcome.Failed(ActionErrors.TargetGone, Say.Name(SayKeys.FailedTargetGone, context.TargetName));
        }
        overlay.ShowGrid(grid.Start(window, area));
        return ActOutcome.Done(ExecMethod.Internal, Say.Of(SayKeys.GridShown)) with
        {
            StateAfter = "grid",
            Undo = Undo.Of(IntentAction.ShowNumbers, ("state", "off")),
        };
    }

    /// <summary>Each control "cN" of the snapshot with its number N and rect.</summary>
    public static IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> Numbered(ScreenSnapshot? screen) => Numbered(screen?.Controls ?? []);

    /// <summary>
    /// Each control "cN" with its number N and rect. The window itself (c1, the first control) is not
    /// drawn (16 Dec 2026): a "1" on the window's edge reads as a stray label next to the real ones.
    /// </summary>
    public static IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> Numbered(IReadOnlyList<ControlInfo> controls)
    {
        var numbered = new List<(int, IReadOnlyList<int>)>();
        foreach (var control in controls)
        {
            if (control.AutomationId == PerceptionFusion.InsideId) continue; // found by its words only
            if (control.Id.StartsWith('c') && int.TryParse(control.Id.AsSpan(1), out var number) && !(number == 1 && control.ControlType == "Window"))
            {
                numbered.Add((number, control.Rect));
            }
        }
        return numbered;
    }
}

/// <summary>
/// Base for maximize_window and restore_window (2026-12-09, review issue 5): WindowPattern first,
/// then the Win32 call, each verified within ChangeWait by what Windows reports.
/// </summary>
public abstract class WindowStateHandler(ActPlatform platform) : OsHandler(platform)
{
    protected async Task<(bool Done, ExecMethod Method)> SetAsync(
        ActContext context, IUiElement element, WindowVisual state, Func<bool> reached, Action win32, CancellationToken cancel)
    {
        var method = ExecMethod.Win32;
        var done = false;
        if (element.WindowState is not null)
        {
            method = ExecMethod.UiAutomation;
            element.SetWindowState(state);
            using (context.Verifying())
            {
                done = await WaitForAsync(reached, Timings.ChangeWait, cancel).ConfigureAwait(false);
            }
        }
        if (!done)
        {
            if (method == ExecMethod.UiAutomation) context.Note($"WindowPattern did not make it {state}: using ShowWindow");
            method = ExecMethod.Win32;
            win32();
            using (context.Verifying())
            {
                done = await WaitForAsync(reached, Timings.ChangeWait, cancel).ConfigureAwait(false);
            }
        }
        return (done, method);
    }

    protected static string StateOf(IWindowManager windows, nint handle) =>
        windows.IsMinimized(handle) ? "minimized" : windows.IsMaximized(handle) ? "maximized" : "normal";
}

/// <summary>maximize_window: maximised, verified by IsZoomed. Undo = restore_window.</summary>
public sealed class MaximizeHandler(ActPlatform platform) : WindowStateHandler(platform)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var (element, failure) = await TargetAsync(context, cancel, TargetKind.Window).ConfigureAwait(false);
        if (failure is not null) return failure;
        var handle = element!.WindowHandle is not 0 and var h ? h : Windows.Foreground();
        var app = AppLabel(context, handle);
        var undo = Undo.Of(IntentAction.RestoreWindow);
        var before = StateOf(Windows, handle);
        if (before == "maximized") return ActOutcome.Already(ExecMethod.Win32, Say.App(SayKeys.WindowMaximized, app), before) with { Undo = undo };

        var (done, method) = await SetAsync(context, element, WindowVisual.Maximized, () => Windows.IsMaximized(handle), () => Windows.Maximize(handle), cancel).ConfigureAwait(false);
        if (!done) return NotChanged(context, method, before, before);
        return ActOutcome.Done(method, Say.App(SayKeys.WindowMaximized, app), verified: true) with
        {
            StateBefore = before,
            StateAfter = "maximized",
            Undo = undo,
        };
    }
}

/// <summary>
/// restore_window: back to the normal size from maximised (or minimised), verified when Windows
/// reports neither. Already normal: already. Undo = maximize_window (or minimize_window).
/// </summary>
public sealed class RestoreWindowHandler(ActPlatform platform) : WindowStateHandler(platform)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var (element, failure) = await TargetAsync(context, cancel, TargetKind.Window).ConfigureAwait(false);
        if (failure is not null) return failure;
        var handle = element!.WindowHandle is not 0 and var h ? h : Windows.Foreground();
        var app = AppLabel(context, handle);
        var before = StateOf(Windows, handle);
        if (before == "normal") return ActOutcome.Already(ExecMethod.Win32, Say.App(SayKeys.WindowRestored, app), before);

        var (done, method) = await SetAsync(context, element, WindowVisual.Normal,
            () => StateOf(Windows, handle) == "normal", () => Windows.Restore(handle), cancel).ConfigureAwait(false);
        if (!done) return NotChanged(context, method, before, before);
        return ActOutcome.Done(method, Say.App(SayKeys.WindowRestored, app), verified: true) with
        {
            StateBefore = before,
            StateAfter = "normal",
            Undo = Undo.Of(before == "maximized" ? IntentAction.MaximizeWindow : IntentAction.MinimizeWindow),
        };
    }
}
