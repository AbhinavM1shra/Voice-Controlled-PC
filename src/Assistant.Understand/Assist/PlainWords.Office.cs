using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

/// <summary>
/// 29 Dec 2026: what Windows itself, Word, Excel, PowerPoint and Outlook have keys for: "show my clipboard", "open the
/// notifications", "insert a row", "go to cell b five", "start the slide show", "new meeting". Of 130 such requests 56 worked;
/// the rest waited for the model, which knows hardly any of these keys.
/// </summary>
public sealed partial class PlainWords
{
    /// <param name="Keys">What is pressed, one after another. One that begins with "&gt;" is typed.</param>
    private sealed record Shortcut(string Says, string[] Keys, Regex Said)
    {
        public WebPlan Plan(bool here = true) => new([.. Keys.Select(k => k[0] == '>' ? Text(k[1..]) : Press(k))], Says) { Here = here, Final = Keys.Length > 1 };
    }

    private static Shortcut S(string says, string keys, params string[] said) => new(says, keys.Split(' '), R(string.Join('|', said.Select(s => $"^(?:{s})$"))));

    private static WebPlan? Of(Shortcut[] table, string text, bool here = true) => table.FirstOrDefault(s => s.Said.IsMatch(text))?.Plan(here);

    // ---- Windows ----------------------------------------------------------------------------------------------------------

    private const string Bring = "(?:(?:show|open|open up|see|view|go to|bring up|pull up|take me to|launch|start|use|get|give me|display)(?: me| up)?(?: the| my| an?)*)";
    private const string Ends = "(?:close|hide|stop|turn off|switch off|exit|disable|quit|end)(?: the| my)?";
    private const string Desktop = "(?:virtual )?desktop";
    private const string MyScreen = "(?:(?:the|my|this) )?(?:screen|display|desktop|monitor|laptop screen)";

    /// <summary>What Windows shows over the window in front, or does to it.</summary>
    private static readonly Shortcut[] PanelsHere =
    [
        S("show what was copied", "win+v", $"{Bring} clipboard(?: history| manager| items)?", "paste from (?:the |my )?clipboard(?: history)?", "(?:what is|what's|whats) (?:on|in) (?:the|my) clipboard", "clipboard history", "(?:show|see)(?: me)? (?:what|everything|all(?: that)?) i(?: have|'ve)? copied"),
        S("show the emojis", "win+period", $"{Bring} emojis?(?: (?:panel|picker|keyboard|menu|list|window))?", "(?:insert|add|put(?: in)?|type|pick|choose)(?: an?| some| the)? (?:emojis?|smileys?)"),
        S("open the menu of the right mouse button", "shift+f10", $"{Bring} (?:context|right[- ]?click|shortcut) menu", "right[- ]?click(?: (?:here|it|this|on (?:it|this)))?"),
        S("show or hide the keyboard on the screen", "ctrl+win+o", $"(?:{Bring}|{Ends}|turn on|enable) (?:on[- ]?screen|virtual|touch) keyboard"),
    ];

    private static readonly Shortcut[] Panels =
    [
        S("open the quick settings", "win+a", $"{Bring} (?:quick settings|(?:action|control) cent(?:er|re))(?: panel)?"),
        S("show the notifications", "win+n", $"{Bring} (?:(?:new|all) )?notifications?(?: (?:cent(?:er|re)|panel|tray|list|area))?", "(?:do i have|are there|check)(?: any| my| the| new)* notifications?"),
        S("open the Run box", "win+r", $"{Bring} run (?:box|dialog(?: box)?|window|command|prompt)"),
        S("open the search of Windows", "win+s", $"{Bring} (?:(?:windows|pc|computer|start menu) search(?: (?:bar|box))?|search (?:bar|box) of (?:windows|the start menu))", "search (?:windows|(?:the|my|this) (?:computer|pc|laptop))"),
        S("make a new desktop", "ctrl+win+d", $"(?:create|make|add)(?: me)? (?:an? |another |one more )?(?:(?:new|another|extra|second|third) )?{Desktop}", $"(?:open|start|give me)(?: me)? (?:an? )?(?:(?:new|another|extra|second) {Desktop}|virtual desktop)", $"new {Desktop}"),
        S("go to the next desktop", "ctrl+win+right", $"(?:(?:go|switch|move|change|jump)(?: on| over)? to |show(?: me)? |open )?(?:the )?next {Desktop}", $"(?:(?:go|switch|move)(?: over)? to )?(?:the )?{Desktop} (?:on|to) the right", "(?:switch|change) (?:the )?desktops?"),
        S("go to the desktop before", "ctrl+win+left", $"(?:(?:go|switch|move|change|jump)(?: back| over)? to |show(?: me)? |open |back to )?(?:the )?(?:previous|last|first|other) {Desktop}", $"(?:(?:go|switch|move)(?: back| over)? to )?(?:the )?{Desktop} (?:on|to) the left"),
        S("close this desktop", "ctrl+win+f4", $"(?:close|remove|delete|shut|get rid of) (?:this|the|my|the current) {Desktop}"),
        S("open the choices for a second screen", "win+p", $"(?:extend|duplicate|mirror|clone|project) {MyScreen}(?: (?:to|on|onto) .{{3,40}})?", "connect(?: me| this| (?:the|my) laptop)?(?: to)? (?:(?:the|my|an?|another) )?(?:projector|(?:second|other|external|extra|big) (?:screen|monitor|display))",
            "(?:show|use)(?: only)? (?:the )?(?:second|other|external|pc|laptop) screen only", "(?:show|use) only (?:the )?(?:second|other|external|pc|laptop) screen"),
        S("open the list of screens to cast to", "win+k", $"(?:cast|stream|beam) (?:{MyScreen}|it|this)(?: (?:to|on|onto) .{{2,40}})?", "connect(?: me| this| (?:the|my) laptop)?(?: to)? (?:(?:the|my|an?) )?(?:tv|television|smart tv|wireless (?:display|monitor)|chromecast)", $"(?:show|put) (?:this|it|{MyScreen}) on (?:the|my) (?:tv|television)"),
        S("start the magnifier", "win+plus", "(?:open|start|launch|turn on|switch on|enable|use|show|activate)(?: me)?(?: the)? (?:magnifier|magnifying glass)", "turn (?:the )?magnifier on", "magnify (?:(?:the|my|this) )?(?:screen|text|page|it|this)"),
        S("close the magnifier", "win+escape", $"{Ends} (?:magnifier|magnifying glass)", "turn (?:the )?magnifier off"),
        S("open the widgets", "win+w", $"{Bring} widgets?(?: (?:panel|board))?"),
        S("show the hidden icons", "win+b enter", $"{Bring} (?:hidden icons|system tray|notification icons)"),
    ];

