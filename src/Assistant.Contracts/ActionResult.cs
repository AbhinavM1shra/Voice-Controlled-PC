using System.Text.Json.Nodes;

namespace Assistant.Contracts;

// ---- Block 10 -> Block 11 ------------------------------------------------------------------

/// <summary>What Block 11 should say: a message key it maps to words, never a sentence.</summary>
/// <param name="Key">One of <see cref="SayKeys"/>.</param>
/// <param name="Args">The values the message needs, such as name or app.</param>
public sealed record SayMessage(string Key, JsonObject Args);

/// <summary>How to reverse an action: another intent action, with its args, on the same target.</summary>
public sealed record UndoStep(IntentAction Action, JsonObject Args);

/// <summary>action.result: Block 10's report to Block 11 after every intent.</summary>
public sealed record ActionResult : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.ActionResult;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    /// <summary>Copied from the intent.</summary>
    public required int IntentId { get; init; }
    public required int UtteranceId { get; init; }
    public required int SnapshotId { get; init; }
    public required IntentAction Action { get; init; }
    public required IntentTarget? Target { get; init; }
    public required ActionStatus Status { get; init; }
    /// <summary>True: the change was seen. False: acted, but no change was seen. Null: nothing to check.</summary>
    public required bool? Verified { get; init; }
    public required ExecMethod Method { get; init; }
    /// <summary>For example "off" before a toggle and "on" after it; null when there is no state.</summary>
    public required string? StateBefore { get; init; }
    public required string? StateAfter { get; init; }
    /// <summary>One of <see cref="ActionErrors"/>; null when nothing went wrong.</summary>
    public required string? Error { get; init; }
    /// <summary>The focused field is a password: Block 11 must never speak the typed text.</summary>
    public required bool Sensitive { get; init; }
    /// <summary>Null: stay silent.</summary>
    public required SayMessage? Say { get; init; }
    /// <summary>Null: this action cannot be reversed.</summary>
    public required UndoStep? Undo { get; init; }
    public required int ExecMs { get; init; }
    public required int VerifyMs { get; init; }
}

/// <summary>action.result error codes.</summary>
public static class ActionErrors
{
    /// <summary>The foreground app is not the one in the intent's snapshot.</summary>
    public const string FocusChanged = "focus_changed";
    /// <summary>The foreground app runs as administrator and the assistant does not; input would be lost.</summary>
    public const string ElevatedWindow = "elevated_window";
    /// <summary>Shift, Ctrl, Alt or Win was still held down.</summary>
    public const string KeysHeld = "keys_held";
    /// <summary>Enter in a terminal would run a command.</summary>
    public const string TerminalEnter = "terminal_enter";
    /// <summary>The target control was not found on screen.</summary>
    public const string TargetGone = "target_gone";
    /// <summary>The target control is disabled.</summary>
    public const string NotEnabled = "not_enabled";
    /// <summary>The target has no way to do this action (no UI Automation pattern or fallback).</summary>
    public const string PatternMissing = "pattern_missing";
    /// <summary>open_app / switch_app: the app is not known or not installed.</summary>
    public const string AppNotFound = "app_not_found";
    /// <summary>open_app: no new window appeared in time.</summary>
    public const string AppDidntOpen = "app_didnt_open";
    /// <summary>The action ran, but the state read back is unchanged.</summary>
    public const string NotChanged = "not_changed";
    /// <summary>The action did not finish in time.</summary>
    public const string AppNotResponding = "app_not_responding";
    /// <summary>No handler for this action (not supported yet).</summary>
    public const string UnknownAction = "unknown_action";
    /// <summary>An unexpected error; the log has the details.</summary>
    public const string Exception = "exception";
    /// <summary>delete of the last dictation: what Block 10 typed last is not that dictation, or not in this field.</summary>
    public const string NothingToDelete = "nothing_to_delete";
    /// <summary>Block 8: an intent with an intent_id already published; it never reached Block 9.</summary>
    public const string DuplicateIntentId = "duplicate_intent_id";
    /// <summary>
    /// close_window on the dialog the last close_window opened ("Save changes?"): closing it would
    /// cancel the close, so it is left for the user to answer.
    /// </summary>
    public const string DialogWaiting = "dialog_waiting";

    public static IReadOnlyList<string> All { get; } =
    [
        FocusChanged, ElevatedWindow, KeysHeld, TerminalEnter, TargetGone, NotEnabled, PatternMissing,
        AppNotFound, AppDidntOpen, NotChanged, AppNotResponding, UnknownAction, Exception, NothingToDelete,
        DuplicateIntentId, DialogWaiting,
    ];
}

/// <summary>
/// action.result say keys. Block 11 maps each key to words; the args each one carries are in
/// braces. CONTRACT-CHANGES.md lists them for the Block 11 side.
/// </summary>
public static class SayKeys
{
    // Safety gate and executor
    /// <summary>{action, name}: asks before acting (confidence between the ask and run thresholds).</summary>
    public const string ConfirmAsk = "confirm.ask";
    /// <summary>{action, name}: the user said no.</summary>
    public const string ConfirmRejected = "confirm.rejected";
    /// <summary>{action}</summary>
    public const string NotSupported = "not_supported";
    /// <summary>{question, options}: options is a list of names.</summary>
    public const string ClarifyAsk = "clarify.ask";
    /// <summary>{cancelled}: how many queued or running intents were cancelled.</summary>
    public const string Stopped = "stopped";
    /// <summary>{}</summary>
    public const string ListeningPaused = "listening.paused";
    /// <summary>The set_mode intent's args, for example {mode} or {dictation_style}.</summary>
    public const string ModeChanged = "mode.changed";
    /// <summary>{}</summary>
    public const string CaptionsOn = "captions.on";
    /// <summary>{}</summary>
    public const string CaptionsOff = "captions.off";
    /// <summary>{app}</summary>
    public const string FailedAppNotResponding = "failed.app_not_responding";
    /// <summary>{action}</summary>
    public const string FailedError = "failed.error";

