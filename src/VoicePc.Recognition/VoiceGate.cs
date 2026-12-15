using VoicePc.Speech;

namespace VoicePc.Recognition;

/// <summary>
/// Settings for <see cref="VoiceGate"/>. Silero VAD says "this is speech", not "this is the user":
/// a colleague two desks away opens it too. In hands-free listening these checks drop what is
/// most likely someone else's voice, before (level) and after (confidence) the final decode.
/// Push-to-talk is never gated: holding the key says the speech is the user's.
/// </summary>
public sealed record VoiceGateOptions
{
    /// <summary>Master switch; off: every utterance is decoded and passed on, as before.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// Hands-free speech must be at least this far above the room's noise floor (dB). The user sits
    /// 40-60 cm from the laptop and is usually 10-15 dB louder at the microphone than a talker 2 m
    /// away; a quiet room through the laptop array measured about −50 dBFS (7 Dec).
    /// </summary>
    public float MinSnrDb { get; init; } = 12f;

    /// <summary>
    /// Hands-free speech more than this far below the user's own speech level (dB) is taken to be
    /// someone else. The level is learnt from push-to-talk utterances, which are known to be the
    /// user's, and from confident hands-free ones (<see cref="LearnFromHandsFreeAbove"/>).
    /// </summary>
    public float MaxDropBelowUserDb { get; init; } = 10f;

    /// <summary>
    /// The user's speech level (dBFS) to start from, before any utterance has been learnt; null:
    /// until then only <see cref="MinSnrDb"/> applies.
    /// </summary>
    public float? UserLevelDbfs { get; init; }

    /// <summary>How many recent user utterances the level is the median of.</summary>
    public int UserLevelWindow { get; init; } = 15;

    /// <summary>
    /// A hands-free utterance also teaches the user's level when its mean word confidence is at least
    /// this and it is at least <see cref="MinSnrDb"/> + 6 dB above the noise floor; null: only
    /// push-to-talk teaches it.
    /// </summary>
    public float? LearnFromHandsFreeAbove { get; init; } = 0.85f;

    /// <summary>
    /// After the decode, a hands-free command whose mean word confidence is below this is dropped:
    /// distant or overlapped speech decodes unsure. Null: no confidence check in command mode.
    /// </summary>
    public float? MinCommandConfidence { get; init; } = 0.5f;

    /// <summary>The same for dictation and spelling (longer text decodes less sure, so it is lower).</summary>
    public float? MinDictationConfidence { get; init; } = 0.4f;

    /// <summary>
    /// The largest boost <see cref="GainNormalizer"/> may give hands-free speech (dB), so faint
    /// far-away speech is not raised to the user's loudness before Parakeet hears it. Push-to-talk
    /// keeps the full boost.
    /// </summary>
    public float HandsFreeMaxGainDb { get; init; } = 12f;
}

/// <summary>Why <see cref="VoiceGate"/> dropped an utterance.</summary>
public enum VoiceGateReason
{
    /// <summary>Not dropped.</summary>
    None,

    /// <summary>The speech was too close to the room's noise floor: far away or very quiet.</summary>
    NearNoiseFloor,

    /// <summary>The speech was much quieter than the user's own voice: someone else in the room.</summary>
    QuieterThanUser,

    /// <summary>The recogniser was unsure of the words: distant, overlapped or mumbled speech.</summary>
    LowConfidence,
}

/// <summary>What <see cref="VoiceGate"/> decided for one utterance, with the figures behind it.</summary>
/// <param name="Reason"><see cref="VoiceGateReason.None"/> when the utterance passes.</param>
/// <param name="SnrDb">Speech level above the noise floor.</param>
/// <param name="UserLevelDbfs">The user's learnt level at the time, or null if none yet.</param>
/// <param name="Confidence">Mean word confidence (post-decode checks only).</param>
public readonly record struct VoiceGateDecision(VoiceGateReason Reason, float SnrDb, float? UserLevelDbfs, float? Confidence = null)
{
    public bool Passed => Reason == VoiceGateReason.None;

    /// <summary>A short line for the console and the trace.</summary>
    public string Describe(float speechLevelDbfs) => Reason switch
    {
        VoiceGateReason.NearNoiseFloor => $"background voice: only {SnrDb:0} dB above the room noise",
        VoiceGateReason.QuieterThanUser => $"background voice: {speechLevelDbfs:0} dBFS, {UserLevelDbfs - speechLevelDbfs:0} dB quieter than you",
        VoiceGateReason.LowConfidence => $"unclear speech: confidence {Confidence:0.00}",
        _ => "passed",
    };
}

/// <summary>
/// Layer 3's check that a hands-free utterance is the user's own voice, close to the laptop: a
/// level check before the decode (so other people's speech costs no Parakeet time) and a confidence
/// check after it. Thread-safe: the final worker calls it, the console may change
/// <see cref="Enabled"/>.
/// </summary>
public sealed class VoiceGate
{
    private readonly object sync = new();
    private readonly Queue<float> userLevels = new();
    private volatile bool enabled;