    private static readonly Regex RecordsScreen = R($"^(?:(?:record|start recording|capture a (?:video|recording) of|(?:make|take) a (?:video|recording) of)(?: a (?:video|recording) of)? {MyScreen}|(?:take|make|start|do|begin|open)(?: me)?(?: an?| the)? screen ?(?:recording|recorder|capture video))$");
    private static readonly Regex SearchesPc = R("^(?:search|look on|look through|search on|search in|search through)(?: all(?: of)?)?(?: the| my| this)? (?:whole |entire )?(?:windows|computer|pc|laptop|start menu|hard drive|system) for (?<x>.{2,60})$|^(?:search for|find|look for|locate|search) (?<x>.{2,60}) (?:on|in) (?:the |my |this )?(?:windows|computer|pc|laptop|start menu)$");
    private static readonly Regex ToolSaid = R("^(?:open up|open|launch|start|run|show(?: me)?|go to|bring up|take me to) (?:the |my )?(?<x>device manager|disk management)$");
    private static readonly Regex BringsWhat = R($"^{Bring} (?<x>.{{2,40}})$");

    /// <summary>The parts of Windows that a key brings up, in any window. What the window itself has under this name comes first: a page's "Notifications".</summary>
    private WebPlan? OfWindows(Spoken words, ScreenSnapshot screen)
    {
        var text = words.Text;
        if (Of(PanelsHere, text) is { } here) return Own() ?? here;
        if (Of(Panels, text, here: false) is { } panel) return Own() ?? panel;
        if (RecordsScreen.IsMatch(text)) return installed.Count > 0 && !installed.Contains("snipping tool") ? null : new WebPlan([Open("snipping tool")], "open the Snipping Tool, which can record the screen") { Final = true };
        if (ToolSaid.Match(text) is { Success: true } tool) return new WebPlan([Open(tool.Groups["x"].Value.ToLowerInvariant())], $"open {Capitals(tool.Groups["x"].Value)}") { Final = true };
        if (SearchesPc.Match(text) is not { Success: true } search || !IsSearched(search.Groups["x"].Value)) return null;
        var x = words.AsWritten(search.Groups["x"].Value);
        return new WebPlan([Brings("win+s"), Text(x)], $"search this PC for “{SlmPlanner.Clip(x, 60)}”") { Final = true };

        WebPlan? Own() => BringsWhat.Match(text) is { Success: true } brings && Exact(brings.Groups["x"].Value, screen) is { } own ? Opens(own) : null;
    }

    /// <summary>Keys that bring up a window for what is typed next. When it does not come, nothing is typed.</summary>
    private static PlannedStep Brings(string keys) => new(SlmPlanner.PressKeys, new JsonObject { ["keys"] = keys, [SlmPlanner.OpensArg] = true });

    // ---- Word, Excel, PowerPoint and Outlook --------------------------------------------------------------------------------

    private WebPlan? Office(Spoken words, ScreenSnapshot screen)
    {
        var text = words.Text;
        return NewTab.Process(screen).ToLowerInvariant() switch
        {
            "excel" => InExcel(words, screen),
            "winword" => Of(WordKeys, text) ?? TableOf(text) ?? Heading(words, screen) ?? Inserted(text, screen) ?? Coloured(text),
            "powerpnt" => InSlides(text, screen) ?? Inserted(text, screen) ?? Coloured(text),
            "outlook" => InOutlook(text, screen),
            _ => screen.FocusedApp.WindowTitle.Contains("Google Docs", StringComparison.OrdinalIgnoreCase) && NewTab.InBrowser(screen) ? Of(DocsKeys, text) ?? Heading(words, screen) ?? Inserted(text, screen) : null,
        };
    }

    private const string Puts = "(?:insert|add|put(?: in)?|make|create|give me|draw)(?: me)?";
    private const string These = "(?:it|this|that|these|those|them|(?:the|this|that|these|my) (?:selected )?(?:text|words?|letters?|numbers?|line|part|selection|paragraph|title|heading))";

    private static readonly Shortcut[] DocsKeys =
    [
        S("insert a footnote", "ctrl+alt+f", $"{Puts} (?:a |another )?foot ?note(?: here)?"),
        S("take the formatting away", "ctrl+slash", $"(?:clear|remove|delete|reset)(?: all)?(?: the)? (?:formatting|format|styles?)(?: (?:of|from|on|in) {These})?"),
        S("make this superscript", "ctrl+period", $"(?:make {These} )?superscript(?: {These})?"),
        S("make this subscript", "ctrl+comma", $"(?:make {These} )?subscript(?: {These})?"),
    ];

