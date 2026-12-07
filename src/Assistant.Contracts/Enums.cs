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
    AskUser,
    None,
}

/// <summary>intent.source</summary>
public enum IntentSource { Speech, Key, Switch, Gesture, Pointer }

public enum ListState { None, Bullet, Numbered }

/// <summary>screen.snapshot focused_field.kind; also intent args.format for dictation.</summary>
public enum FieldKind { RichText, PlainText, Markdown, Terminal, Code, Other }

public enum ControlPattern { Invoke, Toggle, ExpandCollapse, Value, Scroll, SelectionItem, Window }

/// <summary>Kinds used in a dictation intent's args.removed[].kind.</summary>
public enum RemovalKind { Filler, Repeat, SelfCorrection, EscapeWord }

/// <summary>action.result status: what happened to the intent.</summary>
public enum ActionStatus { Done, Already, Failed, Blocked, NeedsConfirm, Dropped, NotSupported, Cancelled, Timeout }

/// <summary>action.result method: how Block 10 acted.</summary>
public enum ExecMethod { Shell, Win32, UiAutomation, Keyboard, Mouse, Internal, None }
