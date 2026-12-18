using System.Text.Json.Serialization;

namespace Assistant.Contracts;

// Every fixed-choice field in the contract is an enum. ContractJson serialises them with a
// snake_case_lower naming policy, so PushToTalk <-> "push_to_talk". Values whose wire form is
// not plain snake_case carry an explicit JsonStringEnumMemberName.
// ContractTests checks every enum here against the lists in contract.schema.json.

public enum MessageType
{
    [JsonStringEnumMemberName("audio.chunk")] AudioChunk,
    [JsonStringEnumMemberName("activation.start")] ActivationStart,
    [JsonStringEnumMemberName("vad.score")] VadScore,
    [JsonStringEnumMemberName("utterance.end")] UtteranceEnd,
    [JsonStringEnumMemberName("speech.partial")] SpeechPartial,
    [JsonStringEnumMemberName("speech.final")] SpeechFinal,
    [JsonStringEnumMemberName("speech.no_speech")] SpeechNoSpeech,
    [JsonStringEnumMemberName("screen.snapshot")] ScreenSnapshot,
    [JsonStringEnumMemberName("mode.decision")] ModeDecision,
    [JsonStringEnumMemberName("intent")] Intent,
    [JsonStringEnumMemberName("action.result")] ActionResult,
    // Feedback experiment 1 (15 Dec 2026; CONTRACT-CHANGES.md): written only with --feedback.
    [JsonStringEnumMemberName("feedback.session")] FeedbackSession,
    [JsonStringEnumMemberName("feedback.utterance")] FeedbackUtterance,
    [JsonStringEnumMemberName("feedback.action")] FeedbackAction,
    // Vision lane (18 Dec 2026; CONTRACT-CHANGES.md): written only with --gesture.
    [JsonStringEnumMemberName("vision.session")] VisionSession,
    [JsonStringEnumMemberName("vision.stats")] VisionStats,
    [JsonStringEnumMemberName("vision.gesture")] VisionGesture,
    [JsonStringEnumMemberName("vision.deixis")] VisionDeixis,
    [JsonStringEnumMemberName("vision.frame")] VisionFrame,
}

public enum Activation { PushToTalk, HandsFree, WakeWord, Switch }

public enum EndReason { KeyReleased, Silence, Cancelled, MaxLength }

public enum Profile { Default, Stammer }

public enum AudioFormat
{
    [JsonStringEnumMemberName("float32")] Float32,
}

public enum Mode { Command, Dictation, Spelling, Sleep, Ignore }

public enum DictationStyle { Clean, Verbatim }

/// <summary>intent.kind</summary>
public enum IntentKind { Command, Dictation, Clarify, None }

