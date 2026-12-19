using Assistant.Understand.Config;
using Assistant.Understand.Text;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Assistant.Understand.Assist.Context;

/// <summary>A solved example: what was said and the calls that were right.</summary>
public sealed record PlanExample(string Say, string Plan);

/// <summary>
/// Okapi BM25 over short documents (Phase 3, 10 Dec 2026). Documents and queries are simplified
/// words, with <see cref="ScreenTree.Words"/>' synonyms added to the query.
/// </summary>
public sealed class Bm25<T>
{
    private const double K1 = 1.2;
    private const double B = 0.75;
    private readonly List<(T Item, string[] Words)> _docs;
    private readonly Dictionary<string, int> _df = new(StringComparer.Ordinal);
    private readonly double _avg;

    public Bm25(IEnumerable<(T Item, string Text)> docs)
    {
        _docs = [.. docs.Select(d => (d.Item, Tokens(d.Text)))];
        foreach (var (_, words) in _docs)
        {
            foreach (var w in words.Distinct()) _df[w] = _df.GetValueOrDefault(w) + 1;
        }
        _avg = _docs.Count == 0 ? 1 : _docs.Average(d => (double)d.Words.Length);
    }

    public int Count => _docs.Count;

    public static string[] Tokens(string text) =>
        [.. TextNorm.Parts(TextNorm.Simplify(text.Replace('-', ' ').Replace('_', ' ').Replace('&', ' ')))];

    /// <summary>The <paramref name="k"/> best for the query, best first, with a score above zero.</summary>
    public IReadOnlyList<(T Item, double Score)> Top(IEnumerable<string> query, int k, Func<T, bool>? keep = null)
    {
        var q = query.Distinct(StringComparer.Ordinal).ToList();
        var n = _docs.Count;
        var scored = new List<(T, double)>();
        foreach (var (item, words) in _docs)
        {
            if (keep is not null && !keep(item)) continue;
            double score = 0;
            foreach (var term in q)
            {
                var tf = words.Count(w => w == term);
                if (tf == 0 || !_df.TryGetValue(term, out var df)) continue;
                var idf = Math.Log(1 + ((n - df + 0.5) / (df + 0.5)));
                score += idf * (tf * (K1 + 1)) / (tf + (K1 * (1 - B + (B * words.Length / _avg))));
            }
            if (score > 0) scored.Add((item, score));
        }
        return [.. scored.OrderByDescending(s => s.Item2).Take(k)];
    }
}

/// <summary>
/// Retrieval: CATALOG lines (the system properties system_set knows, the
/// Settings pages open knows, the installed apps) and EXAMPLES (solved plans from
/// data/plan-examples.yaml), both chosen for the words heard and put in the user part of the
/// prompt, so the system prompt and the tools stay byte-identical for the server's prefix cache.
/// </summary>
public sealed class Retrieval
{
    public const int CatalogLines = 6;
    public const int ExampleCount = 3;

    /// <summary>system_set's properties in words, for retrieval (the names are Assistant.Act's registry).</summary>
    public static readonly (string Property, string Words)[] Properties =
    [
        ("volume", "system_set property volume: sound loudness speakers louder quieter percent up down"),
        ("mute", "system_set property mute: mute unmute silence sound on off"),
        ("brightness", "system_set property brightness: screen display brightness dim dimmer brighter percent"),
        ("dark_mode", "system_set property dark_mode: dark mode light mode theme on off"),
        ("media", "system_set property media: music song track play pause resume next previous skip"),
    ];

    /// <summary>The words that say a system property is meant (any one of them).</summary>
    private static readonly Dictionary<string, string[]> PropertyKeys = new(StringComparer.Ordinal)
    {
        ["volume"] = ["volume", "sound", "loudness", "louder", "quieter", "speakers"],
        ["mute"] = ["mute", "unmute", "silence"],
        ["brightness"] = ["brightness", "dim", "dimmer", "brighter"],
        ["dark_mode"] = ["dark"],
        ["media"] = ["music", "song", "track", "play", "pause", "resume", "skip"],
    };

