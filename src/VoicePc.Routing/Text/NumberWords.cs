using System.Globalization;

namespace VoicePc.Routing.Text;

/// <summary>
/// Turns spoken numbers into digits ("scroll down three" → 3, "set volume to thirty five percent" →
/// 35, "click one hundred and two" → 102). A run of single digits stays separate ("one two three" →
/// 1, 2, 3), because that is how people read out codes and how Spelling mode expects them.
/// </summary>
public static class NumberWords
{
    private static readonly Dictionary<string, int> Units = new(StringComparer.Ordinal)
    {
        ["zero"] = 0, ["oh"] = -1, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5,
        ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9,
    };

    private static readonly Dictionary<string, int> Teens = new(StringComparer.Ordinal)
    {
        ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["thirteen"] = 13, ["fourteen"] = 14, ["fifteen"] = 15,
        ["sixteen"] = 16, ["seventeen"] = 17, ["eighteen"] = 18, ["nineteen"] = 19,
    };

    private static readonly Dictionary<string, int> Tens = new(StringComparer.Ordinal)
    {
        ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["fifty"] = 50, ["sixty"] = 60, ["seventy"] = 70,
        ["eighty"] = 80, ["ninety"] = 90,
    };

    /// <summary>Replaces number-word runs in <paramref name="tokens"/> with their digits.</summary>
    public static IReadOnlyList<PhraseToken> Collapse(IReadOnlyList<PhraseToken> tokens)
    {
        var output = new List<PhraseToken>(tokens.Count);
        int i = 0;
        while (i < tokens.Count)
        {
            if (TryParse(tokens, i, out long value, out int used))
            {
                output.Add(new PhraseToken(value.ToString(CultureInfo.InvariantCulture), tokens[i].FirstWord, tokens[i + used - 1].LastWord));
                i += used;
            }
            else
            {
                output.Add(tokens[i]);
                i++;
            }
        }
        return output;
    }

    /// <summary>Parses the longest number starting at <paramref name="start"/>.</summary>
    public static bool TryParse(IReadOnlyList<PhraseToken> tokens, int start, out long value, out int used)
    {
        value = 0;
        used = 0;
        long total = 0;   // completed thousands groups
        long group = 0;   // current group below 1000
        bool any = false;
        int last = start - 1; // index of the last token consumed
        // What the previous number word was, to know what may follow it.
        Kind previous = Kind.None;
        for (int i = start; i < tokens.Count; i++)
        {
            string t = tokens[i].Text;
            if (Units.TryGetValue(t, out int u) && u >= 0)
            {
                // "one two": a unit cannot follow a unit or a teen; "twenty one" and "hundred one" are fine.
                if (previous is Kind.Unit or Kind.Teen)
                {
                    break;
                }
                group += u;
                previous = Kind.Unit;
            }
            else if (Teens.TryGetValue(t, out int teen))
            {
                if (previous is Kind.Unit or Kind.Teen or Kind.Tens)
                {
                    break;
                }
                group += teen;
                previous = Kind.Teen;
            }
            else if (Tens.TryGetValue(t, out int tens))
            {
                if (previous is Kind.Unit or Kind.Teen or Kind.Tens)
                {
                    break;
                }
                group += tens;
                previous = Kind.Tens;
            }
            else if (t == "hundred" && (previous is Kind.Unit or Kind.Teen || previous == Kind.None && i > start && tokens[i - 1].Text == "a"))
            {
                group = (group == 0 ? 1 : group) * 100;
                previous = Kind.Hundred;
            }
            else if (t == "thousand" && previous != Kind.None && previous != Kind.Thousand)
            {
                total += (group == 0 ? 1 : group) * 1000;
                group = 0;
                previous = Kind.Thousand;
            }
            else if (t == "and" && previous is Kind.Hundred or Kind.Thousand && i + 1 < tokens.Count
                     && (Units.ContainsKey(tokens[i + 1].Text) || Teens.ContainsKey(tokens[i + 1].Text) || Tens.ContainsKey(tokens[i + 1].Text)))
            {
                continue; // "one hundred and two"
            }
            else if (t == "a" && previous == Kind.None && i + 1 < tokens.Count && tokens[i + 1].Text is "hundred" or "thousand")
            {
                continue; // "a hundred"
            }
            else
            {
                break;
            }
            any = true;
            last = i;
        }
        if (!any)
        {
            return false;
        }
        value = total + group;
        used = last - start + 1;
        return true;
    }

    private enum Kind
    {
        None,
        Unit,
        Teen,
        Tens,
        Hundred,
        Thousand,
    }
}