    private static readonly Shortcut[] WordKeys =
    [
        S("insert a footnote", "ctrl+alt+f", $"{Puts} (?:a |another )?foot ?note(?: here)?"),
        S("insert an endnote", "ctrl+alt+d", $"{Puts} (?:an |another )?end ?note(?: here)?"),
        S("switch the tracking of changes", "ctrl+shift+e", "(?:(?:turn|switch) (?:on|off) |start |stop |enable |disable |toggle )?(?:the )?(?:track(?:ing)?(?: of)?(?: (?:the|my|all))? changes)(?: (?:on|off))?", "(?:turn|switch) (?:the )?track(?:ing)? changes (?:on|off)"),
        S("make this superscript", "ctrl+shift+equals", $"(?:make {These} )?superscript(?: {These})?"),
        S("make this subscript", "ctrl+equals", $"(?:make {These} )?subscript(?: {These})?"),
        S("take the formatting of the letters away", "ctrl+space", $"(?:clear|remove|delete|reset)(?: all)?(?: the)? (?:formatting|format)(?: (?:of|from|on|in) {These})?"),
        S("indent this paragraph", "ctrl+m", $"(?:indent|increase the indent(?: of)?)(?: (?:{These}|more|here))?", $"(?:move|push) {These} in"),
        S("indent this paragraph less", "ctrl+shift+m", $"(?:(?:un|de|out)[- ]?(?:in)?dent|decrease the indent(?: of)?|remove the indent(?: (?:of|from))?|indent less)(?: {These})?"),
        S("show other words for this", "shift+f7", $"(?:find|show|give|get|suggest|look up)(?: me)?(?: an?| some| another| the)? (?:synonyms?|other words?|(?:better |different )?words?|thesaurus)(?: (?:for|of) (?:it|this|that|this word|the word))?", "(?:open )?(?:the )?thesaurus"),
        S("make this normal text", "ctrl+shift+n", $"(?:make|turn|change|set|put) {These} (?:(?:to|into|in|as) )?(?:normal|body|plain)(?: (?:text|style))?"),
        S("read this aloud", "ctrl+alt+space", "(?:(?:start )?read(?:ing)?(?: (?:it|me|to me|(?:this|the|my)(?: (?:document|text|page|file|letter|report|paragraph))?|out loud|out|aloud|loudly))+|(?:start |use |turn on )?(?:the )?read aloud)"),
    ];

    private static readonly Regex TableSaid = R($"^{Puts} (?:(?:an?|the|another) )?(?:(?:new|blank|empty) )?table (?:with|of|having) (?:(?<r>\\S+) rows?(?: and| by)? (?<c>\\S+) columns?|(?<c>\\S+) columns?(?: and| by)? (?<r>\\S+) rows?)$|^{Puts} (?:(?:an?|the|another) )?(?<r>\\S+) (?:by|x|cross) (?<c>\\S+) table$");

    /// <summary>"Insert a table with three rows and two columns": the window for it asks for the columns first. Its letters on the ribbon are those of Word in English.</summary>
    private static WebPlan? TableOf(string text) =>
        TableSaid.Match(text) is { Success: true } match && WholeNumber(match.Groups["r"].Value) is >= 1 and <= 200 and var rows && WholeNumber(match.Groups["c"].Value) is >= 1 and <= 63 and var columns
            ? new WebPlan([Press("alt"), Press("n"), Press("t"), Brings("i"), Text($"{columns}"), Press("tab"), Text($"{rows}"), Press("enter")], $"insert a table with {rows} {(rows == 1 ? "row" : "rows")} and {columns} {(columns == 1 ? "column" : "columns")}") { Here = true, Final = true }
            : null;

    private static readonly Regex HeadingSaid = R("^(?:add|insert|put(?: in)?|write|make|create|type) (?:(?:an?|the|new|another) )*(?<sub>sub ?)?heading (?:called|named|saying|that says|titled|with the (?:text|words?|name)) (?<x>.{2,80})$");

    /// <summary>"Add a heading called introduction": on a line of its own, for the keys make a heading of the whole paragraph.</summary>
    private static WebPlan? Heading(Spoken words, ScreenSnapshot screen)
    {
        if (HeadingSaid.Match(words.Text) is not { Success: true } match || UnfinishedWords.All(match.Groups["x"].Value) || WebWords.MoreToDo.IsMatch(match.Groups["x"].Value)) return null;
        var x = words.AsWritten(match.Groups["x"].Value);
        x = char.ToUpperInvariant(x[0]) + x[1..];
        var alone = screen.FocusedField?.TextBefore is { } before && (before.Trim().Length == 0 || before[^1] is '\n' or '\r');
        List<PlannedStep> steps = alone ? [] : [Press("end"), Press("enter")];
        return new WebPlan([.. steps, Press(match.Groups["sub"].Success ? "ctrl+alt+2" : "ctrl+alt+1"), Text(x), Press("enter")], $"write the heading “{SlmPlanner.Clip(x, 60)}”") { Here = true, Final = true };
    }

    private static readonly Regex PutsIn = R($"^{Puts} (?:(?:an?|the|some|another|my) )?(?:new |small |simple )?(?<x>table|pictures?|photos?|images?|page numbers?|header|footer|shapes?|icons?|charts?|graph|symbols?|equation|text ?box|cover page|blank page|video|audio|word ?art|drop cap|smart ?art)(?: (?:here|in here|to this(?: (?:page|slide|document))?|on this (?:page|slide)|in this (?:page|slide|document)|at the (?:top|bottom)|of .{{2,40}}))?$");

