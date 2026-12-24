using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Contracts;

namespace Assistant.Act.Resolve;

/// <summary>
/// Checks before every OS action except open_app and switch_app. A failed check returns at once
/// (blocked; failed for not_enabled) and no OS call is made.
/// </summary>
public sealed class PreFlight(ActPlatform platform)
{
    /// <summary>focus_changed, elevated_window, keys_held, terminal_enter. Null: all passed.</summary>
    public async Task<ActOutcome?> CheckAsync(ActContext context, CancellationToken cancel)
    {
        var windows = platform.Windows;
        var foreground = windows.Foreground();

        // A hidden foreground window (an app that hides on close, such as Copilot; FrontWindows):
        // the screen was read from the window the user sees. When that window is the intent's app,
        // make it the active window now, as Windows would have, so the target lookup, the keys and
        // the checks below all go to it. Any other app stays as it is: focus_changed below.
        // A word that the panel changes stays in the window where it was selected: no other one is brought up for it, or typed in.
        var only = TypeTextHandler.WindowOfFix(context.Intent);
        if (only is null && FrontWindows.ForegroundIsHidden(windows) && windows.SeenInFront() is var seen and not 0
            && Expected(context) is { } wanted && SameProcess(windows.ProcessName(windows.ProcessIdOf(seen)), wanted.Process))
        {
            var hidden = windows.ProcessName(windows.ProcessIdOf(foreground));
            var front = windows.BringToFront(seen);
            context.Note($"the active window was hidden ({(hidden.Length > 0 ? hidden : "unknown")}): {(front ? "brought" : "could not bring")} {wanted.Name}, the window in view, to the front");
            foreground = windows.Foreground();
        }

        var processId = foreground == 0 ? 0 : windows.ProcessIdOf(foreground);
        var process = processId == 0 ? "" : windows.ProcessName(processId);
        // 16 Dec 2026 (log, "minimize window" right after "open chrome"): mid-switch, Windows names
        // no window in front for a moment, and the step was blocked as "  is in front". Wait for one.
        if (process.Length == 0)
        {
            await Waits.UntilAsync(() =>
            {
                foreground = windows.Foreground();
                processId = foreground == 0 ? 0 : windows.ProcessIdOf(foreground);
                process = processId == 0 ? "" : windows.ProcessName(processId);
                return process.Length > 0;
            }, platform.Timings.ChangeWait, platform.Timings.Poll, cancel).ConfigureAwait(false);
        }

        var insertion = context.Intent.Action == IntentAction.TypeText ? platform.Insertion : null;
        // 20 Dec 2026: dictation goes where the user was when they spoke. Another window in front now
        // (a pop-up, a notification) is left for the one they spoke at; if that fails, nothing is typed.
        if (only is null && insertion is { ReturnToApp: true } && WindowToReturnTo(context, foreground, process) is var start && start != 0)
        {
            var back = windows.BringToFront(start);
            context.Note(back ? $"brought back the window the words were for ({process} had come in front)" : "could not bring back the window the words were for");
            if (!back) return ActOutcome.Blocked(ActionErrors.FocusChanged, Say.App(SayKeys.BlockedFocusChanged, Expected(context)?.Name ?? process));
            foreground = start;
            processId = windows.ProcessIdOf(foreground);
            process = windows.ProcessName(processId);
        }

        // 20 Dec 2026: the desktop and the taskbar take no text; the words go on the clipboard instead.
        if (insertion is { CheckTarget: true } && context.Arg("text") is { Length: > 0 } words
            && TextInsertion.IsShell(foreground, process, windows.ClassName(foreground), windows.FocusedClass()))
        {
            var kept = context.Screen?.FocusedField?.IsPassword != true && insertion.Keep(words);
            context.Note($"no text field: {(foreground == 0 ? "no window" : windows.ClassName(foreground))} is in front{(kept ? "; the text is on the clipboard" : "")}");
            return ActOutcome.Blocked(ActionErrors.TargetGone, kept ? Say.Of(SayKeys.TypedToClipboard, ("chars", words.Length)) : Say.Name(SayKeys.FailedTargetGone, "a text field"));
        }

        // focus_changed: the app in front must be the one the intent is for (ActContext.ExpectedApp:
        // the app an earlier step of the same utterance brought up, else the app of the intent's own
        // snapshot even after newer screen reads, else the screen Block 9 asked on). Otherwise the
        // target would be looked up by name, or the text typed, in whatever app is in front: a
        // command queued behind typing, or a "yes", after the user moved to another app.
        if (only is { } window)
        {
            if (window != 0 && foreground != window)
            {
                context.Note($"focus_changed: {process} is in front, and the word is in another window");
                return ActOutcome.Blocked(ActionErrors.FocusChanged, Say.App(SayKeys.BlockedFocusChanged, process));
            }
        }
        else if (Expected(context) is { } expected)
        {
            if (!SameProcess(process, expected.Process))
            {
                context.Note($"focus_changed: {process} is in front, the intent was for {expected.Process}");
                return ActOutcome.Blocked(ActionErrors.FocusChanged, Say.App(SayKeys.BlockedFocusChanged, expected.Name));
            }
        }
        else
        {
            var latest = context.Screen is null ? "none" : context.Screen.SnapshotId.ToString();
            context.Note($"focus_changed check skipped: no screen names the app for intent snapshot {context.Intent.SnapshotId}, latest snapshot {latest}");
        }

        // elevated_window: SendInput into an admin window fails silently, so never try.
        if (processId != 0 && !windows.SelfIsElevated && windows.IsElevated(processId))
        {
            var app = context.Snapshot?.FocusedApp.Name is { Length: > 0 } name ? name : process;
            return ActOutcome.Blocked(ActionErrors.ElevatedWindow, Say.App(SayKeys.BlockedElevatedWindow, app));
        }

        // keys_held: a held Ctrl turns typing into shortcuts.
        IReadOnlyList<string> held = [];
        var released = await Waits.UntilAsync(
            () => (held = platform.Input.HeldModifiers()).Count == 0,
            insertion?.KeysHeldWait ?? platform.Timings.KeysHeldWait, TimeSpan.FromMilliseconds(Math.Min(30, platform.Timings.Poll.TotalMilliseconds)), cancel)
            .ConfigureAwait(false);
        if (!released)
        {
            var keys = new JsonArray([.. held.Select(k => (JsonNode?)JsonValue.Create(k))]);
            return ActOutcome.Blocked(ActionErrors.KeysHeld, Say.Of(SayKeys.BlockedKeysHeld, ("keys", keys)));
        }

        // terminal_enter: Enter in a terminal runs whatever is on the line. Uses the latest snapshot.
        if (context.Intent.Action is IntentAction.NewLine or IntentAction.NewParagraph
            && context.Screen?.FocusedField?.Kind == FieldKind.Terminal)
        {
            return ActOutcome.Blocked(ActionErrors.TerminalEnter, Say.Of(SayKeys.BlockedTerminalEnter));
        }
        return null;
    }

