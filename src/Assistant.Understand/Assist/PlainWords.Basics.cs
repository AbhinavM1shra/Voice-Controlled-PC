using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Understand.Commands;
using Assistant.Understand.Text;
using NumberWords = Assistant.Understand.Dictation.Formatting.NumberWords;

namespace Assistant.Understand.Assist;

/// <summary>
/// 29 Dec 2026: what is said all the time and in many ways, while commands.yaml has one or two of them: "scroll down a bit
/// more", "press enter twice", "save this", "pause the video", "set the volume to fifty", "turn wifi off", "full screen". "Backspace" and
/// "resume" did nothing at all, and the rest waited for the model.
/// </summary>
public sealed partial class PlainWords
{
    /// <param name="held">The talk key was held: one word alone ("save") is meant for the PC.</param>
    private WebPlan? Basics(Spoken words, ScreenSnapshot screen, bool held)
    {
        var text = words.Text;
        if (!held && !text.Contains(' ')) return null;
        var plan = Scrolling(text, screen) ?? Pressing(text, screen) ?? Editing(text, screen) ?? Going(text, screen) ?? FullScreen(text, screen)
            ?? Playing(text, screen) ?? Sum(text, words.Raw, screen, held) ?? Loudness(text, screen) ?? (held ? TooMuch(text) : null) ?? Switching(text, screen) ?? FromList(text, screen) ?? Note(words, screen) ?? Telling(text) ?? Asking(text, screen) ?? Power(text);
        // "Save", in a window that asks where to save it: the button of that name. The browser's own buttons do what the keys do.
        return plan is null ? null : text.ToLowerInvariant() is "back" or "forward" or "reload" or "refresh" && NewTab.InBrowser(screen) ? plan : Bare(text, screen, held) ?? plan;
    }

    // ---- scrolling ----------------------------------------------------------------------------------------------

    private const string View = "(?:(?:(?:on|in|through|down) )?(?:the|this|that|my) (?:page|web ?page|website|site|list|window|document|doc|file|screen|feed|article|results|chat|conversation|menu|panel|app))";
    private const string HowFar = "(?:(?:just )?(?<some>a (?:tiny |little |small )?(?:bit|little)(?: more| further)?|slightly|some more|some|a lot(?: more| further)?|a (?:bunch|ton|whole lot|good bit)|lots|much(?: more| further)?|(?:very |too )?far|way|more|again|further|once more|one more time|(?:for )?(?:half a|half|a|one|another|one more|a full|one full|a whole|the next) (?:page|screen)(?:ful)?|(?:by )?\\w+ (?:more )?(?:pages|screens|times|lines|steps|notches|clicks)|twice|thrice))";
    private const string Vertical = "(?<way>up|down|upwards?|downwards?)";
    private static readonly Regex ScrollSaid = R($"^(?:(?:keep|continue|start) (?:on )?scrolling|(?:please )?scroll(?: on)?)(?: {View})?(?: {HowFar})?(?: {Vertical})?(?: {View})?(?: {HowFar})?(?: {View})?$");
    private static readonly Regex MovesOn = R($"^(?:go|move|jump|page)(?: {View})?(?: {HowFar})? {Vertical}(?: {View})?(?: {HowFar})?(?: {View})?$");
    private static readonly Regex WayAlone = R("^(?:(?<way>up|down)(?: (?:more|further|again|a (?:little|bit)(?: more)?))?|(?:more|further|again|a (?:bit|little)(?: (?:further|more))?) (?<way>up|down)|(?<edge>top|bottom)(?: of (?:the|this) (?:page|list|document|file))?)$");

    private static WebPlan? Scrolling(string text, ScreenSnapshot screen)
    {
        var browser = NewTab.InBrowser(screen);
        if (WayAlone.Match(text) is { Success: true } alone)
        {
            if (screen.FocusedField is not null && !browser) return null; // the cursor may be meant
            return alone.Groups["edge"].Success ? ToEnd(alone.Groups["edge"].Value.Equals("top", StringComparison.OrdinalIgnoreCase)) : By(alone.Groups["way"].Value, null);
        }
        if (ScrollSaid.Match(text) is not { Success: true } match)
        {
            // "Go down" with the cursor in a text is one line down, and "go up" in File Explorer the folder above.
            if (MovesOn.Match(text) is not { Success: true } moves || screen.FocusedField is not null && !browser || SlmPlanner.IsExplorer(screen.FocusedApp.Name) && moves.Groups["some"].Length == 0) return null;
            match = moves;
        }
        return By(match.Groups["way"].Value, Lines(match.Groups["some"].Value.ToLowerInvariant()));

        static WebPlan By(string way, int? lines)
        {
            var up = way.StartsWith("up", StringComparison.OrdinalIgnoreCase);
            var args = new JsonObject { ["direction"] = up ? "up" : "down" };
            if (lines is { } n) args["amount"] = n;
            return new WebPlan([new(SlmPlanner.Scroll, args)], $"scroll {(up ? "up" : "down")}") { Here = true };
        }
    }

    private static WebPlan ToEnd(bool up) =>
        new([new(SlmPlanner.Scroll, new JsonObject { ["direction"] = up ? "up" : "down", [SlmPlanner.ToEndArg] = true })], $"go to the {(up ? "top" : "bottom")}") { Here = true };

    /// <summary>How far, in twentieths of what is seen; null: as far as "scroll down" goes.</summary>
    private static int? Lines(string some)
    {
        if (some.Length == 0 || some is "more" or "again" or "further" or "some" or "some more" or "once more" or "one more time") return null;
        var words = some.Split(' ');
        if (words[^1] is "page" or "screen" or "pageful" or "screenful") return some.Contains("half", StringComparison.Ordinal) ? null : OnePage;
        if (some.Contains("bit", StringComparison.Ordinal) || some.Contains("little", StringComparison.Ordinal) || some == "slightly") return LittleWay;
        if (words[^1] is "pages" or "screens" or "times" or "lines" or "steps" or "notches" or "clicks" or "twice" or "thrice")
        {
            var n = Math.Clamp(Amount(words[0] == "by" ? words[1] : words[0]) ?? 1, 1, 10);
            return words[^1] switch { "pages" or "screens" => n * OnePage, "lines" => n, "steps" or "notches" or "clicks" => n * 3, _ => n * 10 };
        }
        return LongWay;
    }

    private const int LittleWay = 5, OnePage = 18, LongWay = 30;

    // ---- keys by their names --------------------------------------------------------------------------------------

    private const string Often = "(?: (?<n>once|twice|thrice|\\w+(?: more)? times?|again|once more|one more time))?";
    private static readonly Regex PressSaid = R($"^(?:press|hit|tap|push|click)(?: on)?(?: the)? (?<keys>.{{1,40}}?)(?: (?:key|button))?{Often}$");
    private static readonly Regex KeyAlone = R($"^(?:the )?(?<keys>enter|return|escape|esc|tab|space|space ?bar|back ?space|delete|page (?:up|down)|(?:up|down|left|right) arrow|arrow (?:up|down|left|right)|f ?1?[0-9]|(?:control|ctrl|alt|shift|windows)(?: \\w+){{1,3}})(?: key)?{Often}$");

    /// <summary>"Press backspace five times", "enter": keys by their names. What the screen calls the same comes first.</summary>
    private static readonly Regex CapsLock = R("^(?:(?:turn|switch|put) (?:on|off) (?:the )?|(?:press|hit|toggle) (?:the )?)?caps ?lock(?: key)?(?: (?:on|off))?$");

    private static WebPlan? Pressing(string text, ScreenSnapshot screen)
    {
        if (CapsLock.IsMatch(text)) return Do("press Caps Lock", "caps_lock");
        var alone = KeyAlone.Match(text);
        if ((alone.Success ? alone : PressSaid.Match(text)) is not { Success: true } match) return null;
        var said = match.Groups["keys"].Value;
        if (Exact(said, screen) is not null) return null;
        // "Press enter" is a command of its own; "click home" is a link that is not there.
        if (!alone.Success && (!match.Groups["n"].Success || text.StartsWith("click", StringComparison.OrdinalIgnoreCase))) return null;
        if (KeyNames.Parse(TextNorm.Parts(said)) is not { } keys || keys.All(Assistant.Contracts.KeyWireNames.Modifiers.Contains)) return null;
        var times = Count(match);
        return new WebPlan([Press(string.Join('+', keys), times)], $"press {said}{(times > 1 ? $" {times} times" : "")}") { Here = true };
    }

    // ---- undo, save, copy --------------------------------------------------------------------------------------------

