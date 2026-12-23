using System.Text.Json;
using Assistant.Contracts;
using Assistant.Speech.VoicePc;
using Assistant.Understand;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;

namespace Assistant.Voice;

/// <summary>
/// Feedback experiment, round 3 (17 Dec 2026): dictation typed again without a live run. The heard words go
/// through Part 2 as it is now (Block 7 and the typed-word map), on a made-up screen with a plain text field, and
/// come out as feedback.utterance records, the same as a live run writes. Nothing is typed anywhere, and the
/// model server is never asked. Used by "--replay-text" (a session file's heard words; tools/feedback-report/
/// score_script.py --replay-text runs it) to see what a Block 7 change does to a session already recorded, and by
/// "--replay-audio" (WAV files of the tester script through Blocks 2-7) to compare hotwords without a live run.
/// </summary>
/// <remarks>
/// What a session file does not hold is not replayed: pauses between words, the text before the caret and the
/// list the caret was in. So spoken lists and the document's own number style are not judged here.
/// </remarks>
public sealed class FeedbackReplay(UnderstandData data, FeedbackConfig config, string session)
{
    /// <summary>Made-up spacing between heard words: short, so no pause splits the dictation.</summary>
    private const int WordMs = 300;

    private readonly UnderstandData _data = Dictating(FeedbackLog.TypingUnsure(data));
    private int _intents;

    /// <summary>
    /// 23 Dec 2026: all of it was said in dictation mode, and the made-up screen has a text field in focus, so here the mode
    /// follows focus. The console itself starts in command mode (routing.mode_follows_focus: false, 21 Dec): then nothing was typed.
    /// </summary>
    private static UnderstandData Dictating(UnderstandData data) =>
        data with { Config = data.Config with { Routing = data.Config.Routing with { ModeFollowsFocus = true } } };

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

    /// <summary>Names like those on a Notepad window (written from its menus and toolbar, not read from one): Block 4's on-screen names here.</summary>
    public static IReadOnlyList<string> NotepadNames { get; } =
    [
        "Text editor", "Untitled. Unmodified.", "Close Tab", "Add New Tab", "File", "Edit", "View", "Settings", "Headings", "Lists", "Bold", "Italic",
        "Link", "Table", "Clear formatting", "Rewrite", "Minimize", "Maximize", "Close", "System", "Vertical scroll bar", "Zoom", "Line ending", "Encoding",
    ];

    /// <summary>
    /// "--replay-audio folder out.jsonl": the folder's WAV files (A1.wav ... A25.wav; names in number order) as dictations
    /// into Notepad: Blocks 2-4 with the hotwords a live dictation has (the window's names, the command phrases, the
    /// vocabulary, the installed apps, and with --extra-hotwords those), then Part 2. A session file like a live run's.
    /// </summary>
    public static async Task<int> RunAudioAsync(string input, string output, VoicePcOptions speech, UnderstandData data, bool extraHotwords, TextWriter console)
    {
        var files = Wavs(input);
        if (files.Count == 0)
        {
            await console.WriteLineAsync($"No WAV files in {input}.").ConfigureAwait(false);
            return 1;
        }
        var session = Path.GetFileNameWithoutExtension(output);
        var hotwords = Hotwords(data, speech.FixedHotwords, extraHotwords);
        IReadOnlyList<WavUtterance> heard;
        try
        {
            heard = await WavBatch.DecodeAsync(speech with { DecodeWithoutHotwords = true }, files, hotwords).ConfigureAwait(false);
        }
        catch (Exception e) when (e is FileNotFoundException or InvalidDataException)
        {
            await console.WriteLineAsync(e.Message).ConfigureAwait(false);
            return 1;
        }
        File.Delete(output);
        using var log = new FeedbackLog(output, session, data.Config.Feedback, new SystemClock(), extraHotwords: extraHotwords);
        log.Start();
        var replay = new FeedbackReplay(data, data.Config.Feedback, session);
        var typed = 0;
        foreach (var u in heard)
        {
            foreach (var record in await replay.TypeAsync(u.Speech, new FeedbackApp("Notepad.exe", "Notepad"), u.Unboosted, u.Audio).ConfigureAwait(false))
            {
                log.Write(record);
                typed++;
                await console.WriteLineAsync($"  {Path.GetFileNameWithoutExtension(u.File),-5} {record.TypedText}").ConfigureAwait(false);
            }
        }
        log.End();
        var silent = files.Except(heard.Select(h => h.File)).Select(Path.GetFileNameWithoutExtension).ToList();
        await console.WriteLineAsync($"{files.Count} file(s), {heard.Count} utterance(s), {typed} dictation(s), {hotwords.Count} hotwords ({(extraHotwords ? "with" : "without")} the extra ones) -> {output}" +
            (silent.Count > 0 ? $"; nothing heard in {string.Join(", ", silent)}" : "")).ConfigureAwait(false);
        return 0;
    }

    /// <summary>The hotwords of a dictation into Notepad, in the order a live run gives them.</summary>
    public static IReadOnlyList<string> Hotwords(UnderstandData data, IReadOnlyList<string> apps, bool extra) =>
    [
        .. global::VoicePc.Recognition.HotwordLists.WithCapitals(NotepadNames.Where(n => !CommandPhrases.ReadsLikeText(n)).Concat(Block4Phrases.For(data, Mode.Dictation, extra))),
        .. apps,
    ];

    /// <summary>The folder's WAV files with their numbers in order (A2 before A10), or the one file.</summary>
    public static IReadOnlyList<string> Wavs(string input) => File.Exists(input) ? [input]
        : !Directory.Exists(input) ? []
        : [.. Directory.GetFiles(input, "*.wav").OrderBy(f => System.Text.RegularExpressions.Regex.Replace(Path.GetFileName(f), "[0-9]+", m => m.Value.PadLeft(6, '0')), StringComparer.OrdinalIgnoreCase)];

    /// <summary>Block 10's answer, as if the words had been typed.</summary>
    private static ActionResult Done(Intent intent, long tMs) => new()
    {
        TMs = tMs, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId, Action = intent.Action, Target = intent.Target,
        Status = ActionStatus.Done, Verified = null, Method = ExecMethod.Keyboard, StateBefore = null, StateAfter = null, Error = null,
        Sensitive = false, Say = null, Undo = null, ExecMs = 0, VerifyMs = 0,
    };
}
