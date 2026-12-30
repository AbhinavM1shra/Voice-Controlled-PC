using System.Globalization;
using Assistant.Contracts;
using VoicePc;
using VoicePc.Activation;
using VoicePc.Activation.Endpointing;
using VoicePc.Activation.Input;
using VoicePc.Activation.Vad;
using VoicePc.Audio;
using VoicePc.Platform.Windows.Audio;
using VoicePc.Platform.Windows.Input;
using VoicePc.Recognition;
using VoicePc.Recognition.Models;
using VoicePc.Recognition.Sherpa;
using VoicePc.Speech;

namespace Assistant.Speech.VoicePc;

/// <summary>Settings for <see cref="VoicePcSpeechSource"/>.</summary>
public sealed record VoicePcOptions
{
    /// <summary>The models folder; null: $VOICEPC_MODELS, else models/ found upwards.</summary>
    public string? ModelsDir { get; init; }

    /// <summary>Listen without the talk key (Block 1-2's hands-free mode). The talk key's double tap also toggles it.</summary>
    public bool HandsFree { get; init; }

    /// <summary>Replay this 16 kHz WAV file at real speed instead of the microphone (hands-free, no talk key). For tests.</summary>
    public string? WavPath { get; init; }

    /// <summary>Recordings in place of the microphone; everything else is as with one. For testing the app without a person (24 Dec 2026).</summary>
    public PlayedFiles? Played { get; init; }

    /// <summary>The talk key, as the partner's KeyNames reads it ("RightShift", "F9"); null: Right Shift.</summary>
    public string? TalkKey { get; init; }

    /// <summary>Windows' id of the microphone the user chose (<see cref="Microphone"/>); null: Windows' default, which is also used while that one isn't there.</summary>
    public string? MicrophoneId { get; init; }

    /// <summary>20 Dec 2026: from this length on, another key must come twice to throw away what was said; null: once is enough.</summary>
    public TimeSpan? ConfirmDiscardAfter { get; init; }

