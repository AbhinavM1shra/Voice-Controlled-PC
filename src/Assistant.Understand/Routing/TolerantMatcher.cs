using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Routing;

/// <summary>A tolerant or near-miss match and its score (1 = as written).</summary>
public sealed record TolerantHit(PhraseMatch Match, double Score);

/// <summary>Two commands whose patterns read the same once glue words and equivalents are applied: neither matches tolerantly.</summary>
public sealed record TolerantCollision(string CommandA, string PatternA, string CommandB, string PatternB, string Canonical);

/// <summary>
/// Tolerant command matching (understand.yaml matching, 15 Dec 2026). The exact grammar
/// (<see cref="PhraseMatcher"/>) wants a pattern word for word; "Start a numbered list." was typed.
/// Here both the utterance and every pattern's literal words are put in one canonical form: glue
/// words dropped ("a", "the", "please"), each word mapped to its equivalence group's first word
/// ("begin" -> "start", "bulleted" -> "bullet"). Slot words stay as heard and keep their own rules.
/// <list type="bullet">
/// <item>Layer 1 (<see cref="Match"/>): the whole utterance is a pattern in canonical form; scored
/// 1 − glue_cost per glue word skipped − swap_cost per equivalent swapped in; runs at matching.accept.</item>
/// <item>Layer 2 (<see cref="NearMiss"/>): it starts with one command's words and holds all of them in
/// order, plus at most near_miss_extra_words more: Block 9 asks "Do that, or type it?".</item>
/// <item>Learned phrases (<see cref="Learn"/>): a near miss the user said yes to runs directly next time.</item>
/// </list>
/// Patterns of two commands that become the same canonical phrase never match tolerantly
/// (<see cref="Collisions"/>); they still match as written.
/// </summary>
public sealed class TolerantMatcher
{
    /// <param name="Prefix">Canonical literal words before the slot (all of them without a slot).</param>
    /// <param name="RawPrefix">The same words as the pattern spells them (glue words left out), for counting swaps.</param>
    private sealed record Entry(
        CommandDef Command, CommandPattern Pattern,
        IReadOnlyList<string> Prefix, IReadOnlyList<string> Suffix,
        IReadOnlyList<string> RawPrefix, IReadOnlyList<string> RawSuffix,
        int Glue, string Key)
    {
        public int Words => Prefix.Count + Suffix.Count + (Pattern.Slot is null ? 0 : 1);
    }

    /// <summary>An utterance word kept after glue words: canonical text, as heard, and its token position.</summary>
    private readonly record struct Word(string Canon, string Raw, int Pos);

    private readonly MatchingConfig _config;
    private readonly List<Entry> _entries = [];
    private readonly Dictionary<string, List<Entry>> _byKey = new(StringComparer.Ordinal);
    private readonly HashSet<string> _blockedKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CommandDef> _commandsById;
    private readonly Dictionary<string, CommandDef> _learned = new(StringComparer.Ordinal);
    private readonly object _lock = new();
    private readonly HashSet<string> _firstWords = new(StringComparer.Ordinal);

