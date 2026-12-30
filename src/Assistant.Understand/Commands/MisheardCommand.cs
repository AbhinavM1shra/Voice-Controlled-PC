using Assistant.Contracts;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Commands;

/// <summary>A command that words which are none sound like.</summary>
/// <param name="Phrase">The command as people say it: "close this tab".</param>
/// <param name="Likeness">How much it sounds like what was heard, 0 to 1.</param>
/// <param name="Said">The very same words but for small ones ("open the calculator"): said, not misheard, and nothing to ask about.</param>
/// <param name="OnlyTheApp">"Open steam" for "open zoom": the order was heard right, and the name may well be that of something else.</param>
public sealed record SoundsLike(string Phrase, double Likeness, bool Said = false, bool OnlyTheApp = false);

/// <summary>
/// 28 Dec 2026: with an accent, a quiet first sound or some noise the recogniser writes "goes this stab" for "close this
/// tab" and "loss everything" for "close everything", and then nothing happened at all. Here the words are compared, by
/// sound (<see cref="PhoneticKey.Phrase"/>), with the commands there are: every phrase of commands.yaml without a name in it, the
/// browser's tabs, "click ..." for the controls on the screen, "open ..." for the apps and "press ..." for the keys. Whoever
/// uses it asks first (<see cref="UnderstandPipeline"/>).
/// </summary>
public sealed class MisheardCommand
{
    /// <summary>
    /// A phrase with fewer sounds than this ("bold on") has to sound just the same, vowels too: too many others are one sound
    /// away, and "post it" is not "paste it".
    /// </summary>
    private const int MinSounds = 7;

    /// <summary>And with fewer than this it is never looked for ("cut", "cat").</summary>
    private const int MinSoundsAlike = 5;

    private const int MaxWords = 7;
    private const int LongestName = 40;

    private static readonly string[] Tabs = ["close this tab", "close tab", "next tab", "previous tab", "refresh the page", "reload the page", "reopen closed tab"];
    private static readonly string[] Keys =
    [
        "enter", "escape", "tab", "space", "backspace", "delete", "home", "end", "page up", "page down", "up arrow", "down arrow", "left arrow", "right arrow",
        "control a", "control c", "control f", "control s", "control v", "control x", "control z",
    ];

    /// <summary>
    /// What else people tell a computer to do, besides the planner's and the routing's verbs. Words that start with one are what
    /// was said, though the app may not know it: "share this window" is not "close this window".
    /// </summary>
    private static readonly string[] OtherVerbs =
    [
        "accept", "answer", "archive", "attach", "auto", "book", "bookmark", "call", "cancel", "capture", "cast", "check", "choose", "clean", "compare", "compose", "compress", "connect", "convert", "crop", "decrease", "disconnect", "divide",
        "do", "double", "drag", "draw", "drop", "duplicate", "edit", "enlarge", "expand", "explain", "export", "extend", "extract", "fix", "flag", "follow", "forward", "freeze", "group", "halve", "highlight", "import", "increase", "indent",
        "insert", "install", "invite", "join", "leave", "lock", "log", "lower", "mark", "measure", "merge", "mirror", "multiply", "order", "organise", "organize", "pin", "present", "publish", "pull", "raise", "read", "record", "reduce", "reject", "remind",
        "remove", "reply", "report", "reset", "resize", "restart", "rotate", "run", "scan", "schedule", "screenshot", "share", "shrink", "sign", "skip", "snip", "sort", "split", "square", "stop", "submit", "subscribe", "subtract", "sum",
        "summarise", "summarize", "tell", "tidy", "translate", "underline", "uninstall", "unfollow", "unlock", "unpin", "unsubscribe", "unzip", "update", "upload", "download", "wrap", "zip",
    ];

    /// <param name="Bare">The phrase without small words, to tell what was said a little differently from what was misheard.</param>
    /// <param name="Vowels">Which vowels are in it; <paramref name="Sound"/> only says where.</param>
    /// <param name="Rest">How the name in it sounds, or without one the words after the first; empty for a single word.</param>
    /// <param name="Does">What it does: two phrases for one thing are no two commands.</param>
    /// <param name="Words">How many words it has.</param>
    /// <param name="NameAt">How many of them come before the name of an app, a control or a key; 0: it names none.</param>
    /// <param name="IsApp">The name is an app's.</param>
    private sealed record Candidate(string Phrase, string Bare, string First, string Sound, string Vowels, string Rest, string Does, CommandDef? Command, bool InBrowser, int Words, int NameAt, bool IsApp);

