using System.Globalization;
using System.Text;

namespace Assistant.Understand.Dictation.Formatting;

/// <summary>A number read from words: where it ends, its value and its shape.</summary>
/// <param name="End">Index after the last word of the number (exclusive).</param>
/// <param name="Value">The value (integer part plus fraction for decimals).</param>
/// <param name="Digits">The value written in digits, no grouping: "2.5", "1000", "2.1.3" for a version.</param>
/// <param name="IsOrdinal">"twenty first": an ordinal.</param>
/// <param name="IsDecimal">Has a decimal part ("two point five").</param>
/// <param name="IsVersion">Two or more "point"s ("two point one point three").</param>
/// <param name="Scale">The last scale word when the number is a figure and a large scale ("two million", "5 lakh"): kept as a word.</param>
/// <param name="ScaleBase">The figure before <paramref name="Scale"/> ("2" in "2 million"), in digits.</param>
/// <param name="FromDigits">It started with a digit token the recogniser wrote ("500", "2.5").</param>
/// <param name="Mixed">The recogniser's digits and scale words together, more than one scale ("1 crore 20 lakh"):
/// written as one figure only as an amount.</param>
public sealed record SpokenNumber(int End, decimal Value, string Digits, bool IsOrdinal, bool IsDecimal, bool IsVersion,
    string? Scale, string? ScaleBase, bool FromDigits, bool Mixed = false);

