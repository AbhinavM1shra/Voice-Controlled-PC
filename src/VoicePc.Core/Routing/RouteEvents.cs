using VoicePc.Speech;

namespace VoicePc.Routing;

/// <summary>Which engine a phrase template belongs to (architecture doc, Layers 4, 5 and 8).</summary>
public enum PhraseTarget
{
    /// <summary>Handled by the mode manager itself: listening, sleep, mode switches, "stop".</summary>
    Control,

    /// <summary>Structure, style and editing commands for the dictation engine (Layer 8): "new paragraph", "bold that".</summary>
    Dictation,

    /// <summary>PC control for the command engine (Layer 5): "open notepad", "click save".</summary>
    Command,
}

/// <summary>
/// A phrase that matched one of the registry's templates exactly, with its slot values. Layer 5a's
/// YAML registry produces the same shape, so the router does not care where a template came from.
/// </summary>
/// <param name="Id">Template id, for example "app.open" or "dictation.new_paragraph".</param>
/// <param name="Target">The engine that acts on it.</param>
/// <param name="Template">The phrase pattern that matched, for example "open {app}".</param>
/// <param name="Slots">Slot values by name ("app" → "notepad"), normalised.</param>
public sealed record CommandMatch(string Id, PhraseTarget Target, string Template, IReadOnlyDictionary<string, string> Slots)
{
    public string? Slot(string name) => Slots.TryGetValue(name, out var v) ? v : null;

    /// <summary>
    /// False when a checked slot holds something unconfirmed (an {app} that is not installed, such
    /// as "note r" for "notepad"): Layer 5 should fuzzy-match it or ask "Did you mean…?", not act on it.
    /// </summary>
    public bool Exact { get; init; } = true;
}

/// <summary>Why the router decided what it did (shown in traces and, later, as status-bar hints).</summary>
public enum RouteReason
{
    /// <summary>Command mode: every utterance is a command.</summary>
    CommandMode,

    /// <summary>Dictation mode, and the phrase stood alone between pauses, matched exactly and was recognised confidently.</summary>
    IsolatedExactPhrase,

    /// <summary>Dictation mode: ordinary text.</summary>
    Dictation,

    /// <summary>Dictation mode: the phrase matched a template but did not stand alone between pauses.</summary>
    NotIsolated,

    /// <summary>Dictation mode: the phrase matched a template and stood alone, but recognition was not confident enough.</summary>
    LowConfidence,

    /// <summary>"type …" forced text.</summary>
    TypeEscape,

    /// <summary>Shift with the talk key forced text.</summary>
    ShiftEscape,

    /// <summary>"command …" forced a command.</summary>
    CommandEscape,

    /// <summary>Command mode: one of several commands said in one breath ("Open Chrome, close Edge.").</summary>
    CommandChain,

    /// <summary>Only filler words ("um", "mm-hmm"): nothing to act on.</summary>
    Filler,

    /// <summary>Spelling mode.</summary>
    Spelling,

    /// <summary>Sleep mode: only the wake phrase is heard.</summary>
    Sleeping,

    /// <summary>Nothing usable was recognised.</summary>
    Empty,
}

/// <summary>A control action the mode manager carries out (and announces for the status bar).</summary>
public enum ControlAction
{
    StartListening,
    StopListening,
    Sleep,
    Wake,
    CommandMode,
    DictationMode,
    SpellingMode,
    AutoMode,
    /// <summary>"stop" / "cancel" / Esc: cancel a running plan or the utterance in progress (Layer 10's kill switch).</summary>
    Stop,
}

/// <summary>How the mode is chosen (architecture doc, Layer 4 modes table).</summary>
public enum ModePolicy
{
    /// <summary>Follow focus: a text field means Dictation, anything else Command (Voice Access calls the mixed mode "default mode").</summary>
    Auto,

    /// <summary>The user picked Command or Dictation by voice; focus changes no longer switch modes.</summary>
    Manual,
}

/// <summary>Spelling-mode edits for the dictation engine.</summary>
public enum SpellingAction
{
    /// <summary>Append the characters.</summary>
    Characters,

    /// <summary>Remove the last character(s) ("backspace", "delete").</summary>
    Backspace,

    /// <summary>"done": commit what was spelled and return to the previous mode.</summary>
    Done,

    /// <summary>"cancel": discard what was spelled and return to the previous mode.</summary>
    Cancel,
}

