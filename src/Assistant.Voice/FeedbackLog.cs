using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Contracts;
using Assistant.Understand.Config;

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
    private readonly IClock _clock;
    private StreamWriter? _writer;
    private bool _ended;

    public FeedbackLog(string path, string session, FeedbackConfig config, IClock clock)
    {
        Path = path;
        Session = session;
        Config = config;
        _clock = clock;
    }

    /// <summary>The log for this run, or null without --feedback.</summary>
    public static FeedbackLog? For(VoiceOptions options, FeedbackConfig config, IClock clock) =>
        options.Feedback ? new FeedbackLog(DefaultPath(LogSession.Id), LogSession.Id, config, clock) : null;

    /// <summary>demo/output/feedback/&lt;session&gt;.jsonl at the top of the repo (the folder logs/ is in).</summary>
    public static string DefaultPath(string session)
    {
        var logs = System.IO.Path.GetDirectoryName(ActLog.DefaultPath())!;
        var root = System.IO.Path.GetDirectoryName(logs) ?? logs;
        return System.IO.Path.Combine(root, "demo", "output", "feedback", session + ".jsonl");
    }

    public string Path { get; }

    public string Session { get; }

    public FeedbackConfig Config { get; }

    /// <summary>The one line printed at start-up.</summary>
    public string Notice =>
        $"  Feedback mode: the words you dictate are written to {Path} (nowhere else); audio is never saved.";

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
            if (_writer is null)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
                _writer = new StreamWriter(Path, append: true) { AutoFlush = true };
            }
            _writer.WriteLine(line);
        }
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
    };

    /// <summary>
    /// The feedback.utterance for one intent Block 10 was given, or null when the feedback layer
    /// ignores it: anything but a dictation type_text heard in dictation mode (command mode shows
    /// and logs nothing), and any password field.
    /// </summary>
    /// <param name="listening">The listening mode when the words were heard.</param>
    public static FeedbackUtterance? Utterance(string session, SpeechResult speech, Mode? listening, ModeDecision decision,
        Intent intent, ScreenSnapshot snapshot, ActionResult result)
    {
        if (listening != Mode.Dictation || decision.Mode != Mode.Dictation) return null;
        if (intent.Kind != IntentKind.Dictation || intent.Action != IntentAction.TypeText) return null;
        if (result.Sensitive || snapshot.FocusedField?.IsPassword == true) return null;
        var last = speech.Words.Count - 1;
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
            TypedText = intent.Args["text"]?.GetValue<string>() ?? "",
            Typed = null, // step 2: each typed token, its heard words and its doubt level
            Dropped = Dropped(intent.Args),
            BoostedText = null,
            UnboostedText = null,
            Status = result.Status,
        };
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
