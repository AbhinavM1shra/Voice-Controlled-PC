namespace Assistant.Understand.Text;

/// <summary>
/// 28 Dec 2026: words that something must follow. A sentence that ends on one ("open a new tab and", "switch to", "open
/// Notepad and write the") was not over: the person stopped to think.
/// </summary>
public static class UnfinishedWords
{
    private static readonly HashSet<string> LeadOn = new(StringComparer.Ordinal)
    {
        "and", "then", "or", "but", "to", "the", "a", "an", "for", "with", "of", "my", "your", "from", "into", "called", "named", "saying", "type",
    };

    public static bool EndsOn(IReadOnlyList<string> words) => words.Count > 0 && LeadOn.Contains(words[^1]);

    /// <summary>Nothing but such words ("the", "to my"): text that was about to be said.</summary>
    public static bool All(string text) => TextNorm.Parts(TextNorm.Simplify(text)) is { Count: > 0 } words && words.All(LeadOn.Contains);
}
