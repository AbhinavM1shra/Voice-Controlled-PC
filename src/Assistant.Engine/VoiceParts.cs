using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Contracts;
using Assistant.Speech.VoicePc;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;

namespace Assistant.Voice;

/// <summary>Command-line options.</summary>
public sealed record VoiceOptions
{
    public string? ModelsDir { get; init; }
    public bool HandsFree { get; init; }
    /// <summary>Replay a 16 kHz WAV file instead of the microphone (for tests); exits when it ends.</summary>
    public string? WavPath { get; init; }
    /// <summary>--wav-held: the replayed file is heard as if the talk key were held from start to end (--wav: hands-free).</summary>
    public bool WavHoldsKey { get; init; }
    /// <summary>
    /// --hear-files (for tests): no microphone; the console's "hold" and "hear" play WAV files into the running app, which is
    /// otherwise as in use. Whoever touches the mouse or the keyboard ends the test.
    /// </summary>
    public bool HearFiles { get; init; }
    public string? TalkKey { get; init; }
    /// <summary>Windows' id of the microphone the user chose; null: Windows' default, which is also used while that one isn't there.</summary>
    public string? MicrophoneId { get; init; }
    /// <summary>Recordings in place of the microphone, with the bar, the talk key and everything else; null: the microphone. Only the app's --play has it.</summary>
    public PlayedFiles? Played { get; init; }
    /// <summary>For tests that really click and type: the name of the only process that it may be done to; null: any. Only the app's --only-in has it.</summary>
    public string? OnlyIn { get; init; }
    /// <summary>How the user wants dictation typed; null: as data/ says.</summary>
    public DictationChoices? Dictation { get; init; }
    /// <summary>What the user has turned off in the app; null: nothing.</summary>
    public FeatureChoices? Features { get; init; }
    /// <summary>What the user has chosen in the app about pointing and gestures; null in the console.</summary>
    public GestureChoices? Gestures { get; init; }
    public bool Act { get; init; } = true;
    /// <summary>Development only: also write the words to the utterance log (never by default).</summary>
    public bool LogWords { get; init; }
    public bool LiveCaptions { get; init; }
    public bool Pretty { get; init; }
    /// <summary>Also print the contract messages (speech.final, mode.decision, intent, action.result) under each block's line.</summary>
    public bool Json { get; init; }
    /// <summary>Block 12: print the app index (every app, or what one name finds) and exit.</summary>
    public string? ListApps { get; init; }
    /// <summary>The utterance log; null: none.</summary>
    public string? LogPath { get; init; } = VoiceLog.DefaultPath();
    /// <summary>Block 11: the partner's status bar at the top of the screen (never with --wav).</summary>
    public bool Bar { get; init; } = true;
    /// <summary>Block 6b: check the model (starting it if need be), ask it a test question, then exit.</summary>
    public bool CheckSlm { get; init; }
    /// <summary>The app: where each kind of model is (24 Dec 2026); null: they are looked for as always.</summary>
    public ModelPlaces? Models { get; init; }

    /// <summary>Block 6b: start the model server (scripts/ovms-gpu.ps1) when nothing answers at slm.openvino_endpoint.</summary>
    public bool StartSlm { get; init; } = true;
    /// <summary>
    /// The app (stage 3 of the new UI, 23 Dec 2026): no model server while longer requests are off. It starts when they are
    /// turned on. The console starts it either way.
    /// </summary>
    public bool ModelServerWhenWanted { get; init; }
    /// <summary>
    /// Block 9: a spoken yes to a question, said holding the talk key, counts only at this speech
    /// confidence or more (a no at any). Holding the key shows it is the user, not the room, so the
    /// bar is lower than hands-free: soft yeses heard right came at 0.66-0.80 and were ignored at the
    /// old 0.8 (15 Dec 2026). --yes-confidence sets it.
    /// </summary>
    public double YesMinConfidence { get; init; } = 0.50;
    /// <summary>
    /// Block 9: the same for a yes heard hands-free (any activation but push-to-talk). Room talk gave
    /// "Yeah." at 0.07-0.72 (2026-12-10), so this stays higher. --hands-free-yes-confidence sets it.
    /// </summary>
    public double HandsFreeYesMinConfidence { get; init; } = 0.65;

    /// <summary>The confidence a spoken yes needs, by how it was heard.</summary>
    public double YesConfidenceFor(Activation activation) =>
        activation == Activation.PushToTalk ? YesMinConfidence : HandsFreeYesMinConfidence;

