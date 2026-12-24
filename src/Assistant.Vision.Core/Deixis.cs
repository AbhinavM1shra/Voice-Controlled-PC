using System.Text;
using Assistant.Contracts;
using YamlDotNet.Core;

namespace Assistant.Vision;

/// <summary>What a pointing phrase asks for (Step 2).</summary>
public enum DeixisVerb
{
    Click,
    DoubleClick,
    RightClick,
    Open,
    Select,
    WhatIs,
    /// <summary>"close that": the tab or window under the pointer.</summary>
    Close,
    /// <summary>"click here": the spot, named or not.</summary>
    ClickHere,
    ScrollDownHere,
    ScrollUpHere,
    /// <summary>"drag this to here": two pointing words.</summary>
    Drag,
}

/// <summary>A pointing word's slot: a control (this, that, it) or a spot (here, there).</summary>
public enum DeixisSlot { This, Here }

/// <summary>One pointing word as heard, with its times on the app clock.</summary>
public sealed record DeicticWord(DeixisSlot Slot, string Word, long StartMs, long EndMs);

/// <summary>A pointing phrase said alone: the verb and its pointing words, in order.</summary>
public sealed record DeicticRequest(DeixisVerb Verb, IReadOnlyList<DeicticWord> Words, string Normalized);

/// <summary>
/// data/gestures.yaml deixis: (Step 2), the pointing phrases. Each is a list of words where &lt;this&gt; is one of
/// this_words and &lt;here&gt; one of here_words. With --gesture a phrase said alone (a "please" at either end
/// allowed) is taken here, in any listening mode, and never reaches Part 2 or Block 6b.
/// </summary>
public sealed class DeixisGrammar
{
    private readonly List<(DeixisVerb Verb, string[] Tokens)> _patterns;
    private readonly HashSet<string> _this;
    private readonly HashSet<string> _here;

    private DeixisGrammar(List<(DeixisVerb, string[])> patterns, HashSet<string> thisWords, HashSet<string> hereWords)
    {
        _patterns = patterns;
        _this = thisWords;
        _here = hereWords;
    }

    /// <summary>Every phrase the grammar accepts, each pointing slot filled with each of its words, normalised.</summary>
    public IReadOnlyList<string> Phrases()
    {
        var all = new List<string>();
        foreach (var (_, tokens) in _patterns) Expand(tokens, 0, [], all);
        return all;
    }

    private void Expand(string[] tokens, int i, List<string> sofar, List<string> into)
    {
        if (i == tokens.Length)
        {
            into.Add(string.Join(' ', sofar));
            return;
        }
        var options = tokens[i] switch
        {
            "<this>" => _this.Order(StringComparer.Ordinal).ToList(),
            "<here>" => _here.Order(StringComparer.Ordinal).ToList(),
            var t => [t],
        };
        foreach (var option in options)
        {
            sofar.Add(option);
            Expand(tokens, i + 1, sofar, into);
            sofar.RemoveAt(sofar.Count - 1);
        }
    }

    public static DeixisGrammar Load(string? path = null) => Parse(File.ReadAllText(path ?? VisionPhrases.DefaultPath()));

