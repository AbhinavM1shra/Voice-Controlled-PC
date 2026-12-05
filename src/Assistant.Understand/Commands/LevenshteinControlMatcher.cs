using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Commands;

/// <summary>
/// Normalised Levenshtein similarity, 1 - distance / max length, on lowercased names without
/// punctuation. When the control's name has more words than were spoken, the spoken words are
/// also compared with each same-length run of the name's words, and that partial match is
/// scaled by partial_name_factor. So "sent" scores 0.72 against "Sent Items" (example E),
/// below a whole-name match.
/// </summary>
public sealed class LevenshteinControlMatcher(double partialNameFactor) : IControlMatcher
{
    public IReadOnlyList<ControlScore> Rank(string spoken, IReadOnlyList<ControlInfo> controls)
    {
        var query = TextNorm.Simplify(spoken);
        return controls
            .Where(c => c.Enabled)
            .Select(c => new ControlScore(c, Score(query, TextNorm.Simplify(c.Name))))
            .OrderByDescending(s => s.Score) // stable: ties keep screen order
            .ToList();
    }

    /// <summary>Both arguments already normalised (see <see cref="TextNorm.Simplify"/>).</summary>
    public double Score(string query, string name)
    {
        if (query.Length == 0 || name.Length == 0) return 0;
        var whole = Similarity(query, name);

        var queryWords = query.Split(' ');
        var nameWords = name.Split(' ');
        var partial = 0.0;
        for (var i = 0; nameWords.Length > queryWords.Length && i + queryWords.Length <= nameWords.Length; i++)
        {
            var window = string.Join(' ', nameWords, i, queryWords.Length);
            partial = Math.Max(partial, Similarity(query, window));
        }
        return Understand.Score.Round(Math.Max(whole, partial * partialNameFactor));
    }

    public static double Similarity(string a, string b)
    {
        var longest = Math.Max(a.Length, b.Length);
        return longest == 0 ? 1 : 1 - (double)Distance(a, b) / longest;
    }

    public static int Distance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var substitution = previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1);
                current[j] = Math.Min(substitution, Math.Min(previous[j] + 1, current[j - 1] + 1));
            }
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }
}