/// <summary>
/// English number words both ways: reading "two hundred and five", "twenty-first", "two point
/// five", "2.5 million", "five lakh" into values, and writing values back as words or grouped
/// digits. Pure functions on lowercase keys (punctuation already stripped).
/// </summary>
public static class NumberWords
{
    private static readonly string[] UnitNames = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];
    private static readonly string[] TeenNames = ["ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
    private static readonly string[] TensNames = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

    private static readonly Dictionary<string, int> Units = UnitNames.Select((w, i) => (w, i)).ToDictionary(p => p.w, p => p.i);
    private static readonly Dictionary<string, int> Teens = TeenNames.Select((w, i) => (w, i + 10)).ToDictionary(p => p.w, p => p.Item2);
    private static readonly Dictionary<string, int> Tens = TensNames.Select((w, i) => (w, i * 10)).Where(p => p.w.Length > 0).ToDictionary(p => p.w, p => p.Item2);

    private static readonly Dictionary<string, decimal> Scales = new(StringComparer.Ordinal)
    {
        ["thousand"] = 1_000m, ["million"] = 1_000_000m, ["billion"] = 1_000_000_000m, ["trillion"] = 1_000_000_000_000m,
        ["lakh"] = 100_000m, ["lakhs"] = 100_000m, ["lac"] = 100_000m, ["crore"] = 10_000_000m, ["crores"] = 10_000_000m,
    };

    /// <summary>Scale words written after a figure rather than as zeros: "2 million", "5 lakh".</summary>
    private static readonly HashSet<string> KeptScales = ["million", "billion", "trillion", "lakh", "lakhs", "lac", "crore", "crores"];

    private static readonly Dictionary<string, int> OrdinalUnits = new(StringComparer.Ordinal)
    {
        ["first"] = 1, ["second"] = 2, ["third"] = 3, ["fourth"] = 4, ["fifth"] = 5, ["sixth"] = 6, ["seventh"] = 7, ["eighth"] = 8, ["ninth"] = 9,
    };

    private static readonly Dictionary<string, int> OrdinalTeens = new(StringComparer.Ordinal)
    {
        ["tenth"] = 10, ["eleventh"] = 11, ["twelfth"] = 12, ["thirteenth"] = 13, ["fourteenth"] = 14, ["fifteenth"] = 15,
        ["sixteenth"] = 16, ["seventeenth"] = 17, ["eighteenth"] = 18, ["nineteenth"] = 19,
    };

    private static readonly Dictionary<string, int> OrdinalTens = new(StringComparer.Ordinal)
    {
        ["twentieth"] = 20, ["thirtieth"] = 30, ["fortieth"] = 40, ["fiftieth"] = 50, ["sixtieth"] = 60, ["seventieth"] = 70, ["eightieth"] = 80, ["ninetieth"] = 90,
    };

    private static readonly Dictionary<string, decimal> OrdinalScales = new(StringComparer.Ordinal)
    {
        ["hundredth"] = 100m, ["thousandth"] = 1_000m, ["millionth"] = 1_000_000m,
    };

    public static bool IsUnit(string w) => Units.ContainsKey(w);

    /// <summary>A single digit said as a word: zero to nine, and "oh" for zero.</summary>
    public static bool TryDigit(string w, out int digit)
    {
        if (w == "oh" || w == "o") { digit = 0; return true; }
        if (Units.TryGetValue(w, out digit)) return true;
        if (w.Length == 1 && char.IsAsciiDigit(w[0])) { digit = w[0] - '0'; return true; }
        return false;
    }

    /// <summary>Any word that can be part of a spoken number (not "and", "point", "a").</summary>
    public static bool IsNumberWord(string w) =>
        Units.ContainsKey(w) || Teens.ContainsKey(w) || Tens.ContainsKey(w) || w == "hundred" || Scales.ContainsKey(w)
        || OrdinalUnits.ContainsKey(w) || OrdinalTeens.ContainsKey(w) || OrdinalTens.ContainsKey(w) || OrdinalScales.ContainsKey(w);

    public static bool IsOrdinalWord(string w) => OrdinalUnits.ContainsKey(w) || OrdinalTeens.ContainsKey(w) || OrdinalTens.ContainsKey(w) || OrdinalScales.ContainsKey(w);

    /// <summary>The value of a 1 to 99 cardinal or ordinal said as one or two words, used for enumerators and days.</summary>
    public static int? SmallValue(string w) =>
        Units.TryGetValue(w, out var u) ? u
        : Teens.TryGetValue(w, out var t) ? t
        : Tens.TryGetValue(w, out var n) ? n
        : OrdinalUnits.TryGetValue(w, out var o) ? o
        : OrdinalTeens.TryGetValue(w, out var ot) ? ot
        : OrdinalTens.TryGetValue(w, out var on) ? on
        : null;

    /// <summary>A digit token the recogniser wrote: "500", "1,000", "2.5", "-3". Ordinal digits ("21st") via <see cref="TryOrdinalDigits"/>.</summary>
    public static bool TryDigits(string token, out decimal value, out string digits)
    {
        value = 0;
        digits = "";
        if (token.Length == 0 || !(char.IsAsciiDigit(token[0]) || (token[0] == '-' && token.Length > 1 && char.IsAsciiDigit(token[1])))) return false;
        var plain = token.Replace(",", "", StringComparison.Ordinal);
        // "1,000" yes; "1,0" (a list "1,2,3") no.
        if (token.Contains(',') && !GroupedOk(token)) return false;
        if (!decimal.TryParse(plain, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value)) return false;
        digits = plain;
        return true;
    }

    private static bool GroupedOk(string token)
    {
        var intPart = token.Split('.')[0].TrimStart('-');
        var groups = intPart.Split(',');
        return groups[0].Length is >= 1 and <= 3 && groups.Skip(1).All(g => g.Length == 3 || g.Length == 2);
    }

    /// <summary>"21st", "3rd", "100th".</summary>
    public static bool TryOrdinalDigits(string token, out long value)
    {
        value = 0;
        if (token.Length < 3) return false;
        var suffix = token[^2..];
        if (suffix is not ("st" or "nd" or "rd" or "th")) return false;
        return long.TryParse(token[..^2], NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;
    }

    private enum Last { None, Unit, Teen, Tens, Hundred, Scale, Digits, And }

    /// <summary>
    /// Reads the longest number starting at <paramref name="start"/>, or null. Single words that
    /// are only "a"/"and"/"point" are never a number. Stops before a word that cannot continue
    /// it, so "one two" is two numbers (digit runs are read by the formatter on their own).
    /// </summary>
    /// <param name="amount">A currency word comes after it: the recogniser's digits may then also end the number
    /// ("1 lakh 29,990" rupees, 17 Dec 2026). Elsewhere they stay apart: "5 lakh 20 units".</param>
    public static SpokenNumber? Parse(IReadOnlyList<string> keys, int start, bool amount = false)
    {
        if (start >= keys.Count) return null;
        decimal total = 0, group = 0;
        decimal lastScale = decimal.MaxValue;
        var last = Last.None;
        var i = start;
        var ordinal = false;
        var fromDigits = false;
        string? keptScale = null;
        string? scaleBase = null;
        var digitsText = "";
        var hundredInGroup = false;
        var mixed = false;

        for (; i < keys.Count && !ordinal; i++)
        {
            var w = keys[i];
            if (i == start && TryDigits(w, out var dv, out var dd))
            {
                group = dv;
                digitsText = dd;
                fromDigits = true;
                last = Last.Digits;
                continue;
            }
            // 15 Dec 2026 live run: Parakeet wrote "1 crore 20 lakh rupees" (typed "1 crore ₹20 lakh"). The
            // recogniser's digits go on after a scale word, but only into a smaller scale ("20 lakh"), so
            // "5 lakh 20 people" stays two numbers.
            if (last == Last.Scale && !w.Contains('.') && TryDigits(w, out var more, out _) && more > 0 && more == decimal.Truncate(more)
                && (i + 1 < keys.Count && Scales.TryGetValue(keys[i + 1], out var smaller) ? smaller < lastScale && more * smaller < lastScale : amount && more < lastScale))
            {
                group = more;
                last = Last.Digits;
                mixed = true;
                continue;
            }
            if (i == start && TryOrdinalDigits(w, out var od))
            {
                return new SpokenNumber(i + 1, od, od.ToString(CultureInfo.InvariantCulture), true, false, false, null, null, true);
            }
            if (Units.TryGetValue(w, out var u))
            {
                if (last is Last.None or Last.Hundred or Last.Scale or Last.And || (last == Last.Tens && group % 10 == 0)) { group += u; last = Last.Unit; continue; }
                break;
            }
            if (Teens.TryGetValue(w, out var t))
            {
                if (last is Last.None or Last.Hundred or Last.Scale or Last.And) { group += t; last = Last.Teen; continue; }
                break;
            }
            if (Tens.TryGetValue(w, out var n))
            {
                if (last is Last.None or Last.Hundred or Last.Scale or Last.And) { group += n; last = Last.Tens; continue; }
                break;
            }
            if (w == "hundred")
            {
                // "five hundred", "nineteen hundred", "twenty one hundred"; not "hundred" twice in a group.
                if (last is Last.Unit or Last.Teen or Last.Tens && !hundredInGroup && group > 0) { group *= 100; hundredInGroup = true; last = Last.Hundred; continue; }
                break;
            }
            if (Scales.TryGetValue(w, out var scale))
            {
                if (last is Last.Unit or Last.Teen or Last.Tens or Last.Hundred or Last.Digits && scale < lastScale && group > 0)
                {
                    if (KeptScales.Contains(w) && total == 0)
                    {
                        keptScale = w;
                        scaleBase = last == Last.Digits ? digitsText : group.ToString(CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        keptScale = null;
                        scaleBase = null;
                    }
                    total += group * scale;
                    group = 0;
                    lastScale = scale;
                    hundredInGroup = false;
                    last = Last.Scale;
                    continue;
                }
                break;
            }
            if (w == "and" && last is Last.Hundred or Last.Scale && i + 1 < keys.Count
                && (Units.ContainsKey(keys[i + 1]) || Teens.ContainsKey(keys[i + 1]) || Tens.ContainsKey(keys[i + 1])
                    || OrdinalUnits.ContainsKey(keys[i + 1]) || OrdinalTeens.ContainsKey(keys[i + 1]) || OrdinalTens.ContainsKey(keys[i + 1])))
            {
                last = Last.And;
                continue;
            }
            if (OrdinalUnits.TryGetValue(w, out var ou))
            {
                if (last is Last.None or Last.Hundred or Last.Scale or Last.And || (last == Last.Tens && group % 10 == 0)) { group += ou; ordinal = true; i++; break; }
                break;
            }
            if (OrdinalTeens.TryGetValue(w, out var ot))
            {
                if (last is Last.None or Last.Hundred or Last.Scale or Last.And) { group += ot; ordinal = true; i++; break; }
                break;
            }
            if (OrdinalTens.TryGetValue(w, out var on))
            {
                if (last is Last.None or Last.Hundred or Last.Scale or Last.And) { group += on; ordinal = true; i++; break; }
                break;
            }
            if (OrdinalScales.TryGetValue(w, out var os))
            {
                if (last is Last.Unit or Last.Teen or Last.Tens or Last.None && (group > 0 || last == Last.None))
                {
                    group = (group == 0 ? 1 : group) * os;
                    ordinal = true;
                    i++;
                    break;
                }
                break;
            }
            break;
        }

        if (last == Last.And) i--; // a trailing "and" is not part of the number
        if (i == start || (last == Last.None && !ordinal)) return null;
        var value = total + group;
        // "five lakh twenty" is 500,020: the scale word is kept only when nothing comes after it (17 Dec 2026: it was typed "5 lakh").
        if (total > 0 && group > 0)
        {
            keptScale = null;
            scaleBase = null;
        }

        // Decimals and versions: "two point five", "2 point 5", "two point one point three".
        var isDecimal = false;
        var isVersion = false;
        if (!ordinal && keptScale is null)
        {
            var parts = new List<string> { fromDigits && last == Last.Digits && total == 0 ? digitsText : value.ToString(CultureInfo.InvariantCulture) };
            var j = i;
            while (j + 1 < keys.Count && keys[j] == "point" && ReadFraction(keys, j + 1, out var frac, out var after))
            {
                parts.Add(frac);
                j = after;
            }
            if (parts.Count >= 2 && !parts[0].Contains('.'))
            {
                i = j;
                isDecimal = parts.Count == 2;
                isVersion = parts.Count > 2;
                var text = string.Join('.', parts);
                if (isDecimal) value = decimal.Parse(text, CultureInfo.InvariantCulture);
                // "2 point 5 million"
                if (isDecimal && i < keys.Count && KeptScales.Contains(keys[i]))
                {
                    keptScale = keys[i];
                    scaleBase = text;
                    value *= Scales[keys[i]];
                    i++;
                    return new SpokenNumber(i, value, text, false, true, false, keptScale, scaleBase, fromDigits);
                }
                return new SpokenNumber(i, value, text, false, isDecimal, isVersion, null, null, fromDigits);
            }
        }

        if (fromDigits && last == Last.Digits && total == 0)
        {
            var isDec = digitsText.Contains('.');
            return new SpokenNumber(i, value, digitsText, false, isDec, false, null, null, true);
        }
        var digits = value.ToString("0.############", CultureInfo.InvariantCulture); // 2.5 lakh and 500 is 250500, not 250500.0
        if (digits.Contains('.')) isDecimal = true;
        return new SpokenNumber(i, value, digits, ordinal, isDecimal, isVersion, keptScale, scaleBase, fromDigits, mixed);
    }

    /// <summary>Digits after "point": "five" -> "5", "one four" -> "14", "25" -> "25". At least one.</summary>
    private static bool ReadFraction(IReadOnlyList<string> keys, int start, out string fraction, out int end)
    {
        var sb = new StringBuilder();
        var i = start;
        if (i < keys.Count && keys[i].All(char.IsAsciiDigit) && keys[i].Length > 0)
        {
            sb.Append(keys[i]);
            i++;
        }
        else
        {
            while (i < keys.Count && TryDigit(keys[i], out var d) && !(keys[i] is "o" or "oh" && sb.Length == 0 && i + 1 >= keys.Count))
            {
                sb.Append((char)('0' + d));
                i++;
            }
            // "point twenty five" is said too: a tens or teen word on its own.
            if (sb.Length == 0 && i < keys.Count && (Teens.TryGetValue(keys[i], out var teen) || Tens.TryGetValue(keys[i], out teen)))
            {
                var v = teen;
                i++;
                if (teen % 10 == 0 && teen >= 20 && i < keys.Count && Units.TryGetValue(keys[i], out var unit) && unit > 0) { v += unit; i++; }
                sb.Append(v.ToString(CultureInfo.InvariantCulture));
            }
        }
        fraction = sb.ToString();
        end = i;
        return fraction.Length > 0;
    }

    /// <summary>
    /// A year said in pairs: "nineteen ninety", "twenty twenty six", "twenty oh five", "nineteen
    /// hundred". Null when the words are not that shape. "two thousand twenty six" is read by <see cref="Parse"/>.
    /// </summary>
    public static (int End, int Year)? ParseYearPairs(IReadOnlyList<string> keys, int start)
    {
        if (start + 1 >= keys.Count) return null;
        int? First(string w) => Teens.TryGetValue(w, out var t) && t >= 11 ? t : Tens.TryGetValue(w, out var n) ? n : null;
        var century = First(keys[start]);
        if (century is null) return null;
        var i = start + 1;
        // "twenty one twenty": first half may be tens + unit (rare); keep to the common shapes.
        int rest;
        if (keys[i] == "hundred") { rest = 0; i++; }
        else if (keys[i] is "oh" or "o" && i + 1 < keys.Count && Units.TryGetValue(keys[i + 1], out var ou) && ou > 0) { rest = ou; i += 2; }
        else if (Teens.TryGetValue(keys[i], out var t)) { rest = t; i++; }
        else if (Tens.TryGetValue(keys[i], out var n))
        {
            rest = n;
            i++;
            if (i < keys.Count && Units.TryGetValue(keys[i], out var u) && u > 0) { rest += u; i++; }
        }
        else return null;
        var year = century.Value * 100 + rest;
        return year is >= 1100 and <= 2199 ? (i, year) : null;
    }

    // ---- writing ---------------------------------------------------------------------------

    /// <summary>Digits with thousands separators: 1,000,000 (western) or 10,00,000 (indian). Decimals keep their fraction.</summary>
    public static string Group(string digits, bool indian)
    {
        var negative = digits.StartsWith('-');
        var body = negative ? digits[1..] : digits;
        var dot = body.IndexOf('.');
        var intPart = dot < 0 ? body : body[..dot];
        var frac = dot < 0 ? "" : body[dot..];
        if (intPart.Length <= 3) return digits;
        var sb = new StringBuilder();
        if (!indian)
        {
            var first = intPart.Length % 3;
            if (first > 0) sb.Append(intPart, 0, first);
            for (var k = first; k < intPart.Length; k += 3)
            {
                if (sb.Length > 0) sb.Append(',');
                sb.Append(intPart, k, 3);
            }
        }
        else
        {
            var head = intPart[..^3];
            var parts = new List<string>();
            while (head.Length > 2) { parts.Insert(0, head[^2..]); head = head[..^2]; }
            if (head.Length > 0) parts.Insert(0, head);
            sb.Append(string.Join(',', parts)).Append(',').Append(intPart[^3..]);
        }
        return (negative ? "-" : "") + sb + frac;
    }

    /// <summary>0 to 999,999,999 in words: 21 -> "twenty-one", 105 -> "one hundred five".</summary>
    public static string ToWords(long n)
    {
        if (n < 0) return "minus " + ToWords(-n);
        if (n < 10) return UnitNames[n];
        if (n < 20) return TeenNames[n - 10];
        if (n < 100) return TensNames[n / 10] + (n % 10 > 0 ? "-" + UnitNames[n % 10] : "");
        if (n < 1000) return UnitNames[n / 100] + " hundred" + (n % 100 > 0 ? " " + ToWords(n % 100) : "");
        if (n < 1_000_000) return ToWords(n / 1000) + " thousand" + (n % 1000 > 0 ? " " + ToWords(n % 1000) : "");
        return ToWords(n / 1_000_000) + " million" + (n % 1_000_000 > 0 ? " " + ToWords(n % 1_000_000) : "");
    }

    /// <summary>1 -> "first", 21 -> "twenty-first".</summary>
    public static string ToOrdinalWords(long n)
    {
        var words = ToWords(n);
        var cut = Math.Max(words.LastIndexOf(' '), words.LastIndexOf('-')) + 1;
        var lastWord = words[cut..];
        var ord = OrdinalUnits.FirstOrDefault(p => UnitNames[p.Value] == lastWord).Key
            ?? OrdinalTeens.FirstOrDefault(p => TeenNames[p.Value - 10] == lastWord).Key
            ?? OrdinalTens.FirstOrDefault(p => TensNames[p.Value / 10] == lastWord).Key
            ?? (lastWord == "hundred" ? "hundredth" : lastWord == "thousand" ? "thousandth" : lastWord + "th");
        return words[..cut] + ord;
    }

    /// <summary>1 -> "1st", 12 -> "12th", 23 -> "23rd".</summary>
    public static string OrdinalDigits(long n)
    {
        var tens = n % 100;
        var suffix = tens is >= 11 and <= 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
        return n.ToString(CultureInfo.InvariantCulture) + suffix;
    }
}
