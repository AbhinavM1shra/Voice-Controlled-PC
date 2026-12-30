using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Commands;

/// <summary>
/// 29 Dec 2026: of 517 everyday commands said by an Indian English voice about 60 came to nothing, because one or two of their
/// words were heard as others: "show all winners", "we start the computer", "goes the dab", "left a line". Most of them are no
/// phrase of commands.yaml, which <see cref="MisheardCommand"/> knows, but read from the words in many wordings (<see
/// cref="Assist.PlainWords"/>). So here the words are changed, not the phrases: each stretch of up to three words may be one
/// that sounds like it and that commands are made of, the nearest first, until the sentence is one the app understands.
/// Whoever uses it asks first.
/// </summary>
public sealed partial class MisheardWords
{
    /// <summary>What commands are made of, and what the recogniser made something else of.</summary>
    private const string Words = """
        open close quit exit switch go show hide click press hit tap select choose type write enter search find google look scroll zoom
        minimize maximize restore reopen refresh reload save print copy cut paste undo redo delete remove rename create make move snap put
        play pause stop resume continue skip rewind mute unmute turn set change increase decrease raise lower take lock restart reboot
        shut sign log send reply compose start launch bring get give tell check add subtract multiply divide align center
        tab tabs window windows page screen file files folder folders app note document desktop downloads documents pictures photos
        videos music settings volume brightness sound wifi bluetooth light mode dark night battery time date day weather today tomorrow
        text line word sentence paragraph mail email inbox message link button box bar address history bookmarks video song movie
        subtitles screenshot menu browser computer laptop saving size font site website top bottom side arrow space backspace escape
        alt control shift home end key sheet
        new next last previous first second third back forward up down left right in out on off to all this that it the a my full
        bigger smaller louder quieter brighter darker again more called and with about from for into by percent just closed what is
        underline bold italic equals
        """;

    /// <summary>The same for what is said in one breath.</summary>
    private static readonly string[] Pairs =
    [
        "go to", "go back", "go up", "go down", "turn on", "turn off", "turn up", "turn down", "switch to", "scroll down", "scroll up", "zoom in", "zoom out", "skip ahead",
        "press enter", "full screen", "new tab", "next tab", "night light", "dark mode", "select all", "shut down", "log in", "log out", "sign in", "sign out", "close this", "close the",
        "this tab", "the tab", "this page", "the page", "this window", "the window", "what is", "what time", "undo that", "copy that", "volume up", "volume down",
        "close it", "up a", "down a", "bluetooth on", "bluetooth off", "wifi on", "wifi off",
    ];

    /// <summary>Whole commands, for when the gaps between the words went elsewhere too: "turnbu to than", "turnway fire".</summary>
    private static readonly string[] Whole =
    [
        "turn {wifi|bluetooth|night light|dark mode|airplane mode|the sound|the volume|the brightness} {on|off|up|down}", "turn {on|off} {wifi|bluetooth|night light|dark mode|airplane mode|the sound|subtitles}",
        "turn {up|down} the {volume|brightness}", "{increase|decrease|raise|lower} the {volume|brightness}", "make the text {bigger|smaller}",
        "{go|switch} to {the|} {next|previous|first|second|third|fourth|fifth|last} tab", "{next|previous|new|switch} tab", "close {this|the} {tab|window}", "close {all windows|everything|it}", "close {it|} without saving", "open a new {tab|window}", "reopen the closed tab",
        "scroll {up|down}", "scroll {up|down} a {lot|bit|little}", "scroll to the {top|bottom}", "zoom {in|out}", "page {up|down}", "go {back|forward|home}", "{refresh|reload} the page", "{full screen|exit full screen}", "make this full screen",
        "{restart|shut down|lock} the {computer|laptop}", "lock the screen", "show {all windows|the desktop|my files}", "{minimize|maximize|restore} {this|the window|this window}",
        "{compose|write} a new email", "new {email|folder|file|document}", "reply to this email", "{save|copy|paste|cut|undo|redo|delete|print} {this|that}", "save {the|my} changes", "align {this|it} to the {left|right}", "select all", "delete the last word",
        "create a new folder", "take a screenshot", "press {enter|escape|tab|space|backspace|delete|equals}", "open the start menu", "what time is it", "what is the date",
    ];

