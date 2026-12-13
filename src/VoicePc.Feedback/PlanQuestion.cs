using System.Globalization;
using System.Text.RegularExpressions;

namespace VoicePc.Feedback;

/// <summary>
/// A plan's yes/no question taken apart, for a view that shows each step as a chip (the island).
/// "Open notepad, type “hello, there”, then press Ctrl+S? Say yes or no." gives the steps
/// "Open notepad", "Type “hello, there”" and "Press Ctrl+S" (commas inside quotes stay).
/// "Open Notepad, then 2 more steps? Say yes or no." gives one step and 2 more. Anything else is one
/// step: the question's own words.
/// </summary>
/// <param name="Steps">The steps named in the question, in order, each starting with a capital.</param>
/// <param name="MoreSteps">Steps counted but not named ("then 2 more steps").</param>
public sealed partial record PlanQuestion(IReadOnlyList<string> Steps, int MoreSteps)
{
    private static readonly string[] Tails = ["Say yes or no.", "Say “yes” or “no”."];

    /// <summary>Every step, named or not.</summary>
    public int Count => Steps.Count + MoreSteps;

    public static PlanQuestion Parse(string question)
    {
        string text = question.Trim();
        foreach (var tail in Tails)
        {
            if (text.EndsWith(tail, StringComparison.OrdinalIgnoreCase))
            {
                text = text[..^tail.Length].TrimEnd();
                break;
            }
        }
        if (text.EndsWith('?'))
        {
            text = text[..^1].TrimEnd();
        }
        if (text.Length == 0)
        {
            return new([question.Trim()], 0);
        }
        var more = MoreStepsPattern().Match(text);
        if (more.Success && int.TryParse(more.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int count))
        {
            return new([Capitalise(more.Groups[1].Value.Trim())], count);
        }
        var steps = Split(text).Where(s => s.Length > 0).Select(Capitalise).ToList();
        return new(steps.Count > 0 ? steps : [text], 0);
    }

    /// <summary>Splits at commas outside “quotes”, dropping the "then" before the last step.</summary>
    private static List<string> Split(string text)
    {
        var parts = new List<string>();
        int depth = 0;
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '“':
                    depth++;
                    break;
                case '”':
                    depth = Math.Max(0, depth - 1);
                    break;
                case ',' when depth == 0:
                    parts.Add(text[start..i]);
                    start = i + 1;
                    break;
            }
        }
        parts.Add(text[start..]);
        return parts
            .Select(p => p.Trim())
            .Select(p => p.StartsWith("then ", StringComparison.OrdinalIgnoreCase) ? p[5..].Trim() : p)
            .ToList();
    }

    private static string Capitalise(string s) =>
        s.Length == 0 ? s : char.ToUpper(s[0], CultureInfo.InvariantCulture) + s[1..];

    [GeneratedRegex(@"^(.*), then (\d+) more steps?$", RegexOptions.Singleline)]
    private static partial Regex MoreStepsPattern();
}