    public TimeSpan ConfirmDiscardWithin { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>20 Dec 2026: the global shortcut that types the last dictation again ("ctrl+alt+v"); null or empty: none.</summary>
    public string? TypeLastKey { get; init; }

    /// <summary>
    /// Block 3's live captions (FastConformer, speech.partial). Off by default: the model's licence
    /// (NVIDIA NGC terms) is unresolved, and Part 2 never acts on partial text.
    /// </summary>
    public bool LiveCaptions { get; init; }

    /// <summary>
    /// The final recogniser, by its name in <see cref="ModelCatalog"/> (understand.yaml speech.model). When it isn't on this PC, or not whole,
    /// Parakeet TDT v2 is used, and the notes say so.
    /// </summary>
    public string Model { get; init; } = ModelCatalog.ParakeetTdtV2Int8.Name;

    /// <summary>Check every Parakeet file against its pinned SHA-256 before loading (about a second).</summary>
    public bool VerifyModels { get; init; } = true;

    public int AsrThreads { get; init; } = 4;

    /// <summary>Phrases biasing every utterance (app names); the screen's go to <see cref="VoicePcSpeechSource.ScreenHotwords"/>.</summary>
    public IReadOnlyList<string> FixedHotwords { get; init; } = [];

    /// <summary>
    /// Block 4's check on its own hotwords (<see cref="HotwordRecheck"/>): a short utterance whose
    /// boosted decode comes back below this confidence is decoded again without hotwords, and keeps
    /// the better confidence of each word when the words are the same. Assistant.Voice passes what
    /// Block 9 runs without asking (0.85), above Part 2's thresholds.confident. Null: never (one decode).
    /// </summary>
    public double? HotwordRecheckBelow { get; init; }

    /// <summary>
    /// Short clips are decoded with and without hotwords at the same time, instead of a second decode after an
    /// unsure first one (understand.yaml speech.recheck_side_by_side). The words and confidences are the same.
    /// </summary>
    public bool RecheckSideBySide { get; init; }

    /// <summary>
    /// Feedback experiment 1 (Assistant.Voice --feedback): in dictation mode, decode every utterance
    /// a second time without hotwords (<see cref="SecondDecode"/>, <see cref="VoicePcSpeechSource.OnUnboosted"/>).
    /// </summary>
    public bool DecodeWithoutHotwords { get; init; }

    /// <summary>
    /// Feedback round 3 (Assistant.Voice --feedback): a dictation cut at the length limit is cut at the
    /// last end of a sentence instead, and the rest goes into the next one (<see cref="LengthCut"/>).
    /// </summary>
    public bool CutAtSentences { get; init; }

    /// <summary>
    /// Block 3's voice gate: in hands-free listening, drop speech that is most likely someone else's
    /// (much quieter than the user, too close to the room noise, or decoded unsure). Push-to-talk is
    /// never gated. Null: no gate. <see cref="VoicePcSpeechSource.Gate"/> turns it on and off at run time.
    /// </summary>
    public VoiceGateOptions? VoiceGate { get; init; } = new();

    /// <summary>
    /// Which Windows capture processing to ask for: Speech (default), Communications (the call
    /// pipeline, where Windows Voice Clarity and OEM voice isolation such as Lenovo's "Only My
    /// Voice" usually run), Default or Raw.
    /// </summary>
    public CaptureCategory MicMode { get; init; } = CaptureCategory.Speech;

    /// <summary>
    /// Decode during the end-of-speech pause (Layer 2's UtterancePausing): the text is ready up to
    /// about 150 ms sooner after a command. --no-early-decode turns it off.
    /// </summary>
    public bool EarlyDecode { get; init; } = true;

    /// <summary>Decode a long utterance piece by piece at its pauses (Layer 2's UtteranceChunk; understand.yaml dictation.decode_while_speaking).</summary>
    public bool DecodeWhileSpeaking { get; init; }

    /// <summary>How much silence after (or around) the talk key's release ends listening (understand.yaml dictation.release_pad_ms).</summary>
    public TimeSpan ReleasePad { get; init; } = new ListeningOptions().ReleasePad;

    /// <summary>The silence that ends a command while the talk key is held (understand.yaml pauses.held_command_pause_ms).</summary>
    public TimeSpan HeldCommandPause { get; init; } = new EndpointerOptions().HeldCommandPause;

    /// <summary>The silence that ends a command heard hands-free (understand.yaml pauses.hands_free_command_pause_ms).</summary>
    public TimeSpan HandsFreeCommandPause { get; init; } = new EndpointerOptions().HandsFreeCommandPause;

    /// <summary>
    /// Whether these words are a whole command as they are ("stop", "yes"), so that the ordinary pause ends them, not
    /// <see cref="HeldCommandPause"/> or <see cref="HandsFreeCommandPause"/>. The flag says whether the talk key is down.
    /// Asked with each early decode's text, on the recogniser's thread: keep it short. Null: no words are.
    /// </summary>
    public Func<string, bool, bool>? IsWholeCommand { get; init; }

    /// <summary>
    /// Whether more must follow these words ("open a new tab and"), so that only <see cref="UnfinishedCommandPause"/> ends
    /// the command. Asked like <see cref="IsWholeCommand"/>. Null: nothing says so.
    /// </summary>
    public Func<string, bool>? IsUnfinishedCommand { get; init; }

    /// <summary>The silence that ends a command that is clearly not finished (understand.yaml pauses.unfinished_command_pause_ms).</summary>
    public TimeSpan UnfinishedCommandPause { get; init; } = new EndpointerOptions().UnfinishedCommandPause;

    /// <summary>For tests: the replayed file is heard as if the talk key were held from start to end, instead of hands-free.</summary>
    public bool WavHoldsKey { get; init; }

    /// <summary>
    /// For tests of the running app: no microphone, but the WAV files given to <see cref="VoicePcSpeechSource.HearAsync"/>, heard
    /// in a quiet room. Everything else, the talk key's hook too, is as in use.
    /// </summary>
    public bool HearFiles { get; init; }
}

/// <summary>Speech started: Block 2 confirmed speech and opened an utterance.</summary>
/// <param name="TMs">App time of the start of speech.</param>
public sealed record SpeechStart(int UtteranceId, long TMs, Contracts.Activation Activation);

/// <summary>Speech ended: Block 2 closed the utterance (the transcript follows).</summary>
/// <param name="SpeechEndMs">App time the speech itself ended.</param>
/// <param name="ClosedMs">App time Block 2 closed the utterance (after the end-of-speech pause).</param>
public sealed record SpeechEnd(int UtteranceId, long SpeechEndMs, long ClosedMs, EndReason Reason, bool Cancelled);

/// <summary>Block 3's own figures for one decode, raised just before its speech.final or speech.no_speech.</summary>
/// <param name="DecodeMs">The partner's decode time (Transcript.DecodeTime): part of latency_ms, which runs from the end of speech.</param>
/// <param name="Hotwords">How many hotwords the decode was biased towards.</param>
/// <param name="ShiftHeld">Shift was held with the talk key (the partner's "force typing"; Part 2 has no field for it yet).</param>
/// <param name="Ignored">Why the voice gate left the utterance out (levels and confidence, no words), or null.</param>
/// <param name="SpeechDbfs">How loud the speech was, or null when it was not measured.</param>
/// <param name="NoiseDbfs">How loud the room was before it, or null when it was not measured.</param>
public sealed record DecodeInfo(int UtteranceId, int DecodeMs, int Hotwords, bool ShiftHeld, string? Ignored = null,
    float? SpeechDbfs = null, float? NoiseDbfs = null);

/// <summary>The audio of one decoded utterance (feedback round 3), raised just before its speech.final or speech.no_speech.</summary>
/// <param name="Ms">All the audio decoded.</param>
/// <param name="LimitMs">Block 2's hard limit: at this length it cuts wherever it is.</param>
/// <param name="PauseLimitMs">From this length on, Block 2 cuts at the first short pause.</param>
/// <param name="BeforeMs">Audio kept before speech started.</param>
/// <param name="AfterMs">Audio kept after speech ended.</param>
/// <param name="CarriedInMs">Audio at the start taken over from the dictation before, which was cut at the limit.</param>
/// <param name="CarriedOutMs">Audio left to the dictation after, because this one was cut at the limit.</param>
public sealed record SegmentAudio(int UtteranceId, int Ms, int LimitMs, int PauseLimitMs, int BeforeMs, int AfterMs, int CarriedInMs = 0, int CarriedOutMs = 0);

/// <summary>
/// Blocks 1-4 from the VoicePc projects, in-process, wired
/// ListeningHost -> RecognitionHost: WASAPI microphone (or a
/// WAV replay), Silero VAD and the endpointer (300 ms in command mode, 800 ms in dictation; see
/// <see cref="SetMode"/>), Parakeet TDT with hotwords. Each final transcript becomes speech.final
/// (or speech.no_speech when it has no words). Audio stays in memory: nothing is written to disk.
/// Events are raised on a background thread, in utterance order.
/// </summary>
public sealed class VoicePcSpeechSource : ISpeechSource, IAsyncDisposable
{
    private readonly VoicePcOptions _options;
    private readonly AppClock _clock;
    private readonly ListeningHost _listening;
    private readonly RecognitionHost _recognition;
    private readonly ISegmentRecognizer _final;
    private readonly SecondDecode? _second;
    private readonly IStreamingRecognizer? _live;
    private readonly VoiceGate? _gate;
    private readonly ListeningOptions _limits;
    private readonly LengthCut? _cut;
    private readonly FileMicrophone? _files;
    private TalkKeyHook? _talkKey;
    private Task? _pump;
    private int _disposed;