    public VoiceGate(VoiceGateOptions? options = null)
    {
        Options = options ?? new VoiceGateOptions();
        enabled = Options.Enabled;
    }

    public VoiceGateOptions Options { get; }

    /// <summary>Turns the gate on or off at run time.</summary>
    public bool Enabled
    {
        get => enabled;
        set => enabled = value;
    }

    /// <summary>The user's speech level: the median of recent user utterances, else the configured start value.</summary>
    public float? UserLevelDbfs
    {
        get
        {
            lock (sync)
            {
                if (userLevels.Count == 0)
                {
                    return Options.UserLevelDbfs;
                }
                var sorted = userLevels.Order().ToArray();
                int mid = sorted.Length / 2;
                return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2f;
            }
        }
    }

    /// <summary>True when the gate applies to this utterance (on, and hands-free).</summary>
    public bool Applies(AudioSegment segment) => enabled && segment.Trigger != ActivationTrigger.PushToTalk;

    /// <summary>The level check, before the decode.</summary>
    public VoiceGateDecision BeforeDecode(AudioSegment segment)
    {
        float snr = SnrOf(segment);
        float? user = UserLevelDbfs;
        if (!Applies(segment) || !HasLevel(segment))
        {
            return new VoiceGateDecision(VoiceGateReason.None, snr, user);
        }
        if (snr < Options.MinSnrDb)
        {
            return new VoiceGateDecision(VoiceGateReason.NearNoiseFloor, snr, user);
        }
        if (user is { } level && segment.SpeechLevelDbfs < level - Options.MaxDropBelowUserDb)
        {
            return new VoiceGateDecision(VoiceGateReason.QuieterThanUser, snr, user);
        }
        return new VoiceGateDecision(VoiceGateReason.None, snr, user);
    }

    /// <summary>
    /// The confidence check, after the decode. Also learns the user's level from what is surely
    /// theirs. Empty transcripts pass (Part 2 already treats them as no speech).
    /// </summary>
    public VoiceGateDecision AfterDecode(AudioSegment segment, Transcript transcript)
    {
        float snr = SnrOf(segment);
        float? mean = MeanConfidence(transcript);
        if (!transcript.IsEmpty && HasLevel(segment))
        {
            bool userForSure = segment.Trigger == ActivationTrigger.PushToTalk
                ? mean is null || mean >= 0.5f
                : Options.LearnFromHandsFreeAbove is { } learnAbove && mean >= learnAbove && snr >= Options.MinSnrDb + 6f
                  && (UserLevelDbfs is not { } current || segment.SpeechLevelDbfs >= current - Options.MaxDropBelowUserDb / 2);
            if (userForSure)
            {
                Learn(segment.SpeechLevelDbfs);
            }
        }
        float? user = UserLevelDbfs;
        if (!Applies(segment) || transcript.IsEmpty || mean is not { } confidence)
        {
            return new VoiceGateDecision(VoiceGateReason.None, snr, user, mean);
        }
        float? floor = segment.Mode == RecognitionMode.Command || segment.Mode == RecognitionMode.Sleep
            ? Options.MinCommandConfidence
            : Options.MinDictationConfidence;
        return floor is { } min && confidence < min
            ? new VoiceGateDecision(VoiceGateReason.LowConfidence, snr, user, confidence)
            : new VoiceGateDecision(VoiceGateReason.None, snr, user, confidence);
    }

    /// <summary>The largest gain the normaliser may apply to this utterance.</summary>
    public float MaxGainDb(AudioSegment segment, float normal) =>
        Applies(segment) ? Math.Min(normal, Options.HandsFreeMaxGainDb) : normal;

    /// <summary>Adds one utterance level known to be the user's.</summary>
    public void Learn(float speechLevelDbfs)
    {
        if (float.IsNaN(speechLevelDbfs) || speechLevelDbfs <= -119f)
        {
            return;
        }
        lock (sync)
        {
            userLevels.Enqueue(speechLevelDbfs);
            while (userLevels.Count > Math.Max(1, Options.UserLevelWindow))
            {
                userLevels.Dequeue();
            }
        }
    }

    /// <summary>Mean of the word confidences, or null when the recogniser gave none.</summary>
    public static float? MeanConfidence(Transcript transcript)
    {
        var values = transcript.Words.Where(w => w.Confidence is not null).Select(w => w.Confidence!.Value).ToList();
        return values.Count == 0 ? transcript.Confidence : values.Average();
    }

    private static bool HasLevel(AudioSegment segment) =>
        !float.IsNaN(segment.SpeechLevelDbfs) && segment.SpeechLevelDbfs > -119f;

    private static float SnrOf(AudioSegment segment) =>
        float.IsNaN(segment.NoiseFloorDbfs) || segment.NoiseFloorDbfs <= -119f
            ? float.PositiveInfinity
            : segment.SpeechLevelDbfs - segment.NoiseFloorDbfs;
}