/// <summary>intent.action. Named IntentAction to avoid clashing with System.Action.</summary>
public enum IntentAction
{
    Invoke,
    Toggle,
    Expand,
    Collapse,
    Focus,
    Scroll,
    OpenApp,
    SwitchApp,
    CloseWindow,
    MinimizeWindow,
    GoBack,
    Copy,
    Paste,
    Select,
    Delete,
    Undo,
    Stop,
    PauseListening,
    SetMode,
    ShowChanges,
    Restore,
    CaptionsToggle,
    TypeText,
    ListStart,
    ListNext,
    ListEnd,
    Indent,
    Outdent,
    NewParagraph,
    NewLine,
    /// <summary>
    /// Added 2026-12-09 (review issue 4; CONTRACT-CHANGES.md): text formatting. args.style is bold,
    /// italic, underline, heading_1, heading_2, heading_3 or normal; args.scope is that (the last
    /// dictation), on / off (what is typed next) or paragraph (the one the caret is in).
    /// </summary>
    Format,
    /// <summary>
    /// Added 2026-12-09 (review issue 5; CONTRACT-CHANGES.md): "press control s". args.keys lists
    /// the keys pressed together, modifiers first, as wire names ("ctrl", "s").
    /// </summary>
    PressKeys,
    /// <summary>Added 2026-12-09 (issue 5): "click 5", a bare "5" in command mode. args.number; the target is control c5 of the snapshot.</summary>
    ClickNumber,
    /// <summary>Added 2026-12-09 (issue 5): "show numbers" / "hide numbers". args.state on / off.</summary>
    ShowNumbers,
    /// <summary>Added 2026-12-09 (issue 5): maximise the focused window. Its opposite is v1's restore.</summary>
    MaximizeWindow,
    /// <summary>Added 2026-12-09 (issue 5): the focused window back to its normal size, from maximised (or minimised). Not v1's restore, which is a field action.</summary>
    RestoreWindow,
    /// <summary>Added 2026-12-09 (issue 5): Ctrl+X.</summary>
    Cut,
    /// <summary>Added 2026-12-09 (issue 5): Ctrl+Y.</summary>
    Redo,
    /// <summary>Added 2026-12-10 (Phase 2; CONTRACT-CHANGES.md): read a system property (args.property: volume, mute, brightness, dark_mode). Planner only.</summary>
    SystemGet,
    /// <summary>Added 2026-12-10 (Phase 2): set a system property (args.property, and args.value absolute or args.change relative), then read it back.</summary>
    SystemSet,
    /// <summary>Added 2026-12-10 (Phase 2): open a Settings page (args.uri, ms-settings:) or an app (args.app). Planner only.</summary>
    Open,
    /// <summary>Added 2026-12-10 (Phase 3): set a control's text or number (args.value) through the Value or RangeValue pattern, then read it back. Planner only.</summary>
    SetValue,
    /// <summary>Added 2026-12-10 (Phase 3): scroll a control into view (ScrollItem pattern). Planner only.</summary>
    ScrollTo,
    /// <summary>
    /// Vision lane (18 Dec 2026; CONTRACT-CHANGES.md): click at a screen point. args.x, args.y (physical pixels),
    /// args.button (left, right, middle), args.clicks (1 or 2). target: the control there, when one is named.
    /// </summary>
    ClickPoint,
    /// <summary>Vision lane: turn the mouse wheel at a point. args.x, args.y, args.direction (up, down), args.amount (notches).</summary>
    ScrollPoint,
    /// <summary>Vision lane: press a mouse button at a point and hold it (a drag starts). args.x, args.y, args.button.</summary>
    PointerDown,
    /// <summary>Vision lane: move the pointer, the button still held. args.x, args.y.</summary>
    PointerMove,
    /// <summary>Vision lane: let the button go at a point (the drag ends). args.x, args.y, args.button.</summary>
    PointerUp,
    /// <summary>Vision lane: "what is this": say the target's name and kind. Nothing is done.</summary>
    Describe,
    AskUser,
    None,
}

/// <summary>intent.source</summary>
public enum IntentSource
{
    Speech,
    Key,
    Switch,
    Gesture,
    Pointer,
    /// <summary>Vision lane (18 Dec 2026): "click this" said while pointing (the mouse, or the head with --gesture).</summary>
    [JsonStringEnumMemberName("speech+pointer")] SpeechPointer,
    /// <summary>Vision lane (18 Dec 2026): a face or hand gesture, or a dwell click (--gesture).</summary>
    [JsonStringEnumMemberName("vision.gesture")] VisionGesture,
}

public enum ListState { None, Bullet, Numbered }

/// <summary>screen.snapshot focused_field.kind; also intent args.format for dictation.</summary>
public enum FieldKind { RichText, PlainText, Markdown, Terminal, Code, Other }

public enum ControlPattern { Invoke, Toggle, ExpandCollapse, Value, Scroll, SelectionItem, Window, RangeValue }

/// <summary>Kinds used in a dictation intent's args.removed[].kind.</summary>
public enum RemovalKind { Filler, Repeat, SelfCorrection, EscapeWord }

/// <summary>action.result status: what happened to the intent.</summary>
public enum ActionStatus { Done, Already, Failed, Blocked, NeedsConfirm, Dropped, NotSupported, Cancelled, Timeout }

/// <summary>action.result method: how Block 10 acted.</summary>
public enum ExecMethod { Shell, Win32, UiAutomation, Keyboard, Mouse, Internal, None }