    private VoicePcSpeechSource(VoicePcOptions options, AppClock clock, ActivationController activation, ListeningHost listening,
        RecognitionHost recognition, ISegmentRecognizer final, IStreamingRecognizer? live, MutableHotwordSource screenHotwords, IReadOnlyList<string> notes,
        VoiceGate? gate, ListeningOptions limits, LengthCut? cut, FileMicrophone? files)
    {
        _options = options;
        _files = files;
        _clock = clock;
        Activation = activation;
        _listening = listening;
        _recognition = recognition;
        _final = final;
        if (final is HotwordRecheck recheck)
        {
            recheck.Rechecked += (same, cost) => OnNotice(string.Create(CultureInfo.InvariantCulture, $"Block 4: heard unsure with hotwords, so decoded again without them ({cost.TotalMilliseconds:0} ms): ") +
                (same ? "the same words, so each word kept its better confidence" : "other words, so the boosted result stands"));
        }
        _second = final as SecondDecode;
        _live = live;
        _gate = gate;
        _limits = limits;
        _cut = cut;
        ScreenHotwords = screenHotwords;
        Notes = notes;
    }

    public event Action<SpeechResult> OnFinal = delegate { };
    public event Action<SpeechPartial> OnPartial = delegate { };

    /// <summary>Sound, but no words (a cough): speech.no_speech.</summary>
    public event Action<SpeechNoSpeech> OnNoSpeech = delegate { };