    /// <summary>
    /// What this recogniser writes for a whole command, again and again and with different voices, though the sounds are not that near.
    /// </summary>
    private static readonly Dictionary<string, string> Usually = new(StringComparer.Ordinal)
    {
        ["and you"] = "undo", ["and do"] = "undo", ["on do"] = "undo", ["an do"] = "undo", ["and due"] = "undo", ["switch to"] = "switch tab",
    };

    /// <summary>How alike such a one is taken to be: asked about at once, for no model can know.</summary>
    private const double UsuallyAlike = 0.9;

    /// <summary>What else is said of a computer. The app may not know it, but it was heard right: "mute my mic" is not "mute my music".</summary>
    private const string OtherWords = """
        timer alarm stopwatch clock calendar event meeting reminder mic microphone camera webcam speaker speakers headphones keyboard mouse cursor touchpad printer scanner
        storage memory disk drive network hotspot internet router password account profile user theme wallpaper background taskbar icon icons widget widgets
        notification notifications update updates language region privacy sharing recording row rows column columns cell cells table chart graph formula slide slides
        list bullet bullets comment comments reply replies draft drafts attachment spam trash bin recycle archive label star unread contact contacts chat chats call calls
        notes group groups channel playlist album artist channel comments likes post posts story stories feed cart order orders price ticket tickets map maps route location
        code terminal branch commit changes project build error errors log logs data report reports budget invoice bill picture photo image images shape shapes
        name title header footer margin margins colour color picture whole other blue red green yellow black white
        shorter longer simpler clearer nicer better worse easier harder faster slower formal casual friendlier funnier kinder stronger weaker warmer cooler wider narrower
        thicker thinner higher later earlier step hidden visible some any sort sorted filter lofi beats remix relaxing podcast
        """;

    /// <param name="Sound">Without the gaps between words (<see cref="SoundOf"/>).</param>
    /// <param name="Name">The name of an app, a website or something on the screen.</param>
    private readonly record struct Entry(string Text, string Sound, int Words, bool Name = false);

    /// <summary>What a stretch of words may have been.</summary>
    /// <param name="Extra">Added to the cost when the words as heard are likely ones.</param>
    /// <param name="Same">The very word in another form: "opened" for "open".</param>
    /// <param name="Name">An app or a website is called so.</param>
    private readonly record struct Other(string Text, double Cost, int Sounds, bool Same = false, bool Name = false);

    /// <param name="Sounds">How many sounds the changed words have, and <paramref name="Kept"/> the others.</param>
    /// <param name="New">What was put in, each word with a space around it.</param>
    /// <param name="Head">The first word is another one.</param>
    /// <param name="Named">The name of an app or a website was put in.</param>
    private readonly record struct State(int At, string Text, double Cost, int Changed, int Sounds, int Kept, string New, bool Head, bool Named = false);

    private readonly List<Entry> _known, _whole;
    private readonly HashSet<string> _heardRight, _names;
    private readonly IReadOnlySet<string> _verbs;
    private const int MaxWords = 10, LongestSpan = 3, PerSpan = 10, MostRead = 160, MostOpened = 6000, LongestName = 30, MostNames = 240, MostChanges = 3;

    /// <summary>As <see cref="MostRead"/>, while the model waits to be asked (30 Dec 2026): each takes up to 8 ms, and what is found is nearly always among the first.</summary>
    private const int MostReadBefore = 30;

    /// <summary>
    /// What is changed and what it is changed to are at least this alike. A whole sentence of which nothing is left is more so
    /// ("too loud" is not "delete"), and so is a name: "open the editor" is not "open twitter".
    /// </summary>
    private const double ChangedAlike = 0.79, AllChangedAlike = 0.85, NameAlike = 0.85;

    /// <summary>A word that commands are made of was probably heard right, and surely when the recogniser was sure of it: then it may only be one that sounds just the same.</summary>
    private const double KnownWord = 0.5, SureHead = 0.25, SureOfWord = 0.9;

    /// <summary>How far a stretch of up to three sounds may be off: its last one, for one that is made in the same way ("tad" for "tab").</summary>
    private const double Little = 0.6;