    /// <summary>
    /// The app that must still be in front: what the executor chose (<see cref="ActContext.ExpectedApp"/>),
    /// else, for a context made without it, the intent's own snapshot while it is the latest, then
    /// the one Block 9 asked on.
    /// </summary>
    private static FocusedApp? Expected(ActContext context) =>
        context.ExpectedApp
        ?? context.Snapshot?.FocusedApp
        ?? (context.AskedOn is { FocusedApp.Process.Length: > 0 } asked ? asked.FocusedApp : null); // an empty screen model knows no app


    /// <summary>
    /// The window dictation must go back to, or 0 to stay: another app, or another window of the same
    /// app that is not one of its own dialogs, is in front. A window that is gone or that the user
    /// minimised is not brought back. With no window known, the app's only window.
    /// </summary>
    private nint WindowToReturnTo(ActContext context, nint foreground, string process)
    {
        var windows = platform.Windows;
        var expected = Expected(context);
        var sameApp = expected is null || SameProcess(process, expected.Process);
        var start = context.StartWindow;
        if (start == 0)
        {
            if (sameApp) return 0;
            var own = windows.TopLevelWindows().Where(w => SameProcess(w.ProcessName, expected!.Process) && !windows.IsMinimized(w.Handle)).Take(2).ToList();
            return own.Count == 1 ? own[0].Handle : 0;
        }
        if (start == foreground || !windows.Exists(start) || windows.IsMinimized(start)) return 0;
        if (expected is not null && !SameProcess(windows.ProcessName(windows.ProcessIdOf(start)), expected.Process)) return 0; // a reused handle
        return sameApp && windows.RootOwner(foreground) == windows.RootOwner(start) ? 0 : start;
    }

    /// <summary>not_enabled: the control is disabled. Null: enabled.</summary>
    public static ActOutcome? CheckEnabled(IUiElement element, string name) =>
        element.IsEnabled ? null : ActOutcome.Failed(ActionErrors.NotEnabled, Say.Name(SayKeys.FailedNotEnabled, name));

    /// <summary>"WINWORD" and "WINWORD.EXE" are the same process.</summary>
    public static bool SameProcess(string a, string b) =>
        string.Equals(Strip(a), Strip(b), StringComparison.OrdinalIgnoreCase);

    private static string Strip(string process) =>
        process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? process[..^4] : process;
}