    private const string TextOf = "(?:(?:the |this |that |my )?(?:selected |highlighted |whole |entire )?(?:text|word|words|line|sentence|paragraph|selection|part|bit|thing|cell|cells|image|picture)|what is (?:selected|highlighted)|whatever is selected)";
    private const string FileOf = "(?:(?:the |this |that |these |my )?(?:selected |highlighted )?(?:files?|folders?|items?))";
    private const string DocumentOf = "(?:(?:the|this|my|that) (?:current )?(?:file|document|doc|page|web ?page|note|sheet|spreadsheet|workbook|presentation|slides?|image|picture|photo|drawing|code|project|email|mail|article|ticket|pdf|form|draft))";
    private static readonly Regex UndoSaid = R($"^(?:undo|un do|take back|revert)(?: (?:it|this|that|(?:the |my )?(?:last|previous) (?:one|change|thing|edit|action|step)|(?:the|my|that) (?:change|edit|typing|paste|delete)|what i (?:just )?(?:did|typed|wrote)|changes))?{Often}$");
    private static readonly Regex RedoSaid = R($"^(?:redo|re-?do)(?: (?:it|this|that|(?:the |my )?(?:last|previous) (?:one|change|thing|edit|action|step)|(?:the|my) change|what i (?:just )?(?:undid|did)))?{Often}$");
    private static readonly Regex SaveSaid = R($"^save(?: (?:it|this|that|here|(?:all )?(?:the |my |these )?changes|(?:all )?(?:my|the) work|everything|{DocumentOf}))*$");
    private static readonly Regex PictureOfPage = R("^(?:save|download|copy|get|keep) (?:the|this|that) (?:image|picture|photo|pic)$");
    private static readonly Regex PrintSaid = R($"^print(?: out)?(?: (?:it|this|that|{DocumentOf}))?(?: out)?$");
    private static readonly Regex CopySaid = R($"^copy (?:it|this|that|{TextOf}|{FileOf})$");
    private static readonly Regex CutSaid = R($"^cut (?:it|this|that|{TextOf}|{FileOf})$");
    private static readonly Regex PasteSaid = R($"^paste(?: (?:it|this|that|the (?:text|link|image|picture|copied text|file|files)|what i (?:just )?copied))?(?: (?:here|in here|there|in there|in this (?:folder|box|field)|in the (?:box|field)))?$");
    private static readonly Regex DeleteSaid = R($"^(?:delete|remove|erase|get rid of) (?:{TextOf}|{FileOf})$");
    private static readonly Regex DeleteFile = R("^(?:delete|remove|erase|get rid of) (?:the |my )?(?<a>.{1,60}?)(?: (?:file|folder|document))?$");
    private static readonly Regex FolderUp = R("^(?:(?:(?:go|move|take me|get)(?: back)? )?up(?: (?:one|a|by one))?(?: (?:folder|level|directory))?|(?:(?:go|take me|open)(?: back)?(?: to)? )?(?:the )?(?:parent (?:folder|directory)|folder above(?: this(?: one)?)?))$");
    private static readonly Regex DeletePart = R("^(?:delete|remove|erase) (?:the |this |that )?(?:whole |entire |full |complete )?(?:(?<which>last|previous|next|current) )?(?<unit>word|line|character|letter)$");
    private static readonly Regex DeleteAll = R("^(?:delete|erase|remove|clear) (?:everything|all(?: of)?(?: (?:it|this|that|(?:the |my )?text))?|(?:the|this) (?:whole|entire) (?:text|note|document|page|file|thing)|all the text)(?: (?:here|in (?:here|this|the) (?:file|note|document|page|box)|i (?:wrote|typed)))?$");
    private static readonly Regex NewDocument = R("^(?:(?:open|start|create|make|begin|give me)(?: me)? )?(?:an? |another )?(?:(?:new|blank|fresh|empty) )+(?:text )?(?<what>file|document|doc|note|workbook|spreadsheet|presentation|power ?point)$");
    private static readonly Regex NextLine = R("^(?:(?:go to|start|insert|add|make|begin|put in|give me|move to|take)(?: on)? (?:a|the|one) (?:(?:new|next|fresh|blank|empty|another) )?line|(?:another|one more) line)$");

    private static WebPlan? Editing(string text, ScreenSnapshot screen)
    {
        Match match;
        var terminal = NewTab.InTerminal(screen);
        if ((match = UndoSaid.Match(text)).Success) return Times(match, "undo", "ctrl+z");
        if ((match = RedoSaid.Match(text)).Success) return Times(match, "redo", "ctrl+y");
        // Ctrl+S stops a console from writing.
        if (NewTab.InBrowser(screen) && PictureOfPage.IsMatch(text)) return new WebPlan([], "save the picture") { Nothing = "Which picture is meant cannot be told by voice yet. Press the right mouse button on it and choose “Save image as”" };
        if (SaveSaid.IsMatch(text)) return terminal || OnDesktop(screen) ? null : OwnButton(screen, "save") ?? Do("save this", "ctrl+s");
        if (PrintSaid.IsMatch(text)) return terminal || OnDesktop(screen) ? null : OwnButton(screen, "print") ?? Do("print this", "ctrl+p");
        if (CopySaid.IsMatch(text)) return Do("copy this", NewTab.CopyKeys(screen));
        if (CutSaid.IsMatch(text)) return Do("cut this", "ctrl+x");
        if (PasteSaid.IsMatch(text)) return Do("paste", "ctrl+v");
        if ((match = NewDocument.Match(text)).Success) return StartsNew(NewTab.Process(screen).ToLowerInvariant(), match.Groups["what"].Value.ToLowerInvariant()) ? Do("start a new one", "ctrl+n") : null;
        var explorer = NewTab.Process(screen).Equals("explorer", StringComparison.OrdinalIgnoreCase);
        // The Delete key asks first (Block 9). In a text the words come back with "undo".
        if (explorer && !OnDesktop(screen) && FolderUp.IsMatch(text)) return Do("go up one folder", "alt+up");
        if (explorer && DeleteFile.Match(text) is { Success: true } named && !Selected.IsMatch(named.Groups["a"].Value) && FileCalled(named.Groups["a"].Value, screen) is { } file)
            return new WebPlan([Pick(file.Name), Press("delete")], $"delete “{file.Name}”") { Here = true, Final = true };
        if (explorer) return DeleteSaid.IsMatch(text) && text.Contains("file", StringComparison.OrdinalIgnoreCase) | text.Contains("folder", StringComparison.OrdinalIgnoreCase) | text.Contains("item", StringComparison.OrdinalIgnoreCase) ? Do("delete this", "delete") : null;
        if (Aligned(text, screen) is { } aligned) return aligned;
        if (screen.FocusedField is null) return null;
        if (DeleteAll.IsMatch(text)) return Do("delete everything", "ctrl+a", "delete");
        if ((match = DeletePart.Match(text)).Success)
        {
            var next = match.Groups["which"].Value.Equals("next", StringComparison.OrdinalIgnoreCase);
            var last = match.Groups["which"].Value.ToLowerInvariant() is "last" or "previous";
            return match.Groups["unit"].Value.ToLowerInvariant() switch
            {
                "character" or "letter" => Do("delete one letter", next ? "delete" : "backspace"),
                "word" when next => Do("delete the next word", "ctrl+delete"),
                "word" => last ? Do("delete the last word", "ctrl+backspace") : null,
                _ => next || last ? null : Do("delete this line", "home", "shift+end", "backspace"),
            };
        }
        if (DeleteSaid.IsMatch(text)) return Do("delete this", "backspace");
        return NextLine.IsMatch(text) ? Do("start a new line", "enter") : null;

        // "Open a new spreadsheet" in Word is for Excel.
        static bool StartsNew(string process, string what) => process switch
        {
            "notepad" or "notepad++" or "code" => what is "file" or "document" or "doc" or "note",
            "winword" => what is "file" or "document" or "doc",
            "excel" => what is "file" or "document" or "workbook" or "spreadsheet",
            "powerpnt" => what is "file" or "document" or "presentation" or "powerpoint" or "power point",
            _ => false,
        };

        static WebPlan Times(Match how, string says, string keys) => new([Press(keys, Count(how))], Count(how) > 1 ? $"{says} {Count(how)} times" : says) { Here = true };
    }

    private const string TheText = "(?:it|this|that|(?:the|this|that|my) (?:text|title|heading|line|paragraph|sentence|picture|image|words?|cell|cells))";
    private static readonly Regex AlignSaid = R($"^(?:(?<how>cent(?:er|re))(?:[- ]?align)?(?: {TheText})?|(?<how>left|right)[- ]?align(?: {TheText})?|(?:align|put|move|set|make)(?: {TheText})? (?:(?:to|in|at|on|aligned) )?(?:the )?(?<how>cent(?:er|re)(?:ed|d)?|middle|left|right)|(?<how>justify)(?: {TheText})?)$");
    private static readonly HashSet<string> Writes = new(StringComparer.OrdinalIgnoreCase) { "winword", "powerpnt", "outlook" };

    private static readonly Regex StyleSaid = R($"^(?:(?<how>bold|embolden|italici[sz]e|italics?|underline)(?: {TheText})?|(?:make|put|turn|set)(?: {TheText})? (?:(?:in|into|to) )?(?<how>bold|italics?|underlined?))$");

