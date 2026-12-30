using VoicePc.Activation.Endpointing;

namespace VoicePc.Activation;

/// <summary>Layer 2 settings beyond the endpointer's.</summary>
public sealed record ListeningOptions
{
    public EndpointerOptions Endpointer { get; init; } = new();

    /// <summary>RAM pre-roll (architecture doc: 2 s). Must exceed <see cref="TalkKeyLookback"/> + <see cref="EndpointerOptions.LeadingPadding"/>.</summary>
    public TimeSpan RingBuffer { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// When the talk key goes down, the VAD also examines this much audio from before the press, so a
    /// word started a moment before the key is kept. Matches LiveKit's 0.5 s default prefix padding.
    /// </summary>
    public TimeSpan TalkKeyLookback { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// After the talk key is released, keep listening up to this long if the user is still speaking
    /// (people often let go before the last word ends; chat apps offer a "push-to-talk release delay"
    /// for the same reason). Ends at once if the user had already stopped.
    /// </summary>
    public TimeSpan ReleaseTail { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// After the talk key is released, this much silence (silence from before the release counts) means
    /// the user has finished, so listening ends before <see cref="ReleaseTail"/> runs out. Shorter than
    /// the endpointer's trailing padding because the release itself already says "done"; longer than the
    /// gap inside a word ("ap-ple"). Idea from Hex (MIT), which ends its tail on quiet frames.
    /// The trailing padding (150 ms) here gives the behaviour before 20 Dec 2026.
    /// </summary>
    public TimeSpan ReleasePad { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>After the assistant stops speaking, stay deaf this much longer so the room echo dies away.</summary>
    public TimeSpan PlaybackGuard { get; init; } = TimeSpan.FromMilliseconds(150);

    /// <summary>How often <see cref="Speech.InputLevel"/> is published.</summary>
    public TimeSpan LevelInterval { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Stamp events with audio time instead of wall time. Use for WAV replay faster than real time,
    /// where "now" would make every latency look negative.
    /// </summary>
    public bool UseAudioClock { get; init; }

    /// <summary>
    /// Publish <see cref="Speech.UtterancePausing"/> once the end-of-speech pause has begun, so Layer 3
    /// can decode the utterance while the pause runs out instead of after it. The early text is used
    /// only if the utterance then ends with exactly that audio; if the user speaks again it is thrown
    /// away. (Idea from Opensky, which starts Whisper during its pause.)
    /// </summary>
    public bool EarlyDecode { get; init; } = true;

    /// <summary>
    /// How long before the pause ends the early decode starts, at the earliest once the trailing
    /// padding has been heard (the audio is final from then on). 300 ms covers the whole 300 ms command
    /// pause after its 150 ms padding; in dictation (800 ms) it starts at 500 ms of silence, so the
    /// shorter breaths inside a sentence do not each cost a decode. Counted from the mode's own pause also
    /// while the talk key is held (<see cref="EndpointerOptions.HeldCommandPause"/>).
    /// </summary>
    public TimeSpan EarlyDecodeLead { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// 20 Dec 2026: publish <see cref="Speech.UtteranceChunk"/> at a pause of <see cref="ChunkPause"/> once
    /// <see cref="ChunkMin"/> of audio is new, so that a long utterance is decoded piece by piece while the
    /// user still speaks. Off by default.
    /// </summary>
    public bool DecodeWhileSpeaking { get; init; }

    public TimeSpan ChunkPause { get; init; } = TimeSpan.FromMilliseconds(400);

    /// <summary>Shorter pieces would give the recogniser too little context.</summary>
    public TimeSpan ChunkMin { get; init; } = TimeSpan.FromSeconds(5);
}
