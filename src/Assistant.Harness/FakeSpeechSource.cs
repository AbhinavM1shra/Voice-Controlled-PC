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
/// Flags are any activation (push_to_talk, hands_free, wake_word, switch) or profile
/// (default, stammer). Confidence defaults to 0.95. Word timings are null (unknown).
/// </summary>
public sealed partial class FakeSpeechSource(IClock clock, int firstUtteranceId = 1) : ISpeechSource
{
    private const int MsPerWord = 300;
    private const int LatencyMs = 150;
    private int _nextUtterance = firstUtteranceId;

    public event Action<SpeechResult> OnFinal = delegate { };
    public event Action<SpeechPartial> OnPartial = delegate { };

    public const string Usage = "text | confidence | activation | profile   (e.g. c c close this | 0.81 | hands_free | stammer)";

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

        var words = parts[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(ParseWord).ToList();
        var audioMs = MsPerWord * words.Count + 300;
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