    private readonly List<Candidate> _known = [];

    /// <summary>To click and to close what is called so on the screen.</summary>
    private readonly Kept<Candidate?> _click, _close;
    private static readonly Kept<string> Simple = new(TextNorm.Simplify);
    private readonly IReadOnlySet<string> _polite;
    private readonly IReadOnlySet<string> _small;
    private readonly HashSet<string> _verbs;

    /// <summary>What people tell a computer to do, whether the app knows it or not.</summary>
    public IReadOnlySet<string> Verbs => _verbs;
    private readonly IReadOnlySet<string> _knownApps;
    private readonly IReadOnlyDictionary<string, string> _aliases;

    public MisheardCommand(CommandCatalog commands, UnderstandConfig config)
    {
        _knownApps = config.KnownApps;
        _aliases = config.AppAliases;
        (_click, _close) = (new(name => Read($"click {name}", nameAt: 1)), new(name => Read($"close {name}", nameAt: 1)));
        _polite = config.PoliteWords;
        _small = config.Matching.GlueWords;
        _verbs = [.. SlmPlanner.StepVerbs, .. config.Routing.CommandVerbs, .. config.Routing.GoalVerbs, .. OtherVerbs];
        foreach (var command in commands.LiveIn(RouterMode.Normal))
        {
            // A setting takes effect before Block 9 could ask about it, and a recovery command takes back what was typed.
            if (command.Action == IntentAction.None || command.Recovery is not null || PipelineState.IsSetting(command.Action)) continue;
            foreach (var pattern in command.Patterns.Where(p => p.Slot is null)) Add(string.Join(' ', pattern.Prefix), command);
        }
        foreach (var tab in Tabs) Add(tab, null, inBrowser: true);
        Add("open a new tab", null, nameAt: 3); // not "open a new page", which only differs in what is opened
        foreach (var key in Keys) Add($"press {key}", null, nameAt: 1);
        foreach (var app in config.AppsHere().Where(a => a.Length <= LongestName))
        {
            Add($"open {app}", null, nameAt: 1, isApp: true);
            Add($"switch to {app}", null, nameAt: 2, isApp: true);
        }
    }

    private void Add(string phrase, CommandDef? command, bool inBrowser = false, int nameAt = 0, bool isApp = false)
    {
        if (Read(phrase, command, inBrowser, nameAt, isApp) is { } candidate) _known.Add(candidate);
    }

    /// <summary>The names an open window's app goes by: "google chrome" and "chrome", "visual studio code" and "vs code".</summary>
    private IEnumerable<string> NamesOf(string app) =>
        _knownApps.Where(k => app.EndsWith($" {k}", StringComparison.Ordinal)).Concat(_aliases.Where(a => TextNorm.Simplify(a.Value) == app).Select(a => TextNorm.Simplify(a.Key))).Prepend(app).Distinct(StringComparer.Ordinal);

    private Candidate? Read(string phrase, CommandDef? command = null, bool inBrowser = false, int nameAt = 0, bool isApp = false)
    {
        var words = TextNorm.Parts(TextNorm.Simplify(phrase));
        var sound = PhoneticKey.Phrase(words);
        return sound.Length < MinSoundsAlike ? null
            : new Candidate(phrase, Bare(words), words[0], sound, PhoneticKey.Vowels(words), PhoneticKey.Phrase(words.Skip(Math.Max(nameAt, 1))), command is null ? phrase : $"{command.Action} {command.Target} {command.Args.ToJsonString()}", command, inBrowser, words.Count, nameAt, isApp);
    }

    /// <summary>"Copy this" and "copy it" are "copy that".</summary>
    private string Bare(IEnumerable<string> words) => string.Join(' ', words.Where(w => !_small.Contains(w)).Select(w => w is "this" or "it" ? "that" : w));