    /// <summary>Speech started: the trigger for reading the screen and for block 6b's prewarm.</summary>
    public event Action<SpeechStart> OnSpeechStarted = delegate { };

    /// <summary>The utterance closed (its transcript follows unless it was cancelled).</summary>
    public event Action<SpeechEnd> OnSpeechEnded = delegate { };

    /// <summary>
    /// Every event of his Blocks 1-4, unchanged and in order, before it is mapped (microphone,
    /// talk key, levels, live and final text): what his status bar reads (Block 11, via BarFeed).
    /// The audio itself (<see cref="UtteranceAudio"/>) is not passed on.
    /// </summary>
    public event Action<SpeechEvent> OnEvent = delegate { };

    /// <summary>
    /// A key other than the talk key went down on the physical keyboard (not this app's typing, and not Shift, Ctrl,
    /// Alt or the Windows key, which do nothing by themselves).
    /// Raised on the keyboard hook's thread: keep handlers short. Never raised when a WAV file is replayed.
    /// </summary>
    public event Action OnUserKey = delegate { };

    /// <summary>Any key at all, the talk key and Shift too, went down on the physical keyboard. Like <see cref="OnUserKey"/> otherwise.</summary>
    public event Action OnAnyKey = delegate { };

    /// <summary>A key asked to discard a long dictation, and a second one will. On the keyboard hook's thread, like <see cref="OnUserKey"/>.</summary>
    public event Action OnDiscardAsked = delegate { };

    /// <summary>The type-last shortcut was pressed. On the keyboard hook's thread, like <see cref="OnUserKey"/>.</summary>
    public event Action OnTypeLast = delegate { };

    /// <summary>Block 3's decode time and hotword count, just before each final.</summary>
    public event Action<DecodeInfo> OnDecoded = delegate { };

    /// <summary>
    /// Feedback experiment 1 (<see cref="VoicePcOptions.DecodeWithoutHotwords"/>): the same audio
    /// decoded without hotwords, just before its speech.final. Dictation mode only.
    /// </summary>
    public event Action<UnboostedText> OnUnboosted = delegate { };

    /// <summary>Feedback round 3: how much audio each utterance had, just before its final.</summary>
    public event Action<SegmentAudio> OnAudio = delegate { };

    /// <summary>Something the user should know: microphone state, recognition errors, the talk key.</summary>
    public event Action<string> OnNotice = delegate { };

    /// <summary>Block 2's controls: talk key, hands-free, the mode that picks the end-of-speech pause.</summary>
    public ActivationController Activation { get; }

    /// <summary>App time on his clock (his events' Time); Block 11's feed uses the same one.</summary>
    public AppClock Clock => _clock;

    /// <summary>The recogniser that was loaded can make a confident "Yeah." of a noise (<see cref="ModelSpec.HearsYeahInNoise"/>).</summary>
    public bool HearsYeahInNoise => ModelCatalog.Find(_final.Name)?.HearsYeahInNoise == true;

    /// <summary>The screen's hotwords (control names, command phrases for the mode), replaced per snapshot.</summary>
    public MutableHotwordSource ScreenHotwords { get; }

    /// <summary>Block 3's voice gate (hands-free only), or null when it was not built; <see cref="VoiceGate.Enabled"/> toggles it.</summary>
    public VoiceGate? Gate => _gate;

    /// <summary>What was loaded, for the console.</summary>
    public IReadOnlyList<string> Notes { get; }

