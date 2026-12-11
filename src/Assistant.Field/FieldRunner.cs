using System.Diagnostics;
using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Text;
using VoicePc.Recognition;

namespace Assistant.Field;

/// <summary>What Block 4 heard in one clip.</summary>
public sealed record Heard(string Text, double Confidence, IReadOnlyList<WordInfo> Words, int AudioMs, long DecodeMs, int Hotwords)
{
    /// <summary>Block 4's tokens with their probabilities, for --tokens: "▁close 0.99 ▁app 0.04".</summary>
    public string Tokens { get; init; } = "";
}

/// <summary>One case in one voice: what was heard, what Part 2 made of it, and why it missed.</summary>
/// <param name="TypedMatched">Whether the same case matches when typed (the suite's grammar-only run).</param>
public sealed record FieldResult(string Voice, BenchRow Row, Heard Heard, Intent? Intent, string? Problem, bool TypedMatched, string Cause)
{
    public bool Matched => Problem is null;
}

/// <summary>Why a spoken case missed, in the order they are told apart.</summary>
public static class Causes
{
    public const string Ok = "ok";
    /// <summary>Block 4 heard other words.</summary>
    public const string Misheard = "misheard";
    /// <summary>Heard right, but the typed case misses too: Part 2's known limit, nothing to do with speech.</summary>
    public const string AlsoTyped = "also_typed";
    /// <summary>Heard right, below thresholds.confident (0.60): typed as text, or kind none.</summary>
    public const string NotConfident = "not_confident";
    /// <summary>Heard right and confident, typed matches, spoken does not: word timings, pauses.</summary>
    public const string SpokenOnly = "spoken_only";

    public static IReadOnlyList<string> All { get; } = [Misheard, NotConfident, SpokenOnly, AlsoTyped];

    public static string Of(string said, Heard heard, string? problem, bool typedMatched, double confident) =>
        problem is null ? Ok
        : !SameWords(said, heard.Text) ? Misheard
        : !typedMatched ? AlsoTyped
        : heard.Confidence < confident ? NotConfident
        : SpokenOnly;

    /// <summary>The same words, ignoring case, punctuation, pauses and digits written as words.</summary>
    public static bool SameWords(string said, string heard) => Words(said.Replace(" / ", " ")) == Words(heard);

    private static readonly string[] Numbers = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"];

    private static string Words(string text) =>
        string.Join(' ', TextNorm.Simplify(text).Split(' ').Select(w => int.TryParse(w, out var n) && n is >= 0 and <= 10 ? Numbers[n] : w));
}

/// <summary>
/// Runs one case from audio the way Assistant.Voice runs an utterance: Block 4's hotwords for the
/// mode and screen, Block 4's decode, then Part 2 on the case's screen (the harness's fake Outlook
/// or Word), the case's "before" utterances first.
/// </summary>
public sealed class FieldRunner(UnderstandData data, ISegmentRecognizer recognizer, ILanguageAssist assist, bool slm, bool hotwordsOn = true)
{
    /// <summary>Silence around each clip: Block 1's pre-roll before, the end of speech after.</summary>
    public const int PadMs = 300;

    private const int MaxHotwordControls = 100;

    public async Task<FieldResult> RunAsync(string voice, BenchRow row, Func<string, string> clipOf, bool typedMatched)
    {
        var clock = new SystemClock();
        var screen = new FakeScreenModel(clock, row.App.Equals("word", StringComparison.OrdinalIgnoreCase) ? FakeApp.Word : FakeApp.Outlook);
        screen.SetFieldFocused(!row.Mode.Equals("command", StringComparison.OrdinalIgnoreCase));
        if (ContractEnum.TryParse<ListState>(row.List, out var list) && list != ListState.None) screen.SetListState(list);
        var typed = new FakeSpeechSource(clock);
        var pipeline = new UnderstandPipeline(data, clock, assist: assist);
        pipeline.Escalation.Enabled = slm;

        foreach (var before in row.Before)
        {
            var (earlierSpeech, _) = Hear(before, clipOf(before), typed, pipeline.State, screen.Current);
            if (earlierSpeech is null) continue;
            Bench.FollowListState(screen, await pipeline.ProcessAllAsync(earlierSpeech, screen.Current).ConfigureAwait(false));
        }

        if (slm) await pipeline.Escalation.Prewarm(screen.Current, pipeline.State).ConfigureAwait(false);
        var (speech, heard) = Hear(row.Say, clipOf(row.Say), typed, pipeline.State, screen.Current);
        var all = speech is null ? [] : await pipeline.ProcessAllAsync(speech, screen.Current).ConfigureAwait(false);
        var (decision, intent) = all.Count == 0 ? (null, null) : all[^1];
        var escalated = intent?.Args["source"]?.GetValue<string>() == "slm";
        var problem = Bench.Check(row, decision, intent, all.Count, escalated, checkEscalation: slm);
        return new FieldResult(voice, row, heard, intent, problem, typedMatched,
            Causes.Of(row.Say, heard, problem, typedMatched, data.Config.Thresholds.Confident));
    }

    /// <summary>Block 4 on one clip, as speech.final; null when no words were heard (speech.no_speech: Part 2 never sees it).</summary>
    private (SpeechResult? Speech, Heard Heard) Hear(string said, string clip, FakeSpeechSource typed, PipelineState state, ScreenSnapshot screen)
    {
        var mode = state.Mode switch
        {
            RouterMode.Sleep => Mode.Sleep,
            RouterMode.Spelling => Mode.Spelling,
            _ => state.ListeningMode(screen),
        };
        var names = screen.Controls.Skip(1).Select(c => c.Name).Where(n => n.Length is > 0 and <= 40).Distinct().Take(MaxHotwordControls);
        var vocabulary = mode == Mode.Dictation ? data.Formatting.Hotwords : [];
        var hotwords = HotwordLists.WithCapitals(names.Concat(CommandPhrases.Hotwords(data.Commands, mode)).Concat(data.Config.KnownApps).Concat(vocabulary));
        var samples = Tts.ReadWav(clip, PadMs);
        var watch = Stopwatch.StartNew();
        var result = recognizer.Recognize(samples, recognizer.SupportsHotwords && hotwordsOn ? hotwords : null);
        var decodeMs = watch.ElapsedMilliseconds;
        var words = TranscriptBuilder.Words(result)
            .Where(w => w.Text.Trim().Length > 0)
            .Select(w => new WordInfo(w.Text.Trim(), Ms(w.Start), Ms(w.End), w.Confidence is { } c ? Math.Round(Math.Clamp((double)c, 0, 1), 3) : null))
            .ToList();
        var confidence = words.Select(w => w.Conf).Min() ?? 1.0; // the lowest word, as Block 4 gives it
        var audioMs = samples.Length / 16;
        var heard = new Heard(result.Text.Trim(), confidence, words, audioMs, decodeMs, recognizer.SupportsHotwords && hotwordsOn ? hotwords.Count : 0)
        {
            Tokens = string.Join(" ", result.Tokens.Select(t => $"{t.Text} {(t.LogProb is { } p ? Math.Exp(p).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "?")}")),
        };
        if (!result.Text.Any(char.IsLetterOrDigit)) return (null, heard);

        var speech = typed.Parse(said.Replace(" / ", " ")) with
        {
            Text = heard.Text,
            Confidence = confidence,
            Words = words,
            AudioMs = audioMs - PadMs,
            LatencyMs = (int)decodeMs,
            Model = recognizer.Name,
        };
        return (speech, heard);
    }

    private static int Ms(TimeSpan span) => (int)Math.Max(0, Math.Round(span.TotalMilliseconds));
}