    /// <summary>What the ribbon's "Insert" has a button for. The names are those of Office in English.</summary>
    private static WebPlan? Inserted(string text, ScreenSnapshot screen)
    {
        if (PutsIn.Match(text) is not { Success: true } match) return null;
        var button = match.Groups["x"].Value.ToLowerInvariant().TrimEnd('s') switch
        {
            "picture" or "photo" or "image" => "Pictures", "page number" => "Page Number", "shape" => "Shapes", "icon" => "Icons", "chart" or "graph" => "Chart", "symbol" => "Symbol", "textbox" or "text box" => "Text Box",
            "wordart" or "word art" => "WordArt", "smartart" or "smart art" => "SmartArt", "cover page" => "Cover Page", "blank page" => "Blank Page", "drop cap" => "Drop Cap", var x => Capitals(x),
        };
        // On the page at hand, or behind the tab: "Table" is one of the table's own tabs as well.
        if (Exact("insert", screen, "tab") is not { } tab) return Exact(button, screen, "button") is { } shown ? Opens(shown) with { Says = $"open “{shown.Name}”" } : null;
        return new WebPlan([Click(tab.Name), Click(button)], $"open “{button}” on the Insert tab") { Here = true, Final = true };
    }

    private const string Colours = "(?:light |dark |bright )?(?:red|blue|green|yellow|black|white|orange|purple|pink|brown|gr[ae]y|violet|maroon|navy|golden|gold)";
    private static readonly Regex ColourSaid = R($"^(?:(?:make|turn|change|set|write|put|colou?r|paint)(?: {These}| (?:the |my |this )?(?:font|text|letter|heading|title)(?:'s)?(?: colou?r)?)?(?: (?:to|in|into))? {Colours}(?: colou?r)?|(?:change|choose|pick|set)(?: the| this)? (?:font|text|letter)(?:'s)? colou?r)$");

    /// <summary>"Make this text red" was asked about as "make this text right".</summary>
    private static WebPlan? Coloured(string text) => ColourSaid.IsMatch(text) ? new WebPlan([], "change the colour of the text") { Nothing = "Choosing the colour of text does not work by voice yet" } : null;

    // ---- Excel --------------------------------------------------------------------------------------------------------------

    /// <summary>A column's letter, and what the recognizer writes for it: "bee five", "see ten".</summary>
    private const string OneLetter = "(?:[a-z]|bee|be|see|sea|dee|gee|aitch|eye|jay|kay|ell|em|en|oh|pee|queue|cue|are|ess|tea|tee|you|vee|double u|double you|ex|why|zed|zee)";
    private static string CellNamed(string at) => $"(?:cells? )?(?<c{at}>{OneLetter}|[a-z]{{2}}(?=\\d))[ -]?(?<r{at}>\\d{{1,6}}|[a-z]+(?: [a-z]+){{0,4}}?)";
    private static readonly Regex GoToCell = R($"^(?<verb>go to|go back to|jump to|move to|take me to|select|click(?: on)?|open|highlight|mark|choose|show(?: me)?|edit|change|clear|empty|delete|copy|cell) (?:the )?{CellNamed("")}(?: (?:to|through|till|until|and) {CellNamed("2")})?$");
    private static readonly Regex CellAlone = R("^(?:cell )?(?<c>[a-z]{1,2}) ?(?<r>\\d{1,6})$");
    private static readonly Regex WholeColumn = R($"^(?:select|highlight|mark|go to|choose)(?: the)?(?: whole| entire)? (?:column (?<c>{OneLetter})|row (?<r>\\d{{1,6}}|[a-z]+(?: [a-z]+){{0,4}}))$");
    private static readonly Regex TypeInCell = R($"^{Type} (?<x>.+?) (?:in|into|to|at|on) (?:the )?(?:cell )?(?<c>{OneLetter}|[a-z]{{2}}(?=\\d))[ -]?(?<r>\\d{{1,6}}|[a-z]+(?: [a-z]+){{0,4}})$");
    private static readonly Regex EnterInCell = R("^(?:write|enter|put(?: in)?|fill in|key in|input) (?<x>.+?)(?: here| in (?:this|the) cell)?$");
    private static readonly Regex GoToSheet = R("^(?:(?:go|switch|move|change|jump)(?: back| over)? to|open|show(?: me)?|select) (?:the )?(?:(?<x>.{1,30}) (?:work ?)?sheet|(?:work ?)?sheet (?:number |called |named )?(?<n>.{1,30}))$");

    private const string Here = "(?: (?:here|above|above (?:this|it)|before (?:this|it)|in between|on top))?";
    private const string Cells = "(?:it|this|that|these|those|them|(?:the|this|that|these|those|my|all the|all these|the selected) (?:cells?|numbers?|column|row|selection|values?|data|amounts?|prices?|table))";
    private const string AsA = "(?: (?:as|to|into|in))?(?: an?)?";

