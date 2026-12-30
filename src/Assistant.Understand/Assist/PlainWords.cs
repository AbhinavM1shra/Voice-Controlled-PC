using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Understand.Assist.Chat;
using Assistant.Understand.Commands;
using Assistant.Understand.Text;
using NumberWords = Assistant.Understand.Dictation.Formatting.NumberWords;

namespace Assistant.Understand.Assist;

/// <summary>
/// 29 Dec 2026: what people ask of the window in front and of their apps most, read from the words themselves, as
/// <see cref="WebWords"/> does for a browser: "close chrome", "open notepad and type hello", "type cat videos in the search
/// box", "zoom in", "open my downloads". Of 180 such everyday requests the model got one in four wrong: it minimised Chrome,
/// and only opened Notepad. What this cannot read whole is left to the model, as before.
/// </summary>
/// <param name="apps">understand.yaml known_apps, simplified.</param>
/// <param name="installed">The installed apps, simplified; empty when they are not known.</param>
/// <param name="aliases">Other names of apps ("vs code").</param>
public sealed partial class PlainWords(IReadOnlySet<string> apps, IReadOnlySet<string> installed, IReadOnlyDictionary<string, string> aliases)
{
    private static Regex R(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>What the words ask, when it can be told without looking for a name on the screen; null: something else.</summary>
    /// <param name="said">The words as heard: <see cref="WebWords.AsSaid"/>.</param>
    /// <param name="held">The talk key was held: the words are for the PC, and one word alone may be an order.</param>
    public WebPlan? Read(string said, ScreenSnapshot screen, bool held = true)
    {
        var words = new Spoken(said);
        if (words.Text.Length == 0) return null;
        return CellTyped(words, screen) ?? Typing(words, screen) ?? PasteInApp(words.Text, screen) ?? Coded(words.Text, screen) ?? Office(words, screen) ?? OfWindows(words, screen) ?? Edits(words, screen) ?? ToBox(words.Text, screen) ?? Searching(words, screen) ?? Unsaved(words.Text, screen) ?? AppWindow(words.Text, screen)
            ?? Keys(words.Text, screen) ?? Files(words, screen) ?? Folder(words.Text, screen) ?? Basics(words, screen, held) ?? More(words, screen, held);
    }

    /// <summary>
    /// What the words name on the screen: "open the notes file", "play the second video", and the name of a button by itself
    /// ("clear"). After <see cref="WebWords"/>, which knows "open youtube".
    /// </summary>
    /// <param name="held">The talk key was held: the words are the user's, and one word alone may be the name of a button.</param>
    public WebPlan? OnScreen(string said, ScreenSnapshot screen, bool held)
    {
        var words = new Spoken(said);
        return words.Text.Length == 0 ? null : InNewTab(words.Text, screen) ?? InSearchBox(words, screen) ?? Named(words.Text, screen, held) ?? Bare(words.Text, screen, held) ?? ByOtherWords(words.Text, screen, held)
            ?? ToSearchBox(words.Text, screen) ?? Mail(words.Text, screen) ?? AnApp(words.Text, screen) ?? ByItsWords(words.Text, screen) ?? SiteOf(words.Text, screen);
    }

    /// <summary>
    /// "Type cat videos in the search box": what comes after "type" is typed as it is said, but not when its end says which box
    /// it is for. A box that is not found is for the model to find.
    /// </summary>
    public bool SaysWhere(string said, ScreenSnapshot screen)
    {
        var words = new Spoken(said);
        if (CellTyped(words, screen) is not null || Typing(words, screen) is not null) return true;
        var text = WithoutEnter(words.Text, out _);
        return TypeInto.Match(text) is { Success: true } match && Places(match.Groups["rest"].Value).Any(p =>
            NotText.IsMatch(p.Where) && !PartOfText.IsMatch(p.X) && !IsInTheText(p.X, Article.Replace(p.Where, ""), screen) && WordCount(p.X) <= 6);
    }

    /// <summary>"Type I left the keys in the box": the cursor is in one already, and so much is said that this is said too.</summary>
    private static bool IsInTheText(string x, string place, ScreenSnapshot screen) =>
        place.Equals("box", StringComparison.OrdinalIgnoreCase) && screen.FocusedField is not null && WordCount(x) > 3;

    /// <summary>The words without what is only polite, and each of them as it was written.</summary>
    private sealed class Spoken
    {
        private readonly List<string> _raw = [];
        private readonly List<string> _bare = [];

        public Spoken(string said)
        {
            foreach (var word in said.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (WebWords.Bare(word) is not { Length: > 0 } bare) continue;
                _raw.Add(word);
                _bare.Add(bare);
            }
            Text = WebWords.Trimmed(string.Join(' ', _bare));
            Raw = said.Trim().ToLowerInvariant();
        }

        /// <summary>As it was heard, with the signs that <see cref="Text"/> leaves out.</summary>
        public string Raw { get; }

        public string Text { get; }

        /// <summary>The part of <see cref="Text"/> that is to be typed, with the commas and question marks in it, but not with the full stop that ended the request.</summary>
        public string AsWritten(string part)
        {
            var words = part.Split(' ');
            for (var at = _bare.Count - words.Length; at >= 0; at--)
            {
                if (_bare.Skip(at).Take(words.Length).SequenceEqual(words, StringComparer.Ordinal)) return string.Join(' ', _raw.Skip(at).Take(words.Length)).TrimEnd('.', ',', ';', ':');
            }
            return part;
        }
    }

    // ---- typing -------------------------------------------------------------------------------------------

    private const string Type = "(?<verb>type in|type out|type|write down|write in|write|note down|jot down|enter|put in|put|fill in|key in|input)(?: the following)?";
    private const string Then = "(?:and then|and|then)";
    private static readonly Regex ThenEnter = R($"(?: {Then})? (?:press|hit|tap|click)(?: on)?(?: the)? (?:enter|return|search|go)(?: key| button)?$| {Then} (?:search|enter)$");
    /// <summary>"Type cat videos in the search box": the last "in" says where.</summary>
    private static readonly Regex TypeInto = R($"^{Type} (?:the (?:words?|text|name|number) )?(?<rest>.+)$");
    private static readonly Regex SearchInto = R("^(?:search for|search|look for|look up|find) (?<rest>.+)$");
    private static readonly Regex IntoType = R($"^(?:in|into|inside|on) (?<where>.{{2,40}}?) (?:{Type}|(?<search>search for|search|look for|look up|find)) (?<x>.+)$");
    private static readonly Regex GoAndType = R($"^(?:click on|click in|click|tap on|tap|select|choose|focus on|focus|go to|go into|move to|use|open) (?<where>.{{2,40}}?) {Then} (?:{Type}|(?<search>search for|search|look for|look up)) (?<x>.+)$");
    private static readonly Regex OpenAndType = R($"^(?:open up|open|launch|start|go to|go back to|switch to|switch back to|bring up|use) (?<app>.{{2,40}}?) {Then} {Type} (?<x>.+)$");
    private static readonly Regex Preposition = R(" (?:into|inside|in to|in|on|using|with) ");

    private static readonly Regex Article = R("^(?:the|this|that|my|a|an) ");
    private const string BoxWord = "(?:box|bar|field|text ?box|text area|text field|area|input|input box)";
    private static readonly Regex SearchBoxName = R($"^(?:(?:[\\w.]+ )?search(?:ing)? {BoxWord}|search ?(?:box|bar))(?: (?:of|on|in|at the top of) (?:this|the) (?:page|site|website|app|window))?$");
    private static readonly Regex AddressBarName = R("^(?:address|url|u r l|location|web address|website address|browser)(?: and search)? (?:bar|box|field)$");
    /// <summary>"The box": the one with the cursor.</summary>
    private static readonly Regex ThisBoxName = R("^(?:(?:text|input|typing|empty|blank|current) )?(?:box|field|textbox|text ?box|text area|text field)$");
    /// <summary>"The chat": where a message is written.</summary>
    private static readonly Regex MessageBoxName = R("^(?:(?:chat|conversation|message|reply|text message)(?: (?:box|field|bar|window|area))?)$");
    private static readonly Regex BoxNoun = R(" (?:box|bar|field|text ?box|text area|text field|area|input|input box|column|line)$");
    /// <summary>The end of a sentence that is hardly part of a text: "in the name field", "in the search bar".</summary>
    private static readonly Regex NotText = R("^(?:the |this |that |my )?(?:[\\w-]+ ){0,3}(?:text ?box|text field|input box|input|search ?box|search ?bar|address bar|url bar|field|box)$");
    /// <summary>"Type your keys are in the box", "type see you in teams": the place belongs to the text.</summary>
    private static readonly Regex PartOfText = R("\\b(?:is|are|am|was|were|be|been|being|it|them|us|you|me|him|her|put|kept|keep|left|stay|stuck|meet|live|lives|work|works|working|meeting|call|join|check|look|see|i'm|we're|they're|there)$");
    private static readonly Regex Question = R("^(?:how|what|whats|what's|why|where|when|who|which|whose)\\b");

    private static string WithoutEnter(string text, out bool enter)
    {
        enter = ThenEnter.Match(text) is { Success: true, Index: > 0 };
        return enter ? text[..ThenEnter.Match(text).Index] : text;
    }

    /// <summary>The ways to take the end of the words for a place, the last one first.</summary>
    private static IEnumerable<(string X, string Where)> Places(string rest) =>
        Preposition.Matches(rest).Reverse().Where(m => m.Index > 0).Select(m => (rest[..m.Index], rest[(m.Index + m.Length)..]));

    private static readonly Regex MessageField = R("\\b(?:messages?|reply|replies|comments?|post|tweet|write|say)\\b");
    /// <summary>"Search for hello in this chat" is not for the field "Type a message", where Enter sends it.</summary>
    private static bool WritesTo(WebPlan plan) => plan.Steps.Any(s => s.Tool == SlmPlanner.FocusField && IsMessageField(s.Text("name") ?? ""));

    /// <summary>A field in which one writes to somebody: "Type a message", "Add a comment".</summary>
    internal static bool IsMessageField(string name) => MessageField.IsMatch(name) && !Parts(name).Contains("search");

    private WebPlan? Typing(Spoken words, ScreenSnapshot screen)
    {
        var text = WithoutEnter(words.Text, out var enter);
        if (OpenAndType.Match(text) is { Success: true } opened && Verbatim(opened) && InApp(opened.Groups["app"].Value, words.AsWritten(opened.Groups["x"].Value), enter, screen) is { } inApp) return inApp;
        foreach (var pattern in (Regex[])[GoAndType, IntoType])
        {
            if (pattern.Match(text) is not { Success: true } match || !Verbatim(match)) continue;
            if (Into(match.Groups["where"].Value, words.AsWritten(match.Groups["x"].Value), enter || match.Groups["search"].Success, screen) is { } typed && !(match.Groups["search"].Success && WritesTo(typed))) return typed;
        }
        if (SearchInto.Match(text) is { Success: true } search)
        {
            foreach (var (x, where) in Places(search.Groups["rest"].Value))
            {
                if (IsText(x) && Into(where, words.AsWritten(x), enter: true, screen) is { } typed && !WritesTo(typed)) return typed;
            }
        }
        if (TypeInto.Match(text) is not { Success: true } types) return null;
        var verb = types.Groups["verb"].Value.ToLowerInvariant();
        foreach (var (x, where) in Places(types.Groups["rest"].Value))
        {
            if (!IsText(x) || verb.StartsWith("put", StringComparison.Ordinal) && Thing.IsMatch(x) || verb.StartsWith("write", StringComparison.Ordinal) && Described.IsMatch(x)) return null;
            var place = Article.Replace(where, "");
            if (PartOfText.IsMatch(x) && !SearchBoxName.IsMatch(place) && !AddressBarName.IsMatch(place)) continue;
            if (IsInTheText(x, place, screen)) continue;
            if (Into(where, words.AsWritten(x), enter, screen) is { } typed) return typed;
            // "Type hello in notepad"; of a message in the making it is more likely the end ("see everybody in teams").
            if (WordCount(x) <= 4 && !Question.IsMatch(x) && (screen.FocusedField is null || IsInFront(place, screen) || TakesTextAtOnce(place)) && InApp(place, words.AsWritten(x), enter, screen) is { } there) return there;
        }
        return null;
    }

    private static readonly Regex IntoIt = R("(?<=\\w),? (?:in|into|inside) (?:it|there)$");
    private static readonly Regex Thing = R("^(?:an?|the|this|that|it|some|my|your)\\b");
    private static readonly Regex Described = R("^(?:an?|some|me|about|something|down)\\b");

    private static bool IsText(string x) => !UnfinishedWords.All(x) && !WebWords.MoreToDo.IsMatch(x) && !x.StartsWith("and ", StringComparison.OrdinalIgnoreCase); // "find and replace"

    /// <summary>"Write a note about tomorrow" is for the model to write; "type a note" is typed as it is said.</summary>
    private static bool Verbatim(Match match)
    {
        var x = match.Groups["x"].Value;
        return IsText(x) && !(match.Groups["verb"].Value.StartsWith("write", StringComparison.OrdinalIgnoreCase) && (ChatPrompts.DescribesText(x) || Described.IsMatch(x)));
    }

    /// <summary>The words into the box of that name, when there is one on the screen.</summary>
    private static WebPlan? Into(string where, string x, bool enter, ScreenSnapshot screen)
    {
        if (Box(where, screen, out var named) is not { } steps) return null;
        if (named == SearchBoxSays && steps[0].Tool == SlmPlanner.FocusField) steps.Add(Press("ctrl+a")); // what was searched for before goes
        steps.Add(Text(x));
        if (enter) steps.Add(Press("enter"));
        return new WebPlan(steps, $"type “{SlmPlanner.Clip(x, 60)}” in {named}{(enter ? " and press Enter" : "")}") { Here = true };
    }

    private const string SearchBoxSays = "the search box";

    /// <summary>The steps that look something up with the window's own search box, or null when it has none.</summary>
    internal static List<PlannedStep>? LookUp(string x, ScreenSnapshot screen) => SearchBox(screen) is { } box ? [Cursor(box.Name), Press("ctrl+a"), Text(x)] : null;

    /// <summary>The steps that put the cursor into the box of that name (none when it is there), or null.</summary>
    private static List<PlannedStep>? Box(string where, ScreenSnapshot screen, out string named)
    {
        where = Article.Replace(where, "");
        var boxes = Boxes(screen);
        if (SearchBoxName.IsMatch(where) || where.Equals("search", StringComparison.OrdinalIgnoreCase))
        {
            named = SearchBoxSays;
            return SearchBox(screen) is { } box ? [Cursor(box.Name)] : NewTab.InBrowser(screen) ? [Press("ctrl+l")] : null;
        }
        if (AddressBarName.IsMatch(where))
        {
            named = "the address bar";
            return NewTab.InBrowser(screen) ? [Press("ctrl+l")] : null;
        }
        if (ThisBoxName.IsMatch(where))
        {
            named = "the box";
            return screen.FocusedField is not null ? [] : boxes.Count == 1 ? [Cursor(boxes[0].Name)] : null;
        }
        var bare = BoxNoun.Replace(where, "");
        var (said, noun) = (Parts(bare), bare.Length < where.Length);
        var called = boxes.Where(c => NameParts(c.Name) is var name && (name.SequenceEqual(said) || noun && Within(said, name))).ToList();
        if (called.Count == 0 && MessageBoxName.IsMatch(where)) called = [.. boxes.Where(c => NameParts(c.Name).Any(w => w is "message" or "reply" or "chat") && !NameParts(c.Name).Contains("search"))];
        named = $"“{(called.Count > 0 ? called[0].Name : where)}”";
        return called.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? [Cursor(called[0].Name)] : null;
    }

    private static readonly Regex GoToBox = R($"^(?:click(?: on| in| into)?|tap(?: on)?|select|choose|focus(?: on)?|go to|go into|move to|jump to|put (?:the )?cursor (?:in|into|on)|activate) (?<where>.{{2,40}})$");

    /// <summary>"Click on the search bar": the box, where the button beside it may have the better name. "The type column" is the head of a list.</summary>
    private static WebPlan? ToBox(string text, ScreenSnapshot screen)
    {
        if (GoToBox.Match(text) is not { Success: true } match) return null;
        var where = Article.Replace(match.Groups["where"].Value, "");
        if (where.EndsWith(" column", StringComparison.OrdinalIgnoreCase) || where.EndsWith(" line", StringComparison.OrdinalIgnoreCase)) return null;
        if (!SearchBoxName.IsMatch(where) && !AddressBarName.IsMatch(where) && !MessageBoxName.IsMatch(where) && !BoxNoun.IsMatch(where)) return null;
        return Box(where, screen, out var named) is { Count: > 0 } steps ? new WebPlan(steps, $"put the cursor in {named}") { Here = true } : null;
    }

    /// <summary>
    /// "Open notepad and type hello". Only into what takes words as soon as it is there: Notepad, a browser's new tab, or a window
    /// that is open already. Word starts with a page to choose a document from, and the model knows that.
    /// </summary>
    private WebPlan? InApp(string app, string x, bool enter, ScreenSnapshot screen)
    {
        var name = Article.Replace(app, "");
        x = IntoIt.Replace(x, ""); // "bring up notepad and write hello in it"
        List<PlannedStep> steps = [];
        string shown;
        if (NewTab.IsBrowser(name) || NewTab.IsAnyBrowser(name))
        {
            shown = NewTab.Browser(NewTab.IsBrowser(name) ? name : "", screen, installed);
            if (!NewTab.InBrowser(screen) || NewTab.IsBrowser(name) && !NewTab.InBrowser(screen, name)) steps.Add(Open(shown));
            steps.Add(Press("ctrl+t"));
        }
        else if (OpenWindowOf(name, screen) is { } window)
        {
            shown = window.App;
            if (!IsFront(window, screen)) steps.Add(To(window, screen));
        }
        else if (TakesTextAtOnce(name)) steps.Add(Open(shown = Name(name)));
        else return null;
        steps.Add(Text(x));
        if (enter) steps.Add(Press("enter"));
        return new WebPlan(steps, $"type “{SlmPlanner.Clip(x, 60)}” in {Capitals(shown)}") { Here = steps[0].Tool == SlmPlanner.TypeText };
    }

    private static readonly Regex PasteIn = R("^paste(?: (?:it|this|that|them|the (?:text|link|address|image|picture|copied text)|what i (?:just )?copied))? (?:in|into|to|onto|on) (?<app>.{2,40})$");

    /// <summary>"Paste it in Notepad": into the window that is open, or a new page of an app that begins with one.</summary>
    private WebPlan? PasteInApp(string text, ScreenSnapshot screen)
    {
        if (PasteIn.Match(text) is not { Success: true } match) return null;
        var name = Article.Replace(match.Groups["app"].Value, "");
        if (InAFolder.Match(name) is { Success: true } folder) return new WebPlan([Open(FolderName(folder.Groups["f"].Value)), Press("ctrl+v")], $"paste it in {FolderCalled(folder.Groups["f"].Value)}") { Final = true };
        var window = OpenWindowOf(name, screen);
        if (window is null && !TakesTextAtOnce(name)) return null;
        var shown = Capitals(window?.App ?? Name(name));
        return window is not null && IsFront(window, screen) ? new WebPlan([Press("ctrl+v")], $"paste it in {shown}") { Here = true }
            : new WebPlan([window is not null ? To(window, screen) : Open(Name(name)), Press("ctrl+v")], $"paste it in {shown}");
    }

    private static readonly Regex InAFolder = R("^(?<f>desktop|downloads?|documents?|pictures?|photos|music|videos)(?: (?:folder|directory|library))?$");

    private static string FolderName(string said) => TextNorm.Simplify(said) switch { "download" => "downloads", "document" => "documents", "picture" or "photos" => "pictures", var name => name };

    private static string FolderCalled(string said) => FolderName(said) is "desktop" ? "the Desktop folder" : $"your {Capitals(FolderName(said))} folder";

    private bool TakesTextAtOnce(string name) => Name(name) is "notepad" or "sticky notes";

    /// <summary>The window's own search box, not the browser's address bar.</summary>
    internal static ControlInfo? SearchBox(ScreenSnapshot screen) =>
        Boxes(screen).Where(c => NameParts(c.Name).Contains("search")).OrderBy(c => c.Name == screen.FocusedField?.Name ? 0 : 1).ThenBy(Top).FirstOrDefault();

    private static List<ControlInfo> Boxes(ScreenSnapshot screen) =>
        [.. screen.Controls.Where(c => SlmPlanner.TakesText(c) && c.Name.Trim().Length > 0 && !NameParts(c.Name).Any(w => w is "address" or "url"))];

    // ---- searching here ---------------------------------------------------------------------------------------

    private const string OfThis = "(?:the|this|that|my) (?:current |open |whole |entire )?";
    private const string Page = "(?:web ?page|page|document|doc|file|text|note|sheet|spreadsheet|pdf|article)";
    private const string TheWord = "(?:the (?:words?|name|phrase|text|term|(?<digits>numbers?)) )?";
    private static readonly Regex FindOnPage = R($"^(?:find|look for|search for|search|locate|look up) {TheWord}(?<x>.+) (?:on|in|within) {OfThis}{Page}$");
    private static readonly Regex SearchPage = R($"^(?:search|search in|search through|look through|look in|look on) {OfThis}{Page} for {TheWord}(?<x>.+)$");
    /// <summary>"Find budget", in a document: a word or two, and not a thing to look for elsewhere ("find a restaurant", "find my phone").</summary>
    private static readonly Regex FindHere = R($"^(?:find|locate) {TheWord}(?!(?:an?|some|any|my|me|out|your|the|all|it|this|that|these|those|someone|something|somebody|new|cheap|good|best|nearby|how|what|where|when|who|why) )(?<x>\\S+(?: \\S+){{0,2}})$");
    private static readonly Regex SearchPlace = R("^search(?: in| on| through)? (?:the |this |my |that )?(?<place>.{2,30}?) for (?<x>.+)$");
    /// <summary>What is searched with the window's own box: a page's, and in an app any list it has.</summary>
    private static readonly Regex OwnPlace = R("^(?:here|it|web ?site|web site|site|app|window|store|shop|channel|e-?mails?|mails?|mailbox|inbox|messages?|chats?|conversations?|contacts)$");
    private static readonly Regex OwnList = R("^(?:folder|directory|files|list|library|music|songs|settings|notes|documents|downloads|pictures|photos|videos)$");
    private static readonly Regex InFolder = R("^(?:find|look for|search for|search|locate) (?<x>.+) (?:in|inside) (?:this|the|that) (?:current )?(?:folder|directory)$");
    private static readonly Regex SearchFor = R("^(?:search for|search|look for|look up) (?<x>.+)$"), ForTheWeb = R("^(?:search|look up)\\b");
    /// <summary>"Find a hotel but have not chosen a city", "find total, then next match": somebody tells something, or wants more than that.</summary>
    private static readonly Regex OfSentence = R(",|\\b(?:and|but|then|because|i|i'm|we|they|have|has|had|was|were|before)\\b");

    /// <summary>"Find budget on this page", "search my mail for the invoice", "search bbc for elections" with a box called "Search BBC".</summary>
    private WebPlan? Searching(Spoken words, ScreenSnapshot screen)
    {
        var text = WithoutEnter(words.Text, out _);
        var process = NewTab.Process(screen).ToLowerInvariant();
        var here = Finds.Contains(process) && SearchBox(screen) is null ? FindHere.Match(text) : Match.Empty;
        if (here.Success && (!char.IsLetterOrDigit(here.Groups["x"].Value[0]) || IsApp(here.Groups["x"].Value, screen))) here = Match.Empty;
        if ((SearchPage.Match(text) is { Success: true } m ? m : FindOnPage.Match(text) is { Success: true } on ? on : here) is { Success: true } onPage)
        {
            var x = onPage.Groups["x"].Value;
            // Ctrl+F forwards the email in Outlook.
            if (!IsSearched(x) || process is "outlook" or "olk" || !NewTab.InBrowser(screen) && !Finds.Contains(process)) return null;
            List<PlannedStep> steps = [Press("ctrl+f"), Text(InDigits(x, onPage.Groups["digits"].Success) ?? words.AsWritten(x))];
            // Elsewhere the first place is shown while one types, and Enter goes on to the second.
            if (process == "notepad") steps.Add(Press("enter"));
            return new WebPlan(steps, $"find “{SlmPlanner.Clip(x, 60)}” here") { Here = true };
        }
        if (SearchBox(screen) is not { } box) return SearchFor.Match(text) is { Success: true } any && Finds.Contains(process) ? InText(any.Groups["x"].Value) : null;
        if (SlmPlanner.IsExplorer(screen.FocusedApp.Name) && InFolder.Match(text) is { Success: true } inFolder && IsSearched(inFolder.Groups["x"].Value)) return Search(box, words.AsWritten(inFolder.Groups["x"].Value), screen);
        if (SearchPlace.Match(text) is not { Success: true } match || !IsSearched(match.Groups["x"].Value)) return null;
        var place = match.Groups["place"].Value;
        return OwnPlace.IsMatch(place) || !NewTab.InBrowser(screen) && OwnList.IsMatch(place) || Within(Parts(place), Parts(box.Name)) ? Search(box, words.AsWritten(match.Groups["x"].Value), screen) : null;

        // "Search for budget", with a text in front: a word or two is looked for there, and more than that on the web. VS Code has its files for it.
        WebPlan? InText(string x)
        {
            if (!IsSearched(x) || WebWords.Elsewhere.IsMatch(x) || SearchAll.IsMatch(text) || OfSentence.IsMatch(x) || process == "windowsterminal" || NewTab.InTerminal(screen) && process != "code") return null;
            var shown = SlmPlanner.Clip(x, 60);
            if (process == "code") return new WebPlan([Press("ctrl+shift+f"), Text(words.AsWritten(x))], $"search all files for “{shown}”") { Here = true, Final = true };
            if (WordCount(x) > 2 || text.StartsWith("look up", StringComparison.OrdinalIgnoreCase)) return ForTheWeb.IsMatch(text) ? LooksUp(words.AsWritten(x), screen) : null;
            List<PlannedStep> steps = [Press("ctrl+f"), Text(InDigits(x, false) ?? words.AsWritten(x))];
            if (process == "notepad") steps.Add(Press("enter"));
            return new WebPlan(steps, $"find “{shown}” here") { Here = true };
        }
    }

    /// <summary>"Two thousand and twenty five" stands on a page as 2025; "one" may stand there as a word.</summary>
    private static string? InDigits(string x, bool isNumber)
    {
        var words = Parts(x);
        return NumberWords.Parse(words, 0) is { IsOrdinal: false, IsDecimal: false } n && n.End == words.Count && (isNumber || n.Value > 12) ? ((long)n.Value).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    /// <summary>"Search for the invoice", with a search box of its own in the window: File Explorer, Gmail, Outlook.</summary>
    private static readonly Regex AWord = R("^the (?:words?|phrase|text|term) (?=\\S)");
    /// <summary>"The email from City Bank": an inbox is searched for what tells it from the others.</summary>
    private static readonly Regex LetterBy = R("^(?:(?:the|my|an?|any|all|that) )*(?:(?:latest|last|newest|new|old) )?(?:e-?mails?|mails?|messages?)(?: (?:that|which) (?:came|is|was|are|were))? (?:from|by|about|regarding|called|titled) (?=\\S)");
    private static readonly Regex FindsLetter = R("^find (?:me )?(?<x>(?:(?:the|my|an?|any|all|that) )*(?:(?:latest|last|newest|new|old) )?(?:e-?mails?|mails?|messages?) .+)$");
    private static WebPlan? InSearchBox(Spoken words, ScreenSnapshot screen)
    {
        var text = WithoutEnter(words.Text, out _);
        if ((SearchFor.Match(text) is { Success: true } asked ? asked : IsMail(screen) ? FindsLetter.Match(text) : Match.Empty) is not { Success: true } match || SearchBox(screen) is not { } box) return null;
        var x = match.Groups["x"].Value;
        if (WebWords.Elsewhere.Match(x) is { Success: true, Index: > 0 } end) x = x[..end.Index]; // "in my inbox"
        x = LetterBy.Replace(AWord.Replace(x, ""), "");
        return IsSearched(x) ? Search(box, words.AsWritten(x), screen) : null;
    }

    private static bool IsSearched(string x) => IsText(x) && !WebWords.CutShort.IsMatch(x) && !WebWords.NoWords.IsMatch(x);

    private static WebPlan Search(ControlInfo box, string x, ScreenSnapshot screen)
    {
        List<PlannedStep> steps = [Cursor(box.Name), Press("ctrl+a"), Text(x)];
        // Where Enter opens the first of what is found, the words are enough.
        if (NewTab.EnterSearches.Contains(NewTab.Process(screen))) steps.Add(Press("enter"));
        return new WebPlan(steps, $"search here for “{SlmPlanner.Clip(x, 60)}”") { Here = true };
    }

    /// <summary>Apps in which Ctrl+F finds words in the text.</summary>
    private static readonly HashSet<string> Finds = new(StringComparer.Ordinal) { "notepad", "winword", "excel", "code", "acrobat", "acrord32", "notepad++", "devenv", "wordpad", "sumatrapdf", "windowsterminal", "powerpnt" };

    // ---- the windows of an app -------------------------------------------------------------------------------

    private static readonly Regex WindowOrder = R("^(?<verb>close down|close|quit|exit|shut down|shut|kill|end|terminate|minimi[sz]e|hide|maximi[sz]e|restore|unminimi[sz]e)(?: out of)? (?:the |my |this |that )?(?<app>.{2,40}?)(?: (?:app|application|program|window|browser|completely|down))*$");
    private static readonly Regex CloseTab = R("^(?:close|shut) (?:the |my |this |that )?(?<x>.{2,40}?)(?: (?:tab|page|website|web site|site))?$");
    /// <summary>Words that say what kind of thing is meant and not which one.</summary>
    private static readonly HashSet<string> NoNames = new(StringComparer.Ordinal)
    {
        "tab", "tabs", "page", "pages", "window", "windows", "app", "apps", "file", "files", "document", "folder", "program", "browser", "the", "a", "this", "that", "it", "its", "these", "those", "everything", "all", "any", "every",
        "one", "ones", "current", "active", "other", "others", "next", "previous", "last", "new", "open", "menu", "panel", "sidebar", "popup", "pop", "up", "down", "dialog", "box", "message", "email", "mail", "notification", "notifications",
        "list", "numbers", "ribbon", "toolbar", "bar", "ad", "video", "chat", "call", "meeting", "search", "side", "left", "right", "computer", "pc", "laptop", "system", "google", "and",
    };

    private static readonly Regex OfThisKind = R("\\b(?:this|that) ");

    private WebPlan? AppWindow(string text, ScreenSnapshot screen)
    {
        if (WindowOrder.Match(text) is not { Success: true } match) return null;
        var (verb, name) = (match.Groups["verb"].Value.ToLowerInvariant(), match.Groups["app"].Value);
        var action = verb.StartsWith("mini", StringComparison.Ordinal) || verb == "hide" ? "minimize" : verb.StartsWith("maxi", StringComparison.Ordinal) ? "maximize"
            : verb.StartsWith("restore", StringComparison.Ordinal) || verb.StartsWith("unmini", StringComparison.Ordinal) ? "restore" : "close";
        if ((OpenWindowOf(name, screen) ?? Titled(name, screen)) is { } window)
        {
            var front = IsFront(window, screen);
            if (window.Minimized == true && !front && action == "minimize") return new WebPlan([], $"minimize {window.App}") { Nothing = $"{window.App} is minimized already", Already = true };
            List<PlannedStep> steps = front ? [] : [To(window, screen)];
            // A minimised window is back as soon as it is in front.
            if (front || action != "restore" || window.Minimized != true) steps.Add(new(SlmPlanner.Window, new JsonObject { ["action"] = action }));
            return new WebPlan(steps, $"{action} {window.App}") { Here = front, Final = true };
        }
        if (action == "close" && Tab(text, screen) is { } tab) return tab;
        // "Close this mail": the one that is open, and not the app of that name.
        if (OfThisKind.IsMatch(text) && Parts(name).All(NoNames.Contains)) return null;
        // "Close Spotify" must not end in the model opening it.
        return (screen.OpenWindows ?? []).Count > 0 && IsApp(name, screen) ? new WebPlan([], $"{action} {name}") { Nothing = $"{Capitals(name)} is not open" } : null;
    }

    private const string Changes = "(?: (?:it|this|that|anything|(?:the |my |any |all )?(?:changes?|file|document|work)))?";
    private static readonly Regex WithoutSaving = R($"^(?:(?<close>(?:close|quit|exit|leave|shut|end)(?: .{{1,40}}?)??)(?:,? (?:and|but))? (?:without (?:saving|save)|(?:do not|don't|dont) save|discard){Changes}|(?:do not|don't|dont) save{Changes}|(?:discard|throw away) (?:(?:the|my|all|all the|all my) )?changes)$");
    private static readonly Regex ThisOne = R("^(?:close|quit|exit|leave|shut|end)(?: (?:it|this|that|down|(?:the |this |my )?(?:window|file|document|doc|app|note|program|presentation|sheet|workbook)))*$");
    private static readonly string[] NotSavedNames = ["don't save", "do not save", "don't save changes", "discard", "discard changes"];

    /// <summary>
    /// 29 Dec 2026: "close without saving", "close word and don't save": closes it, and presses "Don't save" when it is asked, which not
    /// every app does. Where the question is on the screen already, that button. One yes covers both (Block 9).
    /// </summary>
    private WebPlan? Unsaved(string text, ScreenSnapshot screen)
    {
        if (WithoutSaving.Match(text) is not { Success: true } match) return null;
        var close = match.Groups["close"].Value;
        var thisOne = close.Length == 0 || ThisOne.IsMatch(close);
        if ((thisOne || WindowOrder.Match(close) is { Success: true } named && IsInFront(named.Groups["app"].Value, screen)) && NotSaved(screen) is { } button)
            return new WebPlan([Click(button.Name)], $"close it without saving (“{button.Name}”)") { Here = true, Final = true };
        // A page that is closed asks in its own words, if at all.
        if (close.Length == 0 || thisOne && (OnDesktop(screen) || NewTab.InBrowser(screen))) return null;
        var plan = thisOne ? new WebPlan([new(SlmPlanner.Window, new JsonObject { ["action"] = "close" })], $"close {screen.FocusedApp.Name}") { Here = true } : AppWindow(close, screen);
        return plan is not { Steps: [.., { Tool: SlmPlanner.Window }] steps } ? plan
            : plan with { Steps = [.. steps, new(SlmPlanner.Click, new JsonObject { ["name"] = NotSavedNames[0], [SlmEscalation.IfThereArg] = true })], Says = plan.Says + " without saving", Final = true };
    }

    /// <summary>The button that throws the changes away, in a window that asks about them; "No" in an old one.</summary>
    private static ControlInfo? NotSaved(ScreenSnapshot screen) =>
        Exact("cancel", screen, "button") is null ? null
        : NotSavedNames.Select(n => Exact(n, screen, "button")).FirstOrDefault(c => c is not null)
            ?? (Exact("yes", screen, "button") is not null && screen.Controls.Any(c => NameParts(c.Name).Contains("save")) ? Exact("no", screen, "button") : null);

    /// <summary>"Close the gmail tab", "close youtube": a page of a browser, by its title. Ctrl+W asks first.</summary>
    private static WebPlan? Tab(string text, ScreenSnapshot screen)
    {
        if (CloseTab.Match(text) is not { Success: true } match) return null;
        var said = Parts(match.Groups["x"].Value);
        if (said.All(NoNames.Contains) || said.Any(NumberWords.IsNumberWord)) return null;
        var (close, says) = (Press("ctrl+w"), $"close the {match.Groups["x"].Value} tab");
        if (NewTab.InBrowser(screen))
        {
            if (Within(said, Parts(screen.FocusedApp.WindowTitle))) return new WebPlan([close], says) { Here = true, Final = true };
            var tabs = screen.Controls.Where(c => c.ControlType == "TabItem" && c.Enabled && Within(said, NameParts(c.Name))).ToList();
            if (tabs.Count > 0) return tabs.Count == 1 ? new WebPlan([Click(tabs[0].Name), close], says) { Here = true, Final = true } : null;
        }
        return (screen.OpenWindows ?? []).Where(w => NewTab.IsBrowser(w.App) && !IsFront(w, screen) && Within(said, Parts(w.Title))).ToList() is [var behind] ? new WebPlan([To(behind, screen), close], says) { Final = true } : null;
    }

    /// <summary>The open window of the app that is called this: the one in front, or else the one used last.</summary>
    private OpenWindow? OpenWindowOf(string name, ScreenSnapshot screen)
    {
        var said = Name(name);
        if (said.Length < 2 || !NewTab.IsAnyBrowser(said) && Parts(said).All(NoNames.Contains)) return null;
        var any = NewTab.IsAnyBrowser(said);
        var open = (screen.OpenWindows ?? []).Where(w => any ? NewTab.IsBrowser(w.App) : IsCalled(w.App, said)).ToList();
        return open.FirstOrDefault(w => IsFront(w, screen)) ?? open.OrderBy(w => w.Recent ?? int.MaxValue).FirstOrDefault();
    }

    /// <summary>"Close the quarterly report": the one window with these words in its title. A browser's title is that of a page (<see cref="Tab"/>).</summary>
    private static OpenWindow? Titled(string name, ScreenSnapshot screen)
    {
        var said = Parts(name);
        if (name.Length < 4 || said.Any(w => w.Length > 2 && NoNames.Contains(w)) && said.Count < 2) return null;
        return (screen.OpenWindows ?? []).Where(w => !NewTab.IsBrowser(w.App) && Within(said, Parts(w.Title))).ToList() is [var only] ? only : null;
    }

    /// <summary>"Chrome" is Google Chrome and "power point" PowerPoint; "microsoft" is none of Microsoft's apps.</summary>
    private static bool IsCalled(string app, string said)
    {
        var words = Parts(app);
        var squashed = said.Replace(" ", "", StringComparison.Ordinal);
        return Enumerable.Range(0, words.Count).Any(from => string.Concat(words.Skip(from)) == squashed)
            || said.Contains(' ') && string.Join(' ', words).StartsWith(said + " ", StringComparison.Ordinal);
    }

    private static bool IsFront(OpenWindow window, ScreenSnapshot screen) =>
        !OnDesktop(screen) && screen.OpenWindows is [var first, ..] && ReferenceEquals(first, window) && first.App == screen.FocusedApp.Name;

    private bool IsInFront(string name, ScreenSnapshot screen) => OpenWindowOf(name, screen) is { } window && IsFront(window, screen);

    private bool IsApp(string name, ScreenSnapshot screen) =>
        Name(name) is { Length: > 1 } said && (apps.Contains(said) || installed.Contains(said) || NewTab.IsAnyBrowser(said) || OpenWindowOf(name, screen) is not null);

    /// <summary>The app's name as the lists have it: "the vs code app" is visual studio code.</summary>
    private string Name(string name)
    {
        var said = TextNorm.Simplify(Article.Replace(name, ""));
        return aliases.TryGetValue(said, out var app) ? TextNorm.Simplify(app) : said is "explorer" or "file manager" ? "file explorer" : said;
    }

    /// <summary>The desktop itself has the keyboard: no window is in front.</summary>
    internal static bool OnDesktop(ScreenSnapshot screen) =>
        NewTab.Process(screen).Equals("explorer", StringComparison.OrdinalIgnoreCase) && screen.FocusedApp.WindowTitle is "Program Manager" or "";

    // ---- keys ----------------------------------------------------------------------------------------------------

    private const string Little = "(?<much>(?: (?:a (?:little|bit|lot)(?: more)?|more|some more|again|slightly|further))?)";
    private const string BitMore = "(?: (?:a (?:little |tiny )?(?:bit|little|lot)|much|slightly|even))?";
    private const string OnPage = "(?: (?:on|of|in) (?:the|this|my) (?:page|website|site|document|file|text|note|window|screen|picture|photo|image|pdf))?";
    private const string Times = "(?: (?<n>once|twice|thrice|\\w+ times?|\\w+ more times?))?";
    private const string OneOf = "(?:the|this|the current|this whole|the whole|the entire)";
    private const string Side = "(?<side>left|right)(?:[- ]hand)?(?: (?:side|half|edge))?(?: of (?:the|my) (?:screen|display|monitor))?";
    private const string ThisWindow = "(?:it|this|that|(?:the|this|that|my)(?: current)? (?:window|app|one))";

    private static readonly Regex ZoomIn = R($"^(?:zoom in|zoom into {OneOf} page|make {OneOf} (?:page|website|site|web page|screen){BitMore} (?:bigger|larger)|increase the zoom|zoom level up)(?: on (?:this|it))?{Little}{Times}{OnPage}$");
    private static readonly Regex ZoomOut = R($"^(?:zoom out|zoom back out|make {OneOf} (?:page|website|site|web page|screen){BitMore} smaller|decrease the zoom|reduce the zoom)(?: on (?:this|it))?{Little}{Times}{OnPage}$");
    private static readonly Regex ZoomReset = R("^(?:reset (?:the )?zoom(?: level)?|(?:zoom|go) (?:back )?to (?:the )?(?:normal|default|original|hundred percent|one hundred percent|100 percent|100%)(?: (?:zoom|size))?|(?:normal|default) zoom)$");
    private static readonly Regex Bigger = R($"^make (?:it|this|that|everything|things) (?:(?<much>a (?:little )?bit|a little|a lot|much|slightly|way|even) )?(?<way>bigger|larger|smaller){Little}$");
    private static readonly Regex TextBigger = R($"^(?:(?:make|turn|get) (?:the |this |my )?(?:text|font|letters?|writing|words?|heading|title)(?: size)?{OnPage}{BitMore} (?:bigger|larger)|(?:increase|enlarge|bump up) (?:the |this )?(?:text|font)(?: size)?|(?:bigger|larger) (?:text|font)){Little}{OnPage}$");
    private static readonly Regex TextSmaller = R($"^(?:(?:make|turn|get) (?:the |this |my )?(?:text|font|letters?|writing|words?|heading|title)(?: size)?{OnPage}{BitMore} smaller|(?:decrease|reduce|shrink) (?:the |this )?(?:text|font)(?: size)?|smaller (?:text|font)){Little}{OnPage}$");

    private static readonly Regex History = R("^(?:(?:open|open up|show|show me|go to|check|see|view|bring up) )?(?:the |my )?(?<b>browser |browsing |browser's |web |chrome |search )?history(?: page)?$");
    private static readonly Regex Bookmarks = R("^(?:open|open up|show|show me|go to|see|view|bring up) (?:the |my |all my )?(?:bookmarks|favou?rites|bookmark manager)(?: page| manager)?$");
    private static readonly Regex BrowserDownloads = R("^(?:(?:open|show|show me|go to|see|view) )?(?:the |my )?(?:browser |chrome |edge )?downloads? (?:page|list)$");
    private static readonly Regex CopyAddress = R("^(?:copy|get) (?:the |this )?(?:(?:web ?site |web |page )?(?:address|url|u r l)|link)(?<of> (?:of|to|for) (?:this|the) (?:web ?page|page|web ?site|site|tab|video|article|story))?$|^copy (?:this|the) (?:web ?page|page|web ?site|site|tab|video|article)(?:'s|s)? (?<of>address|url|link)$");
    private static readonly Regex LastTab = R("^(?:(?:go|move|switch|jump|change|skip)(?: over)? to )?(?:the )?(?:very )?last tab$");

    private const string Moving = "(?:(?:scroll|go|jump|move|get|skip|take me|bring me)(?: all the way)?(?: right)?(?: back)?(?: up| down)?(?: all the way)? to)";
    private static readonly Regex ToEdge = R($"^(?:(?:{Moving}|back to) (?:(?:the )?(?:very )?(?<edge>top|bottom|beginning|end)|the (?:very )?(?<edge>start)|(?<edge>start)(?= of ))(?: of (?:the|this|my) (?:page|web ?page|website|site|document|doc|file|list|chat|conversation|screen|article|text|note|email|mail|results))?|scroll (?:back )?(?<edge>up|down) (?:all the way|to the end|completely)|(?:all the way|scroll all the way) (?<edge>up|down))$");
    private static readonly Regex LineEdge = R("^(?:(?:go|move|jump|put|get|skip)(?: the cursor)?(?: back)? (?:to|at) )?(?:the )?(?:very )?(?<edge>start|beginning|front|end) of (?:the|this|that) (?:current )?line$");
    private static readonly Regex MoveCursor = R("^(?:(?:move|go|bring|take)(?<cursor> the cursor| cursor| the caret)?|(?<cursor>cursor))(?: (?<n>\\w+) (?<unit>lines?|rows?|words?|characters?|letters?|spaces?|cells?|pages?))? (?<way>up|down|left|right|back|forward|backwards?|forwards?)(?: (?:by )?(?:(?<n>\\w+) )?(?<unit>lines?|rows?|words?|characters?|letters?|spaces?|cells?|pages?|times))?$");
    private static readonly Regex SelectUnit = R($"^(?:select|highlight|mark) (?:(?<which>the last|the previous|the next|last|previous|next) |{OneOf} )(?<unit>line|word|paragraph)$");
    private static readonly Regex SelectAll = R("^(?:select|highlight|mark) (?:everything|all (?:of )?(?:it|this|that|(?:the |my )?(?:text|files?|folders?|items?|e?mails?|messages?|words?|contents?|photos|pictures|images|rows))|(?:the|this) (?:whole|entire) (?:document|page|text|note|file|thing|sheet))(?: (?:here|on this page|in (?:this|the) (?:folder|document|page|file|note|window)))?$");
    private static readonly Regex CopyAll = R("^copy (?:everything|all (?:of )?(?:it|this|that|(?:the |my )?(?:text|words?|contents?))|(?:the|this) (?:whole|entire) (?:document|page|text|note|file|thing))(?: (?:here|on this page|in (?:this|the) (?:document|page|file|note|window)))?$");
    private static readonly Regex SaveAs = R("^(?:save (?:this |it |the (?:file|document) )?as(?: an?)?(?: (?:new|different|another|separate))*(?: (?:file|document|copy|name))?|save (?:a|another|a new) copy(?: of (?:this|it|the (?:file|document)))?|save (?:this|it) (?:under|with) (?:a )?(?:new|different|another) name)$");

    private static readonly Regex Snap = R($"^(?:(?<snap>snap|dock|pin|tile)(?: {ThisWindow})?(?: over)?(?: (?:to|on|on to|onto|at|in))?|(?:move|put|place|push|send|shift|drag|set|stick|arrange) (?<it>{ThisWindow})(?: over)? (?:to|on|on to|onto|at|in))(?: the| my)? {Side}$");
    private static readonly Regex OtherScreen = R($"^(?:move|put|send|push|shift|throw|take) {ThisWindow}(?: over)? (?:to|on|onto|on to) (?:the |my )?(?<which>other|second|next|left|right|external|big) (?:screen|monitor|display)$");
    private static readonly Regex AllWindows = R("^(?:(?:show|show me|see|view|display|list|let me see)(?: all)?(?: of)?(?: the| my)?(?: open| running)? windows(?: (?:that are |which are |i have )?(?:open|running))?|(?:show|show me|see|view|display|list|let me see)(?: all)?(?: of)?(?: the| my)? (?:open|running) (?:apps|applications)|(?:switch between|flip through) (?:the |my )?(?:open )?(?:windows|apps))$");
    private static readonly Regex LastWindow = R("^(?:(?:go|switch|change|flip|jump|get|take me)(?: back)?(?: over)? to (?:the |my )?(?:last|previous|other|earlier) (?:window|app|application|program|one)(?: i (?:was (?:in|on|using)|had open|used))?|(?:the )?(?:previous|last) (?:window|app)|(?:switch|change) (?:windows?|apps?)|switch back|go back to (?:what i was doing|where i was))$");
    private static readonly Regex PlayMusic = R("^(?:play|start) (?:some |my |the )?(?:music|songs)$");
    private static readonly Regex Updates = R("^(?:check for|look for|search for|install)(?: any| the| new| latest)* (?:windows )?updates?$");
    private static readonly Regex NewMail = R("^(?:(?:write|compose|start|create|draft|make|begin|open)(?: me)? (?:an? )?(?:new |blank |fresh )?(?:e-?mail|mail)|send (?:an?|a new) (?:new )?(?:e-?mail|mail)|(?:write|compose|start|create|draft|make|begin|open) (?:an? )?new message|new (?:e-?mail|mail|message)|compose)$");

    private WebPlan? Keys(string text, ScreenSnapshot screen)
    {
        var process = NewTab.Process(screen).ToLowerInvariant();
        var browser = NewTab.InBrowser(screen);
        Match match;
        if ((match = ZoomIn.Match(text)).Success) return Zoom(match, "Zoom in", "ctrl+plus", "ctrl+page_up", "zoom in");
        if ((match = ZoomOut.Match(text)).Success) return Zoom(match, "Zoom out", "ctrl+minus", "ctrl+page_down", "zoom out");
        if (ZoomReset.IsMatch(text)) return browser || Zooms.Contains(process) ? Do("back to the normal size", "ctrl+0") : null;
        if ((match = Bigger.Match(text)).Success) return !browser ? null : match.Groups["way"].Value.Equals("smaller", StringComparison.OrdinalIgnoreCase) ? Zoom(match, null, "ctrl+minus", null, "zoom out") : Zoom(match, null, "ctrl+plus", null, "zoom in");
        // Windows' settings have a page for it.
        if (InSettings(screen) && (TextBigger.IsMatch(text) || TextSmaller.IsMatch(text))) return PageOfSettings("text size");
        // In Word the letters themselves get bigger, with its own button.
        if ((match = TextBigger.Match(text)).Success) return browser || Zooms.Contains(process) ? Zoom(match, null, "ctrl+plus", null, "make the text bigger") : Exact("increase font size", screen) is { } grow ? Opens(grow) with { Says = "make the letters bigger" } : null;
        if ((match = TextSmaller.Match(text)).Success) return browser || Zooms.Contains(process) ? Zoom(match, null, "ctrl+minus", null, "make the text smaller") : Exact("decrease font size", screen) is { } less ? Opens(less) with { Says = "make the letters smaller" } : null;

        if ((match = History.Match(text)).Success && (browser || match.Groups["b"].Success)) return !match.Groups["b"].Success && Exact("history", screen) is { } own ? Opens(own) : InBrowser("open the history", "ctrl+h");
        if (browser && Bookmarks.IsMatch(text)) return Exact("bookmarks", screen) is { } saved ? Opens(saved) : Do("open the bookmarks", "ctrl+shift+o");
        if (browser && BrowserDownloads.IsMatch(text)) return Do("open the browser's downloads", "ctrl+j");
        if (browser && LastTab.IsMatch(text)) return Do("go to the last tab", "ctrl+9");
        if (browser && (match = CopyAddress.Match(text)).Success) return !match.Groups["of"].Success && Exact("copy link", screen) is { } link ? Opens(link) : Do("copy the address of this page", "ctrl+l", "ctrl+c");

        if ((match = ToEdge.Match(text)).Success) return Edge(match, screen);
        if ((match = LineEdge.Match(text)).Success && screen.FocusedField is not null) return Do($"go to the {match.Groups["edge"].Value} of the line", match.Groups["edge"].Value.Equals("end", StringComparison.OrdinalIgnoreCase) ? "end" : "home");
        if ((match = MoveCursor.Match(text)).Success && Move(match, screen) is { } moved) return moved;
        if ((match = SelectUnit.Match(text)).Success && screen.FocusedField is not null && Select(match) is { } selected) return selected;
        if (SelectAll.IsMatch(text)) return Do("select everything", "ctrl+a");
        if (CopyAll.IsMatch(text)) return Do("copy everything", NewTab.CopyKeys(screen) is "ctrl+c" ? "ctrl+a" : "ctrl+shift+a", NewTab.CopyKeys(screen));
        if (SaveAs.IsMatch(text) && (F12Saves.Contains(process) ? "f12" : ShiftSaves.Contains(process) ? "ctrl+shift+s" : null) is { } saves) return Do("save this as another file", saves);

        // "Move it to the left" may be about what is in the window.
        if ((match = Snap.Match(text)).Success && (match.Groups["snap"].Success || match.Groups["it"].Value.Contains(' ') || SaysSide.IsMatch(text))) return Do($"put this window on the {match.Groups["side"].Value}", $"win+{match.Groups["side"].Value.ToLowerInvariant()}");
        if ((match = OtherScreen.Match(text)).Success) return Do("move this window to the other screen", $"shift+win+{(match.Groups["which"].Value.Equals("left", StringComparison.OrdinalIgnoreCase) ? "left" : "right")}");
        if (AllWindows.IsMatch(text)) return Do("show all windows", "win+tab") with { Here = false };
        if (LastWindow.IsMatch(text)) return Before(screen);
        if (PlayMusic.IsMatch(text)) return new WebPlan([new(SlmPlanner.SystemSet, new JsonObject { ["property"] = "media", ["value"] = "play_pause" })], "play the music");
        if (Updates.IsMatch(text)) return ((string[])["Check for updates", "Check for update"]).Select(n => Exact(n, screen)).FirstOrDefault(c => c is not null) is { } button ? Opens(button) : new WebPlan([new(SlmPlanner.Open, new JsonObject { ["target"] = "windows update" })], "open Windows Update");
        if (NewMail.IsMatch(text) && ((string[])["Compose", "New mail", "New email", "New message"]).Select(n => Exact(n, screen)).FirstOrDefault(c => c is not null) is { } compose) return new WebPlan([Click(compose.Name)], "start a new email") { Here = true };
        return null;

        // Word's and Excel's own button; Paint has other keys for it.
        WebPlan? Zoom(Match how, string? button, string keys, string? paint, string says)
        {
            var times = how.Groups["much"].Captures.Any(c => c.Value.Contains("lot", StringComparison.OrdinalIgnoreCase) || c.Value.Equals("much", StringComparison.OrdinalIgnoreCase)) ? 3 : Count(how);
            return !browser && button is not null && screen.Controls.FirstOrDefault(c => c.Enabled && c.Patterns.Contains(ControlPattern.Invoke) && NameParts(c.Name).SequenceEqual(Parts(button))) is { } named ? new WebPlan([Click(named.Name)], says) { Here = true }
                : process == "mspaint" ? paint is null ? null : new WebPlan([Press(paint, times)], says) { Here = true }
                : browser || Zooms.Contains(process) ? new WebPlan([Press(keys, times)], says) { Here = true } : null;
        }

        WebPlan InBrowser(string says, string keys) => browser ? Do(says, keys)
            : new([Open(NewTab.Browser(text, screen, installed)), Press(keys)], says);
    }

    private static readonly Regex SaysSide = R("\\b(?:side|half|edge|screen|display|monitor)\\b");

    private static WebPlan Do(string says, params string[] keys) => new([.. keys.Select(k => Press(k))], says) { Here = true };

    /// <summary>Apps in which Ctrl and plus make everything bigger, as in a browser.</summary>
    private static readonly HashSet<string> Zooms = new(StringComparer.Ordinal) { "notepad", "code", "windowsterminal", "acrobat", "acrord32", "photos", "notepad++", "sumatrapdf", "whatsapp", "slack", "discord", "ms-teams", "claude" };
    private static readonly HashSet<string> F12Saves = new(StringComparer.Ordinal) { "winword", "excel", "powerpnt", "mspaint" };
    private static readonly HashSet<string> ShiftSaves = new(StringComparer.Ordinal) { "notepad", "code", "photoshop", "acrobat" };
    /// <summary>Windows that are a text from top to bottom: "go to the top" moves the cursor there.</summary>
    private static readonly HashSet<string> Editors = new(StringComparer.OrdinalIgnoreCase) { "notepad", "winword", "code", "notepad++", "devenv", "wordpad" };

    private static WebPlan Edge(Match match, ScreenSnapshot screen)
    {
        var up = match.Groups["edge"].Value.ToLowerInvariant() is "top" or "start" or "beginning" or "up";
        // "Scroll" only looks; "go to the end of the document" goes there to write.
        var inText = screen.FocusedField is not null && Editors.Contains(NewTab.Process(screen)) && !match.Value.Contains("scroll", StringComparison.OrdinalIgnoreCase);
        return new WebPlan([inText ? Press(up ? "ctrl+home" : "ctrl+end") : new PlannedStep(SlmPlanner.Scroll, new JsonObject { ["direction"] = up ? "up" : "down", [SlmPlanner.ToEndArg] = true })], $"go to the {(up ? "top" : "bottom")}") { Here = true };
    }

    /// <summary>"Move down two lines": the cursor, where there is one, or else what is shown.</summary>
    private static WebPlan? Move(Match match, ScreenSnapshot screen)
    {
        var way = match.Groups["way"].Value.ToLowerInvariant() switch { "up" => "up", "down" => "down", "left" or "back" or "backward" or "backwards" => "left", _ => "right" };
        var unit = match.Groups["unit"].Value.ToLowerInvariant().TrimEnd('s');
        var (cursor, said) = (match.Groups["cursor"].Success, match.Groups["n"].Value);
        if (!cursor && unit.Length == 0) return null; // "go back", "go down"
        if ((said.Length == 0 ? 1 : Amount(said)) is not { } n || n is < 1 or > 50) return null;
        var sideways = way is "left" or "right";
        if (sideways && unit is "line" or "row" or "page" || !sideways && unit is "word" or "character" or "letter" or "space") return null;
        if (screen.FocusedField is null || !cursor && NewTab.InBrowser(screen) && unit is "line" or "page")
        {
            if (sideways || cursor) return null;
            return unit == "page" ? new WebPlan([Press($"page_{way}", n)], $"page {way}") { Here = true }
                : new WebPlan([new PlannedStep(SlmPlanner.Scroll, new JsonObject { ["direction"] = way, ["amount"] = n })], $"scroll {way} {n}") { Here = true };
        }
        var many = unit.Length == 0 || unit == "time" ? n == 1 ? "" : $" {n} times" : n == 1 ? $" one {unit}" : $" {n} {unit}s";
        return new WebPlan([Press(unit switch { "word" => $"ctrl+{way}", "page" => $"page_{way}", _ => way }, n)], $"move the cursor {way}{many}") { Here = true };
    }

    /// <summary>Word by word and paragraph by paragraph the way to select is from its end back to its start: that is right from its first letter too.</summary>
    private static WebPlan? Select(Match match)
    {
        var (which, unit) = (match.Groups["which"].Value.ToLowerInvariant(), match.Groups["unit"].Value.ToLowerInvariant());
        string[]? keys = (unit, which.Contains("next", StringComparison.Ordinal) ? "next" : which.Length > 0 ? "last" : "") switch
        {
            ("line", "") => ["home", "shift+end"],
            ("word", "") => ["ctrl+right", "ctrl+shift+left"],
            ("word", "last") => ["ctrl+shift+left"],
            ("word", "next") => ["ctrl+shift+right"],
            ("paragraph", "") => ["ctrl+down", "ctrl+shift+up"],
            _ => null,
        };
        return keys is null ? null : Do($"select {match.Value[(match.Value.IndexOf(' ') + 1)..]}", keys);
    }

    /// <summary>The window used before the one in front, by its title; when it is not known, Alt+Tab.</summary>
    private static WebPlan Before(ScreenSnapshot screen) =>
        (screen.OpenWindows ?? []).Where(w => w.Recent is not null && !IsFront(w, screen)).OrderBy(w => w.Recent).FirstOrDefault() is { } last
            ? new WebPlan([To(last, screen)], $"go back to {last.App}")
            : new WebPlan([Press("alt+tab")], "go to the last window");

    // ---- files and folders ------------------------------------------------------------------------------------------

    private const string KnownPlace = "(?:(?:the|my) (?<place>desktop|downloads?|documents?|pictures?|music|videos)(?: folder)?|(?<place>desktop|downloads?|documents?|pictures?|music|videos) folder)";
    private static readonly Regex NewFolder = R($"^(?:(?:create|make|add|start|open)(?: me)? )?(?:an? |another )?(?:(?:new|empty) )?(?:folder|directory)(?: (?:here|in here|in this folder|(?:on|in|inside|into) {KnownPlace}))?(?: (?:called|named|call|name|with the name|and (?:call|name) it) (?<name>.{{1,60}}?))?(?: (?:on|in|inside|into) {KnownPlace})?$");
    private static readonly Regex MakesFolder = R("^(?:create|make|add)\\b|\\bnew\\b");
    private static readonly Regex Rename = R("^rename (?:the |my )?(?<a>.{1,60}?)(?: (?:file|folder|document))?(?: (?:to|as) (?<b>.{1,60}))?$");
    private static readonly Regex CopyFile = R("^(?<verb>copy|cut) (?:the |my )?(?<a>.{1,60}?) (?:file|folder|document)$");
    private static readonly Regex SelectFile = R("^(?:select|highlight|mark) (?:the |my )?(?<a>.{1,60}?)(?: (?:file|folder|document))?$");
    private static readonly Regex Selected = R("^(?:this|it|that|the selected|selected)(?: one)?$");

    private static WebPlan? Files(Spoken words, ScreenSnapshot screen)
    {
        var text = words.Text;
        if (WebWords.GoesOn(text)) return null; // "a folder called projects and open it"
        if (NewFolder.Match(text) is { Success: true } made && MakesFolder.IsMatch(text) && (made.Groups["place"].Success || NewTab.Process(screen).Equals("explorer", StringComparison.OrdinalIgnoreCase)))
        {
            // "On the desktop", "in my documents": that folder is opened for it, unless it is in front.
            var place = made.Groups["place"].Success ? made.Groups["place"].Value.ToLowerInvariant() switch { "download" => "downloads", "document" => "documents", "picture" => "pictures", var p => p } : null;
            var there = place is null || place == "desktop" && OnDesktop(screen) || SlmPlanner.IsExplorer(screen.FocusedApp.Name) && Parts(screen.FocusedApp.WindowTitle).FirstOrDefault() == place;
            List<PlannedStep> steps = there ? [Press("ctrl+shift+n")] : [Open(place!), Press("ctrl+shift+n")];
            var name = made.Groups["name"].Success ? words.AsWritten(made.Groups["name"].Value) : null;
            if (name is not null) steps.AddRange([Text(name), Press("enter")]);
            return new WebPlan(steps, (name is null ? "make a new folder" : $"make a new folder called “{name}”") + (there ? "" : place == "desktop" ? " on the desktop" : $" in your {Capitals(place!)} folder")) { Here = there, Final = true };
        }
        if (!NewTab.Process(screen).Equals("explorer", StringComparison.OrdinalIgnoreCase)) return null;
        if (Rename.Match(text) is { Success: true } renamed)
        {
            var from = renamed.Groups["a"].Value;
            var to = renamed.Groups["b"].Success ? words.AsWritten(renamed.Groups["b"].Value) : null;
            var file = FileCalled(from, screen);
            if (file is null && !Selected.IsMatch(from)) return null;
            if (file is not null && to is not null)
                return new WebPlan(SlmPlanner.Expand(new PlannedStep(SlmPlanner.Files, new JsonObject { ["action"] = "rename", ["name"] = file.Name, ["to"] = to })), $"rename “{file.Name}” to “{to}”") { Here = true, Final = true };
            List<PlannedStep> steps = file is null ? [Press("f2")] : [Pick(file.Name), Press("f2")];
            if (to is not null) steps.AddRange([Text(to), Press("enter")]);
            return new WebPlan(steps, $"rename {(file is null ? "this" : $"“{file.Name}”")}{(to is null ? "" : $" to “{to}”")}") { Here = true, Final = true };
        }
        if (CopyFile.Match(text) is { Success: true } copied && FileCalled(copied.Groups["a"].Value, screen) is { } one)
            return new WebPlan([Pick(one.Name), Press(copied.Groups["verb"].Value.Equals("cut", StringComparison.OrdinalIgnoreCase) ? "ctrl+x" : "ctrl+c")], $"{copied.Groups["verb"].Value.ToLowerInvariant()} “{one.Name}”") { Here = true, Final = true };
        if (SelectFile.Match(text) is { Success: true } picked && FileCalled(picked.Groups["a"].Value, screen) is { } chosen)
            return new WebPlan([Pick(chosen.Name)], $"select “{chosen.Name}”") { Here = true };
        return null;
    }

    /// <summary>The one file or folder in the list that is called this, with or without its extension.</summary>
    private static ControlInfo? FileCalled(string name, ScreenSnapshot screen)
    {
        var said = Parts(Prepared(name));
        var files = screen.Controls.Where(c => c.Enabled && c.ControlType is "ListItem" or "DataItem").ToList();
        var exact = files.Where(c => PreparedParts.Of(c.Name) is var n && (n.SequenceEqual(said) || Path.HasExtension(c.Name) && n.Take(n.Count - 1).SequenceEqual(said))).ToList();
        return exact.Count == 1 ? exact[0] : exact.Count == 0 && files.Where(c => Within(said, PreparedParts.Of(c.Name))).ToList() is [var only] ? only : null;
    }

    private static readonly Regex MyFiles = R("^(?:(?:open up|open|go to|go back to|switch to|switch back to|show|show me|bring up|launch|start) (?:(?:the |my |all my )?(?:file manager|file browser|file explorers?|files? (?:app|window)|windows explorer)|(?:my |all my )?(?:files|folders)|my file)|(?:my files|file explorer|file manager))$");
    private static readonly Regex KnownFolder = R("^(?:open up|open|go to|show|show me|take me to|bring up|launch|start|view|see) (?<whose>the |my |all my )?(?<f>downloads?|documents?|pictures?|photos|screen ?shots?|music|songs|videos|recycle ?bin|trash|bin|this pc|my computer|desktop)(?<noun> (?:folder|directory|library|files))?$");

    /// <summary>
    /// "Open my downloads", from any window. Something on the screen that is called just that comes first, as in File Explorer or
    /// on a page with a list of videos, unless the folder is said. "The pictures" may be those of a page.
    /// </summary>
    private WebPlan? Folder(string text, ScreenSnapshot screen)
    {
        if (MyFiles.IsMatch(text)) return Exact("files", screen) is { } files && !text.Contains("my", StringComparison.OrdinalIgnoreCase) && text.EndsWith(" files", StringComparison.OrdinalIgnoreCase) ? Opens(files)
            : new WebPlan([OpenWindowOf("file explorer", screen) is { } open && (text.Contains("switch", StringComparison.OrdinalIgnoreCase) || text.Contains("back", StringComparison.OrdinalIgnoreCase)) ? To(open, screen) : Open("file explorer")], "open File Explorer");
        if (KnownFolder.Match(text) is not { Success: true } match) return null;
        var (folder, noun, whose) = (TextNorm.Simplify(match.Groups["f"].Value), match.Groups["noun"].Success, match.Groups["whose"].Value.Trim().ToLowerInvariant());
        if (installed.Contains(folder) && whose.EndsWith("my", StringComparison.Ordinal) && !noun) return new WebPlan([Open(folder)], $"open {Capitals(folder)}"); // "show my photos"
        if (folder is "desktop" && !noun || installed.Contains(folder) || folder is "document" or "picture" or "screenshot" or "screen shot" && !noun) return null; // showing the desktop is a command
        if (whose == "the" && !noun && folder is "pictures" or "photos" or "music" or "songs" or "videos" or "documents") return null;
        if (!noun && !whose.EndsWith("my", StringComparison.Ordinal) && Exact(folder, screen) is { } here) return Opens(here);
        var name = folder switch
        {
            "download" or "downloads" => "downloads", "document" or "documents" => "documents", "picture" or "pictures" or "photos" => "pictures",
            "songs" or "music" => "music", "screenshot" or "screen shot" or "screen shots" => "screenshots", "trash" or "bin" or "recyclebin" or "recycle bin" => "recycle bin", "my computer" => "this pc", _ => folder,
        };
        return new WebPlan([Open(name)], $"open {(name is "this pc" ? "This PC" : name is "recycle bin" ? "the Recycle Bin" : $"your {Capitals(name)} folder")}");
    }

    // ---- names on the screen ---------------------------------------------------------------------------------------------

    private const string Opening = "(?:open up|open|go to|go into|show me|show|view|play|watch|read|visit|check out|check|see|take me to|bring up|click on|click|tap on|tap|select|choose|pick|press)";
    private const string Kinds = "(?:file|folder|document|doc|spreadsheet|presentation|pdf|link|page|web ?page|section|site|article|story|post|news|headline|product|item|result|search result|video|song|clip|movie|playlist|channel|picture|photo|image|e-?mail|mail|message|chat|conversation|thread|tab|button|menu|option|entry|row|one)";
    private const string Which = "(?:the |that |my )?(?:very )?(?<n>first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth|top|latest|newest|most recent|last) (?:unread |new |latest )?(?<kind>" + Kinds + ")s?(?: (?:on|in|from|of) (?:the|this|my) .+| here| (?:to|for) me| out loud| aloud| out)?";
    private static readonly Regex Nth = R($"^{Opening} {Which}$");
    private static readonly Regex NthAlone = R($"^{Which}$");
    private static readonly Regex AboutIt = R($"^{Opening} (?:the |that |this |my )?(?:latest |last |new |newest )?(?<kind>{Kinds})s? (?:about|from|by|called|named|titled|on|regarding|with|for|of|that says|saying|(?<and>and)) (?:the |an? |my )?(?<x>.{{2,60}})$");
    private static readonly Regex Called = R($"^{Opening} (?:the |my |that |this )?(?<x>.{{2,60}}?)(?: (?<kind>{Kinds}))?$");
    private static readonly HashSet<string> FileKinds = new(StringComparer.Ordinal) { "file", "folder", "document", "doc", "spreadsheet", "presentation", "pdf" };
    private static readonly HashSet<string> Letters = new(StringComparer.Ordinal) { "email", "e-mail", "mail", "message", "chat", "conversation", "thread" };
    private static readonly Regex Whose = R("^(?<who>.+)(?:'s|s')(?: (?:last|latest|new|newest|first))?$");
    private static readonly HashSet<string> Films = new(StringComparer.Ordinal) { "video", "song", "clip", "movie" };

    /// <summary>"Play the kitten video next": it is played now.</summary>
    private static readonly Regex AfterThis = R("(?<=\\b(?:video|song|clip|movie|film|one)) (?:next|now|instead|after this(?: one)?)$");

    private static WebPlan? Named(string text, ScreenSnapshot screen, bool held)
    {
        if (WebWords.MoreToDo.IsMatch(text)) return null;
        if (AfterThis.Match(text) is { Success: true } after && Named(text[..after.Index], screen, held) is { } next) return next;
        // "Third video", with the talk key held.
        if ((Nth.Match(text) is { Success: true } asked ? asked : held ? NthAlone.Match(text) : Match.Empty) is { Success: true } nth) return Ordinal(nth.Groups["n"].Value.ToLowerInvariant(), nth.Groups["kind"].Value.ToLowerInvariant(), screen);
        if (Called.Match(text) is not { Success: true } match) return null;
        var (noun, said) = (match.Groups["kind"].Value.ToLowerInvariant(), match.Groups["x"].Value);
        if (Exact(noun.Length > 0 ? $"{said} {noun}" : said, screen) is { } whole) return Opens(whole);
        if (AboutIt.Match(text) is { Success: true } about) return Of(about.Groups["kind"].Value.ToLowerInvariant(), Parts(Prepared(about.Groups["x"].Value)), screen) is { } fits ? Opens(fits) with { Sure = !about.Groups["and"].Success } : null; // "the article and sleep"
        if (noun.Length > 0 && Exact(said, screen, noun) is { } exact) return Opens(exact);
        var files = NewTab.Process(screen).Equals("explorer", StringComparison.OrdinalIgnoreCase);
        if (files && (noun.Length == 0 || FileKinds.Contains(noun) || Films.Contains(noun) || noun is "picture" or "photo" or "image")) return FileCalled(said, screen) is { } file ? Opens(file) : null;
        if (noun.Length == 0) return null;
        // "Open Asha's email".
        if (Letters.Contains(noun) && Whose.Match(said) is { Success: true } whose) return Of(noun, Parts(Prepared(whose.Groups["who"].Value)), screen) is { } letter ? Opens(letter) : null;
        var parts = Parts(Prepared(said));
        // "The notes file" is no link called "Release notes".
        return Pressable(screen, noun).Where(c => Within(parts, PreparedParts.Of(c.Name)) && (!FileKinds.Contains(noun) || Path.GetExtension(c.Name.Trim()).Length is > 2 and < 6)).DistinctBy(c => c.Name).ToList() is [var only] ? Opens(only) : null;
    }

    private static readonly Regex NewTabFor = R("^(?<what>.+?)(?: up)? in (?:a|another|the) (?:new |separate |different )tab$|^(?<what>.+?)(?: up)? in another tab$");

    /// <summary>"Open the sport page in a new tab": the link gets the keyboard, and Ctrl+Shift+Enter opens it as Ctrl+Shift+click would.</summary>
    private static WebPlan? InNewTab(string text, ScreenSnapshot screen) =>
        NewTab.InBrowser(screen) && NewTabFor.Match(text) is { Success: true } match && Named(match.Groups["what"].Value, screen, held: false) is { Sure: true, Steps: [{ Tool: SlmPlanner.Click } click] }
            && screen.Controls.FirstOrDefault(c => c.Name == click.Text("name")) is { ControlType: "Hyperlink" } link
            ? new WebPlan([Cursor(link.Name), Press("ctrl+shift+enter")], $"open “{SlmPlanner.Clip(link.Name, 60)}” in a new tab") { Here = true, Final = true } : null;

    private static WebPlan Opens(ControlInfo control) => new([Click(control.Name)], $"open “{SlmPlanner.Clip(control.Name, 60)}”") { Here = true };

    /// <summary>The one thing of this kind that is about these words: of several emails the newest, of a video's links the one that says how long it is.</summary>
    private static ControlInfo? Of(string kind, IReadOnlyList<string> about, ScreenSnapshot screen)
    {
        var fits = Pressable(screen, kind).Where(c => About(about, PreparedParts.Of(c.Name))).OrderBy(Top).DistinctBy(c => c.Name).ToList();
        if (Letters.Contains(kind) && fits.Where(IsRow).ToList() is { Count: > 0 } rows) return rows[0];
        if (Films.Contains(kind) && fits.Where(c => Lasts.IsMatch(c.Name)).ToList() is [var film]) return film;
        return fits.Count == 1 ? fits[0] : null;
    }

    /// <summary>
    /// "Play the second video": of what looks like one, from the top. Where that is only a guess (a story is any link with a
    /// long name), its name is asked about first.
    /// </summary>
    private static WebPlan? Ordinal(string which, string kind, ScreenSnapshot screen)
    {
        if (which is "last" or "latest" or "newest" or "most recent" && kind == "message" && IsChats(screen)) return ToEnd(up: false) with { Says = "go to the last message" };
        if (which == "last" && !Letters.Contains(kind)) return null;
        var n = NumberWords.SmallValue(which) ?? 1;
        var all = Pressable(screen, kind).OrderBy(Top).ThenBy(c => c.Rect.Count > 0 ? c.Rect[0] : 0).DistinctBy(c => c.Name).ToList();
        var (videos, rows, links) = (Videos(all), all.Where(IsRow).ToList(), all.Where(c => c.ControlType == "Hyperlink").ToList());
        List<ControlInfo> found;
        var sure = true;
        if (NewTab.Process(screen).Equals("explorer", StringComparison.OrdinalIgnoreCase)) found = [.. all.Where(c => c.ControlType is "ListItem" or "DataItem")];
        else if (Films.Contains(kind)) found = videos;
        else if (Letters.Contains(kind) || kind is "row" or "entry") found = rows;
        else if (kind is "result" or "search result" or "link" or "one" or "item" or "page" or "site" && links.Where(c => IsResult.IsMatch(c.Name)).ToList() is { Count: > 1 } results) found = results;
        else if (kind is "result" or "search result" or "one" or "item" && (videos.Count > 1 ? videos : rows) is { Count: > 1 } listed) found = listed;
        else if (kind is "tab" or "button" or "menu" or "option" or "page" or "web page" or "webpage" or "site" or "section" or "channel") return null;
        else (found, sure) = ([.. links.Where(c => WordCount(c.Name) > 2)], false);
        return found.Count < (sure ? n : Math.Max(n, 2)) ? null : Opens(found[n - 1]) with { Sure = sure };
    }

    /// <summary>A video's link says how long it is; "5 minutes ago" is when a story was written.</summary>
    private static readonly Regex Lasts = R(Spelled + "|\\b\\d{1,2}:\\d{2}\\b"), LastsSpelled = R(Spelled);
    private const string Spelled = "\\b\\d+ (?:hours?|minutes?|seconds?)\\b(?! ago)";

    /// <summary>The picture of a video, whose name is its length: "10:03", "10:03 10 minutes, 3 seconds Now playing".</summary>
    private static readonly Regex OnlyLasts = R("^(?:(?:\\d{1,2}:){1,2}\\d{2}|\\d+ (?:hours?|minutes?|seconds?)|now playing|watched|live|new|and|[,. ])+$");

    /// <summary>
    /// The videos of a page, each one once: by their titles, where the picture beside a title is a link too, and without the parts of
    /// a video that are listed under it ("3:15 Intro") where the videos say their length in words.
    /// </summary>
    private static List<ControlInfo> Videos(IReadOnlyList<ControlInfo> all)
    {
        var lasting = all.Where(c => Lasts.IsMatch(c.Name)).ToList();
        var titled = lasting.Where(c => !OnlyLasts.IsMatch(c.Name)).ToList();
        if (titled.Count == 0) return lasting;
        return titled.Where(c => LastsSpelled.IsMatch(c.Name)).ToList() is { Count: > 0 } spelled ? spelled : titled;
    }

    /// <summary>A search engine's result has its address in its name: "Kitten - Wikipedia https://en.wikipedia.org › wiki".</summary>
    private static readonly Regex IsResult = R(" › |https?://");

    /// <summary>A row of a list of emails or chats, not a folder beside it.</summary>
    private static bool IsRow(ControlInfo control) => control.ControlType is "DataItem" or "ListItem" && WordCount(control.Name) > 2;

    /// <summary>The videos of the page that say how long they are, in the order they are read.</summary>
    internal static IReadOnlyList<ControlInfo> VideosOn(ScreenSnapshot screen) =>
        Videos([.. Pressable(screen, "video").OrderBy(Top).ThenBy(c => c.Rect.Count > 0 ? c.Rect[0] : 0).DistinctBy(c => c.Name)]);

    internal static bool ShowsVideos(ScreenSnapshot screen) => Videos([.. Pressable(screen, "video")]).Count > 0;

    private static int Top(ControlInfo control) => control.Rect.Count > 1 ? control.Rect[1] : 0;

    /// <summary>The name of something on the screen, said by itself.</summary>
    private static WebPlan? Bare(string text, ScreenSnapshot screen, bool held)
    {
        var words = Parts(text);
        if (words.Count is 0 or > 6 || !held && words.Count < 2 || words.All(NotNames.Contains) || words.All(w => w.All(char.IsDigit))) return null;
        return Exact(text, screen) is { } control ? new WebPlan([Click(control.Name)], $"click “{SlmPlanner.Clip(control.Name, 60)}”") { Here = true } : null;
    }

    private static readonly Regex Entering = R("^(?:(?:click|tap|press|go to|open)(?: on)?(?: the)? )?(?:(?<in>log ?in|log me in|sign ?in|sign me in)|(?<up>sign ?up|sign me up|register|create (?:an |a new |my )?account|make an account)|(?<out>log ?out|log me out|sign ?out|sign me out|log off))(?: (?:button|link|here|to (?:this|the) (?:site|website|page|app)|of (?:this|the|my) (?:site|website|page|app|account)))?$");
    private static readonly Regex SendsIt = R("^(?:(?:click|tap|press|hit)(?: on)?(?: the)? )?send(?: (?:it|this|that|now|off|button|(?:the|this|my) (?:message|e-?mail|mail|reply|text)))*$");
    private static readonly HashSet<string> SendsWithEnter = new(StringComparer.OrdinalIgnoreCase) { "whatsapp", "whatsapp.root", "telegram", "discord", "slack", "ms-teams", "claude" };
    private static readonly Regex Social = R("^(?:(?:click|tap|press|hit)(?: on)?(?: the)? )?(?<x>subscribe|unsubscribe|like|dislike|follow|unfollow|share|bookmark|download|join|save|comment|reply|post|publish|submit)(?: (?:button|it|this|that|to (?:it|this|this channel|the channel|them|him|her)|(?:this|the|that) (?:one|video|post|channel|song|photo|picture|page|story|article|tweet|reel|short|clip|person|account)|him|her|them))?$");

    /// <summary>
    /// "Log in" where the button says "Sign in", and "subscribe" where it says "Subscribe to Cat Club": the same thing in
    /// other words. Only with one such button on the page.
    /// </summary>
    private static WebPlan? ByOtherWords(string text, ScreenSnapshot screen, bool held)
    {
        if (!held && !text.Contains(' ')) return null;
        if (Entering.Match(text) is { Success: true } entering)
        {
            string[] names = entering.Groups["in"].Success ? ["log in", "login", "sign in", "signin", "log in now", "sign in now", "account log in", "member login", "customer login"]
                : entering.Groups["up"].Success ? ["sign up", "signup", "register", "register now", "create account", "create an account", "sign up now", "sign up for free", "join now", "get started"]
                : ["log out", "logout", "sign out", "signout", "log off"];
            return names.Select(n => Exact(n, screen)).FirstOrDefault(c => c is not null) is { } found ? Opens(found) : null;
        }
        // The button's name is one that asks first ("Send the message?").
        if (SendsIt.IsMatch(text))
        {
            if (Exact("send", screen, "button") is { } send) return Opens(send);
            // Several, or none: in a chat Enter sends what is written. The model pressed it in the inbox.
            return OnThePage("send", screen).Count > 0 ? null : SendsWithEnter.Contains(NewTab.Process(screen)) && screen.FocusedField is not null ? Do("send it", "enter")
                : new WebPlan([], "send it") { Nothing = "There is no “Send” button here" };
        }
        if (Social.Match(text) is not { Success: true } social) return null;
        var word = social.Groups["x"].Value.ToLowerInvariant();
        var buttons = Buttons(word);
        if (buttons.Count == 0 && word == "post") buttons = Buttons("send"); // in a chat
        if (buttons.Count > 1 && buttons.Where(c => WordCount(c.Name) == 1 || NameParts(c.Name) is [_, "this" or "to", ..]).ToList() is [var one]) buttons = [one];
        return buttons is [var only] ? Opens(only) : null;

        List<ControlInfo> Buttons(string first) => [.. Pressable(screen, "").Where(c => (c.ControlType.EndsWith("Button", StringComparison.Ordinal) || c.ControlType == "CheckBox") && NameParts(c.Name) is { Count: > 0 } words && words[0] == first).DistinctBy(c => c.Name)];
    }

    /// <summary>Said to somebody, or as an answer, more often than as the name of a button.</summary>
    private static readonly HashSet<string> NotNames = new(StringComparer.Ordinal) { "ok", "okay", "yes", "no", "yeah", "nope", "hi", "hello", "hey", "bye", "thanks", "thank", "you", "please", "sorry", "well", "so", "right", "good", "great", "fine", "done", "what", "me", "i", "not", "now", "a", "the" };

    /// <summary>The one thing to press that has this name, and only this name.</summary>
    private static ControlInfo? Exact(string name, ScreenSnapshot screen, string kind = "")
    {
        var said = Prepared(Article.Replace(name, ""));
        if (said.Length == 0) return null;
        var all = Pressable(screen, kind).ToList();
        if (all.Where(c => PreparedName(c.Name) == said).ToList() is { Count: > 0 } called) return called is [var only] ? only : null;
        return all.Where(c => Uncounted.Of(c.Name) == said).ToList() is [var counted] ? counted : null;
    }

    /// <summary>A name's words as they are compared, and the name without what counts in it ("Inbox 3 unread"), null when nothing does.</summary>
    private static readonly Kept<IReadOnlyList<string>> PreparedParts = new(name => Parts(Prepared(name)));
    private static readonly Kept<string?> Uncounted = new(name => Counted!.IsMatch(name) ? Prepared(Counted.Replace(name, "")) : null);

    /// <summary>"Cart 2 items", "Inbox 3 unread", "Notifications (5)", "2 items in cart": how many there are is not said.</summary>
    private static readonly Regex Counted = R("^\\d+ (?:new |unread )?(?:items?|products?|things?) in (?:your |the |my )?(?:shopping )?|(?:[ ,:]+|(?<=\\w)(?=\\())\\(?\\d+\\+?(?: (?:new|unread|items?|notifications?|messages?|e-?mails?|chats?)(?: (?:messages?|e-?mails?|notifications?|items?|chats?))?)?\\)?$");

    /// <summary>What can be pressed or chosen, of the kind that was said.</summary>
    private static IEnumerable<ControlInfo> Pressable(ScreenSnapshot screen, string kind) => screen.Controls.Where(c =>
        c.Enabled && c.Name.Trim().Length > 0 && !LevenshteinControlMatcher.OnlyShows(c) && !SlmPlanner.TakesText(c) && c.ControlType is not ("ScrollBar" or "Slider" or "Spinner" or "Document" or "Window" or "Pane" or "List" or "Tree" or "Header" or "StatusBar")
        && c.Patterns.Any(p => p is ControlPattern.Invoke or ControlPattern.SelectionItem or ControlPattern.Toggle or ControlPattern.ExpandCollapse)
        && kind switch
        {
            "" => true,
            "tab" => c.ControlType == "TabItem",
            "button" => c.ControlType.EndsWith("Button", StringComparison.Ordinal),
            "menu" => c.ControlType is "MenuItem" or "Button" or "SplitButton" or "TabItem",
            _ => c.ControlType is not ("TabItem" or "MenuItem" or "CheckBox"),
        });

    /// <summary>Words that say nothing about what a story or an email is about.</summary>
    private static readonly HashSet<string> Small = new(StringComparer.Ordinal) { "the", "a", "an", "of", "to", "in", "on", "for", "and", "my", "about", "from", "by", "with", "at", "is" };

    /// <summary>Every word that says something is in the name, or a form of it: "sleep" in "sleeping", "storms" in "Storm".</summary>
    private static bool About(IReadOnlyList<string> said, IReadOnlyList<string> name)
    {
        var words = said.Where(w => !Small.Contains(w)).ToList();
        return words.Count > 0 && words.All(w => name.Any(n => n == w || w.Length > 3 && n.StartsWith(w, StringComparison.Ordinal) || n.Length > 3 && w.StartsWith(n, StringComparison.Ordinal)));
    }

    // ---- small things ------------------------------------------------------------------------------------------------------

    private static string Prepared(string text) => LevenshteinControlMatcher.Prepare(text);
    private static string PreparedName(string name) => LevenshteinControlMatcher.PrepareName(name);
    private static IReadOnlyList<string> NameParts(string name) => TextNorm.NameParts(name);

    private static IReadOnlyList<string> Parts(string text) => TextNorm.Parts(text);

    private static int WordCount(string text) => Parts(text).Count;

    /// <summary>The words stand in the name, one after another.</summary>
    private static bool Within(IReadOnlyList<string> words, IReadOnlyList<string> name) =>
        words.Count > 0 && Enumerable.Range(0, Math.Max(0, name.Count - words.Count + 1)).Any(at => words.SequenceEqual(name.Skip(at).Take(words.Count)));

    /// <summary>"twice", "three times"; 1 when nothing is said.</summary>
    private static int Count(Match match) => match.Groups["n"].Value.Split(' ')[0] is { Length: > 0 } said ? Amount(said) ?? 1 : 1;

    private static int? Amount(string word) => word.ToLowerInvariant() switch
    {
        "a" or "an" or "once" => 1,
        "twice" => 2,
        "thrice" => 3,
        var w when int.TryParse(w, out var digits) => digits,
        var w when !NumberWords.IsOrdinalWord(w) => NumberWords.SmallValue(w),
        _ => null,
    };

    /// <summary>"visual studio code" as it is written on the bar.</summary>
    private static string Capitals(string name) => string.Join(' ', name.Split(' ').Select(w => w.Length > 0 ? char.ToUpperInvariant(w[0]) + w[1..] : w));

    private static PlannedStep Press(string keys, int times = 1)
    {
        var args = new JsonObject { ["keys"] = keys };
        if (times > 1) args["times"] = Math.Min(times, 50);
        return new(SlmPlanner.PressKeys, args);
    }

    private static PlannedStep Text(string text) => new(SlmPlanner.TypeText, new JsonObject { ["text"] = text });

    private static PlannedStep Click(string name) => new(SlmPlanner.Click, new JsonObject { ["name"] = name });

    private static PlannedStep Cursor(string name) => new(SlmPlanner.FocusField, new JsonObject { ["name"] = name });

    private static PlannedStep Pick(string name) => new(SlmPlanner.UiSelect, new JsonObject { ["target"] = name, [SlmPlanner.SelectOnlyArg] = true });

    private static PlannedStep Open(string app) => new(SlmPlanner.OpenApp, new JsonObject { ["app"] = app });

    /// <summary>To a window that is open; which one of the app's, where it has several.</summary>
    private static PlannedStep To(OpenWindow window, ScreenSnapshot screen)
    {
        var args = new JsonObject { ["app"] = window.App };
        if (window.Title.Length > 0 && (screen.OpenWindows ?? []).Count(w => w.App == window.App) > 1) args[OpenWindow.Arg] = window.Title;
        return new(SlmPlanner.SwitchApp, args);
    }
}