    /// <param name="verbs">What people tell a computer to do, whether the app can do it or not: a sentence that starts with one was heard right.</param>
    public MisheardWords(UnderstandConfig config, IReadOnlySet<string> verbs)
    {
        _verbs = verbs;
        var words = Split(Words);
        _names = [.. config.AppsHere().Concat(config.AppAliases.Keys.Select(TextNorm.Simplify)).Concat(config.WebsiteList.Select(w => TextNorm.Simplify(w.Name))).Except(words)]; // names that were heard right, also while the list counts for nothing else: "youtube" is no "new tab"
        _known = [.. words.Concat(Pairs).Select(w => Read(w)).Concat(_names.Select(n => Read(n, name: true))).OfType<Entry>()];
        _heardRight = [.. words, .. Split(OtherWords), .. _names.SelectMany(n => n.Split(' '))];
        _whole = [.. Whole.SelectMany(Spelled).Select(t => string.Join(' ', Split(t))).Distinct(StringComparer.Ordinal).Select(t => new Entry(t, SoundOf(t.Split(' ')), t.Split(' ').Length))];
    }

    /// <summary>The command that is <see cref="Usually">usually</see> heard as these words, however unsure the recogniser was; null: none, or it is none here.</summary>
    public static SoundsLike? Usual(string heard, Func<string, string?> types) =>
        Usually.TryGetValue(TextNorm.Simplify(heard), out var usual) && types(usual) is not null ? new SoundsLike(usual, UsuallyAlike) : null;

    private static string[] Split(string words) => words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>"Scroll {up|down}" is "scroll up" and "scroll down".</summary>
    private static IEnumerable<string> Spelled(string pattern) =>
        Choice().Match(pattern) is { Success: true } m ? m.Groups[1].Value.Split('|').SelectMany(c => Spelled(pattern[..m.Index] + c + pattern[(m.Index + m.Length)..])) : [pattern];

    [GeneratedRegex(@"\{([^}]+)\}")]
    private static partial Regex Choice();

    [GeneratedRegex(@"\b(\w+) \1\b")]
    private static partial Regex Twice();

    private static Entry? Read(string text, bool name = false)
    {
        var words = TextNorm.Parts(text);
        return words.Count is 0 or > LongestSpan || text.Length > LongestName || SoundOf(words) is not { Length: > 0 } sound ? null : new Entry(text, sound, words.Count, name);
    }

