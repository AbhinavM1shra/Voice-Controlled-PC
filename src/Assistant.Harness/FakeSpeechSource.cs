using System.Globalization;
using System.Text.RegularExpressions;
using Assistant.Contracts;

namespace Assistant.Harness;

/// <summary>
/// Stands in for Part 1. Each typed line becomes a speech.final:
///   text | confidence | flags...
///   click sand | 0.93
///   c c close this | 0.81 | hands_free | stammer
///   c:0.62 c:0.6 close:0.86 this:0.9 | 0.81 | stammer     (word:conf sets a word's confidence)
///   agenda for monday / start numbered list / review the budget | 0.95   (" / " is a pause)
/// Flags are any activation (push_to_talk, hands_free, wake_word, switch) or profile
/// (default, stammer). Confidence defaults to 0.95. Word timings are null (unknown), unless
/// the line has a " / " pause: then every word gets timings (250 ms per word, 50 ms gaps,
/// 650 ms at each "/").
/// </summary>
public sealed partial class FakeSpeechSource(IClock clock, int firstUtteranceId = 1) : ISpeechSource
{
    private const int MsPerWord = 300;
    private const int LatencyMs = 150;
    private const int WordMs = 250;
    private const int GapMs = 50;
    private const int PauseMs = 600;
    private const string Pause = "/";
    private int _nextUtterance = firstUtteranceId;

    public event Action<SpeechResult> OnFinal = delegate { };
    public event Action<SpeechPartial> OnPartial = delegate { };

    public const string Usage = "text | confidence | activation | profile   (e.g. c c close this | 0.81 | hands_free | stammer; \" / \" marks a pause)";

    /// <summary>Parses the line, raises a partial (all but the last word) then the final.</summary>
    public SpeechResult Emit(string line)
    {
        var speech = Parse(line);
        if (speech.Words.Count > 1)
        {
            OnPartial(new SpeechPartial
            {
                TMs = speech.TMs - speech.LatencyMs - MsPerWord,
                UtteranceId = speech.UtteranceId,
                Text = string.Join(' ', speech.Words.Take(speech.Words.Count - 1).Select(w => w.W)),
            });
        }
        OnFinal(speech);
        return speech;
    }

    public SpeechResult Parse(string line)
    {
        var parts = line.Split('|').Select(p => p.Trim()).ToArray();
        if (parts[0].Length == 0) throw new FormatException("No text before the first '|'. Usage: " + Usage);

        var confidence = 0.95;
        if (parts.Length > 1 && parts[1].Length > 0)
        {
            if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out confidence) || confidence is < 0 or > 1)
            {
                throw new FormatException($"'{parts[1]}' is not a confidence from 0 to 1.");
            }
        }

        var activation = Activation.PushToTalk;
        var profile = Profile.Default;
        foreach (var flag in parts.Skip(2).Where(f => f.Length > 0))
        {
            if (ContractEnum.TryParse<Activation>(flag, out var a)) activation = a;
            else if (ContractEnum.TryParse<Profile>(flag, out var p)) profile = p;
            else throw new FormatException($"Unknown flag '{flag}'. Use an activation (push_to_talk, hands_free, wake_word, switch) or a profile (default, stammer).");
        }

        var tokens = parts[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var words = tokens.Where(t => t != Pause).Select(ParseWord).ToList();
        if (words.Count == 0) throw new FormatException("No words, only pauses. Usage: " + Usage);
        var audioMs = MsPerWord * words.Count + 300;
        if (tokens.Contains(Pause))
        {
            // Timed words: positions in ms from the start of the utterance.
            var timed = new List<WordInfo>();
            var at = 0;
            foreach (var token in tokens)
            {
                if (token == Pause)
                {
                    at += PauseMs;
                    continue;
                }
                var word = words[timed.Count];
                timed.Add(word with { StartMs = at, EndMs = at + WordMs });
                at += WordMs + GapMs;
            }
            words = timed;
            audioMs = timed[^1].EndMs!.Value + 300;
        }
        return new SpeechResult
        {
            TMs = Math.Max(clock.NowMs, audioMs + LatencyMs),
            UtteranceId = _nextUtterance++,
            Text = string.Join(' ', words.Select(w => w.W)),
            Confidence = confidence,
            Words = words,
            Activation = activation,
            EndReason = activation == Activation.PushToTalk ? EndReason.KeyReleased : EndReason.Silence,
            Profile = profile,
            AudioMs = audioMs,
            LatencyMs = LatencyMs,
            Model = "fake-speech-source",
        };
    }

    private static WordInfo ParseWord(string token)
    {
        var m = WordWithConf().Match(token);
        return m.Success
            ? new WordInfo(m.Groups["w"].Value, null, null, double.Parse(m.Groups["c"].Value, CultureInfo.InvariantCulture))
            : new WordInfo(token, null, null, null);
    }

    [GeneratedRegex(@"^(?<w>.+):(?<c>0(\.\d+)?|1(\.0+)?|\.\d+)$")]
    private static partial Regex WordWithConf();
}
