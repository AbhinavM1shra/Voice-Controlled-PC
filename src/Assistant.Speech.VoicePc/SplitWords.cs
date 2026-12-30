using System.Globalization;
using Assistant.Contracts;

namespace Assistant.Speech.VoicePc;

/// <summary>
/// 29 Dec 2026: of an Indian English voice the recogniser writes "today", "tomorrow", "tonight" and "percent" as two words
/// ("what is the weather to day", "fifty per cent"). No command has them so, and nobody writes them so either.
/// </summary>
public static class SplitWords
{
    private static readonly HashSet<string> Days = new(StringComparer.Ordinal) { "day", "night", "morning", "evening" };

    /// <summary>"Switch to day view", "go to day three", "to night mode": two words after all.</summary>
    private static readonly HashSet<string> OfADay = new(StringComparer.Ordinal)
    {
        "view", "mode", "care", "trip", "trips", "light", "shift", "vision", "time", "number", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
    };

    public static SpeechResult Join(SpeechResult speech)
    {
        var words = Join(speech.Words, w => w.W, (a, b, both) => new WordInfo(both, a.StartMs, b.EndMs, a.Conf is { } x && b.Conf is { } y ? Math.Min(x, y) : a.Conf ?? b.Conf));
        return ReferenceEquals(words, speech.Words) ? speech
            : speech with { Words = words, Text = string.Join(' ', Join(speech.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), w => w, (_, _, both) => both)) };
    }

    private static IReadOnlyList<T> Join<T>(IReadOnlyList<T> words, Func<T, string> text, Func<T, T, string, T> joined)
    {
        List<T>? result = null;
        for (var i = 0; i < words.Count; i++)
        {
            if (i + 1 < words.Count && AreOne(i > 0 ? Key(text(words[i - 1])) : "", text(words[i]), text(words[i + 1]), i + 2 < words.Count ? Key(text(words[i + 2])) : ""))
            {
                result ??= [.. words.Take(i)];
                result.Add(joined(words[i], words[i + 1], text(words[i]) + text(words[i + 1]).ToLower(CultureInfo.InvariantCulture)));
                i++;
            }
            else result?.Add(words[i]);
        }
        return result ?? words;
    }

    private static bool AreOne(string before, string first, string second, string after)
    {
        if (first.Length == 0 || !char.IsLetter(first[^1])) return false; // "to, day"
        var end = Key(second);
        if (end.EndsWith("'s", StringComparison.Ordinal)) end = end[..^2];
        return (Key(first), end) switch
        {
            ("per", "cent") or ("to", "morrow") => true,
            ("to", "day" or "night") => !Days.Contains(before) && !OfADay.Contains(after) && !(after.Length > 0 && char.IsDigit(after[0])), // "from day to day"
            _ => false,
        };
    }

    private static string Key(string word) => word.Trim('.', ',', '?', '!', ';', ':', '"').Replace('’', '\'').ToLowerInvariant();
}