    private static readonly Shortcut[] SheetKeys =
    [
        S("select this column", "ctrl+space", "(?:select|highlight|mark) (?:(?:this|the|the current|current|entire|whole|full) )*column"),
        S("select this row", "shift+space", "(?:select|highlight|mark) (?:(?:this|the|the current|current|entire|whole|full) )*row"),
        S("insert a row", "shift+space ctrl+shift+equals", $"{Puts} (?:an? |another |one |one more )?(?:(?:new|more|blank|empty) )*row{Here}", "new row"),
        S("insert a row below", "down shift+space ctrl+shift+equals", $"{Puts} (?:an? |another |one |one more )?(?:(?:new|more|blank|empty) )*row (?:below|under|after|underneath|beneath)(?: (?:this|it|this one))?"),
        S("insert a column", "ctrl+space ctrl+shift+equals", $"{Puts} (?:an? |another |one |one more )?(?:(?:new|more|blank|empty) )*column{Here}", $"{Puts} (?:an? )?(?:(?:new|blank|empty) )*column (?:on|to) the left(?: of (?:this|it))?", "new column"),
        S("insert a column on the right", "right ctrl+space ctrl+shift+equals", $"{Puts} (?:an? |another |one |one more )?(?:(?:new|more|blank|empty) )*column (?:(?:on|to) the right(?: (?:of (?:this|it)|side))?|after (?:this|it))"),
        S("delete this row", "shift+space ctrl+minus", "(?:delete|remove|get rid of) (?:this|the|the current|the whole|the entire|this whole|this entire) row"),
        S("delete this column", "ctrl+space ctrl+minus", "(?:delete|remove|get rid of) (?:this|the|the current|the whole|the entire|this whole|this entire) column"),
        S("hide this row", "ctrl+9", "hide (?:this|the|these|the selected) rows?"),
        S("hide this column", "ctrl+0", "hide (?:this|the|these|the selected) columns?"),
        S("show the hidden rows", "ctrl+shift+9", "(?:unhide|un hide|show)(?: all)?(?: the| these)?(?: hidden)? rows?(?: again)?"),
        S("add these up", "alt+equals enter", "auto ?sum(?: (?:it|this|these|here))?", "(?:sum|total|add)(?: up)?(?: (?:it|this|that|these|those|them|all|(?:the|this|these|all|all the|all these|my) (?:column|row|numbers?|cells?|values?|figures?|amounts?|prices?|total)))(?: (?:up|together|here))?", "(?:calculate|find|get|insert|show|give|put|make)(?: me)?(?: the| a)? (?:sum|total)(?: (?:of|for) (?:it|this|these|them|all|(?:the|this|these|all|all the|all these) (?:column|row|numbers?|cells?|values?|figures?|amounts?|prices?)))?(?: here)?"),
        S("go to the next sheet", "ctrl+page_down", "(?:(?:go|move|switch|jump|change)(?: on| over)? to |open |show(?: me)? )?(?:the )?next (?:work ?)?sheet", "(?:switch|change) (?:the )?(?:work ?)?sheets?"),
        S("go to the sheet before", "ctrl+page_up", "(?:(?:go|move|switch|jump|change)(?: back| over)? to |open |show(?: me)? |back to )?(?:the )?(?:previous|prior) (?:work ?)?sheet"),
        S("add a sheet", "shift+f11", "(?:add|insert|create|make|open|start|give me)(?: me)? (?:an? |another |one more )?(?:(?:new|blank|empty|another|extra) )*(?:work ?)?sheet", "(?:new|another) (?:work ?)?sheet"),
        S("switch the filter", "ctrl+shift+l", $"(?:(?:add|put(?: on)?|turn on|turn off|remove|clear|apply|toggle|use|set|make|create|insert|switch on|switch off)(?: an?| the)? )?filters?(?: (?:on|off|here|(?:to |on |for )?{Cells}|(?:to |on |for )?the headers?))?"),
        S("edit this cell", "f2", "(?:edit|change|modify)(?: this| the| the current)? cell"),
        S("show this as money", "ctrl+shift+4", $"(?:(?:format|show|make|display|turn|set|change|put|write)(?: {Cells})?{AsA} )(?:currency|money|dollars?|rupees)(?: format)?"),
        S("show this as a percentage", "ctrl+shift+5", $"(?:(?:format|show|make|display|turn|set|change|put|write)(?: {Cells})?{AsA} )percent(?:age)?s?(?: format)?"),
        S("show this as a number", "ctrl+shift+1", $"(?:(?:format|show|make|display|turn|set|change|put)(?: {Cells})?{AsA} )(?:number|decimal)s?(?: format)?"),
        S("show this as a date", "ctrl+shift+3", $"(?:(?:format|show|make|display|turn|set|change|put)(?: {Cells})?{AsA} )dates?(?: format)?"),
        S("show the formatting of cells", "ctrl+1", $"(?:format|open the format(?:ting)?(?: of)?) {Cells}", "(?:open|show)(?: me)?(?: the)? (?:format cells|cell format(?:ting)?)(?: (?:box|window|dialog|menu))?"),
        S("make a chart. Its kind can be changed with “Change Chart Type”", "alt+f1", $"(?:make|create|insert|add|draw|give me|show(?: me)?|plot)(?: me)?(?: (?:{Cells} (?:as|in|into) )?(?:an?|the))? (?:(?:bar|line|pie|column|new) )?(?:chart|graph)(?: (?:of|from|for|out of|with|using) (?:{Cells}|this data))?", $"(?:plot|chart|graph) {Cells}"),
        S("make a table of this", "ctrl+t", $"(?:make|create|insert|add)(?: me)?(?: {Cells})? ?(?:into |as )?(?:an?|the) table(?: (?:of|from|out of|with) (?:{Cells}|this data))?", $"(?:turn|convert|format) {Cells} (?:into|to|as) a table"),
        S("go to the next cell", "tab", "(?:(?:go|move|jump|skip)(?: on)? to )?(?:the )?next (?:cell|column)", "(?:(?:go|move) to )?(?:the )?cell (?:on|to) the right"),
        S("go to the cell before", "shift+tab", "(?:(?:go|move|jump)(?: back)? to )?(?:the )?previous (?:cell|column)", "(?:(?:go|move) to )?(?:the )?cell (?:on|to) the left"),
        S("go to the cell below", "down", "(?:(?:go|move|jump|skip)(?: on| down)? to )?(?:the )?(?:next row|cell below|row below|line below)", "(?:go |move )?one (?:cell|row) down"),
        S("go to the cell above", "up", "(?:(?:go|move|jump)(?: back| up)? to )?(?:the )?(?:previous row|cell above|row above|line above)", "(?:go |move )?one (?:cell|row) up"),
        S("go to the first cell", "ctrl+home", "(?:(?:go|move|jump|scroll|take me)(?: back| up)? to )?(?:the )?(?:very )?(?:first|top) (?:cell|row)", "(?:(?:go|move|jump|take me)(?: back| up)? to )(?:the )?(?:start|beginning|top)(?: of (?:the|this) (?:sheet|table|data|file|list))?"),
        S("go to the last cell", "ctrl+end", "(?:(?:go|move|jump|scroll|take me)(?: down)? to )?(?:the )?(?:very )?(?:last|bottom) (?:cell|row)", "(?:(?:go|move|jump|take me)(?: down)? to )(?:the )?(?:end|bottom)(?: of (?:the|this) (?:sheet|table|data|file|list))?"),
        S("fill this down", "ctrl+d", $"(?:fill|copy|drag|extend) (?:{Cells} |(?:it|the formula|this formula) )?down(?: to the (?:end|bottom))?", "auto ?fill(?: (?:it|this|down))*"),
        S("paste it into the cell below", "down ctrl+v", "paste (?:it |this )?(?:below|under|underneath|(?:in|into) the (?:cell|row) (?:below|under)(?: (?:it|this))?)"),
        S("empty these cells", "delete", $"(?:clear|empty|delete|erase|remove)(?: the (?:contents?|values?|data)(?: (?:of|from|in))?)? {Cells}", "(?:clear|delete|erase|remove)(?: the)? contents?"),
        S("find the formula to insert", "shift+f3", $"{Puts} (?:a |the |another )?(?:formula|function)(?: here)?", "(?:open|show)(?: me)?(?: the)? (?:functions?|formulas?)(?: (?:list|window|box))?"),
        S("insert a comment", "shift+f2", $"{Puts} (?:a |another )?(?:new )?(?:comment|note)(?: (?:here|to this(?: cell)?|on this(?: cell)?|in this cell))?"),
    ];