    public TolerantMatcher(MatchingConfig config, IEnumerable<CommandDef> commands)
    {
        _config = config;
        var all = commands.ToList();
        _commandsById = all.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var candidates = new List<Entry>();
        foreach (var command in all)
        foreach (var pattern in command.Patterns)
        {
            var first = pattern.Prefix.Count > 0 ? pattern.Prefix[0] : pattern.Suffix.FirstOrDefault();
            if (first is not null)
            {
                _firstWords.Add(first);
                _firstWords.Add(Map(first));
            }
            var (prefix, rawPrefix, gluePrefix) = Canon(pattern.Prefix);
            var (suffix, rawSuffix, glueSuffix) = Canon(pattern.Suffix);
            candidates.Add(new Entry(command, pattern, prefix, suffix, rawPrefix, rawSuffix, gluePrefix + glueSuffix,
                Key(command.OnlyIn, prefix, pattern.Slot, suffix)));
        }

        // The collision check: one canonical phrase, two commands -> neither matches tolerantly.
        var collisions = new List<TolerantCollision>();
        foreach (var group in candidates.GroupBy(e => e.Key))
        {
            var distinct = group.GroupBy(e => e.Command.Id).Select(g => g.First()).ToList();
            if (distinct.Count < 2)
            {
                continue;
            }
            _blockedKeys.Add(group.Key);
            for (var i = 0; i < distinct.Count; i++)
            for (var j = i + 1; j < distinct.Count; j++)
            {
                collisions.Add(new TolerantCollision(distinct[i].Command.Id, distinct[i].Pattern.Text,
                    distinct[j].Command.Id, distinct[j].Pattern.Text, group.Key));
            }
        }
        Collisions = collisions;

        foreach (var entry in candidates)
        {
            if (_blockedKeys.Contains(entry.Key)) continue;
            // An open-ended slot (a control's or an app's name) has its own fuzzy rules; a one-word command stays as written.
            if (entry.Pattern.Slot is SlotKind.Control or SlotKind.App or SlotKind.Window) continue;
            if (entry.Words < config.MinWords || entry.Prefix.Count + entry.Suffix.Count == 0) continue;
            _entries.Add(entry);
            if (!_byKey.TryGetValue(entry.Key, out var list)) _byKey[entry.Key] = list = [];
            list.Add(entry);
            var first = entry.Prefix.Count > 0 ? entry.Prefix[0] : "";
            if (!_byFirst.TryGetValue(first, out var starting)) _byFirst[first] = starting = [];
            starting.Add(entry);
        }
    }

    /// <summary>Tolerant entries by their first canonical word ("" for a pattern that starts with its slot).</summary>
    private readonly Dictionary<string, List<Entry>> _byFirst = new(StringComparer.Ordinal);

    /// <summary>The entries a phrase whose first canonical word is <paramref name="first"/> may match.</summary>
    private IEnumerable<Entry> Starting(string first)
    {
        if (_byFirst.TryGetValue(first, out var list)) foreach (var e in list) yield return e;
        if (_byFirst.TryGetValue("", out var slotFirst)) foreach (var e in slotFirst) yield return e;
    }

    private bool AnyStarting(string first) => _byFirst.ContainsKey(first) || _byFirst.ContainsKey("");

    private static bool IsLive(IReadOnlyCollection<CommandDef> live, CommandDef command) =>
        live is ICollection<CommandDef> c ? c.Contains(command) : live.Contains(command);

    /// <summary>
    /// A cheap test before routing a sentence on its own: one of its first three words starts some
    /// command pattern (as written or in canonical form). "See you then." does not.
    /// </summary>
    public bool MayStartCommand(IEnumerable<string> words)
    {
        foreach (var word in words.SelectMany(TextNorm.Parts).Take(3))
        {
            if (_firstWords.Contains(word) || _firstWords.Contains(Map(word))) return true;
        }
        return false;
    }

    /// <summary>Pattern pairs the collision check took out of tolerant matching (they still match as written).</summary>
    public IReadOnlyList<TolerantCollision> Collisions { get; }

    /// <summary>
    /// Layer 1: the best tolerant match of the whole of <paramref name="tokens"/> among <paramref name="live"/>,
    /// or null (none at matching.accept, or two commands tie).
    /// </summary>
    /// <param name="exact">The exact matcher on given tokens for one command: checks a slot's words by its own rules.</param>
    public TolerantHit? Match(IReadOnlyList<NormToken> tokens, IReadOnlyCollection<CommandDef> live, ListState listState,
        Func<IReadOnlyList<NormToken>, CommandDef, IReadOnlyList<PhraseMatch>> exact)
    {
        var (words, glue) = Words(tokens);
        if (words.Count == 0) return null;

        // A phrase the user taught (a yes to a near miss): as written.
        int learnedCount;
        lock (_lock) learnedCount = _learned.Count;
        if (learnedCount > 0)
        {
            var whole = string.Join(' ', words.Select(w => w.Canon));
            CommandDef? learned;
            lock (_lock) _learned.TryGetValue(Key(RouterMode.Normal, whole), out learned);
            if (learned is not null && IsLive(live, learned))
            {
                var pattern = CommandPattern.Parse(whole);
                return new TolerantHit(new PhraseMatch(learned, pattern, 0, tokens.Count, [], IsFull: true), 1.0);
            }
        }

        // Most dictated sentences start with no command's word: done at once.
        var lead = words.Count > 1 && _config.OptionalLeadWords.Contains(words[0].Canon);
        if (!AnyStarting(words[0].Canon) && !(lead && AnyStarting(words[1].Canon))) return null;

        var hits = Hits(words, glue, tokens, live, exact);
        // "start a new paragraph", "make a new line": a leading verb (matching.optional_lead_words)
        // before a whole command is skipped like a glue word.
        if (hits.Count == 0 && lead)
            hits = Hits(words.Skip(1).ToList(), glue + 1, tokens, live, exact);
        return Pick(hits, listState);
    }

