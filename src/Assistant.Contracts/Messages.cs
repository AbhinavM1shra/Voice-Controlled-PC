using System.Text.Json.Nodes;

namespace Assistant.Contracts;

public static class ContractVersion
{
    public const int Current = 1;
}

/// <summary>Fields every contract message carries.</summary>
public interface IContractMessage
{
    MessageType Type { get; }
    int V { get; }
    long TMs { get; }
}

// ---- Inside Part 1 (logs only) -------------------------------------------------------------

public sealed record AudioChunk : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.AudioChunk;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    public required long Chunk { get; init; }
    public int SampleRate { get; init; } = 16000;
    public int Channels { get; init; } = 1;
    public required int Samples { get; init; }
    public AudioFormat Format { get; init; } = AudioFormat.Float32;
}

public sealed record ActivationStart : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.ActivationStart;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    public required int UtteranceId { get; init; }
    public required Activation Source { get; init; }
    public required int PrerollMs { get; init; }
    public required Profile Profile { get; init; }
}

public sealed record VadScore : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.VadScore;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    public required int UtteranceId { get; init; }
    public required double Prob { get; init; }
}

public sealed record UtteranceEnd : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.UtteranceEnd;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    public required int UtteranceId { get; init; }
    public required EndReason Reason { get; init; }
    /// <summary>Silence that ended it; null unless reason is silence.</summary>
    public required int? SilenceMs { get; init; }
    public required int AudioMs { get; init; }
}

// ---- Part 1 -> Part 2 (the handover contract) ----------------------------------------------

/// <summary>speech.partial: words so far. May change; never act on it.</summary>
public sealed record SpeechPartial : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.SpeechPartial;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    public required int UtteranceId { get; init; }
    public required string Text { get; init; }
}

/// <param name="StartMs">From utterance start. Null until word timing exists.</param>
public sealed record WordInfo(string W, int? StartMs, int? EndMs, double? Conf);

/// <summary>speech.final: the finished result. THE Part 1 output.</summary>
public sealed record SpeechResult : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.SpeechFinal;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    public required int UtteranceId { get; init; }
    /// <summary>Verbatim: fillers and repeats kept.</summary>
    public required string Text { get; init; }
    public required double Confidence { get; init; }
    public required IReadOnlyList<WordInfo> Words { get; init; }
    public required Activation Activation { get; init; }
    public required EndReason EndReason { get; init; }
    public required Profile Profile { get; init; }
    public required int AudioMs { get; init; }
    /// <summary>End of speech to text ready.</summary>
    public required int LatencyMs { get; init; }
    public required string Model { get; init; }
}

/// <summary>speech.no_speech: sound but no words (cough, noise). Part 2 ignores it.</summary>
public sealed record SpeechNoSpeech : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.SpeechNoSpeech;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    public required int UtteranceId { get; init; }
    public required int AudioMs { get; init; }
    public required Activation Activation { get; init; }
    public required EndReason EndReason { get; init; }
}

// ---- Part 3 -> Part 2 ----------------------------------------------------------------------

public sealed record FocusedApp(string Process, string Name, string WindowTitle);

public sealed record FocusedField(string Name, string ControlType, FieldKind Kind, bool IsPassword)
{
    /// <summary>
    /// Optional (12 Dec 2026, dictation formatting): up to 120 characters just before the caret, read
    /// through UI Automation's text pattern, so the formatter can follow the document's own style
    /// ("3 days" already written: digits). Never read for password fields. Left out when unreadable.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? TextBefore { get; init; }
}

/// <param name="Id">Stable within this snapshot.</param>
/// <param name="Rect">[x, y, width, height] in screen pixels.</param>
public sealed record ControlInfo(
    string Id,
    string Name,
    string ControlType,
    string AutomationId,
    IReadOnlyList<int> Rect,
    IReadOnlyList<ControlPattern> Patterns,
    bool Enabled)
{
    /// <summary>
    /// Optional (Phase 3, 10 Dec 2026): the part of the window the control is in: title_bar, menu
    /// (menus, ribbons, toolbars), navigation (trees, side panes, tab lists), content or dialog.
    /// Left out when the screen model does not group controls.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Landmark { get; init; }

    /// <summary>Optional (Phase 3): the control's state as read: "checked", "unchecked", "value=50", "expanded", "collapsed", "selected".</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? State { get; init; }

    /// <summary>
    /// Optional (screen perception, Week 2, 16 Dec 2026): where the control came from when it is
    /// not plain UI Automation. "ocr": text read off the screen, with no UI Automation element
    /// (acted on by clicking its rect). "uia_ocr": a UI Automation element that had no name, named
    /// from the text OCR read inside it. Left out for UI Automation's own controls.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Source { get; init; }

    /// <summary>Optional (Week 2): 0-1, how sure the source was of the name, when it says (Windows.Media.Ocr does not).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? SourceConfidence { get; init; }
}