    /// <summary>"Center this text", "make this bold", in Word, PowerPoint and Google Docs.</summary>
    private static WebPlan? Aligned(string text, ScreenSnapshot screen)
    {
        var (match, style) = (AlignSaid.Match(text), StyleSaid.Match(text));
        if (!match.Success && !style.Success) return null;
        var docs = NewTab.InBrowser(screen) && screen.FocusedApp.WindowTitle.Contains("Google Docs", StringComparison.OrdinalIgnoreCase);
        if (!docs && !Writes.Contains(NewTab.Process(screen))) return null;
        if (style.Success)
        {
            var how = char.ToLowerInvariant(style.Groups["how"].Value[0]) switch { 'i' => "italic", 'u' => "underline", _ => "bold" };
            return Exact(how, screen) is { } shown ? Opens(shown) with { Says = $"make this {(how == "underline" ? "underlined" : how)}" } : Do($"make this {(how == "underline" ? "underlined" : how)}", $"ctrl+{how[0]}");
        }
        var (key, says) = match.Groups["how"].Value.ToLowerInvariant() switch { "left" => ("l", "align this to the left"), "right" => ("r", "align this to the right"), "justify" => ("j", "justify this"), _ => ("e", "center this") };
        return Do(says, docs ? $"ctrl+shift+{key}" : $"ctrl+{key}");
    }

    // ---- lists that drop down, and notes -----------------------------------------------------------------------------

    private static readonly Regex ListSaid = R("^(?:change|set|switch|put|turn|make|adjust) (?<list>.{3,40}?) (?:to|as) (?<value>.{1,40})$");
    private static readonly Regex PercentSaid = R(" ?(?:%|per ?cent)$");

    /// <summary>"Change the scale to 150 percent": a drop-down list on the screen is opened, and what it is to be is chosen from it.</summary>
    private static WebPlan? FromList(string text, ScreenSnapshot screen)
    {
        if (ListSaid.Match(text) is not { Success: true } match || WebWords.GoesOn(text)) return null;
        var said = Prepared(Article.Replace(match.Groups["list"].Value, ""));
        if (screen.Controls.Where(c => c is { Enabled: true, ControlType: "ComboBox" } && c.Patterns.Contains(ControlPattern.ExpandCollapse) && !c.Patterns.Contains(ControlPattern.Value)
                && PreparedName(c.Name) == said).ToList() is not [var list]) return null;
        var value = Figure(Article.Replace(match.Groups["value"].Value, ""));
        return new WebPlan([Click(list.Name), Click(value)], $"set “{SlmPlanner.Clip(list.Name, 60)}” to “{value}”") { Here = true, Final = true };
    }

    /// <summary>"One hundred fifty percent" as it is written: "150%".</summary>
    private static string Figure(string said)
    {
        var bare = PercentSaid.Replace(said, "");
        var words = Parts(bare);
        var figure = words.Count > 0 && NumberWords.Parse(words, 0) is { IsOrdinal: false } n && n.End == words.Count ? n.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : bare;
        return bare.Length < said.Length ? figure + "%" : figure;
    }

    private static readonly Regex NoteSaid = R("^(?:(?:(?:take|make|write|start|create|open|jot down|begin)(?: me)? )?(?:an? |another )?(?:(?:new|quick|blank|short) )*note|(?:write|note|jot) (?:something|this|that) down)$");
    private static readonly Regex NoteOf = R("^(?:(?:take|make|write|jot down)(?: me)? (?:an? )?(?:(?:new|quick|short) )*note(?:,? (?:that|saying|which says|that says))?|(?:note|jot|write) down(?: that| the following)?|note to self) (?<x>.{2,})$");
    private static readonly Regex NoteAbout = R("^(?:about|on|for|to|of|with|regarding|in|called|named|from|here|down)\\b");

    /// <summary>"Take a note", "make a note that the rent is due", where nothing takes text: a new page in Notepad, and the words on it.</summary>
    private static WebPlan? Note(Spoken words, ScreenSnapshot screen)
    {
        if (screen.FocusedField is not null || !SlmEscalation.TakesNoText(screen)) return null;
        if (NoteSaid.IsMatch(words.Text)) return Exact("new note", screen) is { } button ? Opens(button) : new WebPlan([Open("notepad"), Press("ctrl+n")], "start a new note in Notepad") { Final = true };
        // "Write a note about tomorrow" is for the model to write.
        if (NoteOf.Match(words.Text) is not { Success: true } match || NoteAbout.IsMatch(match.Groups["x"].Value) || UnfinishedWords.All(match.Groups["x"].Value)) return null;
        var x = words.AsWritten(match.Groups["x"].Value);
        return new WebPlan([Open("notepad"), Press("ctrl+n"), Text(char.ToUpperInvariant(x[0]) + x[1..])], $"write “{SlmPlanner.Clip(x, 60)}” in a new note in Notepad") { Final = true };
    }

    // ---- sums ------------------------------------------------------------------------------------------------------------

    private static readonly Regex SumStart = R("^(?:(?:what is|what's|whats|what does|what will be|how much is|tell me|calculate|compute|work out|type|enter|press|do) )?");
    private static readonly Regex AsksSum = R("^(?:what is|what's|whats|what does|what will be|how much is|tell me|calculate|compute|work out) ");
    /// <summary>A sum by itself: "twenty five times four". "Ten by twelve" may be the size of a room.</summary>
    private static readonly Regex SaysSum = R("^(?!(?:type|enter|press|do) ).*\\b(?:plus|minus|less|times|multipl(?:y|ied)|divided?|percent of|into|half of|double|twice|add|subtract)\\b|\\d ?[-+×÷*] ?\\d");
    private static readonly (Regex Said, string Sum)[] SumsAsOrders =
    [
        (R("^(?:add(?: up)?|sum(?: up)?|the (?:sum|total) of) (.+) (?:and|to|plus) (.+)$"), "$1 plus $2"), (R("^add (.+)$"), "plus $1"),
        (R("^(?:subtract|take away|take) (.+) from (.+)$"), "$2 minus $1"), (R("^subtract (.+)$"), "minus $1"),
        (R("^multiply (?!it |that |this )(.+) (?:by|and|with) (.+)$"), "$1 times $2"), (R("^multiply(?: (?:it|that|this))? (?:by|with) (.+)$"), "times $1"),
        (R("^divide (?!it |that |this )(.+) by (.+)$"), "$1 over $2"), (R("^divide(?: (?:it|that|this))? by (.+)$"), "over $1"),
        (R("^half of (.+)$"), "$1 over 2"), (R("^(?:double|twice)(?: of)? (.+)$"), "$1 times 2"),
    ];
    private static readonly Regex SumEnd = R(" (?:equals?|is equal to|is|equals to)(?: what)?$");

    /// <summary>"Nine plus seven", with Calculator in front: typed as a person would.</summary>
    /// <param name="raw">The words with the signs between them: "100 - 45".</param>
    private static WebPlan? Sum(string text, string raw, ScreenSnapshot screen, bool held)
    {
        if (!screen.FocusedApp.Name.Equals("Calculator", StringComparison.OrdinalIgnoreCase)) return WorkedOut(text, raw, held);
        if (SlmPlanner.CalculatorModeAsked($"{text} calculator") is { } mode && ModeSaid.IsMatch(text)) return new WebPlan([.. SlmPlanner.CalculatorModeSteps(mode).Where(s => s.Tool != SlmPlanner.OpenApp)], $"{mode} mode") { Here = true };
        if (SumSaid(raw) is not { } sum) return null;
        var steps = SlmPlanner.Expand(new PlannedStep(SlmPlanner.Calculate, new JsonObject { ["expression"] = sum })).Where(s => s.Tool != SlmPlanner.OpenApp).ToList();
        return steps.Count == 0 ? null : new WebPlan(steps, $"work out {SumStart.Replace(text, "")}") { Here = true };
    }