    private List<(TolerantHit Hit, Entry Entry)> Hits(List<Word> words, int glue, IReadOnlyList<NormToken> tokens, IReadOnlyCollection<CommandDef> live,
        Func<IReadOnlyList<NormToken>, CommandDef, IReadOnlyList<PhraseMatch>> exact)
    {
        var hits = new List<(TolerantHit Hit, Entry Entry)>();
        foreach (var entry in Starting(words[0].Canon))
        {
            if (!IsLive(live, entry.Command)) continue;
            if (Score(entry, words, glue, tokens, exact) is { } hit && Assistant.Understand.Score.AtLeast(hit.Score, _config.Accept))
                hits.Add((hit, entry));
        }
        return hits;
    }

    /// <summary>
    /// Layer 2: no command as said, but the words start with one command's words and hold all of
    /// them in order plus at most near_miss_extra_words more ("start a new numbered list"). Only
    /// commands valid in <paramref name="listState"/>, without a slot; null when none or two commands fit.
    /// </summary>
    public TolerantHit? NearMiss(IReadOnlyList<NormToken> tokens, IReadOnlyCollection<CommandDef> live, ListState listState)
    {
        var (words, _) = Words(tokens);
        if (words.Count == 0 || !_byFirst.TryGetValue(words[0].Canon, out var starting)) return null;
        var fits = new List<(Entry Entry, int Extra)>();
        foreach (var entry in starting)
        {
            if (entry.Pattern.Slot is not null || !IsLive(live, entry.Command) || !entry.Command.IsValidIn(listState)) continue;
            // Only commands on the text field (lists, formatting, editing): window and app commands
            // keep Phase 4's rules ("scroll down three now" stays text). A recovery command never asks.
            if (entry.Command.Target != CommandTarget.FocusedField || entry.Command.Recovery is not null) continue;
            var want = entry.Prefix;
            if (want.Count < 2 || words[0].Canon != want[0]) continue;
            var extra = words.Count - want.Count;
            if (extra < 0 || extra > _config.NearMissExtraWords) continue;
            if (!InOrder(words, want)) continue;
            // 15 Dec 2026: the command's own inline words opening the utterance ("second item product
            // demo"): the inline split runs it and types the rest, so there is nothing to ask.
            if (entry.Command.InlinePatterns.Contains(entry.Pattern) && entry.Command.InlineAt != InlineAt.End
                && Enumerable.Range(0, want.Count).All(q => words[q].Canon == want[q])) continue;
            fits.Add((entry, extra));
        }
        if (fits.Count == 0) return null;
        // The command whose words cover the most ("start numbered list" over "start list"); a tie between two commands is typed.
        var fewest = fits.Min(f => f.Extra);
        var closest = fits.Where(f => f.Extra == fewest).ToList();
        if (closest.Select(f => f.Entry.Command.Id).Distinct().Count() > 1) return null;
        var best = closest.OrderByDescending(f => f.Entry.Prefix.Count).First();
        var score = Math.Max(0, 1 - best.Extra * _config.SwapCost * 2);
        return new TolerantHit(new PhraseMatch(best.Entry.Command, best.Entry.Pattern, 0, tokens.Count, [], IsFull: true), score);
    }

