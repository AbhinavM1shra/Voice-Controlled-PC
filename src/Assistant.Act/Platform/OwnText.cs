namespace Assistant.Act.Platform;

/// <summary>What stands right before the cursor, compared with what Block 10 has typed.</summary>
public enum BeforeCursor
{
    /// <summary>The box doesn't say what stands in it, or where the cursor is.</summary>
    CantRead,

    /// <summary>Other text, or something is selected.</summary>
    SomethingElse,

    /// <summary>Exactly this text, and it is selected now.</summary>
    Selected,
}

/// <summary>The text around the cursor, at most <see cref="Reach"/> characters on each side.</summary>
public sealed record CaretPlace(string Before, string Selected, string After)
{
    public const int Reach = 200;
}

/// <summary>
/// Whether two texts are the same words (25 Dec 2026). "Scratch that" and "undo" take only text away that Block 10 has typed itself, so what stands in the box
/// is compared with it. Apps write some of it in their own way: another line end, a curly quote. A text that has become longer or shorter is another one.
/// </summary>
public static partial class OwnText
{
    /// <summary>
    /// The mark that an editor puts before each item of a list and reads out as text: "• cake", "2. songs" (29 Dec 2026: what was typed had none, so "undo that"
    /// and "make it shorter" after a list said that the words aren't there any more).
    /// </summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"(^|\n)(?:[\u2022\u25E6\u25AA\u25CF\u25CB\u25A0\u2023\uF0B7\uF0A7]|\d{1,3}[.)])[ \t]+")]
    private static partial System.Text.RegularExpressions.Regex ListMark();

    public static bool Same(string stands, string typed) => string.Equals(Normal(stands), Normal(typed), StringComparison.OrdinalIgnoreCase);

    /// <summary>Exactly this stands before the cursor now, after what stood there at the start.</summary>
    public static bool Stands(CaretPlace start, CaretPlace now, string typed)
    {
        var (wanted, there) = (Normal(start.Before + typed), Normal(now.Before));
        // Both are at most the last 200 characters.
        var length = Math.Min(wanted.Length, there.Length);
        return length >= Normal(typed).Length && (length >= CaretPlace.Reach - 8 || wanted.Length == there.Length)
            && wanted.AsSpan(wanted.Length - length).Equals(there.AsSpan(there.Length - length), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// What was typed as it stands now: all between where the cursor was and where it is. Null when that can't be told: something else has changed, too, it is
    /// longer, or a letter is among it that was not typed, because then the user has typed as well.
    /// </summary>
    public static string? Between(CaretPlace start, CaretPlace now, string typed)
    {
        if (now.Selected.Length > 0 || now.After != start.After) return null;
        string? found = null;
        for (var length = Math.Min(typed.Length, now.Before.Length); length > 0; length--)
        {
            var rest = now.Before[..^length];
            if (!start.Before.EndsWith(rest, StringComparison.Ordinal) || rest.Length < 20 && rest.Length != start.Before.Length) continue;
            // "tttt" after a t: nobody knows where it begins.
            if (found is not null) return null;
            found = now.Before[^length..];
        }
        var letters = Normal(typed);
        return found is not null && Normal(found).All(c => letters.Contains(c, StringComparison.OrdinalIgnoreCase)) ? found : null;
    }

    /// <summary>Each line end as "\n", each kind of quote, dash and space as the one of the keyboard, and nothing that can't be seen, nor the mark before an item of a list.</summary>
    public static string Normal(string text)
    {
        var normal = new System.Text.StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                case '\r':
                    normal.Append('\n');
                    if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                    break;
                case '\v' or '\u2028' or '\u2029':
                    normal.Append('\n');
                    break;
                case '\u00A0' or '\u202F':
                    normal.Append(' ');
                    break;
                case '\u2018' or '\u2019' or '\u02BC':
                    normal.Append('\'');
                    break;
                case '\u201C' or '\u201D':
                    normal.Append('"');
                    break;
                case '\u2013' or '\u2014':
                    normal.Append('-');
                    break;
                case '\u200B' or '\uFEFF' or '\u00AD':
                    break;
                default:
                    normal.Append(c);
                    break;
            }
        }
        return ListMark().Replace(normal.ToString(), "$1");
    }
}