    /// <summary>The sentence that the app understands and that sounds most like <paramref name="heard"/>; null: none does.</summary>
    /// <param name="sure">How sure the recogniser was of a word.</param>
    /// <param name="types">What these words would write here, "" for nothing; null: the app does not understand them without a model.</param>
    /// <param name="readFrom">Only what is this much like it is read, which is what takes the time: with an answer there may still be a likelier one below it, without there is none above.</param>
    public SoundsLike? Of(string heard, ScreenSnapshot screen, double atLeast, Func<string, double> sure, Func<string, string?> types, double readFrom = 0)
    {
        var words = TextNorm.Parts(TextNorm.Simplify(heard)).ToList();
        if (words.Count is 0 or > MaxWords || words.Contains("then")) return null;
        var sounds = words.Select(w => SoundOf([w]).Length).ToList();
        if (sounds.Sum() < 3) return null;
        var shown = screen.Controls.Where(c => c.Enabled && c.Patterns.Count > 0 && !c.Patterns.Contains(ControlPattern.Window)).Select(c => c.Name)
            .Concat((screen.OpenWindows ?? []).Select(w => w.App)).SelectMany(NameParts).Distinct(StringComparer.Ordinal).Take(MostNames).Select(n => Read(n, name: true)).OfType<Entry>().ToList();
        // "Send it" and "sort by date" were heard right, though the app cannot do them here, and so was "nine times".
        var head = (_verbs.Contains(words[0]) || NumberWords.TryParse([words[0]]) is not null) && sure(words[0]) >= KnownWord;
        var others = Others(words, [.. _known, .. shown], [.. shown.Select(n => n.Text)], head, sure);

        // The nearest sentence first.
        var open = new PriorityQueue<State, double>();
        open.Enqueue(new State(0, "", 0, 0, 0, 0, " ", false), 0);
        if (!head)
        {
            var sound = SoundOf(words);
            foreach (var w in _whole.Where(w => Math.Abs(w.Sound.Length - sound.Length) <= 3))
            {
                var cost = Distance(sound, w.Sound);
                var longest = Math.Max(sound.Length, w.Sound.Length);
                if (cost <= (1 - AllChangedAlike) * longest) open.Enqueue(new State(words.Count, w.Text, cost, 1, longest, 0, $" {w.Text} ", true), cost + PerChange);
            }
        }
        else
        {
            // "Turn blue to sun": the order was heard right, and what follows it sounds like the rest of a whole command.
            foreach (var w in _whole)
            {
                if (RestOf(words, w.Text.Split(' '), sure) is { } rest) open.Enqueue(rest, rest.Cost + PerChange);
            }
        }
        var seen = new HashSet<(int, string)>();
        (SoundsLike Phrase, double Cost)? found = null;
        var tried = 0;
        for (int read = 0, opened = 0; read < MostRead && opened < MostOpened && open.TryDequeue(out var state, out _); opened++)
        {
            if (found is { } best && state.Cost > best.Cost + Rival) break;
            if (!seen.Add((state.At, state.Text))) continue;
            if (state.At == words.Count)
            {
                if (state.New.Length == 1 || state.Text == found?.Phrase.Phrase) continue; // the words as they were heard
                if (Twice().IsMatch(state.Text)) continue; // "close the the tab"
                var (likeness, alone) = (Likeness(state), state.Kept < 3);
                if (found is null && (likeness < (alone ? Math.Max(atLeast, AllChangedAlike) : atLeast) || state is { Kept: < 3, Sounds: <= 3, Cost: > 0.25 })) continue;
                read++;
                if (likeness < readFrom) continue;
                if (readFrom > 0 && ++tried > MostReadBefore) return null;
                if (types(state.Text) is not { } typed || typed.Length > 0 && (state.Head || Writes(typed, state.New))) continue;
                if (found is not null || OnOrOff(words, state)) return null; // "dop" is "top" as well as "stop"
                // "Open steam" for "open zoom": the order was heard right, and the name may well be that of something else.
                found = (new SoundsLike(state.Text, likeness, OnlyTheApp: !state.Head && state.Named && _opens.Contains(words[0])), state.Cost);
                if (state.Kept + state.Sounds > 3) break;
                continue;
            }
            open.Enqueue(state with { At = state.At + 1, Text = Join(state.Text, words[state.At]), Kept = state.Kept + sounds[state.At] }, state.Cost + PerChange * state.Changed);
            if (state.Changed == MostChanges) continue;
            for (var span = 1; span <= LongestSpan && state.At + span <= words.Count; span++)
            {
                foreach (var other in others[state.At, span])
                {
                    var changed = state with
                    {
                        At = state.At + span, Text = Join(state.Text, other.Text), Cost = state.Cost + other.Cost, Changed = state.Changed + (other.Same ? 0 : 1),
                        Sounds = state.Sounds + other.Sounds, New = state.New + other.Text + " ", Head = state.Head || state.At == 0 && !other.Same, Named = state.Named || other.Name,
                    };
                    open.Enqueue(changed, changed.Cost + PerChange * changed.Changed);
                }
            }
        }
        return found?.Phrase;

        static string Join(string text, string word) => text.Length == 0 ? word : $"{text} {word}";
        // What was put in would be written or searched for: whether it was heard right nobody can tell.
        static bool Writes(string typed, string put) => TextNorm.Parts(typed).Any(w => put.Contains($" {w} ", StringComparison.Ordinal));
    }

