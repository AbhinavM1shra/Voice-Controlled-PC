using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

/// <summary>What the words ask, read from the words themselves: of a browser (<see cref="WebWords"/>), or of a window or an app (<see cref="PlainWords"/>).</summary>
/// <param name="Steps">The plan. For a browser: one unless it is in front, then the keys, or a new tab, the words and Enter.</param>
/// <param name="Says">The same in words, for the bar and a question: "search YouTube for “cat videos”".</param>
public sealed record WebPlan(IReadOnlyList<PlannedStep> Steps, string Says)
{
    /// <summary>False: a guess at what was meant ("the second story"), so it is asked about first.</summary>
    public bool Sure { get; init; } = true;

    /// <summary>Its first step is for the window in front.</summary>
    public bool Here { get; init; }

    /// <summary>When a step fails the plan ends there: anything the model would try instead could hit another window.</summary>
    public bool Final { get; init; }

    /// <summary>Nothing is to be done, and why: "Spotify is not open".</summary>
    public string? Nothing { get; init; }

    /// <summary>With <see cref="Nothing"/>: it is so already ("Word is in front already"), so what was said after it can go on.</summary>
    public bool Already { get; init; }

    /// <summary>It ends in a window where the user has something to choose or to set, so what was said after it is not for now.</summary>
    public bool LetsChoose { get; init; }

    /// <summary>Nothing is to be done but to say this: "25 × 4 = 100".</summary>
    public string? Answer { get; init; }
}

/// <summary>
/// 28 Dec 2026: what people say to a browser most, read from the words themselves: "google the weather in pune", "go to
/// github.com", "open youtube and search for cat videos", "open a new tab", "next tab". The model typed the words without
/// Enter, or looked for an app called youtube, and with the model down nothing happened. What this cannot read whole is
/// left to the model, as before.
/// </summary>
/// <param name="apps">Names that are apps ("outlook"): never taken for a website.</param>
public sealed class WebWords(IReadOnlyList<Website> sites, IReadOnlySet<string> apps, IReadOnlySet<string> installed)
{
    private const string Browsers = "google chrome|chrome|microsoft edge|edge|mozilla firefox|firefox|brave browser|brave|opera|vivaldi";
    private const string AnyBrowser = $"(?:(?<b>{Browsers})|web browser|internet browser|browser)";
    private const string Go = "open up|open|go to|go on to|go on|visit|take me to|bring up|pull up|load up|load|launch|navigate to|browse to|head over to|head to|start|show me|check";
    private const string GoOrSwitch = $"{Go}|switch(?: over)? to";
    private const string Then = "(?:and then|and|then|to)";

