using VoicePc.Execution;

namespace VoicePc.Feedback;

/// <summary>What the microphone button shows.</summary>
public enum MicState
{
    /// <summary>Capture is starting or reconnecting.</summary>
    Starting,

    /// <summary>Not listening: push-to-talk is waiting for the talk key.</summary>
    Ready,

    /// <summary>Listening (talk key held, or hands-free) and waiting for speech.</summary>
    Listening,

    /// <summary>Speech detected: an utterance is open.</summary>
    Hearing,

    /// <summary>Listening is paused while the assistant plays sound (half-duplex).</summary>
    Muted,

    /// <summary>Sleep mode: only "wake up" is heard.</summary>
    Sleeping,

    /// <summary>No microphone, no access, or the pipeline stopped.</summary>
    Problem,

    /// <summary>Windows has the microphone muted (mic-mute key or Sound settings): nothing can be heard.</summary>
    MutedInWindows,
}

/// <summary>Where the caption is in an utterance's life.</summary>
public enum CaptionKind
{
    /// <summary>Nothing to show: the bar shows <see cref="BarState.IdleText"/>.</summary>
    Idle,

    /// <summary>Live partial text while the user speaks (may still change).</summary>
    Live,

    /// <summary>The user stopped; the final transcript is on its way.</summary>
    Recognising,

    /// <summary>The committed transcript, with its routing decision.</summary>
    Final,
}

/// <summary>How a piece of the final caption was routed.</summary>
public enum PartKind
{
    Text,
    Command,
    Control,
    Spelling,
    Ignored,
}

/// <summary>A piece of the final caption: "Open Chrome," as a command, "review the budget" as text.</summary>
public sealed record CaptionPart(string Text, PartKind Kind);

/// <summary>The router's decision for an utterance, as a short label beside the caption.</summary>
public enum DecisionKind
{
    Command,
    UnknownCommand,
    Text,
    DictationCommand,
    TextAndCommands,
    Spelling,
    Control,
    Ignored,
}

/// <summary>The decision label: "Command", "2 commands", "Text", "Text + 1 command", "Ignored".</summary>
public sealed record Decision(DecisionKind Kind, string Label, string? Detail = null);

/// <summary>The caption line.</summary>
/// <param name="Text">The words (live, or final).</param>
/// <param name="Parts">For a final caption, its pieces in spoken order with how each was routed; empty otherwise.</param>
/// <param name="UtteranceId">The utterance shown.</param>
/// <param name="Decision">For a final caption, the router's decision.</param>
public sealed record Caption(CaptionKind Kind, string Text, IReadOnlyList<CaptionPart> Parts, long UtteranceId, Decision? Decision = null)
{
    public static readonly Caption Idle = new(CaptionKind.Idle, "", [], 0);
}

/// <summary>A step in the "Now / Next" area.</summary>
/// <param name="Number">Its number in its plan (from 1).</param>
/// <param name="Of">How many steps the plan has.</param>
public sealed record StepView(string Title, StepKind Kind, StepStatus Status, int Number, int Of, bool Preview);

/// <summary>How the last plan ended.</summary>
public enum ResultKind
{
    Success,
    Preview,
    Failure,
    Cancelled,
    Info,
}

/// <summary>The result line: "Opened Notepad", "Done: 2 steps", "No app called “note r” found".</summary>
public sealed record ResultView(ResultKind Kind, string Text);

/// <summary>A hint, warning, error or question under the caption.</summary>
public sealed record HintView(NoticeKind Kind, string Text);

/// <summary>One line of the history panel.</summary>
/// <param name="At">When it was heard (MonoClock).</param>
/// <param name="Heard">The final transcript.</param>
/// <param name="Outcome">What happened.</param>
public sealed record HistoryEntry(long UtteranceId, TimeSpan At, string Heard, string Outcome, ResultKind Kind);

/// <summary>A short sound to play.</summary>
public enum Earcon
{
    None,

    /// <summary>Hands-free listening on, or awake.</summary>
    ListeningOn,

    /// <summary>Hands-free listening off, or asleep.</summary>
    ListeningOff,

    /// <summary>Something failed.</summary>
    Error,

    /// <summary>The assistant needs an answer.</summary>
    Attention,
}

/// <summary>A sound and/or a sentence for screen readers (UI Automation notification), produced by an event.</summary>
/// <param name="Important">Interrupt what the screen reader is saying (errors, questions).</param>
public sealed record FeedbackCue(Earcon Earcon, string? Announcement, bool Important = false);

/// <summary>Everything the status bar shows at one moment. Immutable; the view draws it.</summary>
public sealed record BarState
{
    public MicState Mic { get; init; }

    /// <summary>The microphone's state in words, for its tooltip and screen readers.</summary>
    public string MicLabel { get; init; } = "";

    /// <summary>Input level, 0–1.</summary>
    public double Level { get; init; }

    public bool HandsFree { get; init; }

    public bool TalkKeyHeld { get; init; }

    public RecognitionMode Mode { get; init; }

    /// <summary>The mode follows focus (Voice Access's "default mode") rather than being fixed by voice.</summary>
    public bool FollowsFocus { get; init; }

    public string ModeLabel { get; init; } = "";

    public Caption Caption { get; init; } = Caption.Idle;

    /// <summary>What to show when the caption is idle: how to talk, or what the bar is waiting for.</summary>
    public string IdleText { get; init; } = "";

    /// <summary>The step running now (or about to), when a plan with a command is under way.</summary>
    public StepView? Now { get; init; }

    /// <summary>The step after it, in the same plan or the next one.</summary>
    public StepView? Next { get; init; }

    /// <summary>Steps waiting after <see cref="Next"/>.</summary>
    public int MoreQueued { get; init; }

    public ResultView? Result { get; init; }

    public HintView? Hint { get; init; }

    /// <summary>While <see cref="Hint"/> is a question: how long until it is taken down (its answer window); zero otherwise.</summary>
    public TimeSpan QuestionLeft { get; init; }

    /// <summary>While <see cref="Hint"/> is a question: its whole answer window, for a countdown; zero otherwise.</summary>
    public TimeSpan QuestionHold { get; init; }

    /// <summary>Characters spelled so far in Spelling mode (null outside it).</summary>
    public string? Spelling { get; init; }

    /// <summary>A microphone or pipeline problem, shown until it clears.</summary>
    public string? Problem { get; init; }

    /// <summary>Steps are shown, not carried out (Layers 5, 7 and 8 are not built yet).</summary>
    public bool Preview { get; init; }

    public bool HelpVisible { get; init; }

    /// <summary>Something can be stopped: an utterance is open or a plan is running.</summary>
    public bool CanStop { get; init; }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<HistoryEntry> History { get; init; } = [];
}