    public static DeixisGrammar Parse(string yaml)
    {
        GesturesYaml dto;
        try
        {
            dto = VisionPhrases.Yaml.Deserialize<GesturesYaml>(yaml) ?? new GesturesYaml();
        }
        catch (YamlException e)
        {
            throw new InvalidDataException($"gestures.yaml: {e.InnerException?.Message ?? e.Message}", e);
        }
        var d = dto.Deixis ?? throw new InvalidDataException("gestures.yaml has no deixis: section.");
        var thisWords = d.ThisWords.Select(VisionPhrases.Normalize).ToHashSet(StringComparer.Ordinal);
        var hereWords = d.HereWords.Select(VisionPhrases.Normalize).ToHashSet(StringComparer.Ordinal);
        if (thisWords.Count == 0 || hereWords.Count == 0 || thisWords.Overlaps(hereWords))
            throw new InvalidDataException("gestures.yaml deixis: this_words and here_words must both be given and must not overlap.");
        var patterns = new List<(DeixisVerb, string[])>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, phrases) in d.Phrases)
        {
            var verb = VerbOf(id);
            foreach (var phrase in phrases)
            {
                var tokens = Tokens(phrase.Replace("<this>", " zzthiszz ").Replace("<here>", " zzherezz "))
                    .Select(t => t == "zzthiszz" ? "<this>" : t == "zzherezz" ? "<here>" : t).ToArray();
                if (!tokens.Any(t => t is "<this>" or "<here>") && !tokens.Any(t => thisWords.Contains(t) || hereWords.Contains(t)))
                    throw new InvalidDataException($"gestures.yaml deixis.phrases.{id}: \"{phrase}\" has no pointing word.");
                if (verb == DeixisVerb.Drag && (tokens.Count(t => t == "<this>" || thisWords.Contains(t)) != 1 || tokens.Count(t => t == "<here>" || hereWords.Contains(t)) != 1))
                    throw new InvalidDataException($"gestures.yaml deixis.phrases.drag: \"{phrase}\" needs one <this> and one <here>.");
                if (!seen.Add(string.Join(' ', tokens))) throw new InvalidDataException($"gestures.yaml deixis: \"{phrase}\" is given twice.");
                patterns.Add((verb, tokens));
            }
        }
        foreach (var missing in Enum.GetValues<DeixisVerb>().Where(v => !patterns.Any(p => p.Item1 == v)))
            throw new InvalidDataException($"gestures.yaml deixis.phrases: no phrase for {Wire(missing)}.");
        return new DeixisGrammar(patterns, thisWords, hereWords);
    }

    /// <summary>The verb's id in gestures.yaml and the logs: click, double_click, scroll_down_here ...</summary>
    public static string Wire(DeixisVerb verb)
    {
        var name = verb.ToString();
        var text = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i])) text.Append('_');
            text.Append(char.ToLowerInvariant(name[i]));
        }
        return text.ToString();
    }

    private static DeixisVerb VerbOf(string id) =>
        Enum.GetValues<DeixisVerb>().Where(v => Wire(v) == id).Select(v => (DeixisVerb?)v).FirstOrDefault()
        ?? throw new InvalidDataException($"gestures.yaml deixis.phrases: '{id}' is not one of {string.Join(", ", Enum.GetValues<DeixisVerb>().Select(Wire))}.");

    /// <summary>Lower-case tokens of letters, digits and apostrophes: "Double-click this." is double, click, this.</summary>
    public static IReadOnlyList<string> Tokens(string text) =>
        VisionPhrases.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The pointing phrase these words are, said alone, with each pointing word's time on the app clock; null for
    /// anything else. A word with no timing takes the whole utterance's span.
    /// </summary>
    public DeicticRequest? Match(SpeechResult speech)
    {
        // Tokens with the times of the word they came from ("Double-click" gives two tokens with one time).
        var end = speech.TMs - speech.LatencyMs;
        var start = end - speech.AudioMs;
        var tokens = new List<(string Text, long Start, long End)>();
        foreach (var word in speech.Words)
        {
            var from = word.StartMs is int s ? start + s : start;
            var to = word.EndMs is int e ? start + e : end;
            foreach (var token in Tokens(word.W)) tokens.Add((token, from, to));
        }
        if (tokens.Count == 0)
        {
            foreach (var token in Tokens(speech.Text)) tokens.Add((token, start, end));
        }
        if (tokens.Count > 1 && tokens[0].Text == "please") tokens.RemoveAt(0);
        if (tokens.Count > 1 && tokens[^1].Text == "please") tokens.RemoveAt(tokens.Count - 1);

        foreach (var (verb, pattern) in _patterns)
        {
            if (pattern.Length != tokens.Count) continue;
            var words = new List<DeicticWord>();
            var ok = true;
            for (var i = 0; i < pattern.Length && ok; i++)
            {
                var said = tokens[i];
                switch (pattern[i])
                {
                    case "<this>" when _this.Contains(said.Text):
                        words.Add(new DeicticWord(DeixisSlot.This, said.Text, said.Start, said.End));
                        break;
                    case "<here>" when _here.Contains(said.Text):
                        words.Add(new DeicticWord(DeixisSlot.Here, said.Text, said.Start, said.End));
                        break;
                    case "<this>" or "<here>":
                        ok = false;
                        break;
                    default:
                        if (pattern[i] != said.Text) ok = false;
                        else if (_this.Contains(said.Text)) words.Add(new DeicticWord(DeixisSlot.This, said.Text, said.Start, said.End));
                        else if (_here.Contains(said.Text)) words.Add(new DeicticWord(DeixisSlot.Here, said.Text, said.Start, said.End));
                        break;
                }
            }
            if (ok) return new DeicticRequest(verb, words, string.Join(' ', tokens.Select(t => t.Text)));
        }
        return null;
    }
}