    private static Regex R(string pattern, RegexOptions more = RegexOptions.None) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | more);

    private static readonly Regex Lead = R("^(?:please|okay|ok|hey|so|now|and|then|also|just|kindly|(?:can|could|would|will) you|can we|let us|lets|let's|i want (?:you )?to|i would like (?:you )?to|i'?d like (?:you )?to|i need (?:you )?to|go ahead and) ");
    private static readonly Regex Tail = R(" (?:please|for me|now|right now|thanks|thank you|and then|and|then)$");

    // What may come before the request itself.
    private static readonly Regex NewTabFirst = R($"^(?:(?:open up|open|create|make|start|launch|get|give|bring up|add) )?(?:me )?(?:a |an |the )?(?:(?:brand )?new|another|one more|blank|empty|fresh|separate)(?: new| blank| empty)? tab(?: (?:in|on|with) (?:the |my )?{AnyBrowser})?(?: {Then})?(?= |$)");
    private static readonly Regex InNewTab = R("^in (?:a|another|the) (?:new |separate )?tab ");
    private static readonly Regex BrowserFirst = R($"^(?:open up|open|launch|start|go to|switch to|use|bring up|fire up) (?:the |my |a )?(?:{AnyBrowser}|internet)(?: {Then} | (?=(?:open|search|google|go to|look up|look for|find|visit|new)\\b))");
    private static readonly Regex InBrowserFirst = R($"^(?:in|on|using|with) (?:the |my )?{AnyBrowser} ");
    private static readonly Regex SiteFirst = R($"^(?:{GoOrSwitch}) (?:the |my )?(?<x>.{{2,40}}?) (?:and then|and|then) (?=(?:search|look|find|type|google|play|watch|show)\\b)");

    // The request.
    private static readonly Regex Google = R("^google(?: search)?(?: for)? (?<x>.+)$");
    private static readonly Regex SearchPlaceFor = R("^(?:search up|search|look|browse|check|find)(?: on| in| through)? (?:the |my )?(?<place>.{2,30}?) for (?<x>.+)$");
    /// <summary>29 Dec 2026: "play some jazz music on it", "search for shoes there": the place that was named before, or the page in front.</summary>
    private static readonly Regex OnIt = R(" (?:(?:on|in|from|over|at|through) (?:it|there|that|this)|(?:over |right )?there)$");
    /// <summary>What is to be played, and not only looked for.</summary>
    private static readonly Regex PlaySaid = R("^(?:play me|start playing|play|watch|listen to|put on|stream) (?<x>.+)$");
    /// <summary>"Play it", "play a game", "watch out", "listen to me", "put on the lights": nothing to look for on YouTube.</summary>
    private static readonly Regex NothingToPlay = R("^(?:it|this|that|these|those|them|him|her|me|us|you|your|my|our|out|with|by|along|for|to|at|from|and|or|fair|nice|dead|dumb|around|again|now|here|there|music|songs?|videos?|movies?|something|anything|everything|some|(?:some|a|an|the|any|another|more)(?: (?:good|nice|new|random|other|more|different|great|cool|next))? (?:music|songs?|videos?|movies?|films?|clips?|audio|show|episode|game|games|radio|podcast|playlist|track|recording|file|one|thing|stuff))$"
        + "|^(?:it|this|that|these|those|them|him|her|me|us|you|your|my|our|out|with|by|along|for|to|at|from|and|or|fair|nice|around|the (?:first|second|third|fourth|fifth|last|next|previous|same|video|song|music|movie|film|clip|lights?)) |\\b(?:games?|chess|solitaire|sudoku|minesweeper|ludo|carrom)\\b| next$");
    /// <summary>"Put on some music", but not "put on the lights".</summary>
    private static readonly Regex Heard = R("\\b(?:music|songs?|videos?|movies?|films?|playlists?|albums?|beats|podcasts?|radio|trailers?|episodes?|bhajans?|lo-?fi|jazz|remix|soundtrack|news|highlights)\\b");
    private static readonly Regex OneOfThem = R("^(?:the|this|that) .+ (?:videos?|songs?|clip|movie|film|one)$");
    private static readonly Regex SomeOf = R("^(?:some|any|a few|a little|a bit of) (?=.)");
    /// <summary>"Search on YouTube Arijit Singh", with no "for".</summary>
    private static readonly Regex SearchOn = R("^(?:search|look|find)(?: up)? (?:on|in) (?:the |my )?(?:(?<place>\\S+ \\S+) (?<x>.+)|(?<place>\\S+) (?<x>.+))$"), SearchOnOne = R("^(?:search|look|find)(?: up)? (?:on|in) (?:the |my )?(?<place>\\S+) (?<x>.+)$|^search (?<place>youtube|google|wikipedia|bing) (?<x>.+)$");
    private static readonly Regex Search = R("^(?:search up|search for|search|look up|(?:do|run|make) an? (?:(?<web>google|web|internet|online) |quick |new )*search (?:for|on|of|about)) (?<x>.+)$");
    private static readonly Regex Look = R("^(?:look for|find me|find|show me|play me|play|watch|put on|listen to|pull up|get me) (?<x>.+)$");
    private static readonly Regex Typed = R("^(?:type in|type|write|enter|put in|put) (?<x>.+?)(?: (?:and|then|and then) (?:press|hit|click)(?: on)? (?:enter|search|go))?$");
    /// <summary>"Open the browser", "go back to chrome": the browser itself, and no page.</summary>
    private static readonly Regex TheBrowser = R($"^(?:{GoOrSwitch}|go back to|switch back to|use) (?:the |my |a )?(?:{AnyBrowser}|internet)(?: (?:app|window|browser))?$");
    private const string Opening = "(?:open up|open|create|make|start|launch|get|give|bring up|add|use|(?:go|switch|change)(?: over)?(?: to| into)?)";
    /// <summary>"Open a new window", "a new chrome window please".</summary>
    private static readonly Regex NewWindow = R($"^(?:{Opening} )?(?:me )?(?:an? |the )?(?:(?:brand )?new|another|one more|fresh|separate|second)(?: blank| empty)? (?:{AnyBrowser} )?window(?: (?:in|of|with) (?:the |my )?{AnyBrowser})?$");
    /// <summary>"Open an incognito window", "incognito mode", "a new private tab in firefox". "Private" alone is no such request.</summary>
    private static readonly Regex PrivateWindow = R($"^(?:{Opening} )?(?:me )?(?:an? |the )?(?:new |another |separate )?(?:{AnyBrowser} )?(?:(?:incognito|in ?private|private|private browsing) (?:mode|window|tab|browsing)|(?<={Opening} (?:an? |the )?)(?:incognito|inprivate))(?: (?:in|of|with|on) (?:the |my )?{AnyBrowser})?$|^(?:{Opening} )(?:the |my )?{AnyBrowser} (?:in|with|using) (?:an? )?(?:new )?(?:incognito|in ?private|private)(?: (?:mode|window|tab|browsing))?$");
    private static readonly Regex GoTo = R($"^(?:(?<verb>{GoOrSwitch}) )?(?:the |my )?(?<x>.+?)(?: (?:website|web site|site|webpage|web page|homepage|home page|web app))?$");

    // Where, at the end.
    private static readonly Regex EndNewTab = R(" in (?:a|another|the) (?:new |separate )?tab$");
    private static readonly Regex EndWeb = R("(?: (?:on|in|with|using|via|through) (?:the )?(?:web|internet|net|google search|google\\.com|google)| online| on line)$");
    private static readonly Regex EndBrowser = R($" (?:in|on|with|using) (?:the |my )?{AnyBrowser}$");
    private static readonly Regex EndSite = R(" (?:on|in) (?:this|that|the) (?:current )?(?:web ?site|site)$");
    private static readonly Regex EndPlace = R("^(?<x>.+) (?:on|in|from|at) (?:the |my )?(?<place>.{2,30}?)(?: (?:website|web site|site|app))?$");
    internal static readonly Regex Elsewhere = R("(?: (?:in|on|inside|within|from|through) (?:this|these|that|the|my|our) (?:current |open |whole )?(?:page|website|web site|site|document|doc|file|folder|window|app|application|tab|sheet|spreadsheet|workbook|e?mails?|inbox|chat|conversation|thread|list|text|table|screen|computer|pc|laptop|drive|downloads|documents|desktop|pictures|photos|notes|files|project|code|terminal|settings|start menu|store)| here)$");

    /// <summary>Google's own addresses for a new document, by the website it is made on.</summary>
    internal static string? NewAt(string host) => host.Split('/')[0].ToLowerInvariant() switch
    {
        "docs.google.com" or "docs.new" => "docs.new", "sheets.google.com" or "sheets.new" => "sheets.new", "slides.google.com" or "slides.new" => "slides.new", "forms.google.com" or "forms.new" => "forms.new", _ => null,
    };
    private static readonly Regex NewGoogle = R("^(?:(?:create|make|start|begin|write)(?: me)? (?:an? |another )?(?:new |blank |empty )?|open (?:an? |another )?(?:new |blank |empty ))google (?<x>docs?|documents?|sheets?|spreadsheets?|slides?|presentations?|forms?)$");

    private static readonly Regex Question = R("^(?:how|what|whats|what's|why|where|when|who|which|whose|is|are|can|could|does|do|did|should|will|was|were)\\b");
    /// <summary>"... and open the first one": more than one request, for the model.</summary>
    internal static readonly Regex MoreToDo = R("\\b(?:and|then) (?:then )?(?:open|close|click|press|hit|tap|select|play|scroll|type|write|go|copy|paste|send|save|download|switch|read|tell|show|put|email|mail|minimi[sz]e|maximi[sz]e|search|google|find|look (?:up|for)|(?:sort|filter|order)(?: (?:it|them|the results|these|those))? by|pause|unpause|mute|unmute|zoom|subscribe|bookmark|refresh|reload|watch|listen|reply|(?:add|buy|like|print|share|check|rename|delete|remove|move|make) (?:it|this|that|them|the)|turn (?:it|the|on|off|up|down)|set (?:it|the)|take a)\\b");
    /// <summary>The same behind a name or a place, which hardly has "and then" in it: "rename this to report and then undo it".</summary>
    internal static bool GoesOn(string said) => MoreToDo.IsMatch(said) || AndThen.IsMatch(said);
    private static readonly Regex AndThen = R("\\w (?:and )?then \\w");
    /// <summary>"search for amazon.in on the website, search for": the last request was not said to its end.</summary>
    internal static readonly Regex CutShort = R(" (?:search(?: up)? for|look (?:up|for)|go to|click on|tap on|switch to|type in|open up|scroll (?:up |down )?to)$");
    /// <summary>"search for amazon.in, look for shoes": two requests, though no "and" is between them.</summary>
    private static readonly Regex AddressThenMore = R(@"^\S+\.\S+ (?:search|look|find|open|go|click|type|play|buy|order)\b");
    /// <summary>"search bar", "search this page": not search words.</summary>
    internal static readonly Regex NoWords = R("^(?:(?:the|a|an|this|that|these|those|it|my|here|there|again|everything|something|anything|all|bar|box|field|button|icon|results?|menu|tabs?|pages?|history|engine|settings|website|site)(?: |$))+$|^(?:this|these|that|those|here|the page|the document|the file|the folder)\\b");
    private static readonly Regex Mine = R("^my\\b");
    /// <summary>"Ask it what the capital of France is", "ask claude to write a poem".</summary>
    private static readonly Regex AsksBot = R("^(?:ask|tell) (?:it|(?<bot>chat ?gpt|claude|gemini|copilot|perplexity|grok|deep ?seek))(?: (?:to|for|about|that))? (?<x>.{2,})$");
    private static readonly string[] Bots = ["chatgpt", "claude", "gemini", "copilot", "perplexity", "grok", "deepseek"];
    /// <summary>"play the first video": one that is on the page already.</summary>
    private static readonly Regex OnThePage = R("^(?:the )?(?:first|second|third|fourth|fifth|last|next|previous|top) (?:one|video|result|link|song|picture|image|page|item|option|product)s?\\b");
    private static readonly Regex Chrome = R("^chrome\\b");
    private static readonly Regex AnyBrowserNamed = R($"\\b{AnyBrowser}\\b");

    // Tabs and the page itself.
    private const string To = "(?:(?:go|move|switch|jump|change|skip)(?: over| back)? to )?(?:the )?";
    private static readonly (Regex Words, string Keys, string Says)[] TabKeys =
    [
        (R($"^{To}next (?:browser )?tab$|^(?:switch|change) tabs?$"), "ctrl+tab", "go to the next tab"),
        (R($"^{To}(?:previous|prior) (?:browser )?tab$|^go back (?:a|one) tab$"), "ctrl+shift+tab", "go to the previous tab"),
        (R("^(?:re-?open|restore|bring back|undo closing) (?:(?:the|that|my|last|closed|previous|recently) )*tab(?: (?:i|we) (?:have |had )?(?:just )?closed?)?(?: again)?$|^open the (?:last |recently )?closed tab(?: again)?$"), "ctrl+shift+t", "reopen the closed tab"),
        (R("^close (?:(?:this|the|that|current|active) )*(?:browser |chrome )?tab$"), "ctrl+w", "close this tab"),
        (R("^(?:refresh|reload)(?: (?:the|this|that))?(?: (?:page|tab|site|website|web ?page|browser))?(?: again)?$"), "f5", "refresh the page"),
    ];
    private static readonly Regex TabNumber = R("^(?:(?:go|move|switch|jump|change|take me)(?: over| back)? to |open |select |show(?: me)? |click(?: on)? )?(?:the )?(?:tab (?:number )?(?<n>one|two|three|four|five|six|seven|eight|[1-8])|(?<n>first|second|third|fourth|fifth|sixth|seventh|eighth) tab)$");
    private static readonly string[][] Numbers = [["one", "first"], ["two", "second"], ["three", "third"], ["four", "fourth"], ["five", "fifth"], ["six", "sixth"], ["seven", "seventh"], ["eight", "eighth"]];

    /// <param name="said">The words as heard, with the dots in them ("github.com"): <see cref="AsSaid"/>.</param>
    /// <param name="host">Gives the website in the browser in front ("www.youtube.com"), or null; asked only when the words depend on it, as reading it can take a moment.</param>
    public WebPlan? Read(string said, ScreenSnapshot screen, Func<string?>? host = null)
    {
        var inBrowser = NewTab.InBrowser(screen);
        var rest = Trimmed(Spelled(string.Join(' ', said.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Bare).Where(w => w.Length > 0))));
        if (inBrowser && Tab(rest) is { } tab) return tab;
        if (NewGoogle.Match(rest) is { Success: true } fresh)
        {
            var kind = fresh.Groups["x"].Value.ToLowerInvariant();
            rest = "go to " + (kind.StartsWith("doc", StringComparison.Ordinal) ? "docs.new" : kind.StartsWith('f') ? "forms.new" : kind.StartsWith("sli", StringComparison.Ordinal) || kind.StartsWith('p') ? "slides.new" : "sheets.new");
        }

        string? browser = null;
        Website? on = null;
        var (web, sameTab) = (false, false);
        if (AsksBot.Match(rest) is { Success: true } asks && Asked(asks) is { } asked) return asked;
        while (rest.Length > 0)
        {
            Match first;
            if ((first = NewTabFirst.Match(rest)).Success || (first = InNewTab.Match(rest)).Success || (first = BrowserFirst.Match(rest)).Success || (first = InBrowserFirst.Match(rest)).Success)
            {
                var opens = NewTabFirst.IsMatch(rest);
                web = true;
                browser = Named(first) ?? browser;
                rest = Trimmed(rest[first.Length..].Trim());
                if (rest.Length > 0) continue;
                if (!opens) return null;
                return new WebPlan(browser is not null && !NewTab.InBrowser(screen, browser) ? [Opens(browser), Keys("ctrl+t")] : NewTab.Fix([Keys("ctrl+t")], said, screen, installed), "open a new tab");
            }
            if (on is null && (first = SiteFirst.Match(rest)).Success && Site(first.Groups["x"].Value, screen) is { } site)
            {
                (web, on) = (true, site);
                rest = Trimmed(rest[first.Length..]);
                continue;
            }
            break;
        }

        if (!web && on is null && TheBrowser.Match(rest) is { Success: true } only)
        {
            var named = Named(only);
            return named is not null && !IsApp(named, screen) ? null : new WebPlan([Opens(rest)], $"open {named ?? "the browser"}");
        }
        if (!web && on is null && Window(rest) is { } window) return window;

        // "google maps", "open youtube", "go to github.com": a place, before "google" is taken for searching.
        if (on is null && GoesTo(rest, web, screen) is { } place)
        {
            browser = place.Browser ?? browser;
            return Plan(place.Address, $"go to {place.Name}");
        }

        string words;
        Match match;
        var plays = PlaySaid.IsMatch(rest);
        if ((match = Google.Match(rest)).Success)
        {
            words = Without(EndNewTab, match.Groups["x"].Value);
            if (Chrome.IsMatch(words)) return null;
            web = true;
        }
        else if ((match = SearchPlaceFor.Match(rest)).Success && (IsWeb(match.Groups["place"].Value) || Site(match.Groups["place"].Value, screen) is not null))
        {
            words = match.Groups["x"].Value;
            on ??= Site(match.Groups["place"].Value, screen);
            web = true;
        }
        else if (((match = SearchOn.Match(rest)).Success && Site(match.Groups["place"].Value, screen) is not null || (match = SearchOnOne.Match(rest)).Success && Site(match.Groups["place"].Value, screen) is not null) && !match.Groups["x"].Value.StartsWith("for ", StringComparison.OrdinalIgnoreCase))
        {
            words = match.Groups["x"].Value;
            on ??= Site(match.Groups["place"].Value, screen);
            web = true;
        }
        else if ((match = Search.Match(rest)).Success || (match = Look.Match(rest)).Success || on is not null && (match = Typed.Match(rest)).Success)
        {
            words = match.Groups["x"].Value;
            web |= match.Groups["web"].Success;
            if (on is not null || inBrowser) words = Without(OnIt, words);
            var onThisSite = inBrowser && on is null && EndSite.IsMatch(words);
            if (onThisSite) words = Without(EndSite, words);
            if (!EndOf(ref words, ref browser, ref on, ref web, screen)) return null;
            // "Search for amazon.in" is that website, also while Outlook with a search of its own is in front.
            if (!web && on is null && Search.IsMatch(rest) && Address(words) is { } address) return Plan(address, $"go to {address}");
            if (!web && on is null)
            {
                // Only "search for cat videos": the web when a browser or a console is in front; elsewhere it may be that window's own search.
                if (!Search.IsMatch(rest) || Mine.IsMatch(words)) return null;
                if (inBrowser)
                {
                    on = At(host?.Invoke());
                    // Without the list of websites nobody knows here how this one is searched. Its own search box is the model's to use, as before (30 Dec 2026).
                    if (sites.Count == 0 && !rest.StartsWith("look up ", StringComparison.OrdinalIgnoreCase) && !OnEmptyTab(screen) && !SearchesTheWeb(host?.Invoke(), screen)) return null;
                    if (on is { Search: null } || onThisSite && on is null) return null; // Gmail, WhatsApp: its own search box
                    sameTab = on is not null && !IsGoogle(on);
                }
                // On the desktop there is nothing else to search, and "look up" is said of the web where the window has no search box.
                else if (!NewTab.InTerminal(screen) && !PlainWords.OnDesktop(screen) && !(rest.StartsWith("look up ", StringComparison.OrdinalIgnoreCase) && PlainWords.SearchBox(screen) is null)) return null;
            }
        }
        else return null;

        // "Open claude and type hello": into the page, which is no search.
        if (on is { Search: null } && Typed.IsMatch(rest) && !Search.IsMatch(rest) && !Look.IsMatch(rest)) return null;

        words = Trimmed(words);
        if (plays && Heard.IsMatch(words)) words = Without(SomeOf, words); // "Some Nights" is a song
        if (words.Length == 0 || UnfinishedWords.All(words) || NoWords.IsMatch(words) || OnThePage.IsMatch(words) || MoreToDo.IsMatch(words) || CutShort.IsMatch(words) || AddressThenMore.IsMatch(words)) return null;
        if (on is null && Address(words) is { } typed) return Plan(typed, $"go to {typed}");
        // 29 Dec 2026: "search for youtube and then play some jazz music on it": the website, and no list of what the web has about it.
        if ((on is null || IsGoogle(on)) && Called(words) is { } called) return Plan(called.Address, $"go to {called.Name}");
        if (on is null || IsGoogle(on)) return Plan(words, $"search the web for “{words}”");
        if (on.Search is not { } search) return Plan($"{words} {on.Name}", $"search the web for “{words} {on.Name}”");
        var found = Plan(search + Uri.EscapeDataString(words).Replace("%20", "+", StringComparison.Ordinal), $"search {on.Name} for “{words}”");
        return plays && IsYouTube(on) ? PlaysFirst(found, words) : found;

        WebPlan Plan(string type, string says)
        {
            List<PlannedStep> steps = [Keys(sameTab || browser is null && OnEmptyTab(screen) ? "ctrl+l" : "ctrl+t"), new(SlmPlanner.TypeText, new JsonObject { ["text"] = type }), Keys("enter")];
            if (!inBrowser || browser is not null && !NewTab.InBrowser(screen, browser))
                steps.Insert(0, Opens(browser ?? said));
            return new WebPlan(steps, says);
        }

        // Elsewhere "a new window" is one of that app, unless a browser is named: only the model can tell its keys.
        WebPlan? Window(string words)
        {
            var hidden = PrivateWindow.Match(words) is { Success: true } match ? match : null;
            if ((hidden ?? NewWindow.Match(words)) is not { Success: true } asked) return null;
            var named = Named(asked);
            if (named is not null && !IsApp(named, screen) || hidden is null && !inBrowser && !AnyBrowserNamed.IsMatch(words)) return null;
            var app = named ?? (inBrowser ? screen.FocusedApp.Name : NewTab.Browser(words, screen, installed));
            var there = inBrowser && (named is null || NewTab.InBrowser(screen, named));
            var keys = Keys(hidden is null ? "ctrl+n" : app.Contains("firefox", StringComparison.OrdinalIgnoreCase) ? "ctrl+shift+p" : "ctrl+shift+n");
            // One that is not running opens a new window by itself.
            var running = screen.OpenWindows is not { } open || open.Any(w => NewTab.IsBrowser(w.App) && (named is null || TextNorm.Parts(TextNorm.Simplify(w.App)).Contains(TextNorm.Parts(named)[^1])));
            return new WebPlan(there ? [keys] : hidden is null && !running ? [Opens(words)] : [Opens(words), keys], hidden is null ? "open a new window" : "open a private window");
        }

        // "Ask chatgpt what the capital of France is": into its text box, with Enter; from elsewhere it is opened first.
        WebPlan? Asked(Match said)
        {
            var (bot, x) = (Key(said.Groups["bot"].Value), said.Groups["x"].Value);
            if (UnfinishedWords.All(x) || CutShort.IsMatch(x)) return null;
            var front = Bots.FirstOrDefault(b => TextNorm.Simplify(NewTab.Process(screen)) == b || inBrowser && (Key(screen.FocusedApp.WindowTitle).Contains(b, StringComparison.Ordinal) || Key(host?.Invoke() ?? "").Contains(b, StringComparison.Ordinal)));
            if (front is not null && (bot.Length == 0 || bot == front))
            {
                List<PlannedStep> steps = [new(SlmPlanner.TypeText, new JsonObject { ["text"] = char.ToUpperInvariant(x[0]) + x[1..] }), Keys("enter")];
                if (screen.FocusedField is null && screen.Controls.Where(SlmPlanner.TakesText).ToList() is [var box]) steps.Insert(0, new(SlmPlanner.FocusField, new JsonObject { ["name"] = box.Name }));
                return new WebPlan(steps, $"ask “{x}”") { Here = true };
            }
            if (bot.Length == 0) return null;
            var later = new PlannedStep(SlmPlanner.AsSaid, new JsonObject { [SlmEscalation.WordsArg] = $"ask it {x}" });
            var name = Bots.First(b => b == bot);
            if (IsApp(name, screen)) return new WebPlan([new(SlmPlanner.OpenApp, new JsonObject { ["app"] = name }), later], $"ask {said.Groups["bot"].Value} “{x}”");
            return sites.FirstOrDefault(s => Key(s.Name) == name) is { } page ? Plan(page.Address, "") is var goes ? goes with { Steps = [.. goes.Steps, later], Says = $"ask {page.Name} “{x}”" } : null : null;
        }

        PlannedStep Opens(string words) => new(SlmPlanner.OpenApp, new JsonObject { ["app"] = NewTab.Browser(words, screen, installed) });
    }

    /// <summary>
    /// 29 Dec 2026: "play some jazz music", with nothing of that name on the screen: YouTube is searched for it, and the first video
    /// played; on YouTube itself in the same tab. The model pressed play and pause.
    /// </summary>
    public WebPlan? Plays(string said, ScreenSnapshot screen, Func<string?>? host = null)
    {
        var rest = Trimmed(Spelled(string.Join(' ', said.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Bare).Where(w => w.Length > 0))));
        if (PlaySaid.Match(rest) is not { Success: true } match) return null;
        var words = Without(OnIt, match.Groups["x"].Value);
        if (NothingToPlay.IsMatch(words) || rest.StartsWith("put on ", StringComparison.OrdinalIgnoreCase) && !Heard.IsMatch(words) || EndPlace.Match(words) is { Success: true } place && Within(place.Groups["place"].Value)) return null;
        var there = NewTab.InBrowser(screen) && At(host?.Invoke()) is { } on && IsYouTube(on);
        // "Play the kitten video" on a page of videos is one of those, misheard or under another name.
        if (OneOfThem.IsMatch(words) && PlainWords.ShowsVideos(screen)) return null;
        // An app that plays by itself is in front: its own list is meant.
        if (!there && Players.Contains(NewTab.Process(screen))) return null;
        return there ? Read(rest.EndsWith("youtube", StringComparison.OrdinalIgnoreCase) ? rest : $"play {words} on youtube", screen, host) is { } plan && plan.Steps[0].Text("keys") == "ctrl+t" ? plan with { Steps = [Keys("ctrl+l"), .. plan.Steps.Skip(1)] } : null
            : Read($"play {words} on youtube", screen, host);

        // "Play it on the big screen", "play despacito on spotify": not on YouTube.
        bool Within(string named) => Site(named, screen) is not { } site || !IsYouTube(site);
    }

    private static readonly HashSet<string> Players = new(StringComparer.OrdinalIgnoreCase) { "spotify", "vlc", "Microsoft.Media.Player", "wmplayer", "Music.UI", "itunes", "AppleMusic", "Video.UI" };

    /// <summary>What a results page of YouTube lists first, once it is there.</summary>
    private static WebPlan PlaysFirst(WebPlan search, string words) =>
        search with { Steps = [.. search.Steps, new PlannedStep(SlmPlanner.AsSaid, new JsonObject { [SlmEscalation.WordsArg] = "play the first video" })], Says = $"play “{words}” on YouTube" };

    private static bool IsYouTube(Website site) => Key(site.Name) is "youtube";

    /// <summary>These words are the name of one website, and mean nothing else ("news", "maps").</summary>
    private Website? Called(string words) => Key(words) is var key ? sites.FirstOrDefault(s => Key(s.Name) == key) : null;

    /// <summary>
    /// The words of <paramref name="speech"/> that are left in <paramref name="heard"/> (no "um", no word said twice), as
    /// the recogniser wrote them: "github.com", where <paramref name="heard"/> has "github com".
    /// </summary>
    public static string AsSaid(SpeechResult speech, string heard)
    {
        var left = TextNorm.Parts(heard);
        var at = 0;
        var kept = new List<string>();
        foreach (var word in speech.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = TextNorm.Parts(word);
            if (parts.Count == 0 && word is "-" or "+" or "×" or "÷" or "*" or "/" or "=" && kept.Count > 0) kept.Add(word); // "100 - 45"
            if (parts.Count == 0 || at + parts.Count > left.Count || !parts.SequenceEqual(left.Skip(at).Take(parts.Count), StringComparer.Ordinal)) continue;
            kept.Add(word);
            at += parts.Count;
        }
        return at == left.Count ? string.Join(' ', kept) : heard;
    }

    /// <summary>The website of that name, or null; also for a plan's "open youtube" (<see cref="SlmEscalation"/>).</summary>
    public (string Address, string Name)? Open(string name, ScreenSnapshot screen)
    {
        if (Address(name) is { } address) return (address, address);
        return Site(name, screen) is { } site ? (site.Address, site.Name) : null;
    }

    /// <summary>What people call the website at this address: "Gmail".</summary>
    public string? CalledAt(string address) => At(address)?.Name;

    private static WebPlan? Tab(string words)
    {
        foreach (var (pattern, keys, says) in TabKeys)
        {
            if (pattern.IsMatch(words)) return new WebPlan([Keys(keys)], says);
        }
        if (TabNumber.Match(words) is not { Success: true } match) return null;
        var said = match.Groups["n"].Value.ToLowerInvariant();
        var number = char.IsDigit(said[0]) ? said[0] - '0' : Array.FindIndex(Numbers, n => n.Contains(said)) + 1;
        return new WebPlan([Keys($"ctrl+{number}")], $"go to tab {number}");
    }

    private (string Address, string Name, string? Browser)? GoesTo(string rest, bool web, ScreenSnapshot screen)
    {
        var words = Without(EndNewTab, rest);
        string? browser = null;
        if (EndBrowser.Match(words) is { Success: true } end)
        {
            browser = Named(end);
            words = words[..end.Index];
        }
        words = Without(EndNewTab, words);
        if (GoTo.Match(words) is not { Success: true } match) return null;
        var name = match.Groups["x"].Value;
        // A name on its own is a request only after "open a new tab and", or when it says whose it is ("google maps").
        if (!match.Groups["verb"].Success && !web && !name.StartsWith("google ", StringComparison.OrdinalIgnoreCase)) return null;
        if (Open(name, screen) is not { } found) return null;
        // "Switch to google" is said of the browser more often than of that page.
        return found.Name == "Google" && match.Groups["verb"].Value.StartsWith("switch", StringComparison.OrdinalIgnoreCase) ? null : (found.Address, found.Name, browser);
    }

    /// <summary>Reads where to search off the end of the words; false: not on the web ("in this document", "in outlook").</summary>
    private bool EndOf(ref string words, ref string? browser, ref Website? on, ref bool web, ScreenSnapshot screen)
    {
        var question = Question.IsMatch(words);
        for (var before = ""; before != words;)
        {
            before = words = Trimmed(words);
            if (EndNewTab.IsMatch(words) || EndWeb.IsMatch(words))
            {
                web = true;
                words = Without(EndWeb, Without(EndNewTab, words));
            }
            // "how do i clear the cache in chrome" is all of it the question.
            else if (!question && EndBrowser.Match(words) is { Success: true } end)
            {
                (web, browser) = (true, Named(end) ?? browser);
                words = words[..end.Index];
            }
            else if (!question && on is null && EndPlace.Match(words) is { Success: true } place && Site(place.Groups["place"].Value, screen) is { } site)
            {
                (web, on) = (true, site);
                words = place.Groups["x"].Value;
            }
        }
        if (web || on is not null) return true;
        return !Elsewhere.IsMatch(words) && (question || EndPlace.Match(words) is not { Success: true } named || !IsApp(TextNorm.Simplify(named.Groups["place"].Value), screen));
    }

    private bool IsApp(string name, ScreenSnapshot screen) =>
        apps.Contains(name) || installed.Contains(name) || (screen.OpenWindows ?? []).Any(w => !NewTab.IsBrowser(w.App) && TextNorm.Simplify(w.App) == name);

    /// <summary>A name people would hear as the same ("flip cart") finds it too; a short one must be right.</summary>
    private const double SameName = 0.85;
    private const int LongName = 7;

    private Website? Site(string name, ScreenSnapshot screen)
    {
        if (IsApp(TextNorm.Simplify(name), screen)) return null;
        if (Address(name) is { } address) return At(address);
        var key = Key(name);
        return sites.FirstOrDefault(s => Key(s.Name) == key)
            ?? (key.Length < LongName ? null : sites.Where(s => Key(s.Name).Length >= LongName).Select(s => (Site: s, Score: LevenshteinControlMatcher.Similarity(Key(s.Name), key)))
                .Where(s => Score.AtLeast(s.Score, SameName)).OrderByDescending(s => s.Score).Select(s => s.Site).FirstOrDefault());
    }

    /// <summary>The website at an address: "www.youtube.com", "amazon.com" (the same shop as amazon.in).</summary>
    private Website? At(string? address)
    {
        if (address is null) return null;
        var host = Host(address);
        return sites.Where(s => host == Host(s.Address) || host.EndsWith("." + Host(s.Address), StringComparison.Ordinal)).OrderByDescending(s => Host(s.Address).Length).ThenBy(s => s.Address.Length).FirstOrDefault()
            ?? sites.FirstOrDefault(s => Shop(host) is { } shop && shop == Shop(Host(s.Address)));
    }

    /// <summary>"amazon" of amazon.in and amazon.co.uk; null for a page of a site ("news.google.com").</summary>
    private static string? Shop(string host) => host.Split('.') switch
    {
        [var name, _] => name,
        [var name, "co" or "com", _] => name,
        _ => null,
    };

    private static string Host(string address)
    {
        var host = address.ToLowerInvariant();
        if (host.IndexOf("://", StringComparison.Ordinal) is > 0 and var scheme) host = host[(scheme + 3)..];
        host = host.Split('/', ':', '?')[0];
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    private static string Key(string name) => new([.. name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    /// <summary>"Search youtube for cats", "search for shoes on flipkart", "play jazz on spotify": somewhere that is named, and neither the web nor what is in front.</summary>
    internal static readonly Regex NamesAPlace = R("^search (?!for\\b|up\\b|(?:the |my )?(?:web|internet|net|google|online)\\b|(?:this|that|the) (?:page|site|website|document|file|folder|list)\\b|here\\b|it\\b|in\\b|on (?:the )?(?:web|internet|google)\\b)\\S.*? for \\S"
        + "|^(?:search(?: up| for)?|look (?:up|for)|find(?: me)?|play(?: me)?|watch|listen to)\\b.+ on (?:the )?(?!(?:web|internet|net|google|this|that|it|here|screen|page|top|sale|full|a|an|my)\\b)[\\w.&'-]+(?: [\\w.&'-]+)?$");

    /// <summary>A browser's tab that shows nothing yet: words for the web go into it, not into another one.</summary>
    internal static bool OnEmptyTab(ScreenSnapshot screen) =>
        NewTab.InBrowser(screen) && TextNorm.Simplify(screen.FocusedApp.WindowTitle) is var title && (title == "new tab" || title.StartsWith("new tab ", StringComparison.Ordinal) && !title.Contains("download", StringComparison.Ordinal));

    /// <summary>The page is a search engine's, or nobody can say what it is.</summary>
    private static bool SearchesTheWeb(string? host, ScreenSnapshot screen) =>
        string.IsNullOrEmpty(host) || SearchEngine.IsMatch(host) || screen.FocusedApp.WindowTitle.Contains("Search", StringComparison.Ordinal) && screen.FocusedApp.WindowTitle.Contains(" - ", StringComparison.Ordinal) && SearchEngine.IsMatch(screen.FocusedApp.WindowTitle);

    private static readonly Regex SearchEngine = R(@"(?:^|\.|\b)(?:google|bing|duckduckgo|ecosia|startpage|brave)\b");

    internal static bool IsSearchEngine(string host) => SearchEngine.IsMatch(host);

    private static bool IsGoogle(Website site) => Key(site.Name) == "google";

    private static bool IsWeb(string place) => TextNorm.Simplify(place) is "web" or "internet" or "net" or "google" or "online";

    /// <summary>The endings that make "github.com" an address and leave "report.docx" a file.</summary>
    private static readonly HashSet<string> Endings = new(StringComparer.Ordinal)
    {
        "com", "org", "net", "in", "co", "io", "ai", "dev", "app", "edu", "gov", "uk", "us", "eu", "de", "fr", "ca", "au", "jp", "tv", "me", "info", "biz", "xyz", "site", "online", "store", "shop", "tech", "cloud", "gg", "ly", "so", "to", "fm", "nic", "new",
    };

    private static readonly Regex AddressShape = R(@"^(?:https?://)?(?:[a-z0-9-]+\.)+(?<end>[a-z]{2,})(?::\d{2,5})?(?:/\S*)?$");
    private static readonly Regex Localhost = R(@"^localhost(?:(?::| (?:port |colon )?)(?<port>\d{2,5}))?(?<path>/\S*)?$");

    private static string? Address(string words)
    {
        if (Localhost.Match(words) is { Success: true } local) return "localhost" + (local.Groups["port"].Success ? ":" + local.Groups["port"].Value : "") + local.Groups["path"].Value;
        return AddressShape.Match(words) is { Success: true } match && Endings.Contains(match.Groups["end"].Value.ToLowerInvariant()) ? words.ToLowerInvariant() : null;
    }

    private static readonly Regex Dotted = R(@"(?<![\w.])(?:(?:w w w|triple w|www)(?: dot)? )?[\w-]+(?:\.[\w-]+)*(?: dot [\w-]+)+");
    private static readonly Regex Slashed = R(@"(?<=(?:^| )(?:[\w-]+\.)+[a-z]{2,}(?:/[\w./-]*)?) (?:forward )?slash (?=[\w-])");

    /// <summary>"github dot com slash docs" is "github.com/docs".</summary>
    internal static string Spelled(string words)
    {
        words = Dotted.Replace(words, m =>
        {
            var joined = Regex.Replace(m.Value, "^(?:w w w|triple w|www) (?:dot )?", "www.", RegexOptions.IgnoreCase).Replace(" dot ", ".", StringComparison.OrdinalIgnoreCase);
            return Address(joined) is not null ? joined : m.Value;
        });
        for (var before = ""; before != words;) (before, words) = (words, Slashed.Replace(words, "/", 1));
        return words;
    }

    private static string? Named(Match match) => match.Groups["b"] is { Success: true, Value: var name } ? name.ToLowerInvariant() : null;

    private static string Without(Regex end, string words) => end.Replace(words, "");

    internal static string Bare(string word) => word.TrimStart('"', '“', '(', ',', ';', ':', '!', '?').TrimEnd(',', '.', '?', '!', ';', ':', '"', '”', ')', '…');

    internal static string Trimmed(string words)
    {
        for (var before = ""; before != words;)
        {
            before = words;
            words = Lead.Replace(words, "").Trim();
            if (!Polite.HasMessage(words)) words = Tail.Replace(words, "").Trim();
        }
        return words;
    }

    private static PlannedStep Keys(string keys) => new(SlmPlanner.PressKeys, new JsonObject { ["keys"] = keys });
}
