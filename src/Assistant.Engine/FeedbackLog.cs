using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Contracts;
using Assistant.Feedback;
using Assistant.Speech.VoicePc;
using Assistant.Understand;
using Assistant.Understand.Config;
using Assistant.Understand.Dictation;
using Assistant.Understand.Feedback;

namespace Assistant.Voice;

/// <summary>
/// Feedback experiment 1 (15 Dec 2026, dictation only): the --feedback log. It holds the words
/// dictated, so it is a file of its own, demo/output/feedback/&lt;session&gt;.jsonl, never the
/// utterance log (which keeps no words without --log-words). *.jsonl is git-ignored. One contract
/// message per line: feedback.session at start and end, feedback.utterance per dictation typed in
/// dictation mode, feedback.action per thing the tester does to a word. Never for a password field.
/// </summary>
public sealed class FeedbackLog : IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<FeedbackUtterance> _utterances = [];
    private readonly List<FeedbackAction> _actions = [];
    private readonly IClock _clock;
    private StreamWriter? _writer;
    private bool _ended;

    public FeedbackLog(string path, string session, FeedbackConfig config, IClock clock, string? scriptPath = null, bool extraHotwords = false)
    {
        Path = path;
        Session = session;
        Config = config;
        _clock = clock;
        ScriptPath = scriptPath;
        ExtraHotwords = extraHotwords;
    }

    /// <summary>The tester script the report scores against (demo/feedback-script-v2.tsv), or null.</summary>
    public string? ScriptPath { get; }

    /// <summary>Round 3: the run had --extra-hotwords.</summary>
    public bool ExtraHotwords { get; }

    /// <summary>The log for this run, or null without --feedback.</summary>
    public static FeedbackLog? For(VoiceOptions options, FeedbackConfig config, IClock clock) =>
        options.Feedback ? new FeedbackLog(DefaultPath(LogSession.Id), LogSession.Id, config, clock, DefaultScriptPath(), options.ExtraHotwords) : null;

    /// <summary>demo/output/feedback/&lt;session&gt;.jsonl at the top of the repo (the folder logs/ is in).</summary>
    public static string DefaultPath(string session) => System.IO.Path.Combine(Root(), "demo", "output", "feedback", session + ".jsonl");

    /// <summary>demo/feedback-script-v2.tsv at the top of the repo (Part A of the tester script).</summary>
    public static string DefaultScriptPath() => System.IO.Path.Combine(Root(), "demo", "feedback-script-v2.tsv");

    private static string Root()
    {
        var logs = System.IO.Path.GetDirectoryName(ActLog.DefaultPath())!;
        return System.IO.Path.GetDirectoryName(logs) ?? logs;
    }

    public string Path { get; }

    public string Session { get; }

    public FeedbackConfig Config { get; }

    /// <summary>The one line printed at start-up.</summary>
    public string Notice =>
        $"  Feedback mode: the words you dictate are written to {Path} (nowhere else); audio is never saved.";

    /// <summary>What else --feedback changes, printed under <see cref="Notice"/>.</summary>
    public const string Changes =
        "  Feedback mode: dictation heard too unsure to type (held, or dropped as noise) is typed anyway, grey on the panel and counted apart; " +
        "each dictation is also decoded without hotwords, to compare.";

    /// <summary>
    /// The settings --feedback runs with (the user's choice, 15 Dec 2026): Block 7 types dictation it
    /// would hold as unsure (thresholds.unsure_dictation_below) or drop as noise
    /// (thresholds.noise_dictation_max_words), so the tester sees those words, in red, and can delete
    /// them. Round 2, step 2: such a dictation is tagged would_drop (the log, the panel's grey italics, the
    /// report's counts without them). Both rules are dictation only, so command mode is as before.
    /// </summary>
    public static UnderstandData TypingUnsure(UnderstandData data) => data with
    {
        Config = data.Config with { Thresholds = data.Config.Thresholds with { TypeWouldDrop = true } },
    };

    public void Start() => Write(SessionMessage(FeedbackEvent.Start));

    /// <summary>The end record, once.</summary>
    public void End()
    {
        lock (_gate)
        {
            if (_ended) return;
            _ended = true;
        }
        Write(SessionMessage(FeedbackEvent.End));
    }

    public void Write(IContractMessage message)
    {
        var line = ContractJson.Serialize(message);
        lock (_gate)
        {
            if (message is FeedbackUtterance u) _utterances.Add(u);
            else if (message is FeedbackAction a) _actions.Add(a);
            if (_writer is null)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
                _writer = new StreamWriter(Path, append: true) { AutoFlush = true };
            }
            _writer.WriteLine(line);
        }
    }

    /// <summary>The session's numbers so far (":report", and at the end).</summary>
    public FeedbackReport Report()
    {
        lock (_gate) return FeedbackReport.Build([.. _utterances], [.. _actions]);
    }

    /// <summary>
    /// The report's lines, then (round 2, step 1) the script totals when the session holds a run of the tester
    /// script: at least <see cref="ScriptScore.MinLines"/> of its lines found, as tools/feedback-report/score_script.py
    /// scores it. No script file, or too few lines: the report alone.
    /// </summary>
    public IEnumerable<string> ReportLines()
    {
        foreach (var line in Report().Lines()) yield return line;
        if (ScriptTotals() is { } totals) yield return "  " + totals.Line() + " (tools/feedback-report/score_script.py lists them)";
    }

    /// <summary>The script totals, or null (no script, or fewer than <see cref="ScriptScore.MinLines"/> lines found).</summary>
    public ScriptTotals? ScriptTotals()
    {
        if (ScriptPath is null || !File.Exists(ScriptPath)) return null;
        IReadOnlyList<ScriptLine> script;
        try
        {
            script = ScriptScore.Load(ScriptPath);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
        FeedbackUtterance[] utterances;
        lock (_gate) utterances = [.. _utterances];
        var lines = ScriptScore.Score(script, utterances);
        return lines.Count >= ScriptScore.MinLines ? ScriptScore.Totals(lines) : null;
    }

    private FeedbackSession SessionMessage(FeedbackEvent what) => new()
    {
        TMs = _clock.NowMs,
        Session = Session,
        Event = what,
        Time = LogSession.Now(),
        RedBelow = Config.RedBelow,
        YellowBelow = Config.YellowBelow,
        RecentUtterances = Config.RecentUtterances,
        MarkHotkey = Config.MarkHotkey.ToString(),
        ExtraHotwords = ExtraHotwords,
    };

    /// <summary>
    /// The feedback.utterance for one intent Block 10 was given, or null when the feedback layer
    /// ignores it: anything but a dictation type_text heard in dictation mode (command mode shows
    /// and logs nothing), and any password field.
    /// </summary>
    /// <param name="listening">The listening mode when the words were heard.</param>
    /// <param name="unboosted">The same audio decoded without hotwords, when it was.</param>
    /// <param name="audio">How much audio was decoded, and the limits it was cut by, when known.</param>
    public static FeedbackUtterance? Utterance(string session, FeedbackConfig config, SpeechResult speech, Mode? listening, ModeDecision decision,
        Intent intent, ScreenSnapshot snapshot, ActionResult result, UnboostedText? unboosted = null, SegmentAudio? audio = null)
    {
        return Shows(listening, decision, intent, snapshot) ? Of(session, config, speech, intent, snapshot, result, unboosted, audio) : null;
    }

    /// <summary>The same for a dictation that is known to be one, for what shows it without a log. Null for a password.</summary>
    internal static FeedbackUtterance? Of(string session, FeedbackConfig config, SpeechResult speech, Intent intent, ScreenSnapshot snapshot, ActionResult result,
        UnboostedText? unboosted = null, SegmentAudio? audio = null)
    {
        if (result.Sensitive) return null;
        var last = speech.Words.Count - 1;
        var text = intent.Args["text"]?.GetValue<string>() ?? "";
        var dropped = Dropped(intent.Args);
        var wouldDrop = intent.Args[DictationEngine.ArgWouldDrop]?.GetValue<string>() switch
        {
            DictationEngine.ReasonNoise => WouldDropReason.Noise,
            DictationEngine.ReasonUnsure => WouldDropReason.Unsure,
            _ => (WouldDropReason?)null,
        };
        return new FeedbackUtterance
        {
            TMs = result.TMs,
            Session = session,
            UtteranceId = speech.UtteranceId,
            IntentId = intent.IntentId,
            App = new FeedbackApp(snapshot.FocusedApp.Process, snapshot.FocusedApp.Name),
            EndReason = speech.EndReason,
            Confidence = speech.Confidence,
            Heard = speech.Words.Select((w, i) => new FeedbackHeardWord(w.W, w.Conf, i == last)).ToList(),
            TypedText = text,
            Typed = Typed(config, speech, intent, text, dropped, unboosted),
            Dropped = dropped,
            BoostedText = unboosted?.BoostedText,
            UnboostedText = unboosted?.Text,
            UnboostedMs = unboosted?.DecodeMs,
            Status = result.Status,
            WouldDrop = wouldDrop is not null,
            WouldDropReason = wouldDrop,
            AudioMs = audio?.Ms,
            AudioLimitMs = audio?.LimitMs,
            AudioPauseLimitMs = audio?.PauseLimitMs,
            AudioBeforeMs = audio?.BeforeMs,
            AudioAfterMs = audio?.AfterMs,
            AudioCarriedInMs = audio?.CarriedInMs,
            AudioCarriedOutMs = audio?.CarriedOutMs,
        };
    }

    /// <summary>
    /// Whether the feedback layer shows this intent: a dictation type_text heard in dictation mode,
    /// not into a password field. Known before Block 10 runs it.
    /// </summary>
    public static bool Shows(Mode? listening, ModeDecision decision, Intent intent, ScreenSnapshot snapshot) =>
        listening == Mode.Dictation && decision.Mode == Mode.Dictation
        && intent.Kind == IntentKind.Dictation && intent.Action == IntentAction.TypeText
        && snapshot.FocusedField?.IsPassword != true;

    /// <summary>
    /// Round 3: the dictation as it is typed over a word the tester clicked on the panel. A short one is the right word
    /// for that place, so only the word is typed (<see cref="SaidWord.Fit"/>), and no space before it.
    /// </summary>
    public static Intent Over(Intent intent, SelectedWord over, UnderstandConfig config)
    {
        var args = (JsonObject)intent.Args.DeepClone();
        args["over_selection"] = true;
        var text = args["text"]?.GetValue<string>() ?? "";
        if (text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length is > 0 and <= DocumentTracker.CorrectionMaxWords)
            args["text"] = SaidWord.Fit(text, over.Text, over.StartsSentence, config);
        return intent with { Args = args };
    }

    /// <summary>The console line about the mark hotkey: how to use it, or that another program has it.</summary>
    public static string HotkeyNotice(Hotkey hotkey, bool registered) => registered
        ? $"  Feedback mode: the panel shows each dictation's unsure words; select dictated words in the app and press {hotkey} to mark them wrong."
        : $"  Feedback mode: {hotkey} is taken by another program, so marking with it is off (feedback.mark_hotkey in data/understand.yaml).";

    /// <summary>The feedback.action for one thing the tester did to a typed word.</summary>
    public static FeedbackAction Action(string session, WordChange change, long nowMs) => new()
    {
        TMs = nowMs,
        Session = session,
        UtteranceId = change.UtteranceId,
        IntentId = change.IntentId,
        WordIndex = change.WordIndex,
        Action = change.Action,
        Before = change.Before,
        After = change.After,
        Doubt = change.Doubt,
        Conf = change.Conf,
        MsSinceTyped = Math.Max(0, change.MsSinceTyped),
        How = change.How,
        ByUtteranceId = change.ByUtteranceId,
    };

    /// <summary>One line for the console: a word the tester changed in the document, or did something to on the panel.</summary>
    public static string Line(WordChange change)
    {
        var how = change.How == FeedbackHow.Edit ? "" : $" ({ContractEnum.ToWire(change.How)})";
        return change.Action switch
        {
            FeedbackActionKind.Deleted => $"  (feedback: #{change.UtteranceId} \"{change.Before}\" deleted{how}, {Seconds(change.MsSinceTyped)} after typing)",
            FeedbackActionKind.Replaced => $"  (feedback: #{change.UtteranceId} \"{change.Before}\" changed to \"{change.After}\"{how}, {Seconds(change.MsSinceTyped)} after typing{(SaidWord.OnlyPunctuation(change.Before, change.After) ? ": only punctuation, not a correction" : "")})",
            FeedbackActionKind.ReplacedByDictation => $"  (feedback: #{change.UtteranceId} \"{change.Before}\" replaced by saying \"{change.After}\" (#{change.ByUtteranceId}))",
            FeedbackActionKind.Overwritten => $"  (feedback: #{change.UtteranceId} \"{change.Before}\" was still selected and #{change.ByUtteranceId} was typed over it: not a correction)",
            FeedbackActionKind.TextMoved => $"  (feedback: #{change.UtteranceId} \"{change.Before}\": text moved, nothing done)",
            FeedbackActionKind.Cleared => $"  (feedback: #{change.UtteranceId} \"{change.Before}\" cleared, {Seconds(change.MsSinceTyped)} after typing: not a correction)",
            _ => $"  (feedback: #{change.UtteranceId} \"{change.Before}\" {ContractEnum.ToWire(change.Action).Replace('_', ' ')}{how})",
        };
    }

    /// <summary>One line for the console: where a dictation's words are followed, or why not.</summary>
    public static string Line(UtteranceView view) => view.NotFollowed is { } why
        ? $"  (feedback: #{view.UtteranceId} {why})"
        : $"  (feedback: following {view.Words.Count(w => w.State == WordState.Live)} word(s) in {view.App})";

    private static string Seconds(long ms) => (ms / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s";

    /// <summary>
    /// Each typed token with the heard words it came from and its doubt level. The dictation may be
    /// part of the utterance (split at a pause around a command): its words are found by
    /// args.verbatim. Null without word timings (no heard words to point at).
    /// </summary>
    internal static List<FeedbackTypedWord>? Typed(FeedbackConfig config, SpeechResult speech, Intent intent, string text,
        IReadOnlyList<FeedbackDroppedWords> dropped, UnboostedText? unboosted)
    {
        if (speech.Words.Count == 0) return null;
        var verbatim = intent.Args["verbatim"]?.GetValue<string>() ?? speech.Text;
        var partWords = verbatim.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        var (start, count) = TypedWordMap.PartStart(speech.Words, verbatim) is { } at ? (at, partWords) : (0, speech.Words.Count);
        var kept = TypedWordMap.Kept(start, count, dropped.SelectMany(d => d.Heard));
        var disagree = WordDoubt.Disagreements(speech.Words.Select(w => w.W).ToList(), unboosted?.Words);
        return TypedWordMap.Build(speech.Words, kept, text, config, disagree);
    }

    /// <summary>args.removed (Block 7's deletions), each with every heard word it covers.</summary>
    internal static List<FeedbackDroppedWords> Dropped(JsonObject args)
    {
        var dropped = new List<FeedbackDroppedWords>();
        if (args["removed"] is not JsonArray removed) return dropped;
        foreach (var node in removed.OfType<JsonObject>())
        {
            if (node["kind"]?.GetValue<string>() is not { } kindText || !ContractEnum.TryParse<RemovalKind>(kindText, out var kind)) continue;
            var range = node["word_index"] as JsonArray;
            var heard = range is [{ } first, { } lastIndex]
                ? Enumerable.Range(first.GetValue<int>(), Math.Max(0, lastIndex.GetValue<int>() - first.GetValue<int>() + 1)).ToList()
                : [];
            dropped.Add(new FeedbackDroppedWords(node["text"]?.GetValue<string>() ?? "", kind, heard));
        }
        return dropped;
    }

    public void Dispose()
    {
        lock (_gate) _writer?.Dispose();
    }
}
