using VoicePc.Routing.Text;

namespace VoicePc.Routing.Grammar;

/// <summary>
/// One phrase pattern in the registry's syntax (architecture doc, Layer 10 YAML: <c>"click {element}"</c>):
/// literal words, <c>{slot}</c>, optional parts in <c>[ ]</c> and alternatives in <c>( | )</c>, for
/// example <c>"scroll {direction} [{count}]"</c> or <c>"(minimize|minimise) {app}"</c>.
/// </summary>
public sealed class PhraseTemplate
{
    private readonly Node root;

    public PhraseTemplate(string pattern)
    {
        Pattern = pattern;
        var tokens = Lex(pattern);
        int pos = 0;
        root = ParseSequence(tokens, ref pos, terminator: null);
        if (pos != tokens.Count)
        {
            throw new FormatException($"Unexpected '{tokens[pos]}' in phrase template \"{pattern}\".");
        }
        LiteralCount = CountLiterals(root);
    }

    public string Pattern { get; }

    /// <summary>Literal words on the shortest path; more literals means a more specific template.</summary>
    public int LiteralCount { get; }

    /// <summary>All ways the whole phrase matches, as slot assignments (token ranges).</summary>
    public IEnumerable<IReadOnlyDictionary<string, (int Start, int Length)>> Match(NormalizedPhrase phrase, SlotTypes slots)
    {
        var results = new List<IReadOnlyDictionary<string, (int, int)>>();
        foreach (var (end, bindings) in root.Match(phrase, 0, ImmutableBindings.Empty, slots))
        {
            if (end == phrase.Count)
            {
                results.Add(bindings.ToDictionary());
            }
        }
        return results;
    }

    /// <summary>
    /// The literal ways to say the template, with each slot shown as null ("switch to {app}" →
    /// [switch, to, null]); at most <paramref name="limit"/> of them. Used to bias recognition towards
    /// the command phrases.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string?>> Expand(int limit = 32) =>
        root.Expand(limit).Select(x => (IReadOnlyList<string?>)x).ToList();

    private static List<string> Lex(string pattern)
    {
        var tokens = new List<string>();
        int i = 0;
        while (i < pattern.Length)
        {
            char c = pattern[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c is '[' or ']' or '(' or ')' or '|')
            {
                tokens.Add(c.ToString());
                i++;
            }
            else if (c == '{')
            {
                int close = pattern.IndexOf('}', i);
                if (close < 0)
                {
                    throw new FormatException($"Unclosed slot in \"{pattern}\".");
                }
                tokens.Add(pattern[i..(close + 1)]);
                i = close + 1;
            }
            else
            {
                int start = i;
                while (i < pattern.Length && !char.IsWhiteSpace(pattern[i]) && pattern[i] is not ('[' or ']' or '(' or ')' or '|' or '{'))
                {
                    i++;
                }
                // Literals are normalised the same way as speech, so "Wi-Fi" in a template matches "wi fi".
                foreach (string part in PhraseNormalizer.Clean(pattern[start..i]))
                {
                    tokens.Add(part);
                }
            }
        }
        return tokens;
    }

    private static Node ParseSequence(List<string> tokens, ref int pos, string? terminator)
    {
        var items = new List<Node>();
        var alternatives = new List<Node>();
        while (pos < tokens.Count)
        {
            string t = tokens[pos];
            if (t == terminator)
            {
                break;
            }
            if (t == "|")
            {
                alternatives.Add(new SequenceNode(items.ToArray()));
                items = [];
                pos++;
                continue;
            }
            pos++;
            switch (t)
            {
                case "[":
                    items.Add(new OptionalNode(ParseSequence(tokens, ref pos, "]")));
                    Expect(tokens, ref pos, "]");
                    break;
                case "(":
                    items.Add(ParseSequence(tokens, ref pos, ")"));
                    Expect(tokens, ref pos, ")");
                    break;
                case "]" or ")":
                    throw new FormatException($"Unbalanced '{t}'.");
                default:
                    items.Add(t.StartsWith('{') ? new SlotNode(t[1..^1]) : new LiteralNode(t));
                    break;
            }
        }
        var sequence = new SequenceNode(items.ToArray());
        if (alternatives.Count == 0)
        {
            return sequence;
        }
        alternatives.Add(sequence);
        return new ChoiceNode(alternatives.ToArray());
    }

    private static void Expect(List<string> tokens, ref int pos, string expected)
    {
        if (pos >= tokens.Count || tokens[pos] != expected)
        {
            throw new FormatException($"Expected '{expected}'.");
        }
        pos++;
    }