    /// <summary>What has a button on the ribbon and no key of its own: the tab it is on, and its names.</summary>
    private static readonly (Regex Said, string Tab, string[] Names)[] SheetButtons =
    [
        (R($"^(?:merge|combine|join|merge and cent(?:er|re))(?: {Cells})?(?: (?:together|and cent(?:er|re)(?: (?:it|them))?))?$|^(?:un ?merge|split)(?: {Cells})?$"), "Home", ["Merge & Center", "Merge and Center"]),
        (R($"^(?:wrap|wrap up)(?: the| this| my)? (?:text|words?|cells?)(?: (?:in|of) {Cells})?$|^(?:turn on |use )?(?:text|word) wrap(?:ping)?$"), "Home", ["Wrap Text"]),
        (R("^freeze (?:(?:the|this|my) )?(?:top|first|header) (?:row|line)$|^(?:freeze|lock|pin)(?: the)? (?:headers?|header row|headings?|titles?)$"), "View", ["Freeze Panes", "Freeze Top Row"]),
        (R("^freeze (?:(?:the|this|my) )?first column$"), "View", ["Freeze Panes", "Freeze First Column"]),
        (R("^(?:un)?freeze(?: (?:the|these|this))?(?: (?:panes?|rows?|columns?|cells?|here|it|this))?$"), "View", ["Freeze Panes"]),
        (R($"^(?:sort|arrange|order)(?: {Cells})?(?: by .{{2,30}}| (?:from )?(?:a to z|z to a|ascending|descending|smallest to largest|largest to smallest|alphabetically|in (?:ascending|descending|alphabetical) order))?$"), "Data", ["Sort"]),
        (R($"^remove(?: the| all)? duplicates?(?: (?:rows?|values?|cells?|entries))?(?: (?:from|in) {Cells})?$"), "Data", ["Remove Duplicates"]),
        (R($"^(?:insert|add|make|create)(?: a| the)? pivot ?table(?: (?:of|from|with) {Cells})?$"), "Insert", ["PivotTable"]),
    ];

