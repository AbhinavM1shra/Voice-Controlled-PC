using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Commands;

/// <summary>
/// A number said while numbers are on the screen (27 Dec 2026: after "show numbers" the next words were not understood, because "number three" alone is no
/// command). "Three", "number three", "click three", "press number three" and "three please" are all the same then, also in dictation, where "three" would
/// be typed. In code and not in commands.yaml, because without the numbers these words mean something else.
/// </summary>
public static class NumberSaid
{
    private static readonly HashSet<string> Verbs = new(StringComparer.Ordinal) { "click", "press", "tap", "select", "choose", "pick", "open", "hit" };

    private static readonly HashSet<string> Around = new(StringComparer.Ordinal) { "please", "uh", "um", "okay", "ok", "the", "on" };

    /// <summary>The number that these words are and nothing else; null: they are something else.</summary>
    public static int? In(string words)
    {
        var said = TextNorm.Parts(words).Where(w => !Around.Contains(w)).ToList();
        if (said.Count > 1 && Verbs.Contains(said[0])) said.RemoveAt(0);
        if (said.Count > 1 && said[0] is "number" or "numbers") said.RemoveAt(0);
        // "For" and "to" alone are how the recogniser writes four and two; here nothing else can be meant.
        return said.Count == 0 ? null : NumberWords.TryParseAfter(said, afterWords: true);
    }

    /// <summary>The same utterance in the words that the grammar knows: "click 3", or "3" in the grid, where a number alone looks closer. Null: it is no number.</summary>
    public static SpeechResult? AsCommand(SpeechResult speech, bool grid)
    {
        if (In(speech.Text) is not { } number) return null;
        var click = !grid || Verbs.Overlaps(TextNorm.Parts(speech.Text));
        var digits = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        // The time and the certainty stay those of what was said.
        var (first, last) = (speech.Words.FirstOrDefault(), speech.Words.LastOrDefault());
        WordInfo[] words = first is null || last is null ? [] : click ? [first with { W = "click", EndMs = first.StartMs }, last with { W = digits, StartMs = first.StartMs }] : [last with { W = digits, StartMs = first.StartMs }];
        return speech with { Text = click ? $"click {digits}" : digits, Words = words };
    }
}
