using System.Text.Json;
using Assistant.Contracts;
using Assistant.Speech.VoicePc;
using Assistant.Understand;
using Assistant.Understand.Config;

namespace Assistant.Voice;

/// <summary>
/// Feedback experiment, round 3 (17 Dec 2026): dictation typed again without a live run. The heard words go
/// through Part 2 as it is now (Block 7 and the typed-word map), on a made-up screen with a plain text field, and
/// come out as feedback.utterance records, the same as a live run writes. Nothing is typed anywhere, and the
/// model server is never asked. Used by "--replay-text" (a session file's heard words; tools/feedback-report/
/// score_script.py --replay-text runs it) to see what a Block 7 change does to a session already recorded.
/// </summary>
/// <remarks>
/// What a session file does not hold is not replayed: pauses between words, the text before the caret and the
/// list the caret was in. So spoken lists and the document's own number style are not judged here.
/// </remarks>
public sealed class FeedbackReplay(UnderstandData data, FeedbackConfig config, string session)
{
    /// <summary>Made-up spacing between heard words: short, so no pause splits the dictation.</summary>
    private const int WordMs = 300;

    private readonly UnderstandData _data = FeedbackLog.TypingUnsure(data);
    private int _intents;

    /// <summary>What Part 2 would type for these words in dictation mode: a record per dictation (none when nothing is typed).</summary>
    public async Task<IReadOnlyList<FeedbackUtterance>> TypeAsync(SpeechResult speech, FeedbackApp app, UnboostedText? unboosted = null, SegmentAudio? audio = null)
    {
        var screen = new ScreenSnapshot
        {
            TMs = speech.TMs,
            SnapshotId = speech.UtteranceId,
            FocusedApp = new FocusedApp(app.Process, app.Name, ""),
            FocusedField = new FocusedField("Text", "Document", FieldKind.PlainText, false),
            ListState = ListState.None,
            Controls = [],
        };
        // A pipeline of its own: a mode or a list said in one dictation does not carry over to the next.
        var pipeline = new UnderstandPipeline(_data, new SystemClock(), new Sequence(() => Interlocked.Increment(ref _intents)));
        var typed = new List<FeedbackUtterance>();
        foreach (var (decision, intent) in await pipeline.ProcessAllAsync(speech, screen).ConfigureAwait(false))
        {
            if (intent is null) continue;
            if (FeedbackLog.Utterance(session, config, speech, Mode.Dictation, decision, intent, screen, Done(intent, speech.TMs), unboosted, audio) is { } record)
                typed.Add(record);
        }
        return typed;
    }

    /// <summary>A logged dictation as the speech.final it came from (word times made up: the log has none).</summary>
    public static SpeechResult Speech(FeedbackUtterance logged) => new()
    {
        TMs = logged.TMs,
        UtteranceId = logged.UtteranceId,
        Text = string.Join(' ', logged.Heard.Select(h => h.W)),
        Confidence = logged.Confidence,
        Words = logged.Heard.Select((h, i) => new WordInfo(h.W, i * WordMs, (i + 1) * WordMs - 50, h.Conf)).ToList(),
        Activation = Activation.PushToTalk,
        EndReason = logged.EndReason,
        Profile = Profile.Default,
        AudioMs = logged.Heard.Count * WordMs,
        LatencyMs = 0,
        Model = "replay",
    };

    /// <summary>The decode without hotwords that was logged with it, or null.</summary>
    public static UnboostedText? Unboosted(FeedbackUtterance logged) => logged.UnboostedText is { } text
        ? new UnboostedText(logged.UtteranceId, logged.BoostedText ?? "", text, text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), logged.UnboostedMs ?? 0)
        : null;

    /// <summary>The audio figures that were logged with it, or null (logs from before round 3).</summary>
    public static SegmentAudio? Audio(FeedbackUtterance logged) => logged.AudioMs is { } ms
        ? new SegmentAudio(logged.UtteranceId, ms, logged.AudioLimitMs ?? 0, logged.AudioPauseLimitMs ?? 0, logged.AudioBeforeMs ?? 0, logged.AudioAfterMs ?? 0,
            logged.AudioCarriedInMs ?? 0, logged.AudioCarriedOutMs ?? 0)
        : null;

    /// <summary>
    /// "--replay-text in.jsonl out.jsonl": every dictation of a session typed again. One utterance can have typed
    /// more than one dictation (a command said in the middle): it is replayed once, whole.
    /// </summary>
    public static async Task<int> RunAsync(string input, string output, UnderstandData data, TextWriter console)
    {
        if (!File.Exists(input))
        {
            await console.WriteLineAsync($"{input} not found.").ConfigureAwait(false);
            return 1;
        }
        var logged = new List<FeedbackUtterance>();
        var number = 0;
        foreach (var line in await File.ReadAllLinesAsync(input).ConfigureAwait(false))
        {
            number++;
            if (line.Trim().Length == 0) continue;
            try
            {
                if (ContractJson.Deserialize(line) is FeedbackUtterance u) logged.Add(u);
            }
            catch (JsonException e)
            {
                await console.WriteLineAsync($"{input}:{number}: {e.Message}").ConfigureAwait(false);
                return 1;
            }
        }
        var session = (logged.FirstOrDefault()?.Session ?? Path.GetFileNameWithoutExtension(input)) + "-replay";
        var replay = new FeedbackReplay(data, data.Config.Feedback, session);
        var written = new List<string>();
        var silent = 0;
        foreach (var u in logged.DistinctBy(u => u.UtteranceId))
        {
            var typed = await replay.TypeAsync(Speech(u), u.App, Unboosted(u), Audio(u)).ConfigureAwait(false);
            if (typed.Count == 0) silent++;
            written.AddRange(typed.Select(t => ContractJson.Serialize(t)));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        await File.WriteAllLinesAsync(output, written).ConfigureAwait(false);
        await console.WriteLineAsync($"{written.Count} dictation(s) typed again through Block 7 -> {output}" +
            (silent > 0 ? $" ({silent} utterance(s) typed nothing this time)" : "")).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Block 10's answer, as if the words had been typed.</summary>
    private static ActionResult Done(Intent intent, long tMs) => new()
    {
        TMs = tMs, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId, Action = intent.Action, Target = intent.Target,
        Status = ActionStatus.Done, Verified = null, Method = ExecMethod.Keyboard, StateBefore = null, StateAfter = null, Error = null,
        Sensitive = false, Say = null, Undo = null, ExecMs = 0, VerifyMs = 0,
    };
}