    /// <summary>The command that <paramref name="heard"/> sounds like most, at <paramref name="atLeast"/> or more; null when there is none, or two as good.</summary>
    public SoundsLike? Of(string heard, ScreenSnapshot screen, double atLeast)
    {
        var words = TextNorm.Parts(TextNorm.Simplify(heard)).SkipWhile(_polite.Contains).ToList();
        while (words.Count > 0 && _polite.Contains(words[^1])) words.RemoveAt(words.Count - 1);
        if (words.Count is 0 or > MaxWords) return null;
        var sound = PhoneticKey.Phrase(words);
        var vowels = PhoneticKey.Vowels(words);
        var order = _verbs.Contains(words[0]);
        var inBrowser = NewTab.InBrowser(screen);
        var here = _known.Where(c => (inBrowser || !c.InBrowser) && (c.Command is null || c.Command.IsValidIn(screen.ListState) && Fits(c.Command, screen))).ToList();
        if (Bare(words) is { Length: > 0 } bare && here.Where(c => c.Bare == bare).ToList() is { Count: > 0 } said && said.All(c => c.Does == said[0].Does))
            return new SoundsLike(said[0].Phrase, 1, Said: true);
        if (atLeast >= 1) return null;
        var names = screen.Controls.Where(c => c.Enabled && c.Patterns.Count > 0 && c.Name.Length is > 1 and <= LongestName)
            .Select(c => Simple.Of(c.Name)).Where(n => n.Length > 1).Distinct(StringComparer.Ordinal).ToList();
        // "Lows notepad" is "close notepad" (29 Dec 2026) while Notepad has a window, before it is "open notepad" or "click notepad".
        var windows = (screen.OpenWindows ?? []).Select(w => TextNorm.Simplify(w.App)).Where(n => n.Length is > 1 and <= LongestName).Distinct(StringComparer.Ordinal)
            .SelectMany(app => NamesOf(app).Select(n => Read($"close {n}", nameAt: 1, isApp: true) is { } c ? c with { Does = $"close {app}" } : null)).OfType<Candidate>().ToList();
        // Something else that is called so is the model's to close.
        var forTheModel = names.Select(n => _close.Of(n)).OfType<Candidate>().Where(c => windows.All(w => w.Phrase != c.Phrase)).ToList();
        var best = here.Concat(names.Select(n => _click.Of(n)).OfType<Candidate>()).Concat(windows).Concat(forTheModel)
            .Where(c => Math.Abs(c.Words - words.Count) <= 1)
            .Where(c => 1 - 0.5 * Math.Abs(c.Sound.Length - sound.Length) / Math.Max(c.Sound.Length, sound.Length) >= atLeast - 0.01) // too long or too short to be it
            .Select(c => (Candidate: c, Likeness: Likeness(sound, c.Sound)))
            .Where(c => Score.AtLeast(c.Likeness, c.Candidate.Sound.Length < MinSounds || order && c.Candidate.First != words[0] ? 1 : c.Candidate.Words == words.Count ? atLeast : Math.Max(atLeast, OtherWordCount)))
            .Where(c => c.Candidate.Sound.Length >= MinSounds || c.Candidate.Vowels == vowels)
            .Where(c => RestAlike(words, c.Candidate, atLeast) && !Contrary.Negated(string.Join(' ', words), c.Candidate.Phrase))
            .OrderByDescending(c => c.Likeness).ToList();
        if (best.Count == 0) return null;
        // "Close this tab" and "close tab" are one command; two different ones that fit as well are a guess.
        var (first, likeness) = best[0];
        var rival = best.Skip(1).TakeWhile(c => Score.AtLeast(c.Likeness, likeness)).Any(c => c.Candidate.Does != first.Does);
        return rival || forTheModel.Contains(first) ? null
            : new SoundsLike(first.Phrase, likeness, OnlyTheApp: first.IsApp && words.Take(first.NameAt).SequenceEqual(first.Phrase.Split(' ').Take(first.NameAt), StringComparer.Ordinal));
    }

    /// <summary>A word more or less than the command has ("presenter" for "press enter") takes a closer likeness: "Jordan" is not "scroll down".</summary>
    private const double OtherWordCount = 0.85;