    /// <summary>The talk key's name: "RightShift".</summary>
    public string TalkKeyName => DescribeTalkKey(_options.TalkKey);

    /// <summary>The same before anything is loaded, from the option (null: the default key).</summary>
    public static string DescribeTalkKey(string? talkKey) => KeyNames.Describe(TalkKeyCode(talkKey));

    /// <summary>Completes when a replayed WAV file has been processed and its last event raised.</summary>
    public Task Finished => _pump ?? Task.CompletedTask;

    /// <summary>
    /// Block 12 -> Block 4: the hotwords for the screen in front, read once per utterance by the
    /// final pass: the on-screen control names and the command phrases for the current mode, each
    /// also with a capital first letter (the recogniser capitalises a phrase's first word).
    /// </summary>
    public void SetScreenHotwords(IEnumerable<string> controlNames, IEnumerable<string> commandPhrases) =>
        ScreenHotwords.Set(HotwordLists.WithCapitals(controlNames.Concat(commandPhrases)));

    /// <summary>Loads the models and builds Blocks 1-4 (slow: seconds). Throws when a model is missing.</summary>
    public static VoicePcSpeechSource Create(VoicePcOptions options, IClock clock)
    {
        var modelsDir = ModelsFolder.Resolve(options.ModelsDir);
        var notes = new List<string> { $"Models: {modelsDir}" };
        var sileroPath = VadPath(modelsDir);

        var screenHotwords = new MutableHotwordSource();
        IHotwordSource hotwords = options.FixedHotwords.Count > 0
            ? new CompositeHotwordSource(screenHotwords, new StaticHotwordSource(options.FixedHotwords))
            : screenHotwords;
        ISegmentRecognizer? final = null;
        IStreamingRecognizer? live = null;
        ListeningHost? listening = null;
        try
        {
            final = Recognizer(options, modelsDir, notes);
            if (options.LiveCaptions)
            {
                var spec = ModelCatalog.FastConformerStreaming80ms;
                var files = ModelFiles.Locate(spec, modelsDir) ?? throw new FileNotFoundException($"--live-captions: {spec.Name} not found in {modelsDir}.");
                files.EnsurePresent();
                if (options.VerifyModels) files.VerifyHashes();
                live = new SherpaStreamingRecognizer(new SherpaStreamingOptions { Model = files });
                notes.Add($"Live captions: {live.Name}, {spec.Licence}");
            }

            VoiceGate? gate = options.VoiceGate is { } gateOptions ? new VoiceGate(gateOptions) : null;
            if (gate is not null)
            {
                var g = gate.Options;
                notes.Add(string.Create(CultureInfo.InvariantCulture, $"Block 3: voice gate {(g.Enabled ? "on" : "off")} for hands-free speech: at least {g.MinSnrDb:0} dB above the room noise, ") +
                    string.Create(CultureInfo.InvariantCulture, $"at most {g.MaxDropBelowUserDb:0} dB quieter than your voice") +
                    (g.MinCommandConfidence is { } cc ? string.Create(CultureInfo.InvariantCulture, $", commands heard at {cc:0.00}+") : "") +
                    (g.MinDictationConfidence is { } dc ? string.Create(CultureInfo.InvariantCulture, $", dictation at {dc:0.00}+") : ""));
            }

            var activation = new ActivationController();
            var replay = options.WavPath is not null;
            activation.SetMode(RecognitionMode.Command);
            if (options.HandsFree || replay && !options.WavHoldsKey) activation.SetHandsFree(true);
            var soundFiles = options.HearFiles && !replay ? new FileMicrophone() : null;
            IAudioSource source = replay
                ? new WavFileSource(options.WavPath!, realTime: true)
                : options.Played is { } played ? played.AsMicrophone()
                : soundFiles is not null ? soundFiles
                : options.MicrophoneId is { } chosen ? new ChosenMicrophone(chosen, WindowsMicrophones.ReadNow(), Capture)
                : Capture(null);
            IAudioSource Capture(string? id) => new WasapiSpeechCapture(new WasapiCaptureOptions { DeviceId = id, Category = options.MicMode });
            var vad = new SileroVad(new SileroVadOptions { ModelPath = sileroPath });
            var limits = new ListeningOptions
            {
                EarlyDecode = options.EarlyDecode,
                ReleasePad = options.ReleasePad,
                DecodeWhileSpeaking = options.DecodeWhileSpeaking,
                Endpointer = new EndpointerOptions
                {
                    HeldCommandPause = options.HeldCommandPause,
                    HandsFreeCommandPause = options.HandsFreeCommandPause,
                    UnfinishedCommandPause = options.UnfinishedCommandPause,
                },
            };
            listening = new ListeningHost(source, vad, activation, limits);
            if (options.EarlyDecode) notes.Add("Block 3: decodes during the end-of-speech pause (the text is kept only if no more speech follows)");
            // The plain decode (no hotwords) goes straight to his SherpaOfflineRecognizer, which locks: it can run beside Block 3's.
            var recogniser = final;
            var cut = options.CutAtSentences ? new LengthCut(listening.Events, hear: audio => TranscriptBuilder.Words(recogniser.Recognize(audio, null))) : null;
            if (cut is not null) notes.Add(string.Create(CultureInfo.InvariantCulture, $"Block 2 (feedback): a dictation cut at its length limit ({limits.Endpointer.SoftSplitAfter.TotalSeconds:0}-{limits.Endpointer.MaxSegment.TotalSeconds:0} s) is cut between sentences, and the rest goes into the next one"));
            var recognition = new RecognitionHost(cut?.Events ?? listening.Events, final, live, hotwords, new RecognitionOptions(), gate: gate,
                heardEarly: (id, text) =>
                {
                    if (options.IsWholeCommand?.Invoke(text, activation.TalkKeyHeld) == true) activation.CommandComplete(id);
                    else if (options.IsUnfinishedCommand?.Invoke(text) == true) activation.CommandUnfinished(id);
                });
            notes.Add(replay ? $"Input: {options.WavPath} (replayed at real speed{(options.WavHoldsKey ? ", as if the talk key were held" : "")})"
                : options.Played is { } list ? $"Input: {list.Files.Count} recording(s) instead of the microphone"
                : soundFiles is not null ? "Input: sound files only, for tests; the microphone is not used"
                : $"Input: the default microphone (WASAPI, {options.MicMode.ToString().ToLowerInvariant()} category)");
            return new VoicePcSpeechSource(options, new AppClock(clock), activation, listening, recognition, final, live, screenHotwords, notes, gate, limits, cut, soundFiles);
        }
        catch
        {
            final?.Dispose();
            live?.Dispose();
            listening?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }
    }

