using System.Text.RegularExpressions;

namespace Assistant.Understand.Feedback;

/// <summary>
/// Feedback round 3, step 1 (17 Dec 2026): what a one-line field (address bar, search box, a form's box) and an
/// empty field look like from their text. In such a field the words are used up rather than corrected: going to a
/// website puts its address there, Enter empties it, and an empty one can read back as its own name (Chrome's address bar:
/// "Address and search bar"), all of which were logged as corrections (sessions 20261215-181113-1536, 20261215-193759-b1d0).
/// Pure: no Windows.
/// </summary>
public static partial class FieldText
{
    /// <summary>Stands for an object in text read through UI Automation; Chrome gives it alone for a field showing a placeholder.</summary>
    private const char ObjectReplacement = '\uFFFC';

    /// <summary>The share of a field's letters one change must take to count as replacing the whole field.</summary>
    public const double WholeShare = 0.8;

    /// <summary>
    /// The text as typed into the field: "" when it reads as the field's own name or placeholder (or as an object alone),
    /// which is what an empty field can give. Else the text itself.
    /// </summary>
    public static string Shown(string text, string? name, string? placeholder)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return text;
        if (trimmed.All(c => c == ObjectReplacement || char.IsWhiteSpace(c))) return "";
        return Same(trimmed, name) || Same(trimmed, placeholder) ? "" : text;

        static bool Same(string text, string? label) => label is not null && label.Trim() is { Length: > 0 } l && string.Equals(text, l, StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether a change used up or replaced a one-line field's whole text (not a correction): the field is empty, shows the
    /// address of the page it went to, or nearly all its letters went in the one change.
    /// </summary>
    public static bool UsedUp(string before, string after, TextEdit edit) =>
        string.IsNullOrWhiteSpace(after) || WentTo(before, after) || ReplacedWhole(before, edit);

    /// <summary>The field's text became a web address, and not by a fix inside an address that was there.</summary>
    public static bool WentTo(string before, string after)
    {
        if (!IsWebAddress(after)) return false;
        // "youtube.com" -> "https://www.youtube.com/": gone there. "yotube.com" -> "youtube.com": fixed.
        var was = before.Trim().TrimEnd('.', '/');
        return !IsWebAddress(was) || after.Contains(was, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>One change took at least <see cref="WholeShare"/> of the letters (a letter kept by chance at either end does not matter).</summary>
    public static bool ReplacedWhole(string before, TextEdit edit)
    {
        var all = before.Count(c => !char.IsWhiteSpace(c));
        if (all == 0) return false;
        var taken = before.AsSpan(edit.Start, edit.OldLength);
        var gone = 0;
        foreach (var c in taken) if (!char.IsWhiteSpace(c)) gone++;
        return gone >= WholeShare * all;
    }

    /// <summary>"claude.ai/chat/1", "https://x.org", "10.162.3.214:8770", "localhost:5000", "C:/notes/page.html"; not "krish@x.com" or words.</summary>
    public static bool IsWebAddress(string text) => Address().IsMatch(text.Trim());

    [GeneratedRegex(@"^(?:[a-z][a-z0-9+.\-]*://\S+|[a-z]:/\S+|(?:localhost|\d{1,3}(?:\.\d{1,3}){3}|[a-z0-9\-]+(?:\.[a-z0-9\-]+)*\.[a-z]{2,})(?::\d+)?(?:[/?#]\S*)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();
}
