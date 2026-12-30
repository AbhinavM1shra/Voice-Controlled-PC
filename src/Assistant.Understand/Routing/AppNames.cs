using Assistant.Understand.Commands;
using Assistant.Understand.Text;

namespace Assistant.Understand.Routing;

/// <summary>
/// The &lt;app&gt; slot's sounds-like fallback, for command mode. On the laptop (review of 9 Dec)
/// Parakeet wrote "open nodepad" for "open notepad", and the slot took only exact names, so the
/// command was dropped. Words that are no app name as heard now stand for the one known app that
/// is the same but for spacing ("note pad"), sounds the same (<see cref="PhoneticKey"/>: "nodepad"
/// and "notepad" are both NTPT) or is spelled close (Levenshtein similarity at least
/// thresholds.control_accept: "world" for "word"). Two apps that close: no guess. Spacing alone
/// keeps the full score; anything else scores thresholds.phonetic_score, as a sounds-like control
/// does, so Block 9 asks before it opens anything.
/// </summary>
/// <param name="here">Those of <paramref name="apps"/> that other words may stand for: the ones that are there (28 Dec 2026). Null: all of them.</param>
public sealed class AppNames(IReadOnlySet<string> apps, double accept, double phoneticScore, IReadOnlySet<string>? here = null)
{
    /// <summary>The app <paramref name="heard"/> (simplified words, not an app name as they are) stands for, and its score; null when none, or two.</summary>
    public (string App, double Score)? SoundsLike(string heard)
    {
        var squashed = Squash(heard);
        if (squashed.Length == 0) return null;
        // "Open a new window" and "a new note" sound like OneNote.
        var asksForNew = heard.Split(' ').Contains("new");
        var wordsKey = PhoneticKey.Of(heard);
        var squashedKey = PhoneticKey.Word(squashed);
        var keyUsable = squashedKey.Length >= 2; // one consonant is too little to go on

        (string App, double Score)? found = null;
        foreach (var app in apps)
        {
            var target = Squash(app);
            if (target.Length == 0 || asksForNew && !app.Contains("new", StringComparison.Ordinal)) continue;
            double score;
            if (target == squashed) score = 1.0;
            else if (here?.Contains(app) == false) continue;
            else if (LevenshteinControlMatcher.Similarity(squashed, target) is var letters && letters >= accept
                || letters >= SameLetters && keyUsable && (PhoneticKey.Of(app) == wordsKey || PhoneticKey.Word(target) == squashedKey)) score = phoneticScore;
            else continue;

            if (found is { } other)
            {
                if (other.Score > score) continue;
                if (score > other.Score) found = (app, score);
                else if (Squash(other.App) != target) return null; // two apps equally close: do not guess
            }
            else
            {
                found = (app, score);
            }
        }
        return found;
    }

    /// <summary>Two names with the same sound key also need this many letters in common: the key of "videos" is that of "photos" (28 Dec 2026).</summary>
    private const double SameLetters = 0.5;

    /// <summary>"note pad" -> "notepad".</summary>
    private static string Squash(string text) => string.Concat(text.Where(char.IsLetterOrDigit));
}