/// <summary>
/// One routing decision for (part of) an utterance. An utterance dictated with commands between pauses
/// yields several, in spoken order. <see cref="SpeechEvent.Time"/> is when the router decided.
/// </summary>
public abstract record RouteEvent(TimeSpan Time, long UtteranceId, string Text, RecognitionMode Mode, RouteReason Reason) : SpeechEvent(Time)
{
    /// <summary>End of speech of the routed part, on the MonoClock timeline, for latency traces.</summary>
    public TimeSpan SpeechEnd { get; init; }
}

/// <summary>To the command engine (Layer 5): a grammar match when one exists, otherwise raw text for the LLM or "Did you mean…?".</summary>
public sealed record CommandRoute(TimeSpan Time, long UtteranceId, string Text, RecognitionMode Mode, RouteReason Reason,
    string Normalized, CommandMatch? Match, float? Confidence) : RouteEvent(Time, UtteranceId, Text, Mode, Reason);

/// <summary>To the dictation engine (Layer 8): text to insert, exactly as recognised (Layer 8 applies spoken punctuation and clean-up).</summary>
public sealed record DictationTextRoute(TimeSpan Time, long UtteranceId, string Text, RecognitionMode Mode, RouteReason Reason)
    : RouteEvent(Time, UtteranceId, Text, Mode, Reason);

/// <summary>To the dictation engine (Layer 8): a structure, style or editing command.</summary>
public sealed record DictationCommandRoute(TimeSpan Time, long UtteranceId, string Text, RecognitionMode Mode, RouteReason Reason,
    CommandMatch Match) : RouteEvent(Time, UtteranceId, Text, Mode, Reason);

/// <summary>To the dictation engine (Layer 8): characters spelled in Spelling mode, or an edit.</summary>
public sealed record SpellingRoute(TimeSpan Time, long UtteranceId, string Text, RecognitionMode Mode, RouteReason Reason,
    SpellingAction Action, string Characters) : RouteEvent(Time, UtteranceId, Text, Mode, Reason);

/// <summary>A control phrase the mode manager handled.</summary>
public sealed record ControlRoute(TimeSpan Time, long UtteranceId, string Text, RecognitionMode Mode, RouteReason Reason,
    ControlAction Action, CommandMatch? Match) : RouteEvent(Time, UtteranceId, Text, Mode, Reason);

/// <summary>Heard but deliberately not acted on (sleeping, nothing recognised, not a letter in Spelling mode).</summary>
public sealed record IgnoredRoute(TimeSpan Time, long UtteranceId, string Text, RecognitionMode Mode, RouteReason Reason, string Detail)
    : RouteEvent(Time, UtteranceId, Text, Mode, Reason);

/// <summary>
/// Every routing decision for one final transcript has been published (it follows them, in order).
/// Lets Layers 5, 8 and 9 treat a chain such as "Open Chrome, close Edge" as one plan without guessing
/// when the last part has arrived. <see cref="Routes"/> is empty when nothing was routed.
/// </summary>
/// <param name="Text">The final transcript.</param>
/// <param name="Routes">The decisions, in spoken order (the same objects published before this event).</param>
public sealed record UtteranceRouted(TimeSpan Time, long UtteranceId, string Text, IReadOnlyList<RouteEvent> Routes) : SpeechEvent(Time);

/// <summary>The mode or mode policy changed (status bar, traces).</summary>
public sealed record RoutingModeChanged(TimeSpan Time, RecognitionMode Mode, ModePolicy Policy, RecognitionMode BaseMode, string Reason) : SpeechEvent(Time);

/// <summary>What has keyboard focus, as far as the router needs to know (Layer 6 will supply this from UI Automation).</summary>
/// <param name="IsTextInput">An editable text field or document has focus.</param>
/// <param name="IsPassword">The focused field is a password field (never read, never sent to a model).</param>
/// <param name="Application">Process or app name, when known.</param>
/// <param name="ControlType">UI Automation control type name, when known ("Edit", "Document", "Button").</param>
/// <param name="Name">The focused element's accessible name, when known.</param>
public sealed record FocusInfo(bool IsTextInput, bool IsPassword, string? Application, string? ControlType, string? Name);

/// <summary>Focus changed (from a focus watcher, later Layer 6).</summary>
public sealed record FocusChanged(TimeSpan Time, FocusInfo Focus) : SpeechEvent(Time);

/// <summary>Command ids (commands.yaml) that code outside the router reacts to.</summary>
public static class CommandIds
{
    /// <summary>"what can I say": the bar shows its help panel.</summary>
    public const string WhatCanISay = "what_can_i_say";
}