    // Pre-flight checks and finding the target
    /// <summary>{app}: the app the intent was for.</summary>
    public const string BlockedFocusChanged = "blocked.focus_changed";
    /// <summary>{app}</summary>
    public const string BlockedElevatedWindow = "blocked.elevated_window";
    /// <summary>{keys}: list of held keys, for example ["ctrl"].</summary>
    public const string BlockedKeysHeld = "blocked.keys_held";
    /// <summary>{}</summary>
    public const string BlockedTerminalEnter = "blocked.terminal_enter";
    /// <summary>{name}</summary>
    public const string FailedTargetGone = "failed.target_gone";
    /// <summary>{name}</summary>
    public const string FailedNotEnabled = "failed.not_enabled";
    /// <summary>{name, action}</summary>
    public const string FailedPatternMissing = "failed.pattern_missing";
    /// <summary>{name}</summary>
    public const string FailedNotChanged = "failed.not_changed";

    // Handlers
    /// <summary>{name}</summary>
    public const string ToggleOn = "toggle.on";
    /// <summary>{name}</summary>
    public const string ToggleOff = "toggle.off";
    /// <summary>{name}</summary>
    public const string ToggleAlreadyOn = "toggle.already_on";
    /// <summary>{name}</summary>
    public const string ToggleAlreadyOff = "toggle.already_off";
    /// <summary>{name}</summary>
    public const string InvokeDone = "invoke.done";
    /// <summary>{name}</summary>
    public const string ExpandDone = "expand.done";
    /// <summary>{name}</summary>
    public const string ExpandAlready = "expand.already";
    /// <summary>{name}</summary>
    public const string CollapseDone = "collapse.done";
    /// <summary>{name}</summary>
    public const string CollapseAlready = "collapse.already";
    /// <summary>{name}: the element that now has focus.</summary>
    public const string FocusDone = "focus.done";
    /// <summary>{direction, amount}</summary>
    public const string ScrollDone = "scroll.done";
    /// <summary>{direction}: already at the top or bottom.</summary>
    public const string ScrollAlready = "scroll.already";
    /// <summary>{app}</summary>
    public const string AppOpened = "app.opened";
    /// <summary>{app}</summary>
    public const string AppSwitched = "app.switched";
    /// <summary>{app}</summary>
    public const string FailedAppNotFound = "failed.app_not_found";
    /// <summary>{app}</summary>
    public const string FailedAppDidntOpen = "failed.app_didnt_open";
    /// <summary>{app}</summary>
    public const string WindowMinimized = "window.minimized";
    /// <summary>{app}</summary>
    public const string WindowClosed = "window.closed";
    /// <summary>{app}: a dialog (for example "Save changes?") appeared instead.</summary>
    public const string CloseDialogShown = "close.dialog_shown";
    /// <summary>{app}: asked to close, but the window is still there and no dialog was seen.</summary>
    public const string CloseStillOpen = "close.still_open";
    /// <summary>
    /// {app}: close_window on the dialog the last close opened; not closed (that would cancel it).
    /// Block 11: the user answers it ("click save", "click don't save", "click cancel").
    /// </summary>
    public const string CloseAnswerDialog = "close.answer_dialog";
    /// <summary>{}</summary>
    public const string CopyDone = "copy.done";
    /// <summary>{}</summary>
    public const string PasteDone = "paste.done";
    /// <summary>{}</summary>
    public const string UndoDone = "undo.done";
    /// <summary>{}</summary>
    public const string GoBackDone = "go_back.done";
    /// <summary>{}</summary>
    public const string SelectAll = "select.all";
    /// <summary>{}</summary>
    public const string NewLineDone = "new_line.done";
    /// <summary>{}</summary>
    public const string NewParagraphDone = "new_paragraph.done";
    /// <summary>{chars, text}</summary>
    public const string Typed = "typed";
    /// <summary>{chars}: typed into a password field; the text is never included.</summary>
    public const string TypedPassword = "typed.password";

    // Recovery commands: "type that", "make that a command", "scratch that" (Part 2 Block 6, Block 10)
    /// <summary>{chars}: "make that a command" or "scratch that" removed the last dictation's typed text.</summary>
    public const string DeletedDictation = "deleted.dictation";
    /// <summary>{}: "make that a command" or "scratch that", but what Block 10 typed last is not that dictation; nothing was removed.</summary>
    public const string FailedNothingToDelete = "failed.nothing_to_delete";
    /// <summary>
    /// {heard}: a command-mode kind none with no SLM pick. Block 11: "Heard '&lt;heard&gt;'. Say 'type that' to
    /// type it." Carries the words, so a log must leave its args out.
    /// </summary>
    public const string HeardTypeThat = "heard.type_that";
}