    /// <summary>Words too common to make two requests alike.</summary>
    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "that", "was", "this", "with", "and", "then", "for", "you", "your", "are", "have", "has", "what", "how", "now", "just", "really",
        "its", "can", "not", "but", "all", "get", "got", "yeah", "yes", "okay", "the", "it", "is", "be", "do", "so", "of", "to", "in", "on",
        "at", "up", "me", "my", "we", "he", "she", "they", "them", "him", "her", "our", "a", "an", "i", "please", "could", "would", "will",
    };

    /// <summary>A catalog line and the words that must all be heard for it to fit (any one, for a property).</summary>
    private sealed record Item(string Line, string[] Key, bool Any, string Tool = "");

    private readonly Bm25<Item> _catalog;
    private readonly Bm25<PlanExample> _examples;

    public Retrieval(SettingsCatalog settings, IEnumerable<string> apps, IReadOnlyList<PlanExample> examples)
    {
        var docs = new List<(Item, string)>();
        foreach (var (property, words) in Properties) docs.Add((new($"system_set property \"{property}\"", PropertyKeys[property], true, SetTool), words));
        foreach (var page in settings.Pages)
        {
            docs.Add((new($"Settings page \"{page.Name}\": open(target=\"{page.Said.FirstOrDefault() ?? page.Name}\"), then ui_toggle or ui_set_value on its controls to change it", Bm25<Item>.Tokens(page.Name), false, OpenTool),
                $"{page.Name} settings page {string.Join(' ', page.Said)}"));
        }
        foreach (var app in apps.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            docs.Add((new($"app \"{app}\": open_app(app=\"{app}\")", Bm25<Item>.Tokens(app), false), $"{app} app"));
        }
        _catalog = new Bm25<Item>(docs);
        Examples = examples;
        _examples = new Bm25<PlanExample>(examples.Select(e => (e, e.Say)));
    }

    public IReadOnlyList<PlanExample> Examples { get; }

    public static readonly Retrieval Empty = new(SettingsCatalog.Empty, [], []);

    /// <summary>
    /// The catalog lines that fit <paramref name="heard"/>: a page or an app only when every word of
    /// its name was heard (synonyms count), a property when one of its words was. One shared word
    /// is not enough ("a good movie last night" is not the Night light page; field run, 10 Dec).
    /// </summary>
    public IReadOnlyList<string> Catalog(string heard, int k = CatalogLines)
    {
        var words = ScreenTree.Words(heard);
        return [.. _catalog.Top(words, k, i => i.Key.Length > 0 && (i.Any ? i.Key.Any(words.Contains) : i.Key.All(words.Contains))).Select(x => x.Item.Line)];
    }

    private const string SetTool = "system_set";
    private const string OpenTool = "open";

    /// <summary>Verbs that set a property ("turn the volume up", "mute the sound", "set brightness to 40").</summary>
    private static readonly HashSet<string> SetVerbs = new(StringComparer.Ordinal)
        { "set", "turn", "mute", "unmute", "increase", "decrease", "raise", "lower", "make", "switch", "put", "change" };

    /// <summary>Verbs that open a page ("open display settings", "show me the bluetooth page", "go to sound settings").</summary>
    private static readonly HashSet<string> OpenVerbs = new(StringComparer.Ordinal) { "open", "show", "go" };

    /// <summary>
    /// The one tool the words call for, when the catalog's match is
    /// very strong: exactly one property or page fits (every word of a page's name heard, a word of a
    /// property's), the request is one step (no "and" or "then"), and its verb is of that tool's kind
    /// (set/turn/mute... for system_set, open/show/go for open). Null otherwise: the model chooses.
    /// "Turn on night light" names a page with a set verb: two steps (open it, then its switch), not routed.
    /// </summary>
    public string? Route(string heard)
    {
        var words = ScreenTree.Words(heard);
        var said = TextNorm.Parts(TextNorm.Simplify(heard)).ToHashSet(StringComparer.Ordinal); // with the verbs and "and", which Words drops
        if (said.Contains("and") || said.Contains("then")) return null;
        // The verb says which tool; then exactly one property (or page) of that tool must fit.
        var tool = said.Any(SetVerbs.Contains) ? SetTool : said.Any(OpenVerbs.Contains) ? OpenTool : null;
        if (tool is null) return null;
        if (words.Count > 1) words.Remove("settings"); // "display settings" is the Display page, not the Settings home page
        var fits = _catalog.Top(words, 8, i => i.Tool == tool && i.Key.Length > 0 && (i.Any ? i.Key.Any(words.Contains) : i.Key.All(words.Contains)));
        return fits.Count == 1 ? tool : null;
    }

    /// <summary>
    /// The nearest solved examples, never one with the same words as <paramref name="heard"/>, and
    /// only those sharing at least two content words with it (or all of them, for one-word requests).
    /// </summary>
    public IReadOnlyList<PlanExample> Nearest(string heard, int k = ExampleCount)
    {
        var self = TextNorm.Simplify(heard);
        var content = Content(heard);
        var need = Math.Min(2, content.Count);
        if (need == 0) return [];
        return [.. _examples.Top(ScreenTree.Words(heard), k, e => TextNorm.Simplify(e.Say) != self && Content(e.Say).Count(content.Contains) >= need).Select(x => x.Item)];
    }

    private static HashSet<string> Content(string text) =>
        [.. Bm25<Item>.Tokens(text).Where(w => w.Length > 2 && !Common.Contains(w))];

    /// <summary>The CATALOG and EXAMPLES lines of the user part; empty when nothing fits.</summary>
    public string Part(string heard, int examplesWanted = ExampleCount)
    {
        var catalog = Catalog(heard);
        var examples = examplesWanted > 0 ? Nearest(heard, examplesWanted) : [];
        var text = "";
        if (catalog.Count > 0) text += "CATALOG (things that may fit):\n" + string.Concat(catalog.Select(c => $"- {c}\n"));
        if (examples.Count > 0) text += "EXAMPLES (similar requests, solved):\n" + string.Concat(examples.Select(e => $"\"{e.Say}\" -> {e.Plan}\n"));
        return text;
    }

    private sealed class Row
    {
        public string Say { get; set; } = "";
        public string Plan { get; set; } = "";
    }

    public static IReadOnlyList<PlanExample> ParseExamples(string yaml) =>
        [.. (new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).Build().Deserialize<List<Row>>(yaml) ?? [])
            .Where(r => r.Say.Trim().Length > 0 && r.Plan.Trim().Length > 0)
            .Select(r => new PlanExample(r.Say.Trim(), r.Plan.Trim()))];

    /// <summary>data/plan-examples.yaml next to understand.yaml; none when there is no file.</summary>
    public static IReadOnlyList<PlanExample> LoadExamples(string directory)
    {
        var path = Path.Combine(directory, "plan-examples.yaml");
        return File.Exists(path) ? ParseExamples(File.ReadAllText(path)) : [];
    }
}
