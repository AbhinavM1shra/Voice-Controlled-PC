using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Contracts;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;

namespace Assistant.Voice;

/// <summary>Command-line options.</summary>
public sealed record VoiceOptions
{
    public string? ModelsDir { get; init; }
    public bool HandsFree { get; init; }
    /// <summary>Replay a 16 kHz WAV file instead of the microphone (for tests); exits when it ends.</summary>
    public string? WavPath { get; init; }
    public string? TalkKey { get; init; }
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
    /// <summary>Block 6b: start the model server (scripts/ovms-gpu.ps1) when nothing answers at slm.openvino_endpoint.</summary>
    public bool StartSlm { get; init; } = true;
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
    /// <summary>Block 3's voice gate for hands-free speech (drops background voices); --no-voice-gate turns it off.</summary>
    public bool VoiceGate { get; init; } = true;
    /// <summary>--gate-snr: hands-free speech must be this many dB above the room noise (null: the gate's default).</summary>
    public float? GateSnrDb { get; init; }
    /// <summary>--gate-drop: hands-free speech this many dB quieter than the user's own is someone else (null: default).</summary>
    public float? GateDropDb { get; init; }
    /// <summary>--gate-confidence: a hands-free command heard below this mean confidence is dropped (null: default).</summary>
    public float? GateConfidence { get; init; }
    /// <summary>--mic-mode: Windows capture processing (speech, communications, default, raw); null: speech.</summary>
    public string? MicMode { get; init; }

    public static VoiceOptions Parse(IReadOnlyList<string> args)
    {
        var options = new VoiceOptions();
        for (var i = 0; i < args.Count; i++)
        {
            string Value() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            options = args[i] switch
            {
                "--models" => options with { ModelsDir = Value() },
                "--hands-free" => options with { HandsFree = true },
                "--wav" => options with { WavPath = Value() },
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
                "--hands-free-yes-confidence" => options with { HandsFreeYesMinConfidence = Confidence(Value(), "--hands-free-yes-confidence") },
                "--no-voice-gate" => options with { VoiceGate = false },
                "--gate-snr" => options with { GateSnrDb = Decibels(args[i], Value()) },
                "--gate-drop" => options with { GateDropDb = Decibels(args[i], Value()) },
                "--gate-confidence" => options with { GateConfidence = (float)Confidence(Value(), "--gate-confidence") },
                "--mic-mode" => options with { MicMode = MicModeName(Value()) },
                _ => throw new ArgumentException($"Unknown option {args[i]}."),
            };
        }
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

    private static string MicModeName(string text) => text.ToLowerInvariant() switch
    {
        "speech" or "communications" or "default" or "raw" => text.ToLowerInvariant(),
        _ => throw new ArgumentException($"--mic-mode is speech, communications, default or raw, not {text}."),
    };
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
public sealed record UtteranceTimes
{
    public long? SpeechStartMs { get; set; }
    public long? SpeechEndMs { get; set; }
    public long? ClosedMs { get; set; }
    public long? TranscriptMs { get; set; }
    /// <summary>Block 3's own decode time (inside end of speech -> transcript, with the end-of-speech pause).</summary>
    public long? DecodeMs { get; set; }
    public int? Hotwords { get; set; }
    public long? ScreenReadMs { get; set; }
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
    private StreamWriter? _writer;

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
        // Actions not run because the console was in front (10 Dec): action and reason, no words.
        if (refused is { Count: > 0 }) entry["refused"] = new JsonArray(refused.Select(r => (JsonNode?)JsonValue.Create(r)).ToArray());
        // Block 6b (Phase 0, 10 Dec 2026): the plan's step tool names and the repair rules that
        // fired. Names only, no words.
        if (slm is { Count: > 0 }) entry["slm"] = slm;
        if (logWords) entry["text"] = speech.Text;
        return entry;
    }

    /// <summary>
    /// Block 6b's field data for one utterance (Phase 0, 10 Dec 2026): the step tool names of its
    /// plan and the SlmRepairs rules that fired while it was handled. Null when there is neither.
    /// </summary>
    public static JsonObject? Slm(IReadOnlyList<string>? planTools, IReadOnlyList<string> repairs)
    {
        if (planTools is null && repairs.Count == 0) return null;
        var slm = new JsonObject();
        if (planTools is not null) slm["plan_tools"] = new JsonArray(planTools.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray());
        if (repairs.Count > 0) slm["repairs"] = new JsonArray(repairs.Select(r => (JsonNode?)JsonValue.Create(r)).ToArray());
        return slm;
    }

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

    private static JsonObject Route(ModeDecision decision, Intent? intent) => new()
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
    };

    public void Write(JsonObject entry)
    {
        if (path is null) return;
        lock (_gate)
        {
            if (_writer is null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                _writer = new StreamWriter(path, append: true) { AutoFlush = true };
            }
            _writer.WriteLine(entry.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
        }
    }

    public bool LogsWords => logWords;

    public void Dispose()
    {
        lock (_gate) _writer?.Dispose();
    }

    internal static string Ms(long? ms) => ms is { } v ? v.ToString(CultureInfo.InvariantCulture) + " ms" : "?";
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