    /// <summary>
    /// What it is done to is alike by itself too: "click download" is not "click reload". A name also begins with the same
    /// sound, or a related one: "note add" is Notepad, not OneNote. What gets lost at the start of a sentence is not lost in
    /// the middle of it. A "the" before the name is no part of it: "the notes" is not "photos".
    /// </summary>
    private static bool RestAlike(IReadOnlyList<string> heard, Candidate candidate, double atLeast)
    {
        var (named, from) = (candidate.NameAt > 0, Math.Max(candidate.NameAt, 1));
        if (heard.Count <= from || candidate.Rest.Length == 0) return !named || !heard.SequenceEqual(candidate.Phrase.Split(' ').Take(heard.Count), StringComparer.Ordinal); // "presenter", but not "switch to" and no name
        // "Oh pen calculator", "which chrome": with a word more or less the name may begin one later or earlier.
        var other = named || heard.Count > candidate.Words ? from + heard.Count - candidate.Words : from;
        return new[] { from, other }.Distinct().Any(at =>
            PhoneticKey.Phrase(heard.Skip(at).SkipWhile(w => named && w is ("the" or "a" or "an" or "my"))) is { Length: > 0 } rest
            && Score.AtLeast(Likeness(rest, candidate.Rest), atLeast) && (!named || Changed(rest[0], candidate.Rest[0]) < 1));
    }

    /// <summary>"Your numbers" is not "clear numbers" while none are shown.</summary>
    private static bool Fits(CommandDef command, ScreenSnapshot screen) =>
        command.Action != IntentAction.ShowNumbers || command.Args["state"]?.GetValue<string>() != "off" || screen.NumbersShown == true || screen.GridShown == true;

    /// <summary>
    /// How alike two phrases sound, 0 to 1: 1 less the sounds to change, over the longer one's length. Half a sound for a
    /// related one ("b" for "p", "l" for "r"), and half for all that comes before the first vowel, the part that gets lost.
    /// </summary>
    internal static double Likeness(string heard, string phrase)
    {
        var longest = Math.Max(heard.Length, phrase.Length);
        if (longest == 0) return 1;
        int heardLead = Lead(heard), phraseLead = Lead(phrase);
        Span<double> previous = phrase.Length < 100 ? stackalloc double[phrase.Length + 1] : new double[phrase.Length + 1];
        Span<double> current = phrase.Length < 100 ? stackalloc double[phrase.Length + 1] : new double[phrase.Length + 1];
        previous[0] = 0;
        for (var j = 1; j <= phrase.Length; j++) previous[j] = previous[j - 1] + Missing(j - 1, phraseLead);
        for (var i = 1; i <= heard.Length; i++)
        {
            current[0] = previous[0] + Missing(i - 1, heardLead);
            for (var j = 1; j <= phrase.Length; j++)
            {
                var changed = Changed(heard[i - 1], phrase[j - 1]) * (i <= heardLead && j <= phraseLead ? 0.5 : 1);
                current[j] = Math.Min(previous[j - 1] + changed, Math.Min(previous[j] + Missing(i - 1, heardLead), current[j - 1] + Missing(j - 1, phraseLead)));
            }
            var last = previous;
            previous = current;
            current = last;
        }
        return Score.Round(1 - previous[phrase.Length] / longest);

        static double Missing(int at, int lead) => at < lead ? 0.5 : 1;
    }

    /// <summary>How many sounds come before the first vowel: the "cl" of "close".</summary>
    private static int Lead(string sound) => sound.IndexOf('a', StringComparison.Ordinal) is >= 0 and var at ? at : sound.Length;

    private static readonly int[] Related = GroupsOf("KTPB", "MN", "LR", "SXJ0F");

    /// <summary>For each letter the groups it is in, a bit for each.</summary>
    internal static int[] GroupsOf(params string[] groups)
    {
        var found = new int[128];
        for (var g = 0; g < groups.Length; g++)
        {
            foreach (var letter in groups[g]) found[letter] |= 1 << g;
        }
        return found;
    }

    private static double Changed(char a, char b) => a == b ? 0 : (Related[a & 127] & Related[b & 127]) != 0 ? 0.5 : 1;
}