    /// <summary>The voice activity model's file; throws when it is missing.</summary>
    internal static string VadPath(string modelsDir)
    {
        var path = Path.Combine(modelsDir, "silero_vad.onnx");
        return File.Exists(path) ? path
            : throw new FileNotFoundException($"{path} not found. Run scripts\\get-models.ps1 -NoLive, or pass --models <folder>.");
    }

    /// <summary>The files of the model that was asked for, else those of Parakeet TDT v2; throws when that is missing, too.</summary>
    internal static ModelFiles Chosen(VoicePcOptions options, string modelsDir, List<string> notes)
    {
        var usual = ModelCatalog.ParakeetTdtV2Int8;
        var wanted = ModelCatalog.Find(options.Model) is { Kind: ModelKind.NemoTransducer } known ? known
            : throw new ArgumentException($"speech.model: \"{options.Model}\" is not one of {string.Join(", ", ModelCatalog.All.Where(m => m.Kind == ModelKind.NemoTransducer).Select(m => m.Name))}.");
        if (wanted != usual)
        {
            try
            {
                return Whole(wanted);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                notes.Add($"Block 3: {wanted.Name} can't be used ({e.Message}), so {usual.Name} is");
            }
        }
        return Whole(usual);

        ModelFiles Whole(ModelSpec spec)
        {
            var files = ModelFiles.Locate(spec, modelsDir) ?? throw new FileNotFoundException($"{spec.Name} not found in {modelsDir}. Run scripts\\get-models.ps1 -NoLive.");
            files.EnsurePresent();
            if (options.VerifyModels) files.VerifyHashes();
            return files;
        }
    }