    /// <summary>
    /// <paramref name="whole"/>, when it starts as the words heard do and the part that is not the same sounds like it. What was surely
    /// heard, and is a word of commands, has to be in it: "go to the next step" is not "go to the next tab".
    /// </summary>
    private State? RestOf(List<string> heard, string[] whole, Func<string, double> sure)
    {
        var start = heard.Zip(whole).TakeWhile(p => p.First == p.Second).Count();
        if (start == 0 || start == heard.Count || start == whole.Length) return null;
        var end = heard.Skip(start).Reverse().Zip(whole.Skip(start).Reverse()).TakeWhile(p => p.First == p.Second).Count();
        var (other, meant) = (heard.GetRange(start, heard.Count - start - end), whole[start..^end]);
        if (other.Count == 0 || meant.Length == 0) return null;
        var (sound, rest) = (SoundOf(other), SoundOf(meant));
        if (Math.Abs(sound.Length - rest.Length) > 3) return null;
        var (cost, longest) = (Distance(sound, rest), Math.Max(sound.Length, rest.Length));
        if (cost > (longest <= 3 ? Little : (1 - AllChangedAlike) * longest)) return null;
        if (other.Any(w => _heardRight.Contains(w) && sure(w) >= SureOfWord && !rest.Contains(SoundOf([w]), StringComparison.Ordinal))) return null;
        return new State(heard.Count, string.Join(' ', whole), cost, 1, longest, SoundOf(whole).Length - rest.Length, $" {string.Join(' ', meant)} ", false);
    }

    /// <summary>One change is likelier than two of half the size, and what is this little further off is as likely.</summary>
    private const double PerChange = 0.1, Rival = 0.75;

    /// <summary>What each stretch of the words may have been, by where it starts and how many words it has.</summary>
    private List<Other>[,] Others(List<string> words, List<Entry> known, HashSet<string> shown, bool head, Func<string, double> sure)
    {
        var others = new List<Other>[words.Count, LongestSpan + 1];
        for (var at = 0; at < words.Count; at++)
        {
            for (var span = 1; span <= LongestSpan && at + span <= words.Count; span++)
            {
                others[at, span] = [];
                if (at == 0 && head) continue;
                var stretch = words.GetRange(at, span);
                var said = string.Join(' ', stretch);
                var sound = SoundOf(stretch);
                if (sound.Length == 0) continue;
                var word = stretch.All(w => _heardRight.Contains(w) || shown.Contains(w));
                var surely = word && stretch.All(w => sure(w) >= SureOfWord);
                // "Open the editor": anything can be opened, so there the name alone has to tell.
                var alike = stretch.Count < words.Count && _opens.Contains(words[0]) && at > 0 ? NameAlike : ChangedAlike;
                var right = word ? KnownWord : at == 0 && sure(words[0]) >= SureOfWord ? SureHead : 0;
                others[at, span] = [.. known.Where(k => Math.Abs(k.Words - span) <= 1 && k.Text != said && Math.Abs(k.Sound.Length - sound.Length) <= 3)
                    .Select(k => (k.Name, Other: new Other(k.Text, Distance(sound, k.Sound), Math.Max(sound.Length, k.Sound.Length), Name: _names.Contains(k.Text))))
                    .Where(k => k.Other.Cost == 0 || !surely && !(k.Name && word) && k.Other.Cost <= (k.Other.Sounds <= 3 ? Little : (1 - (k.Name ? NameAlike : alike)) * k.Other.Sounds))
                    .Where(k => !Contrary.Negated(said, k.Other.Text))
                    .Select(k => k.Other.Cost == 0 ? k.Other : k.Other with { Cost = k.Other.Cost + right }).OrderBy(k => k.Cost).Take(PerSpan)];
            }
            if (at == 0 && !head && OrderOf(words[0]) is { } order) others[0, 1].Insert(0, new Other(order, OtherForm, SoundOf([order]).Length, Same: true));
            // "Turn a night light": the end of "on" went into the next word.
            if (at == 1 && words[0] == "turn" && words[1] is "a" or "an" or "and") others[1, 1].Insert(0, new Other("on", 0.25, 2));
        }
        return others;
    }

    /// <summary>"Turnway fire" is "turn wifi off" as well as "turn wifi on": then neither.</summary>
    private static bool OnOrOff(List<string> heard, State state)
    {
        var said = state.Text.Split(' ');
        var at = Array.FindIndex(said, w => w is "on" or "off");
        if (at < 0 || !state.New.Contains($" {said[at]} ", StringComparison.Ordinal)) return false;
        var sound = SoundOf(heard);
        var other = said.Select((w, i) => i == at ? w == "on" ? "off" : "on" : w);
        return Math.Abs(Distance(sound, SoundOf(other)) - Distance(sound, SoundOf(said))) < 0.5;
    }