    /// <summary>A spoken yes heard this way at this confidence is taken (a no always is).</summary>
    public bool TakesYes(Activation activation, double confidence) => confidence >= YesConfidenceFor(activation) - 1e-9;
    /// <summary>--speech-model: another recogniser than understand.yaml speech.model for this run, to compare (28 Dec 2026).</summary>
    public string? SpeechModel { get; init; }
    /// <summary>Block 5's near-command match (14 Dec 2026); --no-near-match turns it off, as before.</summary>
    public bool NearMatch { get; init; } = true;
    /// <summary>
    /// Feedback experiment 1 (15 Dec 2026, dictation only): show and log how sure the model was of
    /// each dictated word. Writes words, but only to demo/output/feedback/&lt;session&gt;.jsonl. Off: nothing changes.
    /// </summary>
    public bool Feedback { get; init; }
    /// <summary>
    /// Feedback round 3, step 3 (17 Dec 2026), an experiment: understand.yaml hotwords.extra (names the recogniser
    /// gets wrong) among Block 4's hotwords in dictation mode. Only with <see cref="Feedback"/>. Off by default.
    /// </summary>
    public bool ExtraHotwords { get; init; }
    /// <summary>
    /// Feedback round 3 (17 Dec 2026): --replay-text in.jsonl out.jsonl types a session's heard words again through
    /// Part 2 as it is now (<see cref="FeedbackReplay"/>) and exits; no microphone, no models, nothing typed.
    /// </summary>
    public (string Input, string Output)? ReplayText { get; init; }
    /// <summary>
    /// Feedback round 3, step 4 (17 Dec 2026): --replay-audio folder out.jsonl takes WAV files through Blocks 2-7 as
    /// dictations, without and with --extra-hotwords, and exits; no microphone, nothing typed.
    /// </summary>
    public (string Input, string Output)? ReplayAudio { get; init; }
    /// <summary>Block 3's voice gate for hands-free speech (drops background voices); --no-voice-gate turns it off.</summary>
    public bool VoiceGate { get; init; } = true;
    /// <summary>--gate-snr: hands-free speech must be this many dB above the room noise (null: the gate's default).</summary>
    public float? GateSnrDb { get; init; }
    /// <summary>--gate-drop: hands-free speech this many dB quieter than the user's own is someone else (null: default).</summary>
    public float? GateDropDb { get; init; }
    /// <summary>--gate-confidence: a hands-free command heard below this mean confidence is dropped (null: default).</summary>
    public float? GateConfidence { get; init; }
    /// <summary>
    /// --ocr-measure (screen perception plan, Week 1, 16 Dec 2026): at the start of each utterance,
    /// also OCR the window in front, alongside the UI Automation read, and log how long it took and how
    /// much it found (an "ocr" line per utterance; no words). For measuring; nothing uses the text yet.
    /// </summary>
    public bool OcrMeasure { get; init; }
    /// <summary>
    /// --no-ocr (Week 2): never fold OCR into the snapshot (no OCR on sparse windows, no second try
    /// when "click X" finds nothing). --ocr-measure and the "ocr" console command still work.
    /// </summary>
    public bool NoOcr { get; init; }
    /// <summary>--no-vision (vision, Week 2): block 6b never sends the window as an image, even to a model that reads images.</summary>
    public bool NoVision { get; init; }

    /// <summary>Talk and act (21 Dec 2026): read answers aloud (--speak), as chat.speak in understand.yaml does.</summary>
    public bool Speak { get; init; }
    /// <summary>--mic-mode: Windows capture processing (speech, communications, default, raw); null: speech.</summary>
    public string? MicMode { get; init; }
    /// <summary>
    /// Vision lane (18 Dec 2026): --gesture, --gesture=mouse, --gesture=all, --gesture=hands (21 Dec), --gesture-record. Off by default: then
    /// nothing vision-related loads (no camera, no models, no threads, no commands).
    /// </summary>
    public Assistant.Vision.GestureFlag Gesture { get; init; } = Assistant.Vision.GestureFlag.None;
    /// <summary>
    /// --takeover-px (idea from Opensky, 16 Dec 2026): while an utterance is handled, moving the
    /// physical mouse more than this many pixels, clicking or typing stops it. 0 turns it off.
    /// Opensky's Windows default is 10; raise it for a shaky hand or a drifting joystick.
    /// 28 Dec 2026: 100, because a brush of the touchpad is more than 10, and moves count only once something is being
    /// done, not while the words are still being worked out.
    /// </summary>
    public int TakeoverPixels { get; init; } = 100;
    /// <summary>--no-early-decode: decode only once the end-of-speech pause is over (as before 16 Dec 2026).</summary>
    public bool EarlyDecode { get; init; } = true;

