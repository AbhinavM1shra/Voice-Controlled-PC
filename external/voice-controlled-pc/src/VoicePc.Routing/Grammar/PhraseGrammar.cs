using VoicePc.Routing.Text;

namespace VoicePc.Routing.Grammar;

/// <summary>One registry entry: an id, the engine it targets and the ways to say it.</summary>
public sealed record PhraseEntry
{
    public required string Id { get; init; }

    public required PhraseTarget Target { get; init; }

    /// <summary>Patterns in <see cref="PhraseTemplate"/> syntax.</summary>
    public required IReadOnlyList<string> Phrases { get; init; }

    /// <summary>For control phrases: what the mode manager does.</summary>
    public ControlAction? Action { get; init; }

    /// <summary>
    /// Only honoured in the given modes (null: all). "done" means something only while spelling, for
    /// example, and must stay plain text while dictating.
    /// </summary>
    public IReadOnlySet<RecognitionMode>? Modes { get; init; }

    public string Description { get; init; } = "";

    /// <summary>The contract action the command runs (commands.yaml <c>action</c>: "open_app", "scroll"), or "".</summary>
    public string CommandAction { get; init; } = "";

    /// <summary>Fixed args (commands.yaml <c>args</c>: direction down, mode dictation), as text.</summary>
    public IReadOnlyDictionary<string, string> Args { get; init; } = new Dictionary<string, string>();
}

/// <summary>A template match and how much it proves.</summary>
/// <param name="Match">The match, with slot values.</param>
/// <param name="Entry">The registry entry.</param>
/// <param name="Exact">
/// True when every slot is closed, free by design, or confirmed by its vocabulary: the "matches a
/// template exactly" part of the architecture doc's rule for commands while dictating.
/// </param>
/// <param name="Specificity">Literal words matched; the most specific template wins.</param>
public sealed record GrammarMatch(CommandMatch Match, PhraseEntry Entry, bool Exact, int Specificity);

/// <summary>
/// Exact whole-phrase matching against the registry (Layer 4's "matches a template exactly"). Layer
/// 5a's grammar fast path adds fuzzy and phonetic matching on top of the same entries; this class
/// never guesses.
/// </summary>
public sealed class PhraseGrammar
{
    private readonly List<(PhraseEntry Entry, PhraseTemplate Template)> templates = [];

    public PhraseGrammar(IEnumerable<PhraseEntry> entries, SlotTypes? slots = null)
    {
        Slots = slots ?? new SlotTypes();
        foreach (var entry in entries)
        {
            Add(entry);
        }
    }

    public SlotTypes Slots { get; }

    public IEnumerable<PhraseEntry> Entries => templates.Select(t => t.Entry).Distinct();

    public void Add(PhraseEntry entry)
    {
        foreach (string phrase in entry.Phrases)
        {
            templates.Add((entry, new PhraseTemplate(phrase)));
        }
    }

    /// <summary>The best match of the whole phrase in <paramref name="mode"/>, or null.</summary>
    public GrammarMatch? Match(NormalizedPhrase phrase, RecognitionMode mode)
    {
        if (phrase.IsEmpty)
        {
            return null;
        }
        GrammarMatch? best = null;
        foreach (var (entry, template) in templates)
        {
            if (entry.Modes is not null && !entry.Modes.Contains(mode))
            {
                continue;
            }
            foreach (var bindings in template.Match(phrase, Slots))
            {
                var values = new Dictionary<string, string>(StringComparer.Ordinal);
                bool exact = true;
                int closedTokens = 0;
                foreach (var (name, (start, length)) in bindings)
                {
                    string value = string.Join(' ', phrase.Tokens.Skip(start).Take(length).Select(t => t.Text));
                    values[name] = value;
                    var type = Slots.Get(name);
                    switch (type.Check)
                    {
                        case SlotCheck.Closed:
                            closedTokens += length;
                            break;
                        case SlotCheck.Validated:
                            exact &= Slots.IsConfirmed(name, value);
                            break;
                        case SlotCheck.FreeCommandOnly:
                            exact = false;
                            break;
                    }
                }
                int specificity = template.LiteralCount * 4 + closedTokens * 2 + (exact ? 1 : 0);
                if (best is null || specificity > best.Specificity || specificity == best.Specificity && exact && !best.Exact)
                {
                    best = new GrammarMatch(new CommandMatch(entry.Id, entry.Target, template.Pattern, values) { Exact = exact }, entry, exact, specificity);
                }
            }
        }
        return best;
    }
}

/// <summary>Turns the registry's phrases into recogniser hotwords.</summary>
public static class GrammarHotwords
{
    /// <summary>
    /// What to bias towards while dictating: the phrases meant to be said mid-dictation, i.e. the
    /// dictation engine's commands ("start numbered list", "bold that") and the control phrases
    /// ("command mode", "go to sleep"), two words or more. Layer 5's commands ("open {app}", "click
    /// …") stay out, so prose is not pulled towards them; Dragon and Voice Access likewise keep their
    /// dictation commands active while dictating.
    /// </summary>
    public static IReadOnlyList<string> ForDictation(PhraseGrammar grammar) =>
        ForMode(grammar, RecognitionMode.Dictation, [PhraseTarget.Dictation, PhraseTarget.Control], minWords: 2);

    /// <summary>Control phrases of two words or more usable in <paramref name="mode"/> ("command mode", "stop listening").</summary>
    public static IReadOnlyList<string> ControlFor(PhraseGrammar grammar, RecognitionMode mode) =>
        ForMode(grammar, mode, [PhraseTarget.Control], minWords: 2);

    /// <summary>
    /// The literal runs of every template usable in <paramref name="mode"/> ("switch to {app}" →
    /// "switch to"; "show desktop" → "show desktop"), keeping runs of two or more words and whole
    /// one-word templates, each also with a capital first letter. Single words cut from longer
    /// templates ("click", "open") are left out: on their own they would bias towards very common
    /// words.
    /// </summary>
    /// <param name="targets">Only entries for these targets (null: all).</param>
    /// <param name="minWords">Shortest phrase kept; 2 also drops whole one-word templates ("stop", "undo").</param>
    public static IReadOnlyList<string> ForMode(PhraseGrammar grammar, RecognitionMode mode,
        IReadOnlyCollection<PhraseTarget>? targets = null, int minWords = 1)
    {
        var phrases = new List<string>();
        foreach (var entry in grammar.Entries)
        {
            if (entry.Modes is not null && !entry.Modes.Contains(mode))
            {
                continue;
            }
            if (targets is not null && !targets.Contains(entry.Target))
            {
                continue;
            }
            foreach (string pattern in entry.Phrases)
            {
                foreach (var expansion in new PhraseTemplate(pattern).Expand())
                {
                    bool literalOnly = expansion.All(t => t is not null);
                    var run = new List<string>();
                    void Emit()
                    {
                        if (run.Count >= Math.Max(2, minWords) || (literalOnly && run.Count == 1 && minWords <= 1))
                        {
                            phrases.Add(string.Join(' ', run));
                        }
                        run.Clear();
                    }
                    foreach (string? token in expansion)
                    {
                        if (token is null)
                        {
                            Emit();
                        }
                        else if (!token.All(char.IsAsciiDigit))
                        {
                            run.Add(token);
                        }
                    }
                    Emit();
                }
            }
        }
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string p in phrases)
        {
            foreach (string variant in new[] { p, char.ToUpperInvariant(p[0]) + p[1..] })
            {
                if (seen.Add(variant))
                {
                    result.Add(variant);
                }
            }
        }
        return result;
    }
}