    private static readonly HashSet<string> _opens = new(StringComparer.Ordinal) { "open", "launch", "start", "switch", "go" };

    private const double OtherForm = 0.1;

    /// <summary>"Opened" and "opening" are "open", when people tell a computer to do that.</summary>
    private string? OrderOf(string word) =>
        Irregular.GetValueOrDefault(word) ?? new[] { "ed", "d", "ing", "es", "s" }.Where(e => word.Length > e.Length + 1 && word.EndsWith(e, StringComparison.Ordinal))
            .SelectMany(e => word[..^e.Length] is var stem && stem[^1] == stem[^2] ? new[] { stem, stem + "e", stem[..^1] } : [stem, stem + "e"]).FirstOrDefault(_verbs.Contains);

    private static readonly Dictionary<string, string> Irregular = new(StringComparer.Ordinal)
    {
        ["made"] = "make", ["found"] = "find", ["wrote"] = "write", ["written"] = "write", ["sent"] = "send", ["took"] = "take", ["taken"] = "take", ["shown"] = "show", ["gone"] = "go", ["went"] = "go",
    };

    /// <summary>How alike the changed words are; those that were kept count at most as much again.</summary>
    private static double Likeness(State s) => Score.Round(1 - s.Cost / (s.Sounds + Math.Min(s.Kept, s.Sounds)));

    /// <summary>"Asha Rao, Lunch on Friday?, 9:12": the name's words, and its first two and all of a short one together.</summary>
    private static IEnumerable<string> NameParts(string name)
    {
        var words = TextNorm.Parts(TextNorm.Simplify(name));
        for (var i = 0; i < Math.Min(words.Count, 8); i++)
        {
            if (words[i].Length > 2) yield return words[i];
        }
        if (words.Count is 2 or 3) yield return string.Join(' ', words);
        if (words.Count > 3) yield return string.Join(' ', words.Take(2));
    }

    // ---- how far two sounds are apart ----------------------------------------------------------------------

    /// <summary>
    /// The sounds of the words one after the other, as <see cref="PhoneticKey.Phrase"/> gives them, with vowels of three kinds: "i"
    /// at the front of the mouth, "u" at the back, "a" between.
    /// </summary>
    public static string SoundOf(IEnumerable<string> words)
    {
        var sound = new System.Text.StringBuilder();
        foreach (var written in words)
        {
            var word = Spoken(written);
            var kinds = VowelKinds(word);
            var at = 0;
            foreach (var letter in PhoneticKey.Word(word, vowels: true))
            {
                var c = letter == 'a' ? at < kinds.Count ? kinds[at++] : 'a' : letter == 'B' ? 'P' : letter;
                if (sound.Length == 0 || sound[^1] != c) sound.Append(c);
            }
        }
        return sound.ToString();
    }

    /// <summary>A word as it is said where the letters tell otherwise: "align", "opened", "notepad".</summary>
    private static string Spoken(string word)
    {
        if (Said.TryGetValue(word, out var said)) return said;
        if (word.EndsWith("gn", StringComparison.Ordinal)) return word[..^2] + "n";
        if (word.Length > 4 && word.EndsWith("ed", StringComparison.Ordinal) && word[^3] is not ('t' or 'd' or 'e')) return word[..^2] + "d";
        return word.Replace("qu", "kw", StringComparison.Ordinal);
    }

    private static readonly Dictionary<string, string> Said = new(StringComparer.Ordinal)
    {
        ["notepad"] = "notpad", ["two"] = "too", ["one"] = "wun", ["eight"] = "ate", ["pause"] = "pawz", ["mouse"] = "mowse", ["quiet"] = "kwyet", ["quote"] = "kote", ["who"] = "hoo", ["whose"] = "hooz", ["youtube"] = "yootube",
    };

    private static bool IsVowel(string word, int i) => word[i] is 'a' or 'e' or 'i' or 'o' or 'u' || word[i] == 'y' && i > 0 && (i + 1 == word.Length || word[i + 1] is not ('a' or 'e' or 'i' or 'o' or 'u'));

