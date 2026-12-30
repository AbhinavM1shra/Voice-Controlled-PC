namespace VoicePc.Activation.Endpointing;

/// <summary>
/// Endpointing rules. Defaults come from the architecture doc where it sets them and from the
/// published defaults of comparable voice pipelines elsewhere; every value is user-adjustable.
/// </summary>
public sealed record EndpointerOptions
{
    /// <summary>Pause that ends an utterance in Command mode (doc: 300 ms).</summary>
    public TimeSpan CommandPause { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// 28 Dec 2026: the pause that ends a command while the talk key is held down. The key says the user
    /// is not finished, so a pause to think no longer cuts the command in two (13 to 28 Dec: 51 of 451
    /// push-to-talk utterances ended at the 300 ms pause, and in 29 of them more speech came within 1.5 s).
    /// Letting the key go still ends the command at once. At or below <see cref="CommandPause"/>: no difference.
    /// </summary>
    public TimeSpan HeldCommandPause { get; init; } = TimeSpan.FromMilliseconds(1200);

    /// <summary>
    /// 28 Dec 2026: the pause that ends a command heard hands-free, when longer than <see cref="CommandPause"/>. The host
    /// that sets it says which commands are whole (<see cref="ActivationController.CommandComplete"/>), so that those do
    /// not wait for it; without that, leave it as it is: no difference.
    /// </summary>
    public TimeSpan HandsFreeCommandPause { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// 28 Dec 2026: the pause that ends a command whose words so far cannot be all of it ("open a new tab and"), once the
    /// host has said so (<see cref="ActivationController.CommandUnfinished"/>). It never shortens the other pauses.
    /// </summary>
    public TimeSpan UnfinishedCommandPause { get; init; } = TimeSpan.FromMilliseconds(2500);

    /// <summary>Pause that ends an utterance in Dictation mode (doc: 800 ms).</summary>
    public TimeSpan DictationPause { get; init; } = TimeSpan.FromMilliseconds(800);

    /// <summary>Spelling mode: letters come with pauses between them, so use the dictation value.</summary>
    public TimeSpan SpellingPause { get; init; } = TimeSpan.FromMilliseconds(800);

    /// <summary>Sleep mode only waits for "wake up", a short command.</summary>
    public TimeSpan SleepPause { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// Speech needed before an utterance opens; anything shorter is a blip and is dropped (doc: blips
    /// under 200 ms). Comparable: Pipecat waits 0.2 s, Silero's own segmenter 250 ms.
    /// </summary>
    public TimeSpan MinSpeech { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Longest gap allowed inside the speech that confirms an utterance ("go | to sleep").</summary>
    public TimeSpan MaxGapBeforeConfirm { get; init; } = TimeSpan.FromMilliseconds(160);

    /// <summary>Audio kept before the detected start of speech. OpenAI's server VAD defaults to 300 ms; LiveKit uses 500 ms.</summary>
    public TimeSpan LeadingPadding { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Silence kept after the end of speech, so recognisers see the final consonant decay.</summary>
    public TimeSpan TrailingPadding { get; init; } = TimeSpan.FromMilliseconds(150);

    /// <summary>Hard limit on a segment (doc: segments over 20 s are split); keeps second-pass models inside their windows.</summary>
    public TimeSpan MaxSegment { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>From this length on, <see cref="SoftSplitPause"/> also ends the utterance, so long dictation splits at a breath rather than mid-word.</summary>
    public TimeSpan SoftSplitAfter { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Pause that splits an utterance once it is longer than <see cref="SoftSplitAfter"/>.</summary>
    public TimeSpan SoftSplitPause { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <param name="mode">What is being listened for.</param>
    /// <param name="talkKeyHeld">The talk key is down: a command gets <see cref="HeldCommandPause"/>.</param>
    /// <param name="handsFree">It is not, and the utterance began without it: a command gets <see cref="HandsFreeCommandPause"/>.</param>
    public TimeSpan PauseFor(RecognitionMode mode, bool talkKeyHeld = false, bool handsFree = false) => mode switch
    {
        RecognitionMode.Command when talkKeyHeld && HeldCommandPause > CommandPause => HeldCommandPause,
        RecognitionMode.Command when !talkKeyHeld && handsFree && HandsFreeCommandPause > CommandPause => HandsFreeCommandPause,
        RecognitionMode.Command => CommandPause,
        RecognitionMode.Dictation => DictationPause,
        RecognitionMode.Spelling => SpellingPause,
        RecognitionMode.Sleep => SleepPause,
        _ => CommandPause,
    };
}
