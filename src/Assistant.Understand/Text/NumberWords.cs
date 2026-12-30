namespace Assistant.Understand.Text;

/// <summary>
/// Spoken numbers to digits, for command slots and control-name matching only. Dictated text
/// is never rewritten. Handles 0-999: "3", "three", "twenty one", "two hundred and five".
/// </summary>
public static class NumberWords
{
    private static readonly Dictionary<string, int> Units = new(StringComparer.Ordinal)
    {
        ["zero"] = 0, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5,
        ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9, ["ten"] = 10, ["eleven"] = 11,
        ["twelve"] = 12, ["thirteen"] = 13, ["fourteen"] = 14, ["fifteen"] = 15, ["sixteen"] = 16,
        ["seventeen"] = 17, ["eighteen"] = 18, ["nineteen"] = 19,
    };

    private static readonly Dictionary<string, int> Tens = new(StringComparer.Ordinal)
    {
        ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["fifty"] = 50,
        ["sixty"] = 60, ["seventy"] = 70, ["eighty"] = 80, ["ninety"] = 90,
    };

    /// <summary>
    /// Words Block 4 writes for a number it heard ("Scroll up too."): one of these alone, right after
    /// a command's own words, is that number. Never alone: a bare "for" is not 4.
    /// </summary>
    private static readonly Dictionary<string, int> SoundsLike = new(StringComparer.Ordinal)
    {
        ["to"] = 2, ["too"] = 2, ["for"] = 4, ["won"] = 1, ["ate"] = 8,
    };

    /// <summary>
    /// A command's number slot: <see cref="TryParse"/>, or, when the slot follows the command's own
    /// words (<paramref name="afterWords"/>: "scroll up &lt;number&gt;"), one word that sounds like a number.
    /// </summary>
    public static int? TryParseAfter(IReadOnlyList<string> tokens, bool afterWords) =>
        TryParse(tokens) ?? (afterWords && tokens.Count == 1 && SoundsLike.TryGetValue(tokens[0], out var n) ? n : null);

    /// <summary>A number is among the words, in digits or written out.</summary>
    public static bool AnySaid(IEnumerable<string> words) => words.Any(w => w.Any(char.IsAsciiDigit) || Units.ContainsKey(w) || Tens.ContainsKey(w) || w is "hundred" or "thousand" or "half");

    /// <summary>The value of normalised tokens that together say one number, or null.</summary>
    public static int? TryParse(IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 1 && tokens[0].Length is > 0 and <= 6 && tokens[0].All(char.IsAsciiDigit)) return int.Parse(tokens[0]);

        var i = 0;
        var total = 0;
        if (i + 1 < tokens.Count && tokens[i + 1] == "hundred" && Units.TryGetValue(tokens[i], out var hundreds) && hundreds is > 0 and < 10)
        {
            total = hundreds * 100;
            i += 2;
            if (i < tokens.Count && tokens[i] == "and") i++;
            if (i == tokens.Count) return tokens[^1] == "and" ? null : total;
        }

        var start = i;
        if (i < tokens.Count && Tens.TryGetValue(tokens[i], out var tens))
        {
            total += tens;
            i++;
            if (i < tokens.Count && Units.TryGetValue(tokens[i], out var unit) && unit is > 0 and < 10)
            {
                total += unit;
                i++;
            }
        }
        else if (i < tokens.Count && Units.TryGetValue(tokens[i], out var small))
        {
            total += small;
            i++;
        }
        return i == tokens.Count && i > start ? total : null;
    }

    /// <summary>
    /// Replaces each run of number words in a normalised string with digits:
    /// "page twenty one" -> "page 21". Used so "click page two" finds "Page 2".
    /// </summary>
    public static string ToDigits(string simplified)
    {
        var words = simplified.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!words.Any(w => Units.ContainsKey(w) || Tens.ContainsKey(w))) return string.Join(' ', words);
        var output = new List<string>(words.Length);
        var i = 0;
        while (i < words.Length)
        {
            var taken = 0;
            int? value = null;
            for (var n = Math.Min(4, words.Length - i); n >= 1; n--)
            {
                var run = words.Skip(i).Take(n).ToList();
                if (run.All(w => w.All(char.IsAsciiDigit))) break; // digits stay as they are
                if (TryParse(run) is int v)
                {
                    value = v;
                    taken = n;
                    break;
                }
            }
            if (value is int found)
            {
                output.Add(found.ToString(System.Globalization.CultureInfo.InvariantCulture));
                i += taken;
            }
            else
            {
                output.Add(words[i]);
                i++;
            }
        }
        return string.Join(' ', output);
    }
}