    public static VoiceOptions Parse(IReadOnlyList<string> args)
    {
        var options = new VoiceOptions();
        for (var i = 0; i < args.Count; i++)
        {
            string Value() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            if (Assistant.Vision.GestureFlag.TryApply(args[i], options.Gesture, out var gesture))
            {
                options = options with { Gesture = gesture };
                continue;
            }
            options = args[i] switch
            {
                "--models" => options with { ModelsDir = Value() },
                "--hands-free" => options with { HandsFree = true },
                "--wav" => options with { WavPath = Value() },
                "--speech-model" => options with { SpeechModel = Value() },
                "--wav-held" => options with { WavPath = Value(), WavHoldsKey = true },
                "--hear-files" => options with { HearFiles = true },
                "--talk-key" => options with { TalkKey = Value() },
                "--no-act" => options with { Act = false },
                "--log-words" => options with { LogWords = true },
                "--log" => options with { LogPath = Value() is var p && p == "none" ? null : p },
                "--live-captions" => options with { LiveCaptions = true },
                "--pretty" => options with { Pretty = true, Json = true },
                "--json" => options with { Json = true },
                "--apps" => options with { ListApps = i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? Value() : "" },
                "--no-bar" => options with { Bar = false },
                "--slm" => options with { CheckSlm = true },
                "--no-slm-start" => options with { StartSlm = false },
                "--yes-confidence" => options with { YesMinConfidence = Confidence(Value()) },
                "--no-near-match" => options with { NearMatch = false },
                "--feedback" => options with { Feedback = true },
                "--extra-hotwords" => options with { ExtraHotwords = true },
                "--replay-text" => options with { ReplayText = (Value(), Value()) },
                "--replay-audio" => options with { ReplayAudio = (Value(), Value()) },
                "--hands-free-yes-confidence" => options with { HandsFreeYesMinConfidence = Confidence(Value(), "--hands-free-yes-confidence") },
                "--no-voice-gate" => options with { VoiceGate = false },
                "--gate-snr" => options with { GateSnrDb = Decibels(args[i], Value()) },
                "--gate-drop" => options with { GateDropDb = Decibels(args[i], Value()) },
                "--gate-confidence" => options with { GateConfidence = (float)Confidence(Value(), "--gate-confidence") },
                "--mic-mode" => options with { MicMode = MicModeName(Value()) },
                "--ocr-measure" => options with { OcrMeasure = true },
                "--no-ocr" => options with { NoOcr = true },
                "--takeover-px" => options with { TakeoverPixels = Pixels(Value()) },
                "--no-early-decode" => options with { EarlyDecode = false },
                "--no-vision" => options with { NoVision = true },
                "--speak" => options with { Speak = true },
                _ => throw new ArgumentException($"Unknown option {args[i]}."),
            };
        }
        if (options.ExtraHotwords && !options.Feedback && options.ReplayAudio is null) throw new ArgumentException("--extra-hotwords is part of the feedback experiment: use it with --feedback.");
        options.Gesture.Check();
        return options;
    }

    private static double Confidence(string text, string option = "--yes-confidence") =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value is >= 0 and <= 1
            ? value
            : throw new ArgumentException($"{option} needs a number from 0 to 1, not {text}.");

