namespace VoicePc.Routing;

/// <summary>Layer 4 settings; every value is user-adjustable (architecture doc, Layer 9 "Settings").</summary>
public sealed record RoutingOptions
{
    /// <summary>
    /// Silence needed before and after a phrase for it to count as a command while dictating
    /// (Dragon's "Pause required before commands", 250 ms by default; Voice Access's "Wait time before
    /// acting" offers 0.1 s to several seconds). 300 ms matches Layer 2's command endpoint.
    /// </summary>
    public TimeSpan CommandPause { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// Lowest word confidence for an isolated exact phrase to count as a command while dictating
    /// ("is recognised confidently"). On this build's synthetic test set, commands said while
    /// dictating and recognised correctly scored 0.70–0.96; misheard phrases scored anywhere from 0.47
    /// to 0.90, so confidence cannot catch them alone (the exact-match rule does most of the work).
    /// Calibrate on the week-1 recordings. Transcripts without confidences pass this test.
    /// </summary>
    public float MinConfidence { get; init; } = 0.6f;

    /// <summary>
    /// Split a dictated utterance at internal pauses of at least <see cref="CommandPause"/>, using
    /// Layer 2's voiced spans and the recogniser's word timings, so "review the budget | next item |
    /// book the venue" yields text, a command and text even when the pauses are shorter than the
    /// dictation endpoint (800 ms).
    /// </summary>
    public bool SplitAtPauses { get; init; } = true;

    /// <summary>
    /// Spelling mode is shelved (7 Dec 2026) and off: no phrase, request or start-up mode enters it,
    /// and the grammar leaves out its phrases (<see cref="Grammar.CommandsYaml.CreateGrammar"/>).
    /// The code stays; set this to true (and build the grammar with <c>spelling: true</c>, with the spelling words added to commands.yaml) to bring it back.
    /// </summary>
    public bool Spelling { get; init; }

    /// <summary>Mode at start-up (the doc's default is Command mode unless a text field has focus).</summary>
    public RecognitionMode StartMode { get; init; } = RecognitionMode.Command;

    /// <summary>
    /// Follow focus: a text field means Dictation, anything else Command (architecture doc, Layer 4
    /// modes table). "command mode" or "dictation mode" fixes the mode until "default mode".
    /// </summary>
    public bool FollowFocus { get; init; } = true;

    /// <summary>"type …" forces text.</summary>
    public IReadOnlyList<string> TypeEscapes { get; init; } = ["type"];

    /// <summary>"command …" forces a command.</summary>
    public IReadOnlyList<string> CommandEscapes { get; init; } = ["command"];

    /// <summary>
    /// Several commands in one utterance ("Open Chrome, close Edge.") are split into one route each,
    /// as Dragonfly's continuous command recognition and Talon allow; at most this many. Zero turns
    /// chaining off (the whole utterance then goes to Layer 5 as one request).
    /// </summary>
    public int MaxChainedCommands { get; init; } = 4;

    /// <summary>Words that join chained commands and are dropped ("open chrome and close edge").</summary>
    public IReadOnlyList<string> ChainConnectors { get; init; } = ["and", "then"];

    /// <summary>
    /// An utterance made only of these (after normalising: "Mm-hmm." → mm, hmm) is ignored rather than
    /// sent anywhere as a command or typed; with the microphone open they are mostly thinking noises
    /// and backchannels.
    /// </summary>
    public IReadOnlyList<string> Fillers { get; init; } = ["um", "umm", "uh", "uhh", "er", "erm", "ah", "hmm", "hm", "mm", "mmm", "mhm", "huh"];
}