    private WebPlan? InExcel(Spoken words, ScreenSnapshot screen)
    {
        var text = words.Text;
        if (CellTyped(words, screen) is { } typed) return typed;
        if (Of(SheetKeys, text) is { } keys) return keys;
        if (CellAlone.Match(text) is { Success: true } alone && Cell(alone, "") is { } one) return At(one);
        if (GoToCell.Match(text) is { Success: true } cell && Cell(cell, "") is { } from && (cell.Groups["c2"].Success ? Cell(cell, "2") : "") is { } to)
        {
            var place = to.Length > 0 ? $"{from}:{to}" : from;
            return cell.Groups["verb"].Value.ToLowerInvariant() switch
            {
                "edit" or "change" => At(place, "f2") with { Says = $"edit {place}" },
                "copy" => At(place, "ctrl+c") with { Says = $"copy {place}" },
                "clear" or "empty" or "delete" => At(place, "delete") with { Says = $"empty {place}" },
                _ => At(place),
            };
        }
        if (WholeColumn.Match(text) is { Success: true } whole && (whole.Groups["c"].Success ? Column(whole.Groups["c"].Value) : WholeNumber(whole.Groups["r"].Value)?.ToString(System.Globalization.CultureInfo.InvariantCulture)) is { } line)
            return At($"{line}:{line}") with { Says = $"select {(whole.Groups["c"].Success ? "column" : "row")} {line}" };
        foreach (var (said, tab, names) in SheetButtons)
        {
            if (!said.IsMatch(text)) continue;
            if (names.Select(n => Exact(n, screen)).FirstOrDefault(c => c is not null) is { } shown) return Opens(shown);
            return Exact(tab, screen, "tab") is { } ribbon ? new WebPlan([Click(ribbon.Name), .. (tab == "View" || tab == "Insert" ? names : names[..1]).Select(Click)], $"open “{names[^1]}” on the {tab} tab") { Here = true, Final = true } : null;
        }
        if (GoToSheet.Match(text) is { Success: true } sheet && SheetCalled(sheet, screen) is { } found) return Opens(found);
        if (DateWritten.IsMatch(text)) return Dated(text, screen, inCell: true);
        // What is written into a cell stands there once Enter or an arrow is pressed.
        return EnterInCell.Match(text) is { Success: true } enters && enters.Groups["x"].Value is var x && IsText(x) && !MadeUp.IsMatch(x) && !Described.IsMatch(x)
            ? new WebPlan([Text(InDigits(x, true) ?? words.AsWritten(x))], $"type “{SlmPlanner.Clip(x, 60)}”") { Here = true } : null;
    }

    /// <summary>"Type 500 in b five": the cell first. "Type" makes text of all that comes after it otherwise (<see cref="SaysWhere"/>).</summary>
    private static readonly Regex FirstCell = R("\\b(?:the )?(?:very )?(?:first|top left) cell$");

    private static WebPlan? CellTyped(Spoken words, ScreenSnapshot screen)
    {
        if (!NewTab.Process(screen).Equals("excel", StringComparison.OrdinalIgnoreCase) || TypeInCell.Match(FirstCell.Replace(words.Text, "cell a one")) is not { Success: true } match || Cell(match, "") is not { } cell || !IsText(match.Groups["x"].Value)) return null;
        var x = InDigits(match.Groups["x"].Value, true) ?? words.AsWritten(match.Groups["x"].Value);
        return At(cell) is var there ? there with { Steps = [.. there.Steps, Text(x), Press("enter")], Says = $"type “{SlmPlanner.Clip(x, 60)}” in {cell}" } : null;
    }

    private static WebPlan At(string cell, string? then = null) =>
        new([Brings("ctrl+g"), Text(cell), Press("enter"), .. then is null ? Array.Empty<PlannedStep>() : [Press(then)]], $"go to {cell}") { Here = true, Final = true };