    /// <summary>One letter for each run of vowels that is heard. "Make" and "mail" have the same.</summary>
    private static List<char> VowelKinds(string word)
    {
        var kinds = new List<char>();
        for (var i = 0; i < word.Length; i++)
        {
            if (!IsVowel(word, i) || i > 0 && IsVowel(word, i - 1)) continue;
            if (word[i] == 'e' && i == word.Length - 1 && i > 1) continue; // "close": the last e is silent
            var second = i + 1 < word.Length ? word[i + 1] : ' ';
            if (word[i] is 'e' or 'i' or 'u' && second == 'r' && (i + 2 == word.Length || !IsVowel(word, i + 2)))
            {
                kinds.Add('a'); // "winner", "first", "turn"
                continue;
            }
            var namesItself = i + 3 == word.Length && word[^1] == 'e'; // "make"
            kinds.Add(word[i] switch
            {
                'o' => 'u',
                'u' => second is ' ' or 'e' or 'i' || namesItself || i + 1 == word.Length ? 'u' : 'a',
                'a' => second is 'i' or 'y' || namesItself ? 'i' : second is 'u' or 'w' ? 'u' : 'a',
                'e' => second is 'w' or 'u' ? 'u' : 'i',
                _ => 'i',
            });
        }
        return kinds;
    }

    /// <summary>How many sounds have to be changed to make one of the other. A related sound is half a change, and so is one that is easily lost.</summary>
    public static double Distance(string heard, string meant)
    {
        var (heardLost, meantLost) = (Losses.Of(heard), Losses.Of(meant));
        Span<double> previous = meant.Length < 100 ? stackalloc double[meant.Length + 1] : new double[meant.Length + 1];
        Span<double> current = meant.Length < 100 ? stackalloc double[meant.Length + 1] : new double[meant.Length + 1];
        previous[0] = 0;
        for (var j = 1; j <= meant.Length; j++) previous[j] = previous[j - 1] + meantLost[j - 1];
        for (var i = 1; i <= heard.Length; i++)
        {
            current[0] = previous[0] + heardLost[i - 1];
            for (var j = 1; j <= meant.Length; j++)
            {
                var weight = i == 1 && j == 1 ? 0.5 : i == heard.Length && j == meant.Length ? 0.75 : 1; // the first and the last are heard least
                current[j] = Math.Min(previous[j - 1] + Changed(heard[i - 1], meant[j - 1]) * weight, Math.Min(previous[j] + heardLost[i - 1], current[j - 1] + meantLost[j - 1]));
            }
            var last = previous;
            previous = current;
            current = last;
        }
        return previous[meant.Length];
    }

    /// <summary><see cref="Lost"/> for every sound of a word or phrase.</summary>
    private static readonly Kept<double[]> Losses = new(sound => [.. Enumerable.Range(0, sound.Length).Select(i => Lost(sound, i))]);

    private static bool Vowel(char c) => c is 'a' or 'i' or 'u';

    /// <summary>What comes before the first vowel, an "h", an "r" after a vowel, a "t" or "d" after a consonant, and what ends a word are heard least.</summary>
    private static double Lost(string sound, int at)
    {
        var c = sound[at];
        var before = at > 0 ? sound[at - 1] : ' ';
        if (c == 'H' || c is 'L' or 'R' && before is 'K' or 'P' or 'T' or 'F') return 0.25; // "goes" for "close"
        if (Vowel(c) || at == sound.Length - 1 || !sound[..at].Any(Vowel)) return 0.5;
        return c == 'R' && Vowel(before) || c == 'T' && !Vowel(before) || Plosives.Contains(c) && Plosives.Contains(before) ? 0.5 : 1; // "note add" for "notepad"
    }

    private static double Changed(char a, char b)
    {
        if (a == b) return 0;
        if (Vowel(a) && Vowel(b)) return a is 'a' || b is 'a' ? 0.25 : 0.5;
        return (Related[a & 127] & Related[b & 127]) != 0 ? 0.5 : Plosives.Contains(a) && Plosives.Contains(b) ? 0.75 : 1;
    }

    /// <summary>For each letter the groups of sounds it is in, a bit for each.</summary>
    private static readonly int[] Related = MisheardCommand.GroupsOf("MN", "LRN", "SXJ", "S0F", "T0", "WR", "WF", "PF");
    private const string Plosives = "KTP";
}
