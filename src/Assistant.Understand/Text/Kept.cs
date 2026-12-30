using System.Collections.Concurrent;

namespace Assistant.Understand.Text;

/// <summary>
/// 29 Dec 2026: what was worked out for the same words before. One sentence that is not understood at once is compared in many
/// wordings with every name on the page: on one with 1,500 links that took up to half a minute. Only in memory, and not much of it.
/// </summary>
internal sealed class Kept<T>(Func<string, T> of, int most = 20_000)
{
    private const int LongestKept = 400;
    private readonly ConcurrentDictionary<string, T> _kept = new(StringComparer.Ordinal);

    public T Of(string words)
    {
        if (words.Length > LongestKept) return of(words);
        if (_kept.TryGetValue(words, out var known)) return known;
        if (_kept.Count >= most) _kept.Clear();
        return _kept[words] = of(words);
    }
}
