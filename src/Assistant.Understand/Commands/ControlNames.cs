namespace Assistant.Understand.Commands;

/// <summary>
/// The names apps give their controls for screen readers can be whole sentences (28 Dec 2026, Microsoft Store):
/// "Racing Smashy. 179 total ratings. Average rating of 4.4 out of five stars. Free". On the screen it says "Racing Smashy".
/// </summary>
public static class ControlNames
{
    /// <summary>A name up to this long is shown as it is.</summary>
    public const int ShortEnough = 40;

    /// <summary>What a name begins with, up to each mark that ends a title: "Asphalt 8: Airborne. Owned" has "Asphalt 8" and "Asphalt 8: Airborne". None: it has no title.</summary>
    public static IEnumerable<string> Titles(string name)
    {
        for (var i = 1; i < name.Length; i++)
        {
            var next = i + 1 < name.Length ? name[i + 1] : ' ';
            var ends = name[i] switch
            {
                '|' or '\u2022' or '\u00B7' or '(' or '[' or '\n' or ';' => true,
                '.' or ',' or ':' or '!' or '?' => char.IsWhiteSpace(next), // not in "Node.js", "10:30" or "1,5"
                '-' or '\u2013' or '\u2014' => char.IsWhiteSpace(name[i - 1]) && char.IsWhiteSpace(next), // not in "Wi-Fi"
                _ => false,
            };
            if (ends && name[..i].Trim() is { Length: > 0 } title && name[i..].Any(char.IsLetterOrDigit)) yield return title;
        }
    }

    /// <summary>The name for the bar and the list of what was done: of a long one its first sentence (but not "Mr"), else its longest title that is short enough, else its beginning.</summary>
    public static string Short(string name)
    {
        if (name.Length <= ShortEnough) return name;
        name = name.Trim();
        var titles = Titles(name).Where(t => t.Length is >= 4 and <= ShortEnough).ToList();
        return titles.FirstOrDefault(t => name[t.Length..].TrimStart(' ')[0] is '.' or '|' or '\n' or '\u2022') ?? titles.LastOrDefault() ?? name[..(ShortEnough - 1)].TrimEnd() + "\u2026";
    }
}
