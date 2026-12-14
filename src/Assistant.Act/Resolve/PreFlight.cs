using System.Text.Json.Nodes;
using Assistant.Act.Execution;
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
        if (FrontWindows.ForegroundIsHidden(windows) && windows.SeenInFront() is var seen and not 0
            && Expected(context) is { } wanted && SameProcess(windows.ProcessName(windows.ProcessIdOf(seen)), wanted.Process))
        {
            var hidden = windows.ProcessName(windows.ProcessIdOf(foreground));
            var front = windows.BringToFront(seen);
            context.Note($"the active window was hidden ({(hidden.Length > 0 ? hidden : "unknown")}): {(front ? "brought" : "could not bring")} {wanted.Name}, the window in view, to the front");
            foreground = windows.Foreground();
        }

        var processId = foreground == 0 ? 0 : windows.ProcessIdOf(foreground);
        var process = processId == 0 ? "" : windows.ProcessName(processId);

        // focus_changed: the app in front must be the one the intent is for (ActContext.ExpectedApp:
        // the app an earlier step of the same utterance brought up, else the app of the intent's own
        // snapshot even after newer screen reads, else the screen Block 9 asked on). Otherwise the
        // target would be looked up by name, or the text typed, in whatever app is in front: a
        // command queued behind typing, or a "yes", after the user moved to another app.
        if (Expected(context) is { } expected)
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
            platform.Timings.KeysHeldWait, TimeSpan.FromMilliseconds(Math.Min(30, platform.Timings.Poll.TotalMilliseconds)), cancel)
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


    /// <summary>not_enabled: the control is disabled. Null: enabled.</summary>
    public static ActOutcome? CheckEnabled(IUiElement element, string name) =>
        element.IsEnabled ? null : ActOutcome.Failed(ActionErrors.NotEnabled, Say.Name(SayKeys.FailedNotEnabled, name));

    /// <summary>"WINWORD" and "WINWORD.EXE" are the same process.</summary>
    public static bool SameProcess(string a, string b) =>
        string.Equals(Strip(a), Strip(b), StringComparison.OrdinalIgnoreCase);

    private static string Strip(string process) =>
        process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? process[..^4] : process;
}
