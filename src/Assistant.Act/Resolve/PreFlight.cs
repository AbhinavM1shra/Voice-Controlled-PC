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
        var processId = foreground == 0 ? 0 : windows.ProcessIdOf(foreground);
        var process = processId == 0 ? "" : windows.ProcessName(processId);

        // focus_changed: against the intent's snapshot while it is the screen model's latest; for an
        // intent confirmed after Block 9's question, against the screen the question was asked on
        // (the "yes" starts a new screen read, so the intent's own snapshot is never the latest by
        // then, and the target would be looked up by name in whatever app is in front).
        if (FocusReference(context) is { } snapshot)
        {
            if (!SameProcess(process, snapshot.FocusedApp.Process))
            {
                var when = context.Snapshot is null ? " when Block 9 asked" : "";
                context.Note($"focus_changed: {process} is in front, the intent was for {snapshot.FocusedApp.Process}{when}");
                return ActOutcome.Blocked(ActionErrors.FocusChanged, Say.App(SayKeys.BlockedFocusChanged, snapshot.FocusedApp.Name));
            }
        }
        else
        {
            var latest = context.Screen is null ? "none" : context.Screen.SnapshotId.ToString();
            context.Note($"focus_changed check skipped: intent snapshot {context.Intent.SnapshotId}, latest snapshot {latest}");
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
    /// The snapshot whose app must still be in front: the intent's own while it is the latest, else
    /// the one Block 9 asked on (when it names an app: an empty screen model knows none).
    /// </summary>
    private static ScreenSnapshot? FocusReference(ActContext context) =>
        context.Snapshot ?? (context.AskedOn is { FocusedApp.Process.Length: > 0 } asked ? asked : null);

    /// <summary>not_enabled: the control is disabled. Null: enabled.</summary>
    public static ActOutcome? CheckEnabled(IUiElement element, string name) =>
        element.IsEnabled ? null : ActOutcome.Failed(ActionErrors.NotEnabled, Say.Name(SayKeys.FailedNotEnabled, name));

    /// <summary>"WINWORD" and "WINWORD.EXE" are the same process.</summary>
    public static bool SameProcess(string a, string b) =>
        string.Equals(Strip(a), Strip(b), StringComparison.OrdinalIgnoreCase);

    private static string Strip(string process) =>
        process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? process[..^4] : process;
}
