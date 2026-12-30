using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Commands;

/// <summary>
/// 28 Dec 2026: what people say around a control's name: "click on save", "press the save button". The grammar looked for a
/// control called "on save", found none, and the model then often kept the "on" too.
/// </summary>
public static class SpokenName
{
    private static readonly HashSet<string> Before = new(StringComparer.Ordinal) { "on", "onto", "at", "the", "a", "an" };

    /// <summary>What kind of thing it is, said after the name.</summary>
    private static readonly HashSet<string> Kinds = new(StringComparer.Ordinal) { "button", "link", "icon", "field", "box", "checkbox", "menu", "option", "item", "control", "tab", "entry" };

    /// <summary>"The first link" names no control called First.</summary>
    private static readonly HashSet<string> Places = new(StringComparer.Ordinal)
    {
        "first", "second", "third", "fourth", "fifth", "last", "next", "previous", "other", "same", "this", "that", "it", "one", "top", "bottom", "left", "right", "middle",
    };

    /// <summary>What people call a button whose name is another, where no control is called what they said.</summary>
    private static readonly Dictionary<string, string> Signs = new(StringComparer.Ordinal)
    {
        ["cross"] = "close", ["x"] = "close", ["gear"] = "settings", ["cog"] = "settings", ["magnifying glass"] = "search",
    };

    /// <summary>The name without the words before it ("on the see all button" -> "see all button"); null when there are none, or nothing else.</summary>
    public static string? WithoutLead(string spoken)
    {
        var words = TextNorm.Parts(spoken);
        var lead = words.TakeWhile(Before.Contains).Count();
        return lead == 0 || lead == words.Count ? null : string.Join(' ', words.Skip(lead));
    }

    /// <summary>The name without its kind after it ("save button" -> "save"); null when it has none, or only says which one.</summary>
    public static string? WithoutKind(string spoken)
    {
        var words = TextNorm.Parts(spoken);
        return words.Count < 2 || !Kinds.Contains(words[^1]) || words.Take(words.Count - 1).All(w => Places.Contains(w) || Before.Contains(w)) ? null : string.Join(' ', words.Take(words.Count - 1));
    }

    /// <summary>How many words of it can be the name: "on the save button" has one.</summary>
    public static int Words(string spoken)
    {
        var name = WithoutLead(spoken) ?? spoken;
        return TextNorm.Parts(WithoutKind(name) ?? name).Count;
    }

    /// <summary>Whether <see cref="RankSpoken"/> finds a control that is called exactly this, without comparing it with the others.</summary>
    public static bool IsCalled(string spoken, IReadOnlyList<ControlInfo> controls)
    {
        if (Named(spoken)) return true;
        var name = WithoutLead(spoken) ?? spoken;
        if (name.Length < spoken.Length && Named(name)) return true;
        if (WithoutKind(name) is { } called)
        {
            name = called;
            if (Named(name)) return true;
        }
        return Signs.TryGetValue(name, out var sign) && Named(sign);

        bool Named(string said) => LevenshteinControlMatcher.AnyCalled(said, controls);
    }

    /// <summary>
    /// The controls by how well their names fit: the words as said, and where no control is called exactly that, without
    /// what is only said around a name, when that fits better. Without its kind only for a name that is then exactly right.
    /// </summary>
    public static IReadOnlyList<ControlScore> RankSpoken(this IControlMatcher matcher, string spoken, IReadOnlyList<ControlInfo> controls)
    {
        static double Best(IReadOnlyList<ControlScore> ranked) => ranked.Count == 0 ? 0 : ranked[0].Score;
        var ranked = matcher.Rank(spoken, controls);
        var name = spoken;
        if (!Score.AtLeast(Best(ranked), 1) && WithoutLead(spoken) is { } bare)
        {
            name = bare;
            var again = matcher.Rank(bare, controls);
            if (Best(again) > Best(ranked)) ranked = again;
        }
        if (!Score.AtLeast(Best(ranked), 1) && WithoutKind(name) is { } called)
        {
            name = called;
            var again = matcher.Rank(called, controls);
            if (Score.AtLeast(Best(again), 1)) ranked = again;
        }
        if (!Score.AtLeast(Best(ranked), 1) && Signs.TryGetValue(name, out var sign))
        {
            var again = matcher.Rank(sign, controls);
            if (Score.AtLeast(Best(again), 1)) ranked = again;
        }
        return ranked;
    }
}
