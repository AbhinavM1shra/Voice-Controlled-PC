namespace VoicePc.Recognition;

/// <summary>
/// Supplies the phrases the final pass is biased towards (architecture doc, Layer 3 "Context
/// biasing: hotwords are the visible element names, app names and the user's vocabulary, refreshed
/// with each screen snapshot"), per recognition mode, so each mode gets its own vocabulary the way
/// Dragonfly switches grammars on and off by context. Read once per utterance on the recognition
/// thread; implementations must be thread-safe and fast. Layer 6 (screen snapshot) and Layer 7 (app
/// index) will add their own.
/// </summary>
public interface IHotwordSource
{
    /// <summary>Phrases for an utterance spoken in <paramref name="mode"/>.</summary>
    IReadOnlyList<string> For(RecognitionMode mode);
}

/// <summary>A fixed list for every mode (the user's vocabulary file, app names).</summary>
public sealed class StaticHotwordSource(IEnumerable<string> phrases) : IHotwordSource
{
    private readonly string[] phrases = phrases.Select(p => p.Trim()).Where(p => p.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

    public int Count => phrases.Length;

    public IReadOnlyList<string> For(RecognitionMode mode) => phrases;

    /// <summary>Reads one phrase per line; blank lines and lines starting with '#' are skipped.</summary>
    public static StaticHotwordSource FromFile(string path) =>
        new(File.ReadAllLines(path).Where(l => !l.TrimStart().StartsWith('#')));
}

/// <summary>Different phrases per mode (command phrases in Command mode, the spelling alphabet in Spelling mode).</summary>
public sealed class ModeHotwordSource(IReadOnlyDictionary<RecognitionMode, IReadOnlyList<string>> byMode) : IHotwordSource
{
    public IReadOnlyList<string> For(RecognitionMode mode) => byMode.TryGetValue(mode, out var list) ? list : [];
}

/// <summary>A list another component replaces as the screen changes (thread-safe swap), for every mode.</summary>
public sealed class MutableHotwordSource : IHotwordSource
{
    private IReadOnlyList<string> current = [];

    public IReadOnlyList<string> For(RecognitionMode mode) => Volatile.Read(ref current);

    public void Set(IEnumerable<string> phrases) => Volatile.Write(ref current, phrases.ToArray());
}

/// <summary>Concatenates several sources, earlier ones first (they win when the list is capped).</summary>
public sealed class CompositeHotwordSource(params IHotwordSource[] sources) : IHotwordSource
{
    public IReadOnlyList<string> For(RecognitionMode mode) => sources.SelectMany(s => s.For(mode)).ToArray();
}

/// <summary>Ready-made phrase lists.</summary>
public static class HotwordLists
{
    /// <summary>
    /// The spelling alphabet and the words that end spelling: Voice Access recommends the NATO
    /// alphabet for spelling because single letters are easily misheard.
    /// </summary>
    public static IReadOnlyList<string> Spelling { get; } = WithCapitals(
    [
        "alpha", "bravo", "charlie", "delta", "echo", "foxtrot", "golf", "hotel", "india", "juliet", "kilo", "lima", "mike",
        "november", "oscar", "papa", "quebec", "romeo", "sierra", "tango", "uniform", "victor", "whiskey", "x-ray", "yankee",
        "zulu", "cap", "space", "dash", "underscore", "dot", "done", "cancel", "backspace",
    ]);

    /// <summary>Each phrase as written and with its first letter capitalised (recognisers capitalise a phrase's first word).</summary>
    public static IReadOnlyList<string> WithCapitals(IEnumerable<string> phrases)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string p in phrases)
        {
            string t = p.Trim();
            if (t.Length == 0)
            {
                continue;
            }
            if (seen.Add(t))
            {
                list.Add(t);
            }
            string capital = char.ToUpperInvariant(t[0]) + t[1..];
            if (seen.Add(capital))
            {
                list.Add(capital);
            }
        }
        return list;
    }
}