    private static float Decibels(string option, string text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value is >= 0 and <= 60
            ? value
            : throw new ArgumentException($"{option} needs a number of dB from 0 to 60, not {text}.");

    private static int Pixels(string text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value is >= 0 and <= 500
            ? value
            : throw new ArgumentException($"--takeover-px needs a whole number of pixels from 0 (off) to 500, not {text}.");

    private static string MicModeName(string text) => text.ToLowerInvariant() switch
    {
        "speech" or "communications" or "default" or "raw" => text.ToLowerInvariant(),
        _ => throw new ArgumentException($"--mic-mode is speech, communications, default or raw, not {text}."),
    };
}

/// <summary>The phrases Block 4 is biased towards besides the names on screen.</summary>
public static class Block4Phrases
{
    /// <summary>The user's folders, which are on no list of apps: "open the downloads folder" was heard as "download server" (28 Dec 2026).</summary>
    public static readonly IReadOnlyList<string> Folders = [.. Assistant.Act.Handlers.AppTable.FolderNames.Where(f => f.Contains(' '))];

    /// <summary>
    /// The command phrases live in the mode; while dictating also the user's vocabulary (formatting.yaml, 12 Dec 2026)
    /// and, with <paramref name="extra"/>, understand.yaml hotwords.extra first (feedback round 3).
    /// </summary>
    /// <param name="gestures">The camera's and the pointer's words (gestures.yaml), when they are on: only while commands are said (24 Dec 2026).</param>
    public static IEnumerable<string> For(UnderstandData data, Mode mode, bool extra = false, IEnumerable<string>? gestures = null)
    {
        IEnumerable<string> phrases = CommandPhrases.Hotwords(data.Commands, mode);
        if (mode == Mode.Command) phrases = phrases.Concat(Folders);
        if (mode == Mode.Command && gestures is not null) return phrases.Union(gestures);
        if (mode != Mode.Dictation) return phrases;
        return (extra ? data.Config.ExtraHotwords : []).Concat(phrases).Concat(data.Formatting.Hotwords);
    }
}

/// <summary>
/// One source of truth for the listening mode: Part 2's. Asleep or spelling as Part 2's router
/// says; otherwise Part 2's own rule on the latest snapshot (a spoken "command mode" / "dictation
/// mode" while focus stays put, else a focused text field means dictation). Each change goes to
/// Block 2, which ends speech after 300 ms in command mode and 800 ms in dictation, so the mode is
/// known before speech ends rather than worked out per utterance.
/// </summary>
public sealed class ModeSync(PipelineState state, Action<Mode> apply)
{
    public Mode? Current { get; private set; }

    public static Mode ModeFor(PipelineState state, ScreenSnapshot screen) => state.Mode switch
    {
        RouterMode.Sleep => Mode.Sleep,
        RouterMode.Spelling => Mode.Spelling,
        _ => state.ListeningMode(screen),
    };

    /// <summary>Works the mode out for this snapshot and tells Block 2 if it changed. True when it changed.</summary>
    public bool Update(ScreenSnapshot screen)
    {
        var mode = ModeFor(state, screen);
        if (mode == Current) return false;
        Current = mode;
        apply(mode);
        return true;
    }
}

/// <summary>Per-utterance timings, app milliseconds (null: not seen).</summary>
/// <summary>
/// Screen perception, Week 2: one OCR read folded into an utterance's snapshot. Counts and times
/// only, never the words.
/// </summary>
public sealed record OcrUse(string Trigger, int Lines, int Named, int Added, int Covered, long CaptureMs, long OcrMs, long TotalMs)
{
    public JsonObject ToJson() => new()
    {
        ["trigger"] = Trigger,
        ["lines"] = Lines,
        ["named"] = Named,
        ["added"] = Added,
        ["covered"] = Covered,
        ["timings_ms"] = new JsonObject { ["capture"] = CaptureMs, ["ocr"] = OcrMs, ["total"] = TotalMs },
    };
}

public sealed record UtteranceTimes
{
    public long? SpeechStartMs { get; set; }
    public long? SpeechEndMs { get; set; }
    public long? ClosedMs { get; set; }
    public long? TranscriptMs { get; set; }
    /// <summary>Block 3's own decode time (inside end of speech -> transcript, with the end-of-speech pause).</summary>
    public long? DecodeMs { get; set; }
    public int? Hotwords { get; set; }
    /// <summary>Why the voice gate left the utterance out, or null (28 Dec 2026).</summary>
    public string? Ignored { get; set; }
    /// <summary>How loud the speech was and the room before it, dBFS (28 Dec 2026: what the voice gate goes by).</summary>
    public float? SpeechDbfs { get; set; }
    public float? NoiseDbfs { get; set; }
    public long? ScreenReadMs { get; set; }
    /// <summary>Controls in the snapshot the utterance was understood against (16 Dec 2026: how much UI Automation found).</summary>
    public int? Controls { get; set; }
    /// <summary>Week 2: what OCR added to the snapshot for this utterance (counts only), or null when it did not run.</summary>
    public OcrUse? Ocr { get; set; }
    /// <summary>How long the transcript waited for the screen read (0: it was ready first).</summary>
    public long? ScreenWaitMs { get; set; }
    public long? IntentMs { get; set; }
    public long? ActionDoneMs { get; set; }

    public static long? Between(long? from, long? to) => from is { } a && to is { } b ? b - a : null;
}

/// <summary>
/// The utterance log (2f): every utterance's confidence, route and timings, one JSON line each,
/// so the "confident" threshold can be set from real speech. No words unless --log-words: ids,
/// reasons, confidences, timings and lengths only. Audio is never written anywhere.
/// </summary>
public sealed class VoiceLog(string? path, bool logWords) : IDisposable
{
    private readonly Lock _gate = new();
    /// <summary>What could not be written yet, because another program had the file. Not more than a few hundred lines wait.</summary>
    private readonly Queue<string> _waiting = new();

    public static string DefaultPath() =>
        Path.Combine(Path.GetDirectoryName(ActLog.DefaultPath())!, "voice-log.jsonl");

    public static JsonObject Entry(SpeechResult speech, IReadOnlyList<(ModeDecision Decision, Intent? Intent)> results,
        IReadOnlyList<ActionResult> actions, UtteranceTimes times, bool logWords, IReadOnlyList<string>? refused = null, JsonObject? slm = null)
    {
        var entry = new JsonObject
        {
            ["time"] = LogSession.Now(), // wall clock and run id (10 Dec): t_ms restarts with every run
            ["session"] = LogSession.Id,
            ["t_ms"] = speech.TMs,
            ["utterance_id"] = speech.UtteranceId,
            ["confidence"] = speech.Confidence,
            ["word_conf"] = new JsonArray(speech.Words.Select(w => (JsonNode?)(w.Conf is { } c ? JsonValue.Create(c) : null)).ToArray()),
            ["words"] = speech.Words.Count,
            ["chars"] = speech.Text.Length,
            ["audio_ms"] = speech.AudioMs,
            ["latency_ms"] = speech.LatencyMs,
            ["activation"] = ContractEnum.ToWire(speech.Activation),
            ["end_reason"] = ContractEnum.ToWire(speech.EndReason),
            ["model"] = speech.Model,
            ["hotwords"] = times.Hotwords,
            ["speech_dbfs"] = times.SpeechDbfs,
            ["noise_dbfs"] = times.NoiseDbfs,
            ["controls"] = times.Controls,
            ["routes"] = new JsonArray(results.Select(r => (JsonNode)Route(r.Decision, r.Intent)).ToArray()),
            ["actions"] = new JsonArray(actions.Select(a => (JsonNode)new JsonObject
            {
                ["intent_id"] = a.IntentId,
                ["status"] = ContractEnum.ToWire(a.Status),
                ["error"] = a.Error,
                ["say"] = a.Say?.Key,
                ["gate_reason"] = a.Say?.Key == SayKeys.ConfirmAsk ? a.Say.Args["reason"]?.DeepClone() : null,
            }).ToArray()),
            ["timings_ms"] = new JsonObject
            {
                ["speech"] = UtteranceTimes.Between(times.SpeechStartMs, times.SpeechEndMs),
                ["end_of_speech_to_transcript"] = UtteranceTimes.Between(times.SpeechEndMs, times.TranscriptMs),
                ["decode"] = times.DecodeMs,
                ["transcript_to_intent"] = UtteranceTimes.Between(times.TranscriptMs, times.IntentMs),
                ["intent_to_action_done"] = UtteranceTimes.Between(times.IntentMs, times.ActionDoneMs),
                ["screen_read"] = times.ScreenReadMs,
                ["screen_wait"] = times.ScreenWaitMs,
            },
        };
        // Phase 0 of "Reliable planning with Qwen3.5-4B" (17 Dec 2026): what came of the utterance, in one word.
        entry["outcome"] = Outcome(actions);
        // Actions not run because the console was in front (10 Dec): action and reason, no words.
        if (times.Ocr is { } ocr) entry["ocr"] = ocr.ToJson();
        if (refused is { Count: > 0 }) entry["refused"] = new JsonArray(refused.Select(r => (JsonNode?)JsonValue.Create(r)).ToArray());
        // Block 6b (Phase 0, 10 Dec 2026): the plan's step tool names and the repair rules that
        // fired. Names only, no words.
        if (slm is { Count: > 0 }) entry["slm"] = slm;
        if (logWords) entry["text"] = speech.Text;
        return entry;
    }

    /// <summary>
    /// Phase 0 (17 Dec 2026): what came of one utterance, for counting reliability from the field log.
    /// failed: a step failed, was blocked or is not supported. dropped: a step was dropped, cancelled
    /// or timed out (a no to Block 9, a stop). asked: Block 9's question is still open. checked:
    /// every step done and read back. unchecked: every step done, at least one not read back. none:
    /// nothing ran (kind none, nothing understood, or no intent).
    /// </summary>
    public static string Outcome(IReadOnlyList<ActionResult> actions)
    {
        if (actions.Count == 0) return "none";
        if (actions.Any(a => a.Status is ActionStatus.Failed or ActionStatus.Blocked or ActionStatus.NotSupported)) return "failed";
        if (actions.Any(a => a.Status is ActionStatus.Dropped or ActionStatus.Cancelled or ActionStatus.Timeout)) return "dropped";
        // A question answered yes shows as needs_confirm, then the step's own result.
        var last = actions.GroupBy(a => a.IntentId).Select(g => g.Last()).ToList();
        if (last.Any(a => a.Status == ActionStatus.NeedsConfirm)) return "asked";
        return last.All(a => a.Verified == true) ? "checked" : "unchecked";
    }

    /// <summary>
    /// Block 6b's field data for one utterance (Phase 0, 10 Dec 2026): the step tool names of its
    /// plan and the SlmRepairs rules that fired while it was handled. Null when there is neither.
    /// </summary>
    public static JsonObject? Slm(IReadOnlyList<string>? planTools, IReadOnlyList<string> repairs, JsonObject? vision = null, string? model = null,
        IReadOnlyList<string>? notAsked = null)
    {
        if (planTools is null && repairs.Count == 0 && vision is null && model is null && notAsked is not { Count: > 0 }) return null;
        var slm = new JsonObject();
        // 21 Dec 2026: why the words were not sent to the model (speech confidence, pre-filter, mode): no words.
        if (notAsked is { Count: > 0 }) slm["not_asked"] = new JsonArray(notAsked.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
        if (planTools is not null) slm["plan_tools"] = new JsonArray(planTools.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray());
        if (repairs.Count > 0) slm["repairs"] = new JsonArray(repairs.Select(r => (JsonNode?)JsonValue.Create(r)).ToArray());
        if (vision is not null) slm["vision"] = vision;
        // Two models (17 Dec 2026): the served model 6b used ("ocr" for a click placed from OCR alone).
        if (model is not null) slm["model"] = model;
        return slm;
    }

    /// <summary>
    /// Vision, Week 2: what was sent to the model as an image, for the log. Sizes, counts and times
    /// only: never the image. Vision on demand (17 Dec 2026): mode, needs_eyes_reason, image_sent and
    /// looks_requested, also when no image went (<paramref name="image"/> null).
    /// </summary>
    public static JsonObject Vision(Assistant.Understand.Assist.SlmImage? image, (int Aims, long Ms, int Failed)? aim = null, int fastClicks = 0,
        (int Anchors, int Ambiguous, long Ms)? anchored = null, Assistant.Understand.Assist.SlmEscalation.VisionDecision? decided = null)
    {
        var vision = new JsonObject();
        if (decided is not null)
        {
            vision["mode"] = decided.Mode switch
            {
                Assistant.Understand.Config.VisionMode.Always => "always",
                Assistant.Understand.Config.VisionMode.Off => "off",
                _ => "on_demand",
            };
            vision["needs_eyes_reason"] = decided.NeedsEyesReason;
            vision["image_sent"] = decided.ImageSent;
            if (decided.LooksRequested > 0) vision["looks_requested"] = decided.LooksRequested;
        }
        if (image is not null)
        {
            vision["width"] = image.Width;
            vision["height"] = image.Height;
            vision["marks"] = image.Marks.Count;
            vision["kb"] = (int)Math.Round(image.Jpeg.Length / 1024.0);
            vision["capture_ms"] = image.CaptureMs;
        }
        // Vision aim (17 Dec 2026): counts and time only, never the words or the points.
        if (aim is { } a)
        {
            vision["aims"] = a.Aims;
            vision["aim_ms"] = a.Ms;
            vision["aim_failed"] = a.Failed;
        }
        // Vision fast click: single clicks that skipped the planner (a count, no words).
        if (fastClicks > 0) vision["fast_clicks"] = fastClicks;
        // OCR text pointing (17 Dec 2026): points placed from OCR words, how many had several
        // places to choose from, and the OCR read plus placing time. Counts only, never the words.
        if (anchored is { } t)
        {
            vision["text_anchors"] = t.Anchors;
            vision["text_ambiguous"] = t.Ambiguous;
        }
        if (anchored is not null || image?.Text.Count > 0) vision["text_ms"] = (image?.TextMs ?? 0) + (anchored?.Ms ?? 0);
        return vision;
    }

    /// <summary>23 Dec 2026: how long the screen took to come to rest after a step, beside the 350 ms every step waited before.</summary>
    public static JsonObject SettleEntry(ActionResult after, Assistant.Act.Platform.Settled settled) => new()
    {
        ["time"] = LogSession.Now(),
        ["session"] = LogSession.Id,
        ["kind"] = "settle",
        ["utterance_id"] = after.UtteranceId,
        ["intent_id"] = after.IntentId,
        ["action"] = ContractEnum.ToWire(after.Action),
        ["ended"] = settled.End.ToString().ToLowerInvariant(),
        ["ms"] = settled.Ms,
        ["pictures"] = settled.Pictures,
    };

    /// <summary>
    /// One step of a Block 6b plan and how it ended (Phase 0, 10 Dec 2026), as its own line: the
    /// later steps run after the utterance's line is written. Tool and status names only, no words.
    /// </summary>
    public static JsonObject StepEntry(Intent intent, ActionResult result, IReadOnlyList<string> repairs)
    {
        var entry = new JsonObject
        {
            ["time"] = LogSession.Now(),
            ["session"] = LogSession.Id,
            ["kind"] = "plan_step",
            ["utterance_id"] = intent.UtteranceId,
            ["intent_id"] = intent.IntentId,
            ["plan_id"] = intent.Args[SlmEscalation.PlanIdArg]?.DeepClone(),
            ["step"] = intent.Args[SlmEscalation.PlanStepArg]?.DeepClone(),
            ["steps"] = intent.Args[SlmEscalation.PlanStepsArg]?.DeepClone(),
            ["tool"] = intent.Args["slm_step"]?.DeepClone(),
            ["action"] = ContractEnum.ToWire(intent.Action),
            ["status"] = ContractEnum.ToWire(result.Status),
            ["error"] = result.Error,
            ["repair"] = intent.Args["slm_repair"] is not null,
        };
        if (repairs.Count > 0) entry["repairs"] = new JsonArray(repairs.Select(r => (JsonNode?)JsonValue.Create(r)).ToArray());
        return entry;
    }

    /// <summary>
    /// Where a Block 6b plan stopped without sending another step, and why (17 Dec 2026), as its own line: the
    /// plan_step lines show only the steps that ran. Tool names and codes only, no words.
    /// </summary>
    /// <param name="controls">17 Dec 2026: how many controls the last read of the screen had (a page not read shows as a
    /// few: live run 14:58, 12 where a page had about 100), and its window's app; no words.</param>
    public static JsonObject StopEntry(int utteranceId, PlanStop stop, ScreenSnapshot? last = null)
    {
        var entry = new JsonObject
        {
            ["time"] = LogSession.Now(),
            ["session"] = LogSession.Id,
            ["kind"] = "plan_stop",
            ["utterance_id"] = utteranceId,
            ["plan_id"] = stop.PlanId,
            ["step"] = stop.Step,
            ["steps"] = stop.Steps,
            ["tool"] = stop.Tool,
            ["why"] = stop.Why,
        };
        if (last is not null)
        {
            entry["controls"] = last.Controls.Count;
            entry["process"] = last.FocusedApp.Process;
        }
        return entry;
    }

    /// <summary>
    /// One OCR read (screen perception plan, Week 1, 16 Dec 2026), as its own line: the engine, the
    /// app, the size of the area read, how long capture and OCR took and how much text was found.
    /// Counts only: the words are never logged, not even with --log-words.
    /// </summary>
    /// <param name="utteranceId">The utterance it ran alongside (--ocr-measure); null for the ocr console command.</param>
    public static JsonObject OcrEntry(Assistant.Act.Platform.ScreenTextRead read, string app, int? utteranceId, int? controls = null) => new()
    {
        ["time"] = LogSession.Now(),
        ["session"] = LogSession.Id,
        ["kind"] = "ocr",
        ["utterance_id"] = utteranceId,
        ["engine"] = read.Engine,
        ["app"] = app,
        ["area"] = new JsonArray([.. read.Area.Select(v => (JsonNode?)JsonValue.Create(v))]),
        ["image_scale"] = read.ImageScale,
        ["lines"] = read.Lines.Count,
        ["words"] = read.WordCount,
        ["controls"] = controls,
        ["timings_ms"] = new JsonObject
        {
            ["capture"] = read.CaptureMs,
            ["ocr"] = read.OcrMs,
        },
    };

    private static JsonObject Route(ModeDecision decision, Intent? intent)
    {
        var route = RouteFields(decision, intent);
        // 17 Dec 2026: why 6b rejected it, as a code (no words); only on a rejection, so other lines stay as they were.
        if (intent?.Args["slm_reject"] is { } reject) route["reject"] = reject.DeepClone();
        return route;
    }

    private static JsonObject RouteFields(ModeDecision decision, Intent? intent) => new()
    {
        ["mode"] = ContractEnum.ToWire(decision.Mode),
        ["known_phrase"] = decision.Checks.KnownPhrase,
        ["valid_in_state"] = decision.Checks.ValidInState,
        ["said_alone"] = decision.Checks.SaidAlone,
        ["confident"] = decision.Checks.Confident,
        ["kind"] = intent is null ? null : ContractEnum.ToWire(intent.Kind),
        ["action"] = intent is null ? null : ContractEnum.ToWire(intent.Action),
        ["reason"] = intent?.Args["reason"]?.DeepClone(),
        ["source"] = intent?.Args["source"]?.DeepClone(),
        ["intent_conf"] = intent?.Confidence,
        // Week 4, for the field report: how well the control name matched, and whether the control
        // was read off the screen (ocr, uia_ocr) or came from UI Automation (null). No words.
        ["match_score"] = intent?.Args["match_score"]?.DeepClone(),
        ["control_source"] = intent?.Args[Assistant.Understand.Commands.CommandEngine.ControlSourceArg]?.DeepClone(),
        // 17 Dec 2026: why block 6b gave nothing to run, in one word (timeout, bad_call, not_said, ...). No words.
        ["slm_rejected_kind"] = intent?.Args[Assistant.Understand.Assist.SlmEscalation.RejectedKindArg]?.DeepClone(),
        // 28 Dec 2026, to count what comes of them: asked about because the words were unsure, a web command read without
        // the model, and how much misheard words sounded like the command they were taken for.
        ["ask_first"] = intent?.Args[Assistant.Understand.Commands.CommandEngine.AskFirstArg]?.DeepClone(),
        ["as_said"] = intent?.Args[Assistant.Understand.Assist.SlmEscalation.AsSaidArg]?.DeepClone(),
        ["sounds_like"] = intent?.Args[UnderstandPipeline.SoundsLikeArg]?.DeepClone(),
        // 21 Dec 2026, chat: a question answered after its plan came to nothing (the old reason), and a hands-free
        // question that was held back (no address word, no recent answer), so the log can tell it from an answer.
        ["chat_from"] = intent?.Args["chat_from"]?.DeepClone(),
        ["chat_held"] = intent?.Args[Assistant.Understand.Assist.SlmEscalation.ChatHeldArg]?.DeepClone(),
    };

    /// <summary>27 Dec 2026: longer requests are on or off from here on, and what has set them: the start, a page of the app, the console.</summary>
    public static JsonObject LongerRequestsEntry(bool on, string by) => new()
    {
        ["time"] = LogSession.Now(),
        ["session"] = LogSession.Id,
        ["kind"] = "longer_requests",
        ["on"] = on,
        ["by"] = by,
    };

    /// <summary>
    /// 28 Dec 2026: something said that never became words to act on, as its own line. In the failed session of that
    /// day 13 of 44 utterances left no trace at all, so nobody could tell why the app had done nothing.
    /// </summary>
    /// <param name="why">One of <see cref="NotHeard"/>'s words.</param>
    /// <param name="detail">Levels and confidences only, no words.</param>
    /// <param name="times">The utterance's own, for how loud it was; null when there was none.</param>
    public static JsonObject NotHeardEntry(string why, int? utteranceId, Activation? activation, long? audioMs, string? detail = null, UtteranceTimes? times = null)
    {
        var entry = new JsonObject
        {
            ["time"] = LogSession.Now(),
            ["session"] = LogSession.Id,
            ["kind"] = "not_heard",
            ["utterance_id"] = utteranceId,
            ["why"] = why,
            ["activation"] = activation is { } a ? ContractEnum.ToWire(a) : null,
            ["audio_ms"] = audioMs,
            ["speech_dbfs"] = times?.SpeechDbfs,
            ["noise_dbfs"] = times?.NoiseDbfs,
        };
        if (detail is not null) entry["detail"] = detail;
        return entry;
    }

    /// <summary>28 Dec 2026: the user moved the mouse, clicked or typed, and what was being done stopped (one line, so the log can count it).</summary>
    /// <param name="during">"acting": a step was running. "thinking": the words were still being worked out.</param>
    public static JsonObject TakeoverEntry(int utteranceId, string what, string during, bool planPaused) => new()
    {
        ["time"] = LogSession.Now(),
        ["session"] = LogSession.Id,
        ["kind"] = "takeover",
        ["utterance_id"] = utteranceId,
        ["what"] = what.Replace(' ', '_'),
        ["during"] = during,
        ["plan_paused"] = planPaused,
    };

    /// <summary>
    /// 17 Dec 2026: an exception that ended an utterance or a plan step, as its own line: the type
    /// and where it was thrown (method names only). The message is left out: it can hold words.
    /// </summary>
    public static JsonObject ErrorEntry(int utteranceId, Exception e) => new()
    {
        ["time"] = LogSession.Now(),
        ["session"] = LogSession.Id,
        ["kind"] = "error",
        ["utterance_id"] = utteranceId,
        ["error"] = e.GetType().Name,
        ["at"] = e.TargetSite is { } site ? $"{site.DeclaringType?.Name}.{site.Name}" : null,
    };

    /// <summary>
    /// Never throws: a full disk, or another program that has the file open, must not stop voice control. The file is open only
    /// while a line is written, so that the app and the console can both write.
    /// </summary>
    public void Write(JsonObject entry)
    {
        if (path is null) return;
        lock (_gate)
        {
            _waiting.Enqueue(entry.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
            while (_waiting.Count > MostWaiting) _waiting.Dequeue();
            Flush();
        }
    }

    private const int MostWaiting = 500;

    private void Flush()
    {
        if (path is null || _waiting.Count == 0) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.AppendAllLines(path, _waiting);
            _waiting.Clear();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // With the next line, or at the end.
        }
    }

    public bool LogsWords => logWords;

    public void Dispose()
    {
        lock (_gate) Flush();
    }

    internal static string Ms(long? ms) => ms is { } v ? v.ToString(CultureInfo.InvariantCulture) + " ms" : "?";
}

/// <summary>
/// 28 Dec 2026: what the bar says, and the log records, when something was said
/// but no words came of it. Before, only the console said so, or nothing did.
/// </summary>
public static class NotHeard
{
    /// <summary>There was speech, but the recogniser made out no words.</summary>
    public const string NoWords = "no_words";
    /// <summary>The hands-free voice gate took it for somebody else's voice, or was not sure enough of the words.</summary>
    public const string Ignored = "ignored";
    /// <summary>Another key was pressed with the talk key held: thrown away.</summary>
    public const string Discarded = "discarded";
    /// <summary>The talk key was held, and nothing in it sounded like speech.</summary>
    public const string NoSpeech = "no_speech";
    /// <summary>Heard while an answer was read aloud.</summary>
    public const string WhileSpeaking = "while_speaking";

    /// <summary>Shorter presses are taps, and Shift held for a capital letter.</summary>
    public static readonly TimeSpan ShortestHold = TimeSpan.FromMilliseconds(700);

    /// <summary>How long each line stays on the bar, unless the user speaks first.</summary>
    public static readonly TimeSpan Hold = TimeSpan.FromSeconds(6);

    /// <summary>The bar's line, or null when there is nothing to tell (a noise in the room while listening hands-free).</summary>
    /// <param name="ignored">The voice gate's reason, with <see cref="Ignored"/>.</param>
    public static string? Line(string why, Activation activation, string talkKey, string? ignored = null) => why switch
    {
        NoWords when activation == Activation.PushToTalk => "Heard you, but couldn't make out any words. Say it again.",
        // On this branch not for a voice heard hands-free: other people talk in the room, and the user found such lines on the bar random (28 Dec 2026).
        // The log has each of them.
        Ignored when activation != Activation.PushToTalk => null,
        Ignored when ignored?.StartsWith("unclear", StringComparison.Ordinal) == true => $"Heard something, but not clearly. Say it again, or hold {talkKey} while you speak.",
        Ignored => $"Heard a voice, but too quiet to be sure it was yours. Speak up, or hold {talkKey} while you speak.",
        Discarded => "Thrown away, because another key was pressed while you spoke. Say it again.",
        NoSpeech => $"Heard no speech while you held {talkKey}. Speak closer to the microphone, or a little louder.",
        _ => null,
    };
}

/// <summary>
/// A line typed in the voice console: "slm", ":slm off", "apps teams". The colon is optional, and
/// a semicolon counts as one: Right Shift is the talk key and is swallowed while held, so a colon
/// typed with it arrives as ';'.
/// </summary>
public static class ConsoleCommand
{
    /// <summary>The command word (lower case) and the rest; null for an empty line.</summary>
    public static (string Name, string Arg)? Parse(string line)
    {
        var parts = line.Trim().TrimStart(':', ';').Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? null : (parts[0].ToLowerInvariant(), parts.Length > 1 ? parts[1] : "");
    }
}
