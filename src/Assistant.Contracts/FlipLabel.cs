namespace Assistant.Contracts;

/// <summary>
/// A button whose name is what pressing it does next: "Turn on now" while the thing is off, "Turn off
/// now" once it is on; "Enable" / "Disable", "Show ruler" / "Hide ruler" (19 Dec 2026, desktop bench
/// all-on6: "turn on night light" pressed such a button twice and ended off). It has no Toggle pattern:
/// the name is the only thing that says the state.
/// </summary>
/// <param name="Offers">What pressing it does: true turns on (so it is off now), false turns off.</param>
/// <param name="What">The thing it names, lower case ("ruler"); "" when it names none ("Turn on now").</param>
/// <param name="Opposite">The name it has in the other state ("Turn off now").</param>
public sealed record FlipLabel(bool Offers, string What, string Opposite)
{
    /// <summary>The intent arg (set by the planner, slm.related_clicks) that says the target is such a button; its value is the thing's name.</summary>
    public const string Arg = "flip_label";

    private static readonly (string Word, string Other, bool On)[] Verbs =
        [("enable", "disable", true), ("disable", "enable", false), ("show", "hide", true), ("hide", "show", false)];

    /// <summary><paramref name="name"/> as such a label, or null. "Show" and "Hide" need a thing after them (alone they are menus).</summary>
    public static FlipLabel? Parse(string? name)
    {
        var words = (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return null;
        static bool Is(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
        if (words.Length > 1 && (Is(words[0], "turn") || Is(words[0], "switch")) && (Is(words[1], "on") || Is(words[1], "off")))
        {
            var on = Is(words[1], "on");
            return new(on, Thing(words.Skip(2)), string.Join(' ', [words[0], on ? "off" : "on", .. words.Skip(2)]));
        }
        foreach (var (word, other, on) in Verbs)
        {
            if (!Is(words[0], word)) continue;
            var what = Thing(words.Skip(1));
            if (what.Length == 0 && word is "show" or "hide") return null;
            var cased = char.IsUpper(words[0][0]) ? char.ToUpperInvariant(other[0]) + other[1..] : other;
            return new(on, what, string.Join(' ', [cased, .. words.Skip(1)]));
        }
        return null;
    }

    private static string Thing(IEnumerable<string> words) =>
        string.Join(' ', words.Select(w => w.ToLowerInvariant()).Where(w => w is not ("now" or "the" or "it")));
}