    private static int CountLiterals(Node node) => node switch
    {
        LiteralNode => 1,
        SequenceNode s => s.Items.Sum(CountLiterals),
        ChoiceNode c => c.Options.Min(CountLiterals),
        _ => 0,
    };

    /// <summary>Persistent list of slot bindings, cheap to extend while backtracking.</summary>
    private sealed record ImmutableBindings(string? Name, int Start, int Length, ImmutableBindings? Next)
    {
        public static readonly ImmutableBindings Empty = new(null, 0, 0, null);

        public ImmutableBindings Add(string name, int start, int length) => new(name, start, length, this);

        public Dictionary<string, (int, int)> ToDictionary()
        {
            var d = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
            for (var b = this; b?.Name is not null; b = b.Next)
            {
                d.TryAdd(b.Name, (b.Start, b.Length));
            }
            return d;
        }
    }

    private abstract class Node
    {
        public abstract IEnumerable<(int End, ImmutableBindings Bindings)> Match(NormalizedPhrase phrase, int pos, ImmutableBindings bindings, SlotTypes slots);

        public abstract List<List<string?>> Expand(int limit);
    }

    private sealed class LiteralNode(string word) : Node
    {
        public override List<List<string?>> Expand(int limit) => [[word]];

        public override IEnumerable<(int, ImmutableBindings)> Match(NormalizedPhrase phrase, int pos, ImmutableBindings bindings, SlotTypes slots)
        {
            if (pos < phrase.Count && phrase.Tokens[pos].Text == word)
            {
                yield return (pos + 1, bindings);
            }
        }
    }

    private sealed class SlotNode(string name) : Node
    {
        public override List<List<string?>> Expand(int limit) => [[null]];

        public override IEnumerable<(int, ImmutableBindings)> Match(NormalizedPhrase phrase, int pos, ImmutableBindings bindings, SlotTypes slots)
        {
            var type = slots.Get(name);
            int max = Math.Min(type.MaxTokens, phrase.Count - pos);
            // Longest first, so a greedy reading wins when several fit.
            for (int length = max; length >= type.MinTokens; length--)
            {
                if (type.Accepts(phrase, pos, length))
                {
                    yield return (pos + length, bindings.Add(name, pos, length));
                }
            }
        }
    }

    private sealed class OptionalNode(Node inner) : Node
    {
        public override List<List<string?>> Expand(int limit) => [.. inner.Expand(limit).Take(limit - 1), []];

        public override IEnumerable<(int, ImmutableBindings)> Match(NormalizedPhrase phrase, int pos, ImmutableBindings bindings, SlotTypes slots)
        {
            foreach (var r in inner.Match(phrase, pos, bindings, slots))
            {
                yield return r;
            }
            yield return (pos, bindings);
        }
    }

    private sealed class SequenceNode(Node[] items) : Node
    {
        public Node[] Items { get; } = items;

        public override List<List<string?>> Expand(int limit)
        {
            var results = new List<List<string?>> { new() };
            foreach (var item in Items)
            {
                var next = new List<List<string?>>();
                foreach (var prefix in results)
                {
                    foreach (var tail in item.Expand(limit))
                    {
                        if (next.Count >= limit)
                        {
                            break;
                        }
                        next.Add([.. prefix, .. tail]);
                    }
                }
                results = next;
            }
            return results;
        }

        public override IEnumerable<(int, ImmutableBindings)> Match(NormalizedPhrase phrase, int pos, ImmutableBindings bindings, SlotTypes slots) =>
            MatchFrom(0, phrase, pos, bindings, slots);

        private IEnumerable<(int, ImmutableBindings)> MatchFrom(int index, NormalizedPhrase phrase, int pos, ImmutableBindings bindings, SlotTypes slots)
        {
            if (index == Items.Length)
            {
                yield return (pos, bindings);
                yield break;
            }
            foreach (var (next, b) in Items[index].Match(phrase, pos, bindings, slots))
            {
                foreach (var r in MatchFrom(index + 1, phrase, next, b, slots))
                {
                    yield return r;
                }
            }
        }
    }

    private sealed class ChoiceNode(Node[] options) : Node
    {
        public Node[] Options { get; } = options;

        public override List<List<string?>> Expand(int limit) => Options.SelectMany(o => o.Expand(limit)).Take(limit).ToList();

        public override IEnumerable<(int, ImmutableBindings)> Match(NormalizedPhrase phrase, int pos, ImmutableBindings bindings, SlotTypes slots)
        {
            foreach (var option in Options)
            {
                foreach (var r in option.Match(phrase, pos, bindings, slots))
                {
                    yield return r;
                }
            }
        }
    }
}