    /// <summary>The canonical phrase the words stand for ("Start a NEW numbered list" -> "start new number list").</summary>
    public string Canonical(IEnumerable<string> words) =>
        string.Join(' ', words.SelectMany(TextNorm.Parts).Where(w => !_config.GlueWords.Contains(w)).Select(Map));

    /// <summary>
    /// A phrase the user said yes to, for <paramref name="commandId"/>: it runs directly from now on.
    /// False (nothing learned) for an unknown command, an empty phrase, or one that reads the same as
    /// another command's pattern (the collision check).
    /// </summary>
    public bool Learn(string phrase, string commandId)
    {
        if (!_commandsById.TryGetValue(commandId, out var command) || command.OnlyIn != RouterMode.Normal) return false;
        var canonical = Canonical([phrase]);
        if (canonical.Length == 0) return false;
        var key = Key(RouterMode.Normal, canonical);
        if (_blockedKeys.Contains(key)) return false;
        if (_byKey.TryGetValue(key, out var same) && same.Any(e => e.Command.Id != commandId)) return false;
        lock (_lock)
        {
            if (_learned.TryGetValue(key, out var had) && had.Id != commandId) return false;
            _learned[key] = command;
        }
        return true;
    }

    /// <summary>The user does not want this phrase any more: it is asked about again, or typed. False: it was not learned.</summary>
    public bool Forget(string phrase)
    {
        lock (_lock) return _learned.Remove(Key(RouterMode.Normal, Canonical([phrase])));
    }

    /// <summary>Learns these and forgets all others. One that now reads like another command is skipped.</summary>
    public void LearnOnly(IReadOnlyList<(string Phrase, string CommandId)> phrases)
    {
        var wanted = phrases.Select(p => Canonical([p.Phrase])).ToHashSet(StringComparer.Ordinal);
        foreach (var phrase in Learned.Keys.Where(p => !wanted.Contains(p))) Forget(phrase);
        foreach (var (phrase, commandId) in phrases) Learn(phrase, commandId);
    }

    /// <summary>The learned phrases: canonical phrase -> command id.</summary>
    public IReadOnlyDictionary<string, string> Learned
    {
        get
        {
            lock (_lock) return _learned.ToDictionary(kv => kv.Key.Split('|')[1], kv => kv.Value.Id, StringComparer.Ordinal);
        }
    }