    private static string? Cell(Match match, string at)
    {
        var row = match.Groups["r" + at].Value.ToLowerInvariant() switch { "to" or "too" => "two", "for" or "fore" => "four", "ate" => "eight", "won" => "one", "tree" => "three", var said => said };
        return WholeNumber(row) is >= 1 and var n ? Column(match.Groups["c" + at].Value) + n.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    private static string Column(string said) => said.ToLowerInvariant() switch
    {
        "bee" or "be" => "B", "see" or "sea" => "C", "dee" => "D", "gee" => "G", "aitch" => "H", "eye" => "I", "jay" => "J", "kay" => "K", "ell" => "L", "em" => "M", "en" => "N", "oh" => "O", "pee" => "P",
        "queue" or "cue" => "Q", "are" => "R", "ess" => "S", "tea" or "tee" => "T", "you" => "U", "vee" => "V", "double u" or "double you" => "W", "ex" => "X", "why" => "Y", "zed" or "zee" => "Z", var letter => letter.ToUpperInvariant(),
    };

    /// <summary>"Go to sheet two", "open the sales sheet": the tab at the bottom of the window.</summary>
    private static ControlInfo? SheetCalled(Match match, ScreenSnapshot screen)
    {
        var said = (match.Groups["n"].Success ? match.Groups["n"] : match.Groups["x"]).Value;
        var name = string.Concat(Parts(said));
        var number = WholeNumber(said)?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return screen.Controls.Where(c => c is { Enabled: true, ControlType: "TabItem" } && string.Concat(NameParts(c.Name)) is var tab && (tab == name || number is not null && tab == "sheet" + number)).DistinctBy(c => c.Name).ToList() is [var only] ? only : null;
    }

    // ---- PowerPoint -----------------------------------------------------------------------------------------------------------

    private const string TheShow = "(?:slide ?shows?|presentation|presenting|show)";
    private static readonly Shortcut[] SlideKeys =
    [
        S("add a slide", "ctrl+m", "(?:add|insert|create|make|give me|put(?: in)?)(?: me)? (?:an? |another |one more |one )?(?:(?:new|blank|empty|another) )*slide(?: (?:here|after this(?: one)?|below))?", "(?:open|start) (?:an? )?(?:new|blank|empty|another) slide", "(?:an? )?(?:new|another) slide"),
        S("start the slide show here", "shift+f5", "(?:start|begin|play|run|present|show|resume|continue)(?: the| this| my)?(?: (?:slide ?show|presentation|presenting|it|slides))?(?: again)? from (?:this|here|the current|this current)(?: slide| one)?"),
        S("start the slide show", "f5", "(?:start|begin|play|run|launch|open|show|go to|view|show me)(?: the| this| my)? (?:slide ?show|presentation)(?: (?:from|at) (?:the )?(?:start|beginning|top|first slide))?", "present(?: (?:this|it|the slides|my slides|now|the presentation|my presentation))?", "(?:start|begin) presenting", "slide ?show(?: mode)?", "(?:play|show) (?:the|my|these) slides"),
        S("end the slide show", "escape", $"(?:stop|end|exit|finish|quit|leave|cancel)(?: the| this| my)? {TheShow}(?: mode)?", "close (?:the|this) slide ?show"),
        S("make a copy of this slide", "ctrl+shift+d", "(?:duplicate|clone|copy|repeat) (?:this|the|the current) slide(?: again)?", "make a copy of (?:this|the) slide"),
        S("insert a comment", "ctrl+alt+m", $"{Puts} (?:a |another )?(?:new )?comment(?: (?:here|on this(?: slide)?|to this(?: slide)?))?"),
    ];
    private static readonly Regex EndSlide = R("^(?:(?:go|move|jump|scroll|skip|take me)(?: back)?(?: down| up)? to |open |show me |show )?(?:the )?(?:very )?(?:(?<last>last|final)|first) slide$");
    private static readonly Regex SlideNumber = R("^(?:(?:go|move|jump|skip|take me)(?: back)? to |open |show me |show )?slide (?:number )?(?<n>[\\w ]{1,20})$");

    private static WebPlan? InSlides(string text, ScreenSnapshot screen)
    {
        // While it is shown the window has another name, and other keys.
        var shown = screen.FocusedApp.WindowTitle.Contains("Slide Show", StringComparison.OrdinalIgnoreCase);
        if (shown && Regex.IsMatch(text, "^close (?:the|this|my) (?:presentation|show)$", RegexOptions.IgnoreCase)) return Do("end the slide show", "escape");
        if (EndSlide.Match(text) is { Success: true } end) return Do($"go to the {(end.Groups["last"].Success ? "last" : "first")} slide", $"{(shown ? "" : "ctrl+")}{(end.Groups["last"].Success ? "end" : "home")}");
        if (SlideNumber.Match(text) is { Success: true } number && WholeNumber(number.Groups["n"].Value) is >= 1 and <= 999 and var n)
        {
            if (shown) return new WebPlan([Text(n.ToString(System.Globalization.CultureInfo.InvariantCulture)), Press("enter")], $"go to slide {n}") { Here = true, Final = true };
            return screen.Controls.Where(c => c.Enabled && c.ControlType is "ListItem" or "DataItem" && NameParts(c.Name) is ["slide", var at, ..] && at == n.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList() is [var only] ? Opens(only) : null;
        }
        return Of(SlideKeys, text);
    }

    // ---- Outlook ----------------------------------------------------------------------------------------------------------------

    private const string MakesNew = "(?:schedule|create|make|set up|start|arrange|book|plan|add|open|send|new|write)(?: me)?(?: an?| another)?(?: new)?";
    private const string ThisLetter = "(?:it|this|that|(?:this|the|that) (?:e-?mail|mail|message|one|conversation))";
    private static readonly Shortcut[] LetterKeys =
    [
        S("open a new meeting, where people and the time can be filled in", "ctrl+shift+q", $"{MakesNew} (?:teams )?meeting(?: (?:request|invite|invitation))?(?: (?:with|for|on|at|about|tomorrow|today|next|this|in) ?.{{0,60}})?"),
        S("open a new appointment, where the time can be filled in", "ctrl+shift+a", $"{MakesNew} (?:(?:calendar )?appointment|calendar (?:event|entry)|event)(?: (?:with|for|on|at|about|tomorrow|today|next|this|in) ?.{{0,60}})?"),
        S("mark it as read", "ctrl+q", $"mark (?:{ThisLetter} )?as read"),
        S("mark it as unread", "ctrl+u", $"mark (?:{ThisLetter} )?as (?:unread|not read|new)"),
        S("flag it", "insert", $"(?:flag|star) {ThisLetter}", $"mark {ThisLetter} as important"),
        S("start a new contact", "ctrl+shift+c", $"{MakesNew} contact"),
        S("start a new task", "ctrl+shift+k", $"{MakesNew} task"),
        S("check for new mail", "f9", "(?:check for|get|fetch|sync|load|look for|send and receive)(?: any| the| my| all)*(?: new| latest)*(?: (?:e-?mails?|mails?|messages?))?"),
    ];

    /// <summary>The parts of Outlook, by the button that is there, or by its number.</summary>
    private static readonly (Regex Said, string Says, string[] Names, string Keys)[] LetterParts =
    [
        (R($"^(?:{Bring}|switch to|check) (?:contacts?|address book|people)(?: list)?$"), "open the contacts", ["people", "contacts"], "ctrl+3"),
        (R($"^(?:{Bring}|switch to|check) calendar$"), "open the calendar", ["calendar"], "ctrl+2"),
        (R($"^(?:{Bring}|switch to|check) (?:tasks?|to ?do(?: list)?)$"), "open the tasks", ["tasks", "to do"], "ctrl+4"),
    ];

    private static WebPlan? InOutlook(string text, ScreenSnapshot screen)
    {
        foreach (var (said, says, names, keys) in LetterParts)
            if (said.IsMatch(text)) return names.Select(n => Exact(n, screen)).FirstOrDefault(c => c is not null) is { } button ? Opens(button) with { Says = says } : Do(says, keys);
        // A button of the same name does it as well, and says so ("Mark as Unread").
        if (MarkSaid.Match(text) is { Success: true } mark && MarkNames(mark).SelectMany(n => OnThePage(n, screen)).FirstOrDefault() is { } marks) return This(marks, screen);
        return Of(LetterKeys, text);
    }
}