    /// <summary>Block 3's final recogniser with Block 4's checks around it; throws when the model is missing.</summary>
    internal static ISegmentRecognizer Recognizer(VoicePcOptions options, string modelsDir, List<string> notes)
    {
        var parakeet = Chosen(options, modelsDir, notes);
        ISegmentRecognizer final = new SherpaOfflineRecognizer(new SherpaOfflineOptions { Model = parakeet, NumThreads = options.AsrThreads, EnableHotwords = true, MaxParallel = options.RecheckSideBySide ? 2 : 1 });
        notes.Add($"Block 3: {final.Name}, hotwords {(final.SupportsHotwords ? "on" : "off")}, {parakeet.Spec.Licence}");
        if (options.HotwordRecheckBelow is { } below && final.SupportsHotwords)
        {
            TimeSpan? sideBySide = options.RecheckSideBySide ? HotwordRecheck.DefaultSideBySideUpTo : null;
            final = new HotwordRecheck(final, below, sideBySideUpTo: sideBySide);
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"Block 4: a short utterance heard below {below:0.00} with hotwords is decoded again without them") +
                (sideBySide is { } upTo ? string.Create(CultureInfo.InvariantCulture, $" (up to {upTo.TotalSeconds:0} s of audio: both at the same time)") : ""));
        }
        if (options.DecodeWithoutHotwords && final.SupportsHotwords)
        {
            final = new SecondDecode(final);
            notes.Add("Block 4 (feedback): in dictation every utterance is also decoded without hotwords, to compare");
        }
        return final;
    }

    /// <summary>Starts listening, and the talk key unless a WAV file is replayed.</summary>
    public void Start()
    {
        _pump = Task.Run(PumpAsync);
        _recognition.Start();
        if (_options is { WavPath: not null, WavHoldsKey: true }) Activation.TalkKeyDown(MonoClock.Now, shift: false);
        _listening.Start();
        if (_options.WavPath is null)
        {
            _talkKey = new TalkKeyHook(Activation, new PushToTalkOptions
            {
                VirtualKey = TalkKeyCode(_options.TalkKey),
                ConfirmDiscardAfter = _options.ConfirmDiscardAfter,
                ConfirmDiscardWithin = _options.ConfirmDiscardWithin,
            }, _options.TypeLastKey is { Length: > 0 } shortcut ? KeyShortcut.Parse(shortcut) : null);
            _talkKey.DiscardAsked += _ => OnDiscardAsked();
            _talkKey.ShortcutPressed += () => OnTypeLast();
            if (_talkKey.ShortcutWarning is { } warning) OnNotice(warning);
            _talkKey.UserKeyDown += e =>
            {
                if (!KeyNames.IsModifier(e.VirtualKey)) OnUserKey();
            };
            _talkKey.PhysicalKeyDown += _ => OnAnyKey();
            _talkKey.KeyUpLost += _ => OnNotice($"{TalkKeyName}'s release never reached voice control (a Windows prompt or an admin window had the keyboard), so listening stopped.");
        }
    }

    /// <summary>
    /// Part 2's mode, so Block 2 ends speech after the right pause: 300 ms in command mode, 800 ms
    /// in dictation (the partner's defaults). Call whenever Part 2's mode can change.
    /// </summary>
    public void SetMode(Mode mode)
    {
        Activation.SetMode(SpeechMapping.RecognitionModeOf(mode));
        if (_second is not null) _second.Enabled = mode == Mode.Dictation;
    }

    public void SetHandsFree(bool on) => Activation.SetHandsFree(on);

    /// <summary>
    /// For tests (<see cref="VoicePcOptions.HearFiles"/>): this 16 kHz WAV file is heard as if it were spoken now, with the
    /// talk key held from its first sound to its last, or with the key left alone. Completes when it has been heard.
    /// </summary>
    public async Task HearAsync(string wavPath, bool holdTalkKey)
    {
        if (_files is null) throw new InvalidOperationException("Sound files are heard only with --hear-files.");
        var heard = _files.HearAsync(wavPath); // read before the key goes down: a file that cannot be read holds nothing
        if (holdTalkKey) Activation.TalkKeyDown(MonoClock.Now, shift: false);
        try
        {
            await heard.ConfigureAwait(false);
        }
        finally
        {
            if (holdTalkKey) Activation.TalkKeyUp(MonoClock.Now);
        }
    }

    private async Task PumpAsync()
    {
        await foreach (var e in _recognition.Events.ReadAllAsync().ConfigureAwait(false))
        {
            if (e is not UtteranceAudio)
            {
                try
                {
                    OnEvent(e);
                }
                catch (Exception ex)
                {
                    // The bar's feed must not stop the speech stream either.
                    OnNotice($"Speech event listener failed: {ex.GetType().Name}: {ex.Message}");
                }
            }
            try
            {
                switch (e)
                {
                    case UtteranceStarted s:
                        OnSpeechStarted(new SpeechStart(checked((int)s.UtteranceId), _clock.Ms(s.SpeechStart), SpeechMapping.ActivationOf(s.Trigger)));
                        break;
                    case UtteranceEnded ended:
                        var segment = ended.Segment;
                        OnSpeechEnded(new SpeechEnd(checked((int)segment.Id), _clock.Ms(segment.SpeechEnd), _clock.Ms(ended.Time),
                            SpeechMapping.EndReasonOf(segment.EndReason), segment.EndReason == SegmentEndReason.Cancelled));
                        break;
                    case TranscriptPartial p:
                        OnPartial(new SpeechPartial { TMs = _clock.Ms(p.Time), UtteranceId = checked((int)p.UtteranceId), Text = p.Text });
                        break;
                    case TranscriptFinal f:
                        if (f.Transcript.Ignored is { } why)
                        {
                            OnNotice($"Ignored #{f.Segment.Id}, {why}");
                        }
                        OnDecoded(SpeechMapping.DecodeOf(f));
                        OnAudio(SpeechMapping.AudioOf(f.Segment, _limits.Endpointer, _cut?.TakeCarried(f.Segment.Id) ?? default));
                        if (_second?.Take(f.Transcript.Text) is { } taken)
                        {
                            OnUnboosted(UnboostedText.Of(f, taken.Plain, taken.Cost));
                        }
                        switch (SpeechMapping.FromFinal(f, _clock))
                        {
                            case SpeechResult result: OnFinal(result); break;
                            case SpeechNoSpeech none: OnNoSpeech(none); break;
                        }
                        break;
                    case RecognitionError error:
                        OnNotice($"Block 3 could not decode utterance {error.UtteranceId}: {error.Message}");
                        break;
                    case CaptureStatusChanged status:
                        OnNotice($"Microphone: {status.Status.State}{(status.Status.DeviceName is { } d ? $" ({d})" : "")}{(status.Status.Detail is { } detail ? $": {detail}" : "")}");
                        break;
                    case AudioDropped dropped:
                        OnNotice($"Audio lost: {dropped.Packets} packet(s), {dropped.Reason}");
                        break;
                }
            }
            catch (Exception ex)
            {
                // A handler's bug must not stop the speech stream.
                OnNotice($"Speech event handler failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private static int TalkKeyCode(string? talkKey) => talkKey is { } name ? KeyNames.Parse(name) : KeyNames.RightShift;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _talkKey?.Dispose();
        await _listening.DisposeAsync().ConfigureAwait(false);
        await _recognition.DisposeAsync().ConfigureAwait(false);
        if (_pump is not null) await _pump.ConfigureAwait(false);
        _final.Dispose();
        _live?.Dispose();
    }
}

/// <summary>Where the models are: --models, $VOICEPC_MODELS, else models/ searched upwards.</summary>
public static class ModelsFolder
{
    public static string Resolve(string? explicitDir)
    {
        if (explicitDir is not null) return Path.GetFullPath(explicitDir);
        if (Environment.GetEnvironmentVariable("VOICEPC_MODELS") is { Length: > 0 } fromEnv && Directory.Exists(fromEnv)) return Path.GetFullPath(fromEnv);
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "models");
                if (File.Exists(Path.Combine(candidate, "silero_vad.onnx"))) return candidate;
            }
        }
        return Path.GetFullPath("models");
    }
}