    /// <summary>"What is twenty five times four", with anything but Calculator in front: the answer, at once. The model took seconds for it and was sometimes wrong.</summary>
    private static WebPlan? WorkedOut(string text, string raw, bool held)
    {
        if (!AsksSum.IsMatch(text) && !(held && SaysSum.IsMatch(raw)) || SumSaid(raw) is not { } sum || sum[0] is '+' or '*' or '/') return null;
        var shown = Regex.Replace(sum, "(?<=[\\d%])[-+*/]", m => m.Value switch { "*" => " × ", "/" => " ÷ ", "-" => " − ", _ => " + " });
        if (Regex.Match(sum, "^([\\d.]+%)\\*([\\d.]+)$") is { Success: true } part) shown = $"{part.Groups[1].Value} of {part.Groups[2].Value}";
        return Result(sum) is { } result ? new WebPlan([], $"work out {shown}") { Answer = $"{shown} = {result.ToString("#,##0.########", System.Globalization.CultureInfo.InvariantCulture)}" }
            : new WebPlan([], $"work out {shown}") { Nothing = "That cannot be worked out" };
    }

    /// <summary>What "15%*200" or "2+3*4" comes to: times and divided by before plus and minus. "200+10%" is 220, as on a calculator. Null: divided by nothing, or too large.</summary>
    private static decimal? Result(string sum)
    {
        var parts = Regex.Matches(sum, "(?<sign>[-+*/]?)(?<n>[\\d.]+)(?<percent>%?)").Select(m => (Sign: m.Groups["sign"].Value, N: decimal.Parse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture), Percent: m.Groups["percent"].Length > 0)).ToList();
        try
        {
            var (total, term) = (0m, 0m);
            for (var i = 0; i < parts.Count; i++)
            {
                var (sign, n, percent) = parts[i];
                if (sign is "*") term *= percent ? n / 100 : n;
                else if (sign is "/") term /= percent ? n / 100 : n;
                else
                {
                    total += term;
                    var alone = i + 1 == parts.Count || parts[i + 1].Sign is not ("*" or "/");
                    term = (sign == "-" ? -1 : 1) * (!percent ? n : i > 0 && alone ? total * n / 100 : n / 100);
                }
            }
            return total + term;
        }
        catch (Exception e) when (e is DivideByZeroException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>"Twenty five into four" is 25*4, as people say it in India, and "hundred by five" is 100/5. Null when it is no sum.</summary>
    private static string? SumSaid(string raw)
    {
        var said = SumEnd.Replace(SumStart.Replace(raw.TrimEnd('.', ',', '?', '=', '!').Replace(", ", " ", StringComparison.Ordinal).ToLowerInvariant(), ""), "").Trim();
        foreach (var (order, sum1) in SumsAsOrders)
        {
            if (!order.IsMatch(said)) continue;
            said = order.Replace(said, sum1);
            break;
        }
        said = said.Replace("×", " x ", StringComparison.Ordinal).Replace("÷", " over ", StringComparison.Ordinal).Replace("*", " x ", StringComparison.Ordinal).Replace("/", " over ", StringComparison.Ordinal).Replace("+", " plus ", StringComparison.Ordinal).Replace("%", " percent", StringComparison.Ordinal);
        var words = Regex.Replace(Regex.Replace(said, "(?<=\\d) ?- ?(?=\\d)", " minus "), "\\ba (?=hundred|thousand|million)|(?:(?<=^)|(?<=\\b(?:plus|minus|add|less|times|x|by|over|and|of) ))(?=(?:hundred|thousand|million)\\b)", "one ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var sum = new System.Text.StringBuilder();
        var (at, numbers, signs) = (0, 0, 0);
        while (at < words.Length)
        {
            if (sum.Length > 0 || Sign(words, at).Length > 0)
            {
                var (sign, length) = Sign(words, at);
                if (sign.Length == 0 || length == 0) return null;
                (at, signs) = (at + length, signs + 1);
                sum.Append(sign);
            }
            if (at < words.Length && decimal.TryParse(words[at], System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var digits)) (sum, at) = (sum.Append(digits.ToString(System.Globalization.CultureInfo.InvariantCulture)), at + 1);
            else if (at < words.Length && NumberWords.Parse(words, at) is { IsOrdinal: false } n && n.End > at) (sum, at) = (sum.Append(((decimal)n.Value).ToString(System.Globalization.CultureInfo.InvariantCulture)), n.End);
            else return null;
            numbers++;
            if (at < words.Length && words[at] is "percent") (sum, at) = (sum.Append('%'), at + 1);
        }
        return numbers == 0 || signs == 0 ? null : sum.ToString();

        static (string Sign, int Length) Sign(string[] words, int at) => words[at..] switch
        {
            ["plus" or "add", ..] => ("+", 1),
            ["minus" or "less" or "-", ..] => ("-", 1),
            ["times" or "x" or "into", ..] => ("*", 1),
            ["multiplied" or "multiply", "by" or "with" or "into", ..] => ("*", 2),
            ["divided" or "divide", "by", ..] => ("/", 2),
            ["multiply" or "multiplied", ..] => ("*", 1),
            ["divide" or "divided" or "over" or "by" or "upon", ..] => ("/", 1),
            ["of", ..] => ("*", 1), // "ten percent of eighty"
            _ => ("", 0),
        };
    }

    private static readonly Regex ModeSaid = R("^(?:(?:switch|change|go|set it|put it)(?: back)? (?:to|in|into) |back to |open |use )?(?:the )?(?:standard|normal|basic|scientific|programmer)(?: (?:mode|calculator|view))?$");

    /// <summary>A page's own button for this, which knows more than the browser's key, or that of a window that asks ("Save", "Cancel").</summary>
    private static WebPlan? OwnButton(ScreenSnapshot screen, string name) =>
        (NewTab.InBrowser(screen) || Exact("cancel", screen, "button") is not null) && Exact(name, screen, "button") is { } button ? Opens(button) : null;

    // ---- back and on ---------------------------------------------------------------------------------------------------

    private const string PageOf = "(?:page|web ?page|site|website|web ?site|screen|step|place|folder)";
    private static readonly Regex BackSaid = R($"^(?:(?:(?:go|take me|move|bring me|get|head) back|back)(?: again)?(?: to)?(?: (?:(?:a|one|the|my|that) )?(?:(?:previous|last|other|earlier|first) )?{PageOf}| to (?:the|my) (?:search )?results)?(?: (?:before(?: this(?: one)?)?|i was on|we were on))?(?: (?<n>twice|\\w+ times|\\w+ pages))?|(?:(?:go|take me) to )?(?:the )?(?:previous|last|prior) (?:page|web ?page|site|website|screen)|(?:the )?page before(?: this(?: one)?)?)$");
    private static readonly Regex NextPage = R("^(?:(?:go|move|turn|skip|take me)(?: on)? to |open |show me |show )?(?:the )?next (?:page|slide)(?: of (?:the )?(?:results|list))?$");
    private static readonly Regex PageBefore = R("^(?:(?:go|move|turn|take me)(?: back)?(?: to)? |open |show me |show |back to )?(?:the )?(?:previous|prior|last) (?:page|slide)$");
    private static readonly string[] NextNames = ["next page", "next", "go to next page", "next results"];

    private static readonly Regex HomePage = R("^(?:(?:(?:go|take me|get)(?: back)? to|go(?: back)?|open|show(?: me)?|back to|click(?: on)?) )(?:(?:the|this site's|the site's|its|their) )?(?:(?:web)?site(?:'s)? )?(?:home ?page|main page|front page|start page|home)(?: of (?:this|the) (?:site|website|web ?page|page|app))?$");
    private static readonly string[] HomeNames = ["home", "home page", "homepage", "go to home page", "go to homepage", "main page", "front page"];
    private static readonly Regex RefreshSaid = R("^(?:refresh|reload|sync)(?: (?:it|this|that|again|(?:the |this |my )?(?:inbox|mail|mailbox|e-?mails?|messages?|list|folder|window|feed|results|screen|app|website|site|tab|timeline|news|scores?|view|video|document|data|files?|page|browser)))*$");

    private static WebPlan? Going(string text, ScreenSnapshot screen)
    {
        var process = NewTab.Process(screen);
        if (HomePage.IsMatch(text) && HomeNames.Select(n => Exact(n, screen)).FirstOrDefault(c => c is not null) is { } home) return Opens(home);
        // Gmail has a button for it; in Outlook F5 does nothing, and F9 gets the mail.
        if (RefreshSaid.IsMatch(text)) return Exact("refresh", screen, "button") is { } again ? Opens(again) : process.Equals("outlook", StringComparison.OrdinalIgnoreCase) ? Do("get new mail", "f9") : NewTab.InBrowser(screen) || F11Fills.Contains(process) || process.Equals("olk", StringComparison.OrdinalIgnoreCase) ? Do("refresh this", "f5") : null;
        if (Paged.Contains(process) && PageBefore.IsMatch(text) && !(process.Equals("winword", StringComparison.OrdinalIgnoreCase) && text.Contains("last", StringComparison.OrdinalIgnoreCase))) return Do("go to the page before", "page_up");
        if (BackSaid.Match(text) is { Success: true } back)
        {
            var before = text.Contains("previous", StringComparison.OrdinalIgnoreCase) ? new[] { "previous page", "previous" }.Select(n => Exact(n, screen)).FirstOrDefault(c => c is not null) : null;
            if (before is not null) return Opens(before);
            if (!NewTab.InBrowser(screen) && !process.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return Exact("back", screen) is { } button ? Opens(button) : null;
            return new WebPlan([Press("alt+left", Count(back))], "go back") { Here = true };
        }
        if (!NextPage.IsMatch(text)) return null;
        if (NextNames.Select(n => Exact(n, screen)).FirstOrDefault(c => c is not null) is { } next) return Opens(next);
        return NewTab.InBrowser(screen) || Paged.Contains(process) ? Do("go to the next page", "page_down") : null;
    }

    private static readonly HashSet<string> Paged = new(StringComparer.OrdinalIgnoreCase) { "winword", "acrobat", "acrord32", "sumatrapdf", "powerpnt" };

    // ---- the whole screen ------------------------------------------------------------------------------------------------

    private const string Whole = "full ?screen(?: mode| view)?";
    private static readonly Regex WholeSaid = R($"^(?:(?:make|turn|put|get|switch|change|show|watch|play|open|view|set) (?:(?:it|this|that|(?:the|this|my) (?:video|page|window|app|browser|movie|film|picture|photo|slides?|presentation))(?: (?:to|into|in|on|as))? )?(?:a |the )?|(?:go|enter|turn on|switch|view)(?: (?:to|into|in|on))? )?{Whole}$|^(?:make|let|have) (?:it|this|that|(?:the|this|my) (?:video|movie|film|clip|page|picture|photo|image|presentation|slides?|game)) (?:fill|take)(?: up)? the (?:whole |entire |full )?screen$");
    private static readonly Regex NotWhole = R($"^(?:(?:exit|leave|close|get out of|come out of|go out of|get me out of|turn off|stop|end|quit|disable|cancel)(?: the| this)? {Whole}|(?:not|no|no more) {Whole})$");

    /// <summary>Apps that fill the whole screen with F11, as a browser does.</summary>
    private static readonly HashSet<string> F11Fills = new(StringComparer.OrdinalIgnoreCase) { "code", "photos", "microsoft.media.player", "windowsterminal", "explorer", "devenv", "notepad++" };
    private static readonly Regex Again = R("^(?:(?:restore|un ?maximi[sz]e)(?: down)?(?: (?:it|this|the window|this window|the app))?|make (?:the|this) (?:windows?|app) (?:a (?:bit|little) |much )?smaller)$");
    private static readonly Regex WindowBigger = R("^(?:make (?:the|this) (?:window|app) (?:a (?:bit|little) |much )?(?:bigger|larger|as big as (?:possible|it can be|the screen)|fill the screen)|fill the (?:whole |entire )?screen)$");

    private static WebPlan? FullScreen(string text, ScreenSnapshot screen)
    {
        var browser = NewTab.InBrowser(screen);
        var key = browser || F11Fills.Contains(NewTab.Process(screen)) ? "f11" : NewTab.Process(screen).Equals("vlc", StringComparison.OrdinalIgnoreCase) ? "f" : null;
        if (NotWhole.IsMatch(text)) return PlayerButton(screen, "exit full screen") is { } exit ? Opens(exit) : key is not null ? Do("leave full screen", key) : null;
        if (WindowBigger.IsMatch(text)) return new WebPlan([new(SlmPlanner.Window, new JsonObject { ["action"] = "maximize" })], "maximize this window") { Here = true, Final = true };
        if (Again.IsMatch(text)) return new WebPlan([new(SlmPlanner.Window, new JsonObject { ["action"] = "restore" })], "restore this window") { Here = true, Final = true };
        if (!WholeSaid.IsMatch(text)) return null;
        if (PlayerButton(screen, "full screen") is { } button) return Opens(button);
        return key is not null ? Do("fill the whole screen", key) : new WebPlan([new(SlmPlanner.Window, new JsonObject { ["action"] = "maximize" })], "maximize this window") { Here = true, Final = true };
    }

    // ---- what is playing ---------------------------------------------------------------------------------------------------

    private const string Playable = "(?:(?:the|this|that|my) )?(?:video|song|music|movie|film|clip|audio|podcast|track|playback|show|episode|recording|playlist|radio)";
    /// <summary>What is started and stopped; "start recording" and "stop the show" are something else.</summary>
    private const string Played = "(?:(?:the|this|that|my) )?(?:video|song|music|movie|film|clip|audio|podcast|track|playback|episode|radio)";
    private static readonly Regex PauseSaid = R($"^(?:pause(?: (?:playing|watching))?(?: (?:it|this|that|now|{Playable}))*|(?:stop|halt)(?: playing| watching)? {Played}(?: now)?|stop playing(?: (?:it|this|that))?)$");
    private static readonly Regex PlaySaid = R($"^(?:(?:play|resume|unpause|continue|keep) (?:playing|watching)(?: (?:it|this|that|{Playable}))?|(?:play|resume|unpause)(?: (?:it|this|that|{Playable}))?(?: again| now)?|(?:start|continue) {Played}(?: again| now)?)$");
    private static readonly Regex NextSaid = R("^(?:(?:(?:go|skip|move|jump|switch)(?: on)? to |play |put on |start )?(?:the )?(?:next|following) (?:song|track|video|episode|tune|clip|one)|(?:skip|change) (?:this |the |that )?(?:song|track|video|episode|tune|music)|(?:skip|next)(?: (?:it|this one|that one))?)$");
    private static readonly Regex PreviousSaid = R("^(?:(?:(?:go back|go|skip back|skip|move|jump|switch|back)(?: on)? to |play |put on )?(?:the )?(?:previous|last) (?:song|track|video|episode|tune|clip)(?: again)?|(?:the )?(?:song|track|video) before(?: this(?: one)?)?)$");
    private static readonly Regex SkipAd = R("^skip(?: (?:it|this|(?:(?:the|this|these|that|all) )?(?<ad>ads?|advert|adverts|advertisements?|commercials?|intro|recap|trailer)))?(?: now)?$");
    /// <summary>What the button of an advertisement says after "Skip"; not "Skip navigation".</summary>
    private static readonly HashSet<string> Skipped = new(StringComparer.Ordinal) { "ad", "ads", "intro", "recap", "advert", "advertisement", "trailer", "credits", "opening", "video", "now" };
    private static readonly Regex Captions = R("^(?:(?:turn on|turn off|switch on|switch off|show|hide|enable|disable|toggle|put on|remove|get)(?: me)? (?:the )?(?:subtitles?|captions?|closed captions|cc)|(?:turn|switch|put) (?:the )?(?:subtitles?|captions?|closed captions) (?:on|off)|(?:subtitles?|captions?)(?: on| off| please)?)$");
    private static readonly Regex Seek = R("^(?:(?:skip|go|jump|move|fast ?forward|forward|rewind|seek|scrub)(?: (?:the|this) video)?)(?: (?<way>ahead|forwards?|on|back|backwards?))?(?: by)? (?<n>[\\w ]{1,14}?) (?<unit>seconds?|minutes?)(?: (?<way>ahead|forwards?|on|back|backwards?))?(?: in (?:the|this) video)?$");

    private static WebPlan? Playing(string text, ScreenSnapshot screen)
    {
        if (SkipAd.Match(text) is { Success: true } ad)
        {
            if (screen.Controls.Where(c => c.Enabled && c.Patterns.Contains(ControlPattern.Invoke) && NameParts(c.Name) is { Count: > 0 } words && words[0] == "skip" && words.Skip(1).All(Skipped.Contains)).DistinctBy(c => c.Name).ToList() is [var skip]) return Opens(skip) with { Says = "skip it" };
            if (ad.Groups["ad"].Success) return new WebPlan([], "skip it") { Nothing = "There is no Skip button on the screen yet" };
        }
        // The media key starts what is paused, and pauses what is playing: never when the player says that it is so already.
        if (PauseSaid.IsMatch(text)) return PlayerButton(screen, "pause") is { } pause ? Opens(pause) with { Says = "pause" } : PlayerButton(screen, "play") is not null ? new WebPlan([], "pause") { Nothing = "It is paused already", Already = true } : Media("play_pause", "pause");
        if (PlaySaid.IsMatch(text))
        {
            // At its end a video has "Replay" in the place of "Play".
            if ((PlayerButton(screen, "play") ?? PlayerButton(screen, "replay")) is { } play) return Opens(play) with { Says = "play" };
            if (PlayerButton(screen, "pause") is not null && text.EndsWith(" again", StringComparison.OrdinalIgnoreCase) && ToPlayer(screen, "play it from the start", "0") is { } anew) return anew;
            var several = screen.Controls.Count(c => Lasts.IsMatch(c.Name)) > 1;
            if (PlayerButton(screen, "pause") is not null && !several) return new WebPlan([], "play") { Nothing = "It is playing already", Already = true };
            // On a page full of videos "play the video" says too little.
            return several && text.Contains("video", StringComparison.OrdinalIgnoreCase) ? null : Media("play_pause", "play");
        }
        if (NextSaid.IsMatch(text))
        {
            if (PlayerButton(screen, "next") is { } next) return Opens(next) with { Says = "go to the next one" };
            return Kind.IsMatch(text) ? Media("next", "go to the next one") : null; // "next" alone could be anything
        }
        if (PreviousSaid.IsMatch(text)) return PlayerButton(screen, "previous") is { } before ? Opens(before) with { Says = "go to the one before" } : Media("previous", "go to the one before");
        if (Captions.IsMatch(text)) return (PlayerButton(screen, "subtitles") ?? PlayerButton(screen, "captions") ?? PlayerButton(screen, "closed captions")) is { } cc ? Opens(cc) : null;
        return Seek.Match(text) is { Success: true } seek ? Skips(seek, screen) : null;
    }

    private static readonly Regex Kind = R("\\b(?:song|track|video|episode|tune|clip|music)\\b");

    private static WebPlan Media(string value, string says) => new([new(SlmPlanner.SystemSet, new JsonObject { ["property"] = "media", ["value"] = value })], says);

    /// <summary>
    /// The player's own button: "Pause", "Next (SHIFT+n)", "Full screen keyboard shortcut f", "Subtitles/closed captions". Not
    /// "Play Funny cats of the year", which is a video.
    /// </summary>
    private static ControlInfo? PlayerButton(ScreenSnapshot screen, string name)
    {
        var said = Parts(name);
        return screen.Controls.Where(c => c.Enabled && c.ControlType.EndsWith("Button", StringComparison.Ordinal) && NameParts(c.Name) is var words && words.Count >= said.Count && words.Take(said.Count).SequenceEqual(said)
                && words.Skip(said.Count).All(ButtonWords.Contains) && !(name != "exit full screen" && words.Contains("exit")))
            .DistinctBy(c => c.Name).ToList() is [var only] ? only : null;
    }

    private static readonly HashSet<string> ButtonWords = new(StringComparer.Ordinal) { "keyboard", "shortcut", "video", "track", "song", "closed", "captions", "subtitles", "off", "on", "mode", "shift", "n", "p", "k", "f", "c", "m", "cc", "button" };

    /// <summary>YouTube goes ten seconds back with J and on with L.</summary>
    private static WebPlan? Skips(Match match, ScreenSnapshot screen)
    {
        if (Whole100(match.Groups["n"].Value) is not { } n) return null;
        var seconds = match.Groups["unit"].Value.StartsWith("min", StringComparison.OrdinalIgnoreCase) ? n * 60 : n;
        var back = match.Groups["way"].Value.StartsWith("back", StringComparison.OrdinalIgnoreCase) || match.Value.StartsWith("rewind", StringComparison.OrdinalIgnoreCase);
        var tens = (int)Math.Round(seconds / 10.0, MidpointRounding.AwayFromZero);
        return tens is < 1 or > 30 ? null : ToPlayer(screen, $"go {(back ? "back" : "ahead")} {tens * 10} seconds", back ? "j" : "l", tens);
    }

    // ---- sound and light -----------------------------------------------------------------------------------------------------

    private const string Property = "(?:(?:the|my|this) )?(?:(?:system|computer|laptop|screen|display|master|speaker|pc)(?:'s)? )?(?<what>volume|sound|brightness)(?: level| levels)?(?: (?:of|on) (?:the|my|this) (?:screen|computer|laptop|display|pc|video|speakers?))?";
    private const string Percent = "(?:(?<word>full|max|maximum|the max(?:imum)?|the highest|highest|its highest|half|half way|halfway|min|minimum|the min(?:imum)?|the lowest|lowest|its lowest)|(?<number>[\\w ]{1,24}?|\\d{1,3}) ?(?:percent|per cent|%)|(?<number>\\d{1,3}|\\w+(?: \\w+)?))";
    private const string ABit = "(?: (?<bit>(?:just )?a (?:tiny |little )?(?:bit|little)(?: more)?|slightly|some more|more|again|further|a lot(?: more)?|much(?: more)?|way))?";
    private static readonly Regex LevelTo = R($"^(?:(?:set|turn|put|change|make|bring|take|keep|adjust|get|move)(?: (?<dir>up|down))? |(?<dir>increase|decrease|reduce|raise|lower|drop) )?{Property}(?: (?<dir>up|down))?(?: (?<prep>to|at|by|on))? {Percent}$");
    private static readonly Regex LevelWord = R("^(?<word>full|maximum|max|highest|half|minimum|min|lowest) (?<what>volume|sound|brightness)$");
    private static readonly Regex LevelMore = R($"^(?:(?:(?:turn|bring|put|move|crank|pump|make)(?: (?<dir>up|down))? |(?<dir>increase|decrease|reduce|raise|lower|drop|boost|dim) )?{Property}(?: (?<bit>way|a lot|a (?:little )?bit|a little))?(?: (?<dir>up|down|higher|lower|louder|brighter))?{ABit}|(?:(?:make|turn|play|get|put) (?:it|this|that|{Playable}|(?:the|my|this) (?:sound|volume|computer|laptop|pc|screen|display)) )?{{0}}(?<q>louder|quieter|brighter|darker|dimmer){ABit})$".Replace("{0}", "(?:(?<bit>a (?:little |tiny )?(?:bit|little|lot)|much|slightly|way) )?", StringComparison.Ordinal));
    private static readonly Regex DimScreen = R($"^(?:dim|darken|brighten)(?: up)? (?:it|this|(?:the|my|this) (?:screen|display|laptop))(?: down)?{ABit}$");
    private static readonly Regex MuteSaid = R("^(?:(?<off>un ?mute|un-mute)|mute|silence)(?: (?:it|this|that|everything|all|(?:the |my |this )?(?:volume|sounds?|audio|computer|laptop|pc|speakers?|system|music|(?<video>video|tab))))?$");
    private static readonly Regex SoundOff = R("^(?:(?:turn|switch) (?<s>on|off) (?:the |my )?(?:sounds?|volume|audio|speakers?)|(?:turn|switch) (?:the |my )?(?:sounds?|volume|audio|speakers?)(?: back)? (?<s>on|off)|(?:sounds?|volume|audio) (?<s>on|off))$");

    private static WebPlan? Loudness(string text, ScreenSnapshot screen)
    {
        Match match;
        if ((match = SoundOff.Match(text)).Success) return Mutes(match.Groups["s"].Value.Equals("off", StringComparison.OrdinalIgnoreCase));
        if ((match = MuteSaid.Match(text)).Success)
        {
            var on = !match.Groups["off"].Success;
            return match.Groups["video"].Success && PlayerButton(screen, on ? "mute" : "unmute") is { } button ? Opens(button) : Mutes(on);
        }
        if ((match = LevelWord.Match(text)).Success) return Level(What(match), Named(match.Groups["word"].Value));
        if ((match = LevelTo.Match(text)).Success && (match.Groups["word"].Success ? Named(match.Groups["word"].Value) : Whole100(match.Groups["number"].Value)) is { } level)
        {
            // "Turn the volume up ten" and "by ten" are ten more; "increase the volume to fifty" is fifty.
            var by = match.Groups["prep"].Value.Equals("by", StringComparison.OrdinalIgnoreCase) || !match.Groups["prep"].Success && match.Groups["dir"].Success && match.Groups["number"].Success;
            return !by ? Level(What(match), level) : Less(match.Groups["dir"].Value) is { } less ? Changes(What(match), $"{(less ? "-" : "+")}{level}") : null;
        }
        if ((match = LevelMore.Match(text)).Success)
        {
            var q = match.Groups["q"].Value.ToLowerInvariant();
            var what = q.Length == 0 ? What(match) : q is "louder" or "quieter" ? "volume" : "brightness";
            if ((q.Length > 0 ? q is "quieter" or "darker" or "dimmer" : Less(match.Groups["dir"].Value)) is not { } less) return null;
            return Changes(what, match.Groups["bit"].Value.ToLowerInvariant() is { } bit && (bit.Contains("lot", StringComparison.Ordinal) || bit.Contains("much", StringComparison.Ordinal) || bit == "way") ? less ? "-30" : "+30" : less ? "down" : "up");
        }
        return DimScreen.IsMatch(text) ? Changes("brightness", text.StartsWith("bright", StringComparison.OrdinalIgnoreCase) ? "up" : "down") : null;

        static string What(Match said) => said.Groups["what"].Value.Equals("brightness", StringComparison.OrdinalIgnoreCase) ? "brightness" : "volume";
        static int Named(string word) => word.Contains("half", StringComparison.OrdinalIgnoreCase) ? 50 : word.Contains("min", StringComparison.OrdinalIgnoreCase) || word.Contains("low", StringComparison.OrdinalIgnoreCase) ? 0 : 100;
        static bool? Less(string dir) => dir.ToLowerInvariant() switch { "up" or "increase" or "raise" or "boost" or "higher" or "louder" or "brighter" => false, "" => null, _ => true };
        static WebPlan Mutes(bool on) => Sets("mute", "value", on ? "on" : "off", on ? "mute the sound" : "turn the sound back on");
        static WebPlan Level(string what, int to) => Sets(what, "value", to, $"set the {what} to {to}");
        static WebPlan Changes(string what, string by) => Sets(what, "change", by, $"turn the {what} {(by is "down" || by[0] == '-' ? "down" : "up")}");
        static WebPlan Sets(string property, string how, JsonNode value, string says) => new([new(SlmPlanner.SystemSet, new JsonObject { ["property"] = property, [how] = value })], says);
    }

    private static readonly Regex TooMuchSaid = R("^(?:(?:(?:it|this|that|(?<what>(?:the|my|this) (?:volume|brightness|sound|music|video|song|audio|movie|screen|display|laptop))) (?:is|was|sounds|looks|seems)|it's|its|that's|thats|this's) )?(?:(?:a (?:little )?bit|a little|way|much|far|just|still) )*too (?<how>loud|noisy|quiet|silent|soft|bright|dark|dim|low|high)$");
    private static readonly Regex TurnIt = R("^turn (?:it|this|that) (?<way>up|down)(?: (?:a (?:little )?(?:bit|little)|a little bit|a lot|more|some more|again|further))*$");
    private static readonly Regex NotHeard = R("^i (?:can't|cant|cannot|can not|can hardly|can barely) hear (?:it|this|that|anything|a thing|the (?:video|sound|music|song|audio|movie))$");

    /// <summary>"It's too loud", with the talk key held: what is too much gets less.</summary>
    private static WebPlan? TooMuch(string text)
    {
        if (TurnIt.Match(text) is { Success: true } turn) return new WebPlan([new(SlmPlanner.SystemSet, new JsonObject { ["property"] = "volume", ["change"] = turn.Groups["way"].Value.ToLowerInvariant() })], $"turn the volume {turn.Groups["way"].Value.ToLowerInvariant()}");
        var how = NotHeard.IsMatch(text) ? "quiet" : TooMuchSaid.Match(text).Groups["how"].Value.ToLowerInvariant();
        if (how.Length == 0) return null;
        var of = Parts(TooMuchSaid.Match(text).Groups["what"].Value).LastOrDefault() ?? "";
        if (how is "low" or "high" && of is not ("volume" or "sound" or "audio" or "music" or "brightness")) return null; // "it's too high" may be a price
        var what = how is "bright" or "dark" or "dim" || of == "brightness" ? "brightness" : "volume";
        var less = how is "loud" or "noisy" or "bright" or "high";
        return new WebPlan([new(SlmPlanner.SystemSet, new JsonObject { ["property"] = what, ["change"] = less ? "down" : "up" })], $"turn the {what} {(less ? "down" : "up")}");
    }

    /// <summary>"Sixty five", "65", "a hundred": a whole number up to a hundred, or null.</summary>
    private static int? Whole100(string said)
    {
        var words = Parts(said.Replace("%", "", StringComparison.Ordinal)).SkipWhile(w => w is "a" or "an").ToList();
        if (words.Count == 0) return said.Trim().Equals("a", StringComparison.OrdinalIgnoreCase) ? 1 : null;
        if (words is ["zero"] or ["0"]) return 0;
        return NumberWords.Parse(words, 0) is { IsOrdinal: false, IsDecimal: false } n && n.End == words.Count && n.Value is >= 0 and <= 100 ? (int)n.Value : null;
    }

    // ---- switches and settings -------------------------------------------------------------------------------------------------

    private const string SwitchNames = "wi ?-?fi|wireless|blue ?tooth|night light|blue light filter|dark mode|dark theme|light mode|light theme|air ?plane mode|aeroplane mode|flight mode|do not disturb|dnd|focus assist|battery saver|energy saver|power saver|mobile hotspot|hotspot|live captions|magnifier|narrator";
    private static readonly Regex SwitchSaid = R($"^(?:(?:turn|switch|put)(?: back)? (?<s>on|off) (?:the |my )?(?<x>{SwitchNames})|(?<do>enable|activate|disable|deactivate) (?:the |my )?(?<x>{SwitchNames})|(?:turn|switch|put) (?:the |my )?(?<x>{SwitchNames})(?: back)? (?<s>on|off)|(?<x>{SwitchNames}) (?<s>on|off))$");
    private static readonly Regex SettingsSaid = R("^(?:open up|open|go to|show me|show|bring up|take me to|launch|view|check) (?:the |my )?(?<x>.{2,30}?) settings(?: page| menu)?$");

    private const string TheLook = "(?:it|this|everything|windows|(?:the|my) (?:pc|computer|laptop|screen|system|display|colou?rs?|theme|look))";
    private static readonly Regex LookSaid = R($"^(?:(?:(?:switch|change|go|turn|set|put|move|flip)(?: {TheLook})?(?: (?:over|back))?(?: (?:to|into|in|on))?(?: the)?|use(?: the)?|make {TheLook}|give me) )?(?<x>dark|light) (?:mode|theme)$|^(?:change|set|switch|make|turn) (?:the |my )?(?:theme|colou?rs?|windows)(?: (?:to|into))? (?<x>dark|light)$");

    private WebPlan? Switching(string text, ScreenSnapshot screen)
    {
        if (LookSaid.Match(text) is { Success: true } mode)
        {
            var dark = mode.Groups["x"].Value.Equals("dark", StringComparison.OrdinalIgnoreCase);
            return new WebPlan([new(SlmPlanner.SystemSet, new JsonObject { ["property"] = "dark_mode", ["value"] = dark ? "on" : "off" })], $"turn {(dark ? "dark" : "light")} mode on");
        }
        if (SwitchSaid.Match(text) is { Success: true } match)
        {
            var on = match.Groups["do"].Success ? match.Groups["do"].Value.ToLowerInvariant() is "enable" or "activate" : match.Groups["s"].Value.Equals("on", StringComparison.OrdinalIgnoreCase);
            var what = TextNorm.Simplify(match.Groups["x"].Value) switch
            {
                "wi fi" or "wifi" or "wireless" => "wifi", "blue tooth" => "bluetooth", "blue light filter" => "night light", "aeroplane mode" or "air plane mode" or "flight mode" => "airplane mode",
                "dnd" or "focus assist" => "do not disturb", "energy saver" or "power saver" => "battery saver", "hotspot" => "mobile hotspot", var name => name,
            };
            var state = on ? "on" : "off";
            var says = $"turn {(what == "wifi" ? "Wi-Fi" : what == "bluetooth" ? "Bluetooth" : what)} {state}";
            if (what is "dark mode" or "dark theme" or "light mode" or "light theme")
                return new WebPlan([new(SlmPlanner.SystemSet, new JsonObject { ["property"] = "dark_mode", ["value"] = what.StartsWith("dark", StringComparison.Ordinal) == on ? "on" : "off" })], says);
            // Windows has no key for it: its page in Settings, and the switch there.
            return new WebPlan([new(SlmPlanner.Open, new JsonObject { ["target"] = $"{what} settings" }), new(SlmPlanner.UiToggle, new JsonObject { ["target"] = what, ["state"] = state })], says);
        }
        // "Open chrome settings" is not a page of Windows.
        if (SettingsSaid.Match(text) is not { Success: true } page || IsApp(page.Groups["x"].Value, screen)) return null;
        var said = SettingsCatalogKey(page.Groups["x"].Value);
        return Settings.Pages.FirstOrDefault(p => p.Said.Contains(said, StringComparer.Ordinal)) is { } found ? new WebPlan([new(SlmPlanner.Open, new JsonObject { ["target"] = $"{page.Groups["x"].Value} settings" })], $"open the {found.Name} settings") : null;
    }

    private static string SettingsCatalogKey(string said) => Config.SettingsCatalog.Key(said);

    /// <summary>data/settings-catalog.yaml: the pages of Windows' Settings.</summary>
    public Config.SettingsCatalog Settings { get; init; } = Config.SettingsCatalog.Empty;

    // ---- what the PC knows itself -------------------------------------------------------------------------------------------------

    private const string WhatIs = "(?:what is|what's|whats|what are|what're|tell me|show me|check|say|give me)";
    private const string Now = "(?: (?:right )?now| today| at the moment| currently)?";
    private static readonly Regex TimeSaid = R($"^(?:(?:do you know |tell me |check )?what time (?:is it|it is)|{WhatIs} (?:the )?(?:current |exact )?time(?: is it)?|(?:the )?(?:current )?time){Now}$");
    private static readonly Regex DateSaid = R($"^(?:(?:do you know |tell me |check )?(?:what|which) (?:day|date)(?: of the (?:week|month))? (?:is it|it is|is today|today is|is this)|{WhatIs} (?:the )?(?:current )?(?:date|day)(?: today)?|{WhatIs} (?:today|today's date|todays date|today's day)|today's date|todays date){Now}$");
    private const string Pc = "(?:(?:the|my|this) )?(?:laptop|computer|pc|battery|device)";
    private static readonly Regex BatterySaid = R(
        $"^(?:how much (?:battery|charge|power|juice)(?: (?:life|charge|power|percentage))?(?: (?:is|do i have|have i got|is there|does {Pc} have))?(?: (?:left|remaining|still left))?(?: (?:on|in) {Pc})?"
        + $"|(?:{WhatIs}|how is|how's|hows) (?:(?:the|my|current) )*(?:(?:laptop|computer|pc) )?(?:battery|charge)(?: (?:level|percentage|percent|status|life|charge|at|doing|left|looking))*"
        + $"|(?:the |my )?battery(?: (?:level|percentage|percent|status|life|check|left))?|(?:is|are) (?:it|{Pc}) (?:still )?(?:charging|charged|plugged in|on battery|low on battery)|am i (?:charging|plugged in|on battery)){Now}$");
    private static readonly Regex LevelSaid = R(
        $"^(?:{WhatIs} (?:(?:the|my|current) )*(?<x>volume|brightness)(?: (?:level|at|set at|set to))*|what (?<x>volume|brightness) (?:is it|am i on|are we on|is it at)|how (?<x>loud|bright) is (?:it|the sound|the volume|the screen|my screen|this)(?: set)?|(?:the )?(?:current )?(?<x>volume|brightness) level){Now}$");
    private static readonly Regex MutedSaid = R("^(?:is|are) (?:it|the (?:sound|volume|audio|speakers?)|my (?:sound|volume|laptop|computer|pc|speakers?)|this) (?:muted|on mute)$");

    /// <summary>"What time is it", "how much battery is left", "what's the volume": read from Windows, at once and without the model.</summary>
    private static WebPlan? Telling(string text)
    {
        var property = TimeSaid.IsMatch(text) && text.Contains(' ') ? "time" : DateSaid.IsMatch(text) ? "date" : BatterySaid.IsMatch(text) ? "battery" : MutedSaid.IsMatch(text) ? "mute"
            : LevelSaid.Match(text) is { Success: true } level ? level.Groups["x"].Value.ToLowerInvariant() is "volume" or "loud" ? "volume" : "brightness" : null;
        return property is null ? null
            : new WebPlan([new(SlmPlanner.SystemGet, new JsonObject { ["property"] = property })], property switch { "time" => "say what time it is", "date" => "say what day it is", "mute" => "see if the sound is off", _ => $"read the {property}" });
    }

    // ---- what only the web knows ---------------------------------------------------------------------------------------------------

    private static readonly Regex Weather = R("^(?:(?:what is|what's|whats|how is|how's|hows|tell me|show me|check|get me|give me|see) )?(?:(?:the|today's|todays|tomorrow's|tomorrows|this week's) )*(?:weather|temperature)(?: (?:forecast|report))?(?: (?:like|going to be|look like|looking like|be))*(?<rest>(?: (?:in|for|at|today|tomorrow|tonight|now|right now|outside|this|next|on) ?.{0,40})?)$|^(?:is it|will it)(?: going to)? (?:rain|raining|snow|snowing|hot|cold|sunny)(?<rest>(?: (?:today|tomorrow|tonight|outside|now|right now|this (?:week|weekend|morning|afternoon|evening)|on [a-z]+day|in (?!here|there|this|the )[a-z ]{2,30}))*)$");

    /// <summary>The model cannot know the weather; a search does.</summary>
    private WebPlan? Asking(string text, ScreenSnapshot screen)
    {
        if (Online(text, screen) is { } online) return online;
        // "Show me the weather" on a page with a link to it.
        if (WebWords.GoesOn(text) || Weather.Match(text) is not { Success: true } match || match.Groups["rest"].Length == 0 && !text.StartsWith("wh", StringComparison.OrdinalIgnoreCase) && Exact("weather", screen) is not null) return null;
        return LooksUp($"weather{match.Groups["rest"].Value.Replace(" outside", "", StringComparison.OrdinalIgnoreCase)}".Trim(), screen);
    }

    private static readonly Regex OnTheWeb = R("^(?:(?:the )?(?:web|internet|net)|google|online) for (?=\\S)");

    private WebPlan LooksUp(string words, ScreenSnapshot screen)
    {
        words = OnTheWeb.Replace(words, ""); // "search the web for shoes", with Word in front
        List<PlannedStep> steps = [Press("ctrl+t"), Text(words), Press("enter")];
        if (!NewTab.InBrowser(screen)) steps.Insert(0, Open(NewTab.Browser("", screen, installed)));
        return new WebPlan(steps, $"search the web for “{words}”");
    }

    private const string Asked = "(?:(?:what is|what's|whats|what are|tell me|show me|show|check|get me|give me|find me|find|see|search for|search|open up|open|read me|read|play|watch|go to|bring up|pull up|load) )?(?:(?:the|today's|todays|latest|current|live|this|my|new|todays) )*";
    /// <summary>What changes from day to day: the news, a score, a price.</summary>
    private static readonly Regex OfToday = R($"^{Asked}(?<x>(?:(?:[a-z]+ ){{0,3}})(?:news|headlines)(?: (?:today|now|of today|about .{{2,30}}|on .{{2,30}}|from .{{2,30}}|in .{{2,30}}))?|(?:[a-z]+ ){{0,3}}(?:match )?(?:scores?|scorecard|points table)(?: (?:today|now|of .{{2,30}}|in .{{2,30}}))?|(?:[a-z]+ ){{0,3}}(?:share|stock|gold|silver|petrol|diesel|fuel|bitcoin|dollar|euro|crypto) (?:price|rate|value)s?(?: (?:today|now|of .{{2,30}}|in .{{2,30}}))?|(?:share |stock |market )?(?:price|rate) of .{{2,40}}|exchange rate(?: .{{2,30}})?)$");
    private static readonly Regex NearHere = R($"^(?:(?:find|show|search for|search|look for|get|where is|where's|where are|is there|are there)(?: me)? )?(?<x>.{{3,40}} (?:near me|nearby|near by|near here|near my (?:home|house|office|place)|around me|around here|close to me|close by|in my area))$");
    private const string NoSentence = "(?!.*\\b(?:is|are|was|were|needs?|has|have|had|looks?|seems?|goes|went|will|would|should|must|can|could|but|because)\\b)";
    private static readonly Regex TheWay = R($"^(?:show|give|get|find|tell|search|search for|open)(?: me)? (?:the )?(?<x>(?:directions?|route|way|distance) (?:to|from|between) {NoSentence}.{{3,60}})$|^(?<x>(?:directions|route|distance) (?:to|from|between) {NoSentence}.{{3,60}})$|^(?<x>(?:how far is it (?:to|from)|how (?:to reach|do i get to|far is)) .{{3,60}})$");
    private static readonly Regex SomeGood = R("^(?:find me|find|show me|get me|look for|give me|suggest me|suggest|recommend me|recommend) (?:(?:an?|some|any|the|one) )?(?<x>(?:(?:good|best|great|nice|cheap|cheapest|top|top \\w+|popular|easy|quick|simple|famous|healthy|funny|affordable|latest|new) )+(?<what>\\w+)(?: .{2,60})?)$");
    /// <summary>What is on the PC, or on the page: "find the latest email".</summary>
    private static readonly Regex OnThePc = R("\\b(?:e-?mails?|mails?|messages?|files?|folders?|documents?|downloads?|screen ?shots?|tabs?|windows?|chats?|notifications?|one|ones|items?|settings|results?|comments?|updates?|version|line|page|post|reply|orders?)\\b");

    /// <summary>"Show me the news", "restaurants near me", "find a good recipe for soup": the model knows none of it, and the web does. What the screen calls so comes first.</summary>
    private WebPlan? Online(string text, ScreenSnapshot screen)
    {
        var today = OfToday.Match(text);
        if (today.Success && (Exact(today.Groups["x"].Value, screen) ?? Exact(Regex.Replace(today.Groups["x"].Value, "^(?:.* )?(news|headlines|scores?)$", "$1", RegexOptions.IgnoreCase), screen)) is not null) return null;
        var match = today.Success ? today : NearHere.Match(text) is { Success: true } near ? near : TheWay.Match(text) is { Success: true } way ? way : SomeGood.Match(text);
        if (!match.Success || WebWords.MoreToDo.IsMatch(text) || WebWords.Elsewhere.IsMatch(text) || UnfinishedWords.All(match.Groups["x"].Value)) return null;
        if (match.Groups["what"].Success && (OnThePc.IsMatch(text) || SearchBox(screen) is not null || !text.Contains(" for ", StringComparison.OrdinalIgnoreCase) && WordCount(match.Groups["x"].Value) < 3)) return null;
        return LooksUp(text.StartsWith("how", StringComparison.OrdinalIgnoreCase) ? text : match.Groups["x"].Value, screen);
    }

    private static readonly Regex SomeSite = R("^(?:open up|open|go to|visit|show me|take me to|launch|load) (?:the )?(?<x>.{2,40}?)(?:'s)? (?:official )?(?:web ?site|site|portal)$");
    private static readonly Regex NoSite = R("^(?:the|this|that|a|an|my|another|other|same|new|next|previous|last|first|second|third|web|main|old|full|mobile|desktop|whole|official|own)\\b");

    /// <summary>"Open the ICICI bank website", which is none of the websites known by name: a search shows it.</summary>
    private WebPlan? SiteOf(string text, ScreenSnapshot screen) =>
        SomeSite.Match(text) is { Success: true } match && !NoSite.IsMatch(match.Groups["x"].Value) && !WebWords.MoreToDo.IsMatch(text) ? LooksUp($"{match.Groups["x"].Value} website", screen) : null;

    // ---- the PC itself ---------------------------------------------------------------------------------------------------------------

    private const string ThePc = "(?:the |my |this )?(?:computer|laptop|pc|machine|system|windows)";
    private static readonly Regex PowerSaid = R($"^(?:(?<off>shut ?down|turn off|power off|power down|switch off) {ThePc}|(?<off>shut) {ThePc} down|(?<off>turn|switch) {ThePc} off|(?<again>restart|reboot) {ThePc}|(?<sleep>put) {ThePc} to sleep|(?<sleep>sleep) {ThePc}|(?<out>log off|log out|sign out|sign off|log me out|sign me out)(?: of)? {ThePc})$");

    /// <summary>
    /// "Restart the computer": the menu of Win+X, "Shut down or sign out", and there U, R, S or I. Always asked about first. Windows
    /// itself waits for programs with something unsaved.
    /// </summary>
    private static WebPlan? Power(string text)
    {
        if (PowerSaid.Match(text) is not { Success: true } match) return null;
        var (key, says) = match.Groups["off"].Success ? ("u", "shut down the computer") : match.Groups["again"].Success ? ("r", "restart the computer") : match.Groups["sleep"].Success ? ("s", "put the computer to sleep") : ("i", "sign out of Windows");
        return new WebPlan([Press("win+x"), Press("u"), Press(key)], says) { Sure = false, Final = true };
    }
}
