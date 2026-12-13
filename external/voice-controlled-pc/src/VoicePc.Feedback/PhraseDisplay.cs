using System.Text;

namespace VoicePc.Feedback;

/// <summary>
/// Turns a registry phrase pattern into what the "what can I say" list shows: the first alternative of
/// each choice, optional words dropped, slots as placeholders. "(minimize|minimise) {app}" becomes
/// "minimize &lt;app&gt;"; "scroll {direction} [{count}] [times]" becomes "scroll &lt;direction&gt; [&lt;count&gt;]".
/// </summary>
public static class PhraseDisplay
{
    public static string Format(string pattern)
    {
        int pos = 0;
        string text = Sequence(pattern, ref pos, terminator: null);
        return string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Renders up to the terminator (or the end); for a choice, only its first alternative.</summary>
    private static string Sequence(string p, ref int pos, char? terminator)
    {
        var first = new StringBuilder();
        var current = first;
        var discard = new StringBuilder();
        while (pos < p.Length)
        {
            char c = p[pos];
            if (c == terminator)
            {
                break;
            }
            switch (c)
            {
                case '|':
                    current = discard;
                    pos++;
                    break;
                case '(':
                    pos++;
                    string choice = Sequence(p, ref pos, ')');
                    pos++; // ')'
                    current.Append(' ').Append(choice).Append(' ');
                    break;
                case '[':
                    pos++;
                    string inner = Sequence(p, ref pos, ']');
                    pos++; // ']'
                    // Optional words go; an optional slot stays, marked as optional.
                    if (inner.Contains('<'))
                    {
                        current.Append(" [").Append(inner.Trim()).Append("] ");
                    }
                    break;
                case '{':
                    int close = p.IndexOf('}', pos);
                    if (close < 0)
                    {
                        close = p.Length - 1;
                    }
                    current.Append(" <").Append(p[(pos + 1)..close]).Append("> ");
                    pos = close + 1;
                    break;
                default:
                    current.Append(c);
                    pos++;
                    break;
            }
        }
        return first.ToString().Trim();
    }
}
