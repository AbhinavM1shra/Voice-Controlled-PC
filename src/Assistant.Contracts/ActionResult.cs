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
    /// <summary>23 Dec 2026: a plan's type_text, and the field it clicked before (args.into) does not have the cursor; nothing was typed.</summary>
    public const string FieldNotFocused = "field_not_focused";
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
    /// <summary>"bold that" and the like: nothing Block 10 typed is still the last thing it did, so there is nothing to format.</summary>
    public const string NothingToFormat = "nothing_to_format";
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
        NothingToFormat, DuplicateIntentId, DialogWaiting, FieldNotFocused,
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
    /// <summary>{action, name, step, of}: a later step of a 6b plan (issue 7) waits for the answer to the plan's question, asked on its first step. Block 11 asks nothing more.</summary>
    public const string ConfirmPlanStep = "confirm.plan_step";
    /// <summary>{action, name, step, of}: a later step of a 6b plan was not run because an earlier one was not (no, no answer, dropped, stopped).</summary>
    public const string PlanStepSkipped = "plan.step_skipped";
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
    /// <summary>{chars}: 20 Dec 2026. Nothing in front takes text (the desktop, the taskbar), so the dictation was put on the clipboard.</summary>
    public const string TypedToClipboard = "typed.to_clipboard";
    /// <summary>{name}</summary>
    public const string FailedTargetGone = "failed.target_gone";
    /// <summary>{name}</summary>
    public const string FailedNotEnabled = "failed.not_enabled";
    /// <summary>{name, action}</summary>
    public const string FailedPatternMissing = "failed.pattern_missing";
    /// <summary>{name}</summary>
    public const string FailedNotChanged = "failed.not_changed";
    /// <summary>{action, name, why}: Phase 4 (11 Dec 2026). The step ran but its after-check failed ("typed, but the field does not show it").</summary>
    public const string FailedCheck = "failed.check";
    /// <summary>{steps, unchanged?}: Phase 4. Every step of a 6b plan ran and was checked. unchanged (23 Dec 2026) is true when the last step was a click and nothing on the screen changed.</summary>
    public const string PlanDone = "plan.done";
    /// <summary>{step, of, what, why}: Phase 4. A 6b plan stopped: which step, what it was, and why.</summary>
    public const string PlanStopped = "plan.stopped";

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
    /// <summary>Vision lane (18 Dec 2026), "what is this": {name, control_type, kind} (kind: the type in words, "button").</summary>
    public const string PointerDescribe = "pointer.describe";
    /// <summary>Vision lane: a drag ended (pointer_up after pointer_down): {name} (where it was dropped; "" for a spot).</summary>
    public const string DragDone = "drag.done";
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
    /// <summary>{app}: open_app has started it, and ended before its window was there because something else was said (28 Dec 2026).</summary>
    public const string AppOpening = "app.opening";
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

    // Formatting (2026-12-09, review issue 4)
    /// <summary>{list_type}</summary>
    public const string ListStarted = "list.started";
    /// <summary>{item_number}: item_number only in a numbered list.</summary>
    public const string ListNextDone = "list.next";
    /// <summary>{}</summary>
    public const string ListEnded = "list.ended";
    /// <summary>{}</summary>
    public const string ListIndented = "list.indented";
    /// <summary>{}</summary>
    public const string ListOutdented = "list.outdented";
    /// <summary>{}: outdent at the list's own level; nothing to do.</summary>
    public const string ListAlreadyOutdented = "list.already_outdented";
    /// <summary>{style, scope}</summary>
    public const string Formatted = "format.done";
    /// <summary>{style, scope}: "bold on" while Block 10 already turned bold on (or "bold off" while it is off).</summary>
    public const string FormatAlready = "format.already";
    /// <summary>{style}: "bold that" with nothing typed to format.</summary>
    public const string FailedNothingToFormat = "failed.nothing_to_format";
    /// <summary>{}</summary>
    public const string NewParagraphDone = "new_paragraph.done";
    /// <summary>{chars, text}</summary>
    public const string Typed = "typed";
    /// <summary>{chars}: typed into a password field; the text is never included.</summary>
    public const string TypedPassword = "typed.password";

    // Priority commands for the V1 gate (2026-12-09, review issue 5)
    /// <summary>{keys}: the keys pressed, as the bar shows them ("Ctrl+S").</summary>
    public const string KeysPressed = "keys.pressed";
    /// <summary>{count}: numbers are shown on this many controls.</summary>
    public const string NumbersShown = "numbers.shown";
    /// <summary>{}</summary>
    public const string NumbersHidden = "numbers.hidden";
    /// <summary>{} (Week 3): the mouse grid is shown over the window in front.</summary>
    public const string GridShown = "grid.shown";
    /// <summary>{number} (Week 3): the grid zoomed into cell number.</summary>
    public const string GridZoomed = "grid.zoomed";
    /// <summary>{number} (Week 3): the centre of grid cell number was clicked.</summary>
    public const string GridClicked = "grid.clicked";
    /// <summary>{app}</summary>
    public const string WindowMaximized = "window.maximized";
    /// <summary>{app}: back to its normal size (from maximised or minimised).</summary>
    public const string WindowRestored = "window.restored";
    /// <summary>{}</summary>
    public const string CutDone = "cut.done";
    /// <summary>{}</summary>
    public const string RedoDone = "redo.done";
    /// <summary>{property, value} (Phase 2, 10 Dec 2026): system_get, or system_set read back: "Volume is 50%". value is "50%", "on", "off".</summary>
    public const string SystemValue = "system.value";
    /// <summary>{property, value}: system_set of an action (media: next, previous, play_pause), which has no value to read back.</summary>
    public const string SystemDone = "system.done";
    /// <summary>{property, problem}: system_get / system_set could not read, parse or set it.</summary>
    public const string FailedSystem = "failed.system";
    /// <summary>{name}: open showed a Settings page.</summary>
    public const string SettingsOpened = "settings.opened";
    /// <summary>{text}: 23 Dec 2026. A plan's web search (or address) was typed into the browser's address bar and entered, in one step.</summary>
    public const string WebSearched = "web.searched";
    /// <summary>{name, value} (Phase 3, 10 Dec 2026): set_value read back: "Font size is 14".</summary>
    public const string ValueSet = "value.set";
    /// <summary>{name}: scroll_to brought the control into view.</summary>
    public const string ScrolledTo = "scroll.to";
    /// <summary>{number}: "click 9" with no control numbered 9 on screen (Part 2's kind none, reason no_such_number).</summary>
    public const string FailedNoSuchNumber = "failed.no_such_number";

    // Recovery commands: "type that", "make that a command", "scratch that" (Part 2 Block 6, Block 10)
    /// <summary>{chars}: "make that a command" or "scratch that" removed the last dictation's typed text.</summary>
    public const string DeletedDictation = "deleted.dictation";
    /// <summary>{}: "make that a command" or "scratch that", but what Block 10 typed last is not that dictation; nothing was removed.</summary>
    public const string FailedNothingToDelete = "failed.nothing_to_delete";
    /// <summary>{}: "scratch that" or "undo" (25 Dec 2026): what Block 10 typed no longer stands right before the cursor of the same box; nothing was removed.</summary>
    public const string FailedNotBeforeCursor = "failed.not_before_cursor";
    /// <summary>{}: "scratch that" or "undo" (25 Dec 2026): the box does not say what stands in it, so nothing was removed.</summary>
    public const string FailedCantReadBox = "failed.cant_read_box";
    /// <summary>{}: "undo" in a text (25 Dec 2026): the last change there was not Block 10's own; nothing was undone.</summary>
    public const string FailedNothingToUndo = "failed.nothing_to_undo";
    /// <summary>{}: "scratch that" or "make that a command" with no dictation since the last command (Part 2's kind none, reason no_dictation). Block 11: "Nothing to scratch."</summary>
    public const string FailedNoDictation = "failed.no_dictation";
    /// <summary>
    /// {heard}: a command-mode kind none with no SLM pick. Block 11: "Heard '&lt;heard&gt;'. Say 'type that' to
    /// type it." Carries the words, so a log must leave its args out.
    /// </summary>
    public const string HeardTypeThat = "heard.type_that";

    // Practice-run gaps 1 and 3 (10 Dec 2026): no command is dropped without a word any more.
    /// <summary>{}: a command heard below the ask band (Block 9's low_confidence drop). Block 11: "Didn't catch that", with the error earcon.</summary>
    public const string FailedNotCaught = "failed.not_caught";
    /// <summary>{action}: a command contract v1 lacks (Part 2's kind none, reason needs_v2_action; action is args.v2_action, e.g. volume_up). Block 11: "Not supported yet: volume up."</summary>
    public const string FailedNotSupportedYet = "failed.not_supported_yet";
    /// <summary>{}: "what can I say" (needs_v2_action, v2_action show_help). Block 11 opens its help panel.</summary>
    public const string HelpShown = "help.shown";
}