/// <summary>One open window: the app, and the title without the app's name ("" when there is nothing else). Minimized is left out when it is not.</summary>
public sealed record OpenWindow(string App, string Title)
{
    /// <summary>open_app and switch_app, optional (28 Dec 2026): args.window is the <see cref="Title"/> of the window that is meant, not just any window of the app.</summary>
    public const string Arg = "window";

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? Minimized { get; init; }

    /// <summary>1 for the window used or hidden last before the one in front, 2 for the one before it. Left out when it is not known to have been used.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? Recent { get; init; }
}

/// <summary>screen.snapshot: what is on screen right now.</summary>
public sealed record ScreenSnapshot : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.ScreenSnapshot;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    public required int SnapshotId { get; init; }
    public required FocusedApp FocusedApp { get; init; }
    public required FocusedField? FocusedField { get; init; }
    /// <summary>Whether the cursor is inside a list the assistant started.</summary>
    public required ListState ListState { get; init; }
    public required IReadOnlyList<ControlInfo> Controls { get; init; }
    /// <summary>
    /// Optional (10 Dec 2026, CONTRACT-CHANGES.md): the names of the apps with a visible window,
    /// front first, no repeats, at most 12. Block 6b shows them to the model so "go back to my
    /// email" can name Outlook. Left out when the screen model does not list them.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? OpenApps { get; init; }

    /// <summary>Optional (Phase 3, 10 Dec 2026): which of <see cref="OpenApps"/> are minimised.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? MinimizedApps { get; init; }

    /// <summary>
    /// Optional (19 Dec 2026, the short planner): the open windows, the one in front first, at most 10. Block 6b
    /// shows them to the model so "go back to my note" can name the app that has the note.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<OpenWindow>? OpenWindows { get; init; }

    /// <summary>
    /// Optional (screen perception, Week 3, 16 Dec 2026): true while the mouse grid is on screen: a
    /// spoken number then means grid cell 1-9, not control c&lt;number&gt;. Left out otherwise.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? GridShown { get; init; }

    /// <summary>
    /// Optional (28 Dec 2026): whether the numbers overlay is on screen. False: the user sees no numbers, so
    /// "click 9" means the control called 9, not control c9. Left out when the screen model does not say.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? NumbersShown { get; init; }
}

// ---- Inside Part 2 (logs only, but tests assert on it) -------------------------------------

public sealed record ModeChecks(bool KnownPhrase, bool ValidInState, bool SaidAlone, bool Confident);

/// <summary>mode.decision: command or dictation, and why.</summary>
public sealed record ModeDecision : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.ModeDecision;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    public required int UtteranceId { get; init; }
    public required int SnapshotId { get; init; }
    public required Mode Mode { get; init; }
    /// <summary>Lowercased, stammered repeats merged.</summary>
    public required string NormalizedText { get; init; }
    public required ModeChecks Checks { get; init; }
    public required DictationStyle DictationStyle { get; init; }
}

// ---- Part 2 -> Part 4 ----------------------------------------------------------------------

public sealed record IntentTarget(string? ControlId, string Name, string ControlType, string App);

/// <summary>intent: THE Part 2 output. What should happen, to what, and how sure.</summary>
public sealed record Intent : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.Intent;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    public required int IntentId { get; init; }
    public required int UtteranceId { get; init; }
    public required int SnapshotId { get; init; }
    public required IntentSource Source { get; init; }
    public required IntentKind Kind { get; init; }
    public required IntentAction Action { get; init; }
    public required IntentTarget? Target { get; init; }
    /// <summary>Free-form in the schema. Typed views: <see cref="IntentArgs"/>.</summary>
    public required JsonObject Args { get; init; }
    public required double Confidence { get; init; }
    public required long TStartMs { get; init; }
    public required long TEndMs { get; init; }
}