    private TolerantHit? Score(Entry entry, List<Word> words, int glue, IReadOnlyList<NormToken> tokens,
        Func<IReadOnlyList<NormToken>, CommandDef, IReadOnlyList<PhraseMatch>> exact)
    {
        var p = entry.Prefix;
        var s = entry.Suffix;
        if (entry.Pattern.Slot is null)
        {
            if (words.Count != p.Count) return null;
            for (var i = 0; i < p.Count; i++)
            {
                if (words[i].Canon != p[i]) return null;
            }
            var swaps = 0;
            for (var i = 0; i < p.Count; i++)
            {
                if (words[i].Raw != entry.RawPrefix[i]) swaps++;
            }
            var match = new PhraseMatch(entry.Command, entry.Pattern, 0, tokens.Count, [], IsFull: true);
            return new TolerantHit(match, Points(Math.Abs(glue - entry.Glue), swaps));
        }

        // A slot: the canonical literals at the ends, the words between them as heard.
        if (words.Count <= p.Count + s.Count) return null;
        for (var i = 0; i < p.Count; i++)
        {
            if (words[i].Canon != p[i]) return null;
        }
        for (var i = 0; i < s.Count; i++)
        {
            if (words[words.Count - s.Count + i].Canon != s[i]) return null;
        }
        var slotFrom = p.Count == 0 ? 0 : words[p.Count - 1].Pos + 1;
        var slotTo = s.Count == 0 ? tokens.Count : words[words.Count - s.Count].Pos;
        if (slotTo <= slotFrom) return null;
        var slot = tokens.Skip(slotFrom).Take(slotTo - slotFrom).ToList();

        // The pattern as written around the slot as heard: the exact matcher checks the slot.
        var at = tokens[0].WordIndex;
        var written = entry.Pattern.Prefix.Select(w => new NormToken(w, at))
            .Concat(slot)
            .Concat(entry.Pattern.Suffix.Select(w => new NormToken(w, tokens[^1].WordIndex)))
            .ToList();
        var full = exact(written, entry.Command).FirstOrDefault(m => m.IsFull && ReferenceEquals(m.Pattern, entry.Pattern));
        if (full is null) return null;

        var outsideGlue = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            if ((i < slotFrom || i >= slotTo) && _config.GlueWords.Contains(tokens[i].Text)) outsideGlue++;
        }
        var swapCount = 0;
        for (var i = 0; i < p.Count; i++)
        {
            if (words[i].Raw != entry.RawPrefix[i]) swapCount++;
        }
        for (var i = 0; i < s.Count; i++)
        {
            if (words[words.Count - s.Count + i].Raw != entry.RawSuffix[i]) swapCount++;
        }
        var matched = new PhraseMatch(entry.Command, entry.Pattern, 0, tokens.Count, slot, IsFull: true)
        {
            SoundsLikeApp = full.SoundsLikeApp,
            SlotScore = full.SlotScore,
        };
        return new TolerantHit(matched, Points(Math.Abs(outsideGlue - entry.Glue), swapCount));
    }

    private double Points(int glueSkipped, int swaps) => 1 - glueSkipped * _config.GlueCost - swaps * _config.SwapCost;

    /// <summary>The best hit; null if two commands share the best score.</summary>
    private static TolerantHit? Pick(List<(TolerantHit Hit, Entry Entry)> hits, ListState listState)
    {
        if (hits.Count == 0) return null;
        var ranked = hits
            .OrderByDescending(h => h.Hit.Score)
            .ThenByDescending(h => h.Entry.Command.IsValidIn(listState))
            .ThenByDescending(h => h.Entry.Prefix.Count + h.Entry.Suffix.Count)
            .ToList();
        var top = ranked[0];
        var rival = ranked.Skip(1).FirstOrDefault(h => h.Entry.Command.Id != top.Entry.Command.Id);
        if (rival.Hit is not null
            && Assistant.Understand.Score.AtLeast(rival.Hit.Score, top.Hit.Score)
            && rival.Entry.Command.IsValidIn(listState) == top.Entry.Command.IsValidIn(listState))
        {
            return null;
        }
        return top.Hit;
    }

    private static bool InOrder(List<Word> words, IReadOnlyList<string> want)
    {
        var j = 0;
        for (var i = 0; i < words.Count && j < want.Count; i++)
        {
            if (words[i].Canon == want[j]) j++;
        }
        return j == want.Count;
    }

    private (List<Word> Words, int Glue) Words(IReadOnlyList<NormToken> tokens)
    {
        var words = new List<Word>(tokens.Count);
        var glue = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i].Text;
            if (_config.GlueWords.Contains(t))
            {
                glue++;
                continue;
            }
            words.Add(new Word(Map(t), t, i));
        }
        return (words, glue);
    }

    private (List<string> Canon, List<string> Raw, int Glue) Canon(IReadOnlyList<string> literals)
    {
        var canon = new List<string>(literals.Count);
        var raw = new List<string>(literals.Count);
        var glue = 0;
        foreach (var w in literals)
        {
            if (_config.GlueWords.Contains(w))
            {
                glue++;
                continue;
            }
            canon.Add(Map(w));
            raw.Add(w);
        }
        return (canon, raw, glue);
    }

    private string Map(string word) => _config.Canonical.TryGetValue(word, out var head) ? head : word;

    private static string Key(RouterMode mode, IReadOnlyList<string> prefix, SlotKind? slot, IReadOnlyList<string> suffix) =>
        slot is null ? Key(mode, string.Join(' ', prefix)) : $"{mode}|{string.Join(' ', prefix)} <{slot}> {string.Join(' ', suffix)}";

    private static string Key(RouterMode mode, string phrase) => $"{mode}|{phrase}";
}