/// <summary>data/gestures.yaml deixis: (for the deserializer only).</summary>
public sealed class DeixisYaml
{
    public List<string> ThisWords { get; set; } = [];
    public List<string> HereWords { get; set; } = [];
    /// <summary>Verb id (click, double_click ...) to its phrases.</summary>
    public Dictionary<string, List<string>> Phrases { get; set; } = [];
}

/// <summary>How one pointing word was resolved from the samples around it.</summary>
/// <param name="Candidates">Named controls under the pointer, most time first, with their share of the samples.</param>
/// <param name="Point">The chosen control's centre, or the median position for a spot.</param>
public sealed record DeixisOutcome(DeixisChoice Choice, ControlRef? Control, IReadOnlyList<(ControlRef Control, double Share)> Candidates,
    (int X, int Y)? Point, string Why, int Samples, long FromMs, long ToMs, PointerSource? Source);

/// <summary>
/// Resolving "this" and "here" (Step 2). The samples run from deixis.before_word_ms before the word starts to the
/// word's end. "this": the named control under the pointer for the most time wins if it has at least
/// deixis.min_share of the window; otherwise the user is asked which (the top two); with no named control at all,
/// nothing. "here": the median position.
/// </summary>
public static class DeixisResolver
{
    public static (long From, long To) Window(DeicticWord word, DeixisConfig config) => (word.StartMs - config.BeforeWordMs, word.EndMs);

    /// <param name="visible">The hit test: false for a control another window covers (it is left out). Null: all are.</param>
    /// <param name="readAgain">
    /// What the pointer was over can have been read a few seconds ago, before a page opened. So before it says that nothing was there, the window is read
    /// once more, and the same places are looked up in that (24 Dec 2026). Null: it was read just now.
    /// </param>
    public static DeixisOutcome Resolve(DeicticWord word, IReadOnlyList<PointerSample> samples, DeixisConfig config, Func<ControlRef, bool>? visible = null,
        Func<Func<int, int, ControlRef?>>? readAgain = null)
    {
        var outcome = Look(word, samples, config, visible);
        if (outcome is not { Choice: DeixisChoice.None, Samples: > 0 } || readAgain is null) return outcome;
        var at = readAgain();
        return Look(word, [.. samples.Select(s => s with { Control = at(s.X, s.Y) })], config, visible);
    }

    private static DeixisOutcome Look(DeicticWord word, IReadOnlyList<PointerSample> samples, DeixisConfig config, Func<ControlRef, bool>? visible)
    {
        var (from, to) = Window(word, config);
        var source = samples.Count == 0 ? (PointerSource?)null : samples[^1].Source;
        if (samples.Count == 0) return new(DeixisChoice.None, null, [], null, "no_samples", 0, from, to, null);
        if (word.Slot == DeixisSlot.Here)
        {
            return new(DeixisChoice.Point, null, Shares(samples, visible), Median(samples), "median", samples.Count, from, to, source);
        }
        var candidates = Shares(samples, visible);
        if (candidates.Count == 0) return new(DeixisChoice.None, null, [], Median(samples), "nothing_named", samples.Count, from, to, source);
        var (top, share) = candidates[0];
        if (share >= config.MinShare - 1e-9)
            return new(DeixisChoice.Control, top, candidates, top.Centre, "majority", samples.Count, from, to, source);
        return new(DeixisChoice.Ask, null, candidates, Median(samples), "no_majority", samples.Count, from, to, source);
    }

    /// <summary>Each targetable, visible control's share of all the samples (samples over nothing count in the total), most first.</summary>
    public static List<(ControlRef Control, double Share)> Shares(IReadOnlyList<PointerSample> samples, Func<ControlRef, bool>? visible = null)
    {
        var counts = new List<(ControlRef Control, int Count)>();
        foreach (var sample in samples)
        {
            if (sample.Control is not { Targetable: true } control) continue;
            var at = counts.FindIndex(c => c.Control.SameAs(control));
            if (at < 0) counts.Add((control, 1));
            else counts[at] = (counts[at].Control, counts[at].Count + 1);
        }
        return counts
            .Where(c => visible is null || visible(c.Control))
            .Select(c => (c.Control, Share: (double)c.Count / samples.Count))
            .OrderByDescending(c => c.Share)
            .ToList();
    }

    public static (int X, int Y) Median(IReadOnlyList<PointerSample> samples)
    {
        var xs = samples.Select(s => s.X).Order().ToList();
        var ys = samples.Select(s => s.Y).Order().ToList();
        return (xs[xs.Count / 2], ys[ys.Count / 2]);
    }
}
