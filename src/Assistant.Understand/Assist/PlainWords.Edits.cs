using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

/// <summary>
/// 29 Dec 2026: what is done to a line, a word or a paragraph ("copy this line", "delete this paragraph", of which one letter went), and what
/// Word, Notepad and VS Code have a key or a box for: "find and replace", "replace cat with dog", "double spacing".
/// </summary>
public sealed partial class PlainWords
{
    private static readonly Regex UnitDone = R($"^(?<verb>copy|cut|delete|remove|erase|clear|take out|duplicate|repeat) (?:(?<which>the last|the previous|the next|the first|last|previous|next|first|my last) |{OneOf} )(?<unit>line|word|paragraph)$");
    private static readonly Regex FirstOf = R("^(?:select|highlight|mark) the first (?<unit>line|word|paragraph)$");
    private static readonly Regex CutAll = R("^cut (?:everything|all (?:of )?(?:it|this|that|(?:the |my )?(?:text|words?|contents?))|(?:the|this) (?:whole|entire) (?:document|page|text|note|file|thing))$");
    private static readonly Regex PasteAt = R("^paste(?: (?:it|this|that|what i (?:just )?copied))? (?:at|to|on) the (?:very )?(?<edge>end|bottom|top|start|beginning)(?: of (?:the|this|my) (?:document|doc|page|file|note|text|email|mail))?$");
    private static readonly Regex CursorAt = R("^(?:(?:move|put|place|bring|take|set|send) (?:the |my )?cursor|cursor) (?:back )?(?:to|at|on|in) (?:the )?(?:very )?(?<edge>end|start|beginning|top|bottom|front)(?: of (?:the|this|my) (?<of>line|document|doc|page|file|note|text|email|mail))?$");
    private static readonly Regex UndoMany = R("^(?<verb>undo|redo) (?:the |my )?(?:last|previous|past) (?<n>\\w+) (?:changes|things|steps|edits|actions|ones)$");
    private static readonly Regex BlankLine = R("^(?:leave|add|insert|put(?: in)?) (?:a|an|one) (?:blank|empty) line(?: (?:here|in between))?$");
    private static readonly Regex AllAfter = R("^(?:delete|remove|erase|clear|get rid of) (?:everything|all(?: (?:of )?the text)?|all of it) (?<way>after|below|under|before|above)(?: (?:this|here|that|it|the cursor|this (?:line|point|word)))?$");
    private static readonly Regex FindReplace = R("^(?:(?:open|show|start|use|do(?: a)?)(?: me)? )?(?:the )?(?:find and replace|search and replace|replace(?: (?:box|dialog|window|text|words?|something))?)$");
    private static readonly Regex ReplaceWith = R("^(?:find and replace|replace|change|swap)(?: (?<all>all(?: of)?(?: the)?|every|each))?(?: the)?(?: (?:words?|name|text|term|phrase))? (?<a>.{1,60}?) (?:with|by|to|into|for)(?: the (?:words?|name|text|term|phrase))? (?<b>.{1,60}?)(?<where> (?:everywhere|in (?:the|this|my) (?:whole |entire )?(?:document|doc|text|file|note|page)))?$");
    /// <summary>"Find cat and replace it with dog".</summary>
    private static readonly Regex FoundAndReplaced = R("^(?:find|search(?: for)?|look for)(?: all(?: of)?(?: the)?| every)?(?: (?:the )?(?:words?|name|text|term|phrase))? (?<a>.{1,60}?),? and (?:then )?(?:replace|change|swap|switch) (?:it|them|that|this|all(?: of (?:it|them))?|every one)(?: (?:with|to|by|into|for))+ (?<b>.{1,60})$");
    private static readonly Regex Referred = R("^(?:it|this|that|these|those|them|something|(?:this|that|the|my|a|an) .*|.*\\b(?:font|size|colou?r|style|volume|brightness|theme|view|layout|language|zoom|speed|name|title|margins?|spacing|tab|window|picture|image|settings?)\\b.*)$");
    private static readonly Regex Spacing = R("^(?:(?:set|make|change|use|put)(?: the)? (?:line )?spacing (?:to |at |of )?(?<n>one and a half|1\\.5|one point five|1 point 5|single|double|one|two|1|2)|(?:use |make it |set )?(?<n>single|double|one and a half)[- ](?:line )?spac(?:e|ed|ing)(?: (?:this|it|the (?:text|document|paragraph)))?)$");
    private static readonly Regex AddsComment = R("^(?:add|insert|make|write|leave|start)(?: an?| new)* comment(?: (?:here|on this|to this|about this))?$|^(?:new )?comment (?:here|on (?:this|it))$");
    private static readonly Regex AddsLink = R("^(?:add|insert|put(?: in)?|make|create)(?: an?| the| new)* (?:hyper ?)?link(?: (?:here|to this|on this|for this))?$|^(?:turn|make) this (?:into )?(?:an? )?(?:hyper ?)?link$");
    private static readonly Regex CountsWords = R("^(?:count (?:the |my |all )*words|(?:(?:show|open|check|get|give|tell)(?: me)?|what(?: is|'s|s)?)(?: the| my)? word count|word count|how many words(?: (?:are there|is this|is it|are|have i|do i have|did i write|written|so far|are in|there are))*)(?: (?:here|in (?:this|the|my|here) ?(?:document|doc|text|file|essay|note)?|so far))?$");
    private static readonly Regex Highlighted = R("^highlight (?:it|this|that|the (?:text|selection|selected text|title|heading|sentence))(?: in)?(?: yellow)?$");
    private static readonly Regex AllCaps = R("^(?:make|turn|put|convert|change|set)(?: (?:it|this|that|the (?:text|title|heading|word|line|selection)))?(?: (?:in|into|to|all))* (?:all )?(?:caps|capitals|capital letters|upper ?case)$|^(?:upper ?case|capitali[sz]e) (?:it|this|that|the (?:text|title|heading|word|line|selection)|everything)$");
    private static readonly Regex LowerCase = R("^(?:make|turn|put|convert|change|set)(?: (?:it|this|that|the (?:text|word|line|selection)))?(?: (?:in|into|to|all))* (?:lower ?case|small letters)$|^lower ?case (?:it|this|that)$");
    private static readonly Regex MovesParagraph = R("^move (?:this|the|that)(?: current)? paragraph (?<way>up|down)$");
    private static readonly Regex MovesLine = R("^move (?:this|the|that)(?: current)? line(?: one)? (?<way>up|down)(?: (?:a|one) line)?$");
    private static readonly HashSet<string> Replaces = new(StringComparer.Ordinal) { "winword", "excel", "notepad", "code", "notepad++", "powerpnt", "wordpad", "devenv" };

    private static readonly Regex SignSaid = R("^(?:put(?: in)?|add|insert|give|place) (?:me )?(?:an? |one |the )?(?<sign>[a-z -]{2,30}?)(?: (?:sign|symbol|mark))?(?: (?:here|there|now|in here|at the end))?$");
    /// <summary>"Put a full stop here". "Type full stop" is typed as it is said, by the dictation's own rules.</summary>
    private static readonly Dictionary<string, string> Signs = new(StringComparer.Ordinal)
    {
        ["full stop"] = ".", ["fullstop"] = ".", ["period"] = ".", ["dot"] = ".", ["comma"] = ",", ["question"] = "?", ["exclamation"] = "!", ["exclamation point"] = "!", ["exclamatory"] = "!", ["colon"] = ":", ["semicolon"] = ";", ["semi colon"] = ";", ["hyphen"] = "-", ["dash"] = "-", ["minus"] = "-",
        ["underscore"] = "_", ["slash"] = "/", ["forward slash"] = "/", ["backslash"] = "\\", ["back slash"] = "\\", ["apostrophe"] = "'", ["single quote"] = "'", ["quote"] = "\"", ["quotation"] = "\"", ["double quote"] = "\"", ["inverted comma"] = "\"", ["open bracket"] = "(", ["opening bracket"] = "(", ["close bracket"] = ")", ["closing bracket"] = ")",
        ["at"] = "@", ["at the rate"] = "@", ["at the rate of"] = "@", ["hash"] = "#", ["hashtag"] = "#", ["dollar"] = "$", ["rupee"] = "₹", ["percent"] = "%", ["percentage"] = "%", ["star"] = "*", ["asterisk"] = "*", ["plus"] = "+", ["equal"] = "=", ["equals"] = "=", ["equal to"] = "=", ["ampersand"] = "&", ["and"] = "&",
    };

    private static readonly Regex IntoFolder = R("^(?<verb>copy|duplicate|move|cut|shift|put|send|transfer|take) (?:(?:it|this|that|these|them)|(?:the |this |that |these |my )?(?:selected )?(?:files?|folders?|items?)|(?:the |my )?(?<a>.{1,50}?)(?: (?:file|folder|document))?) (?:and paste (?:it|this|them) )?(?:to|into|in to|in|on|onto|over to) (?:the |my )?(?<f>desktop|downloads?|documents?|pictures?|photos|music|videos)(?: (?:folder|directory|library))?$");

    /// <summary>"Copy this file to the desktop", "move the report to documents", in File Explorer: the folder is opened in a window of its own.</summary>
    private static WebPlan? ToFolder(string text, ScreenSnapshot screen)
    {
        if (!NewTab.Process(screen).Equals("explorer", StringComparison.OrdinalIgnoreCase) || IntoFolder.Match(text) is not { Success: true } match) return null;
        var copies = match.Groups["verb"].Value.ToLowerInvariant() is "copy" or "duplicate" or "send";
        var file = match.Groups["a"].Success ? FileCalled(match.Groups["a"].Value, screen) : null;
        if (match.Groups["a"].Success && file is null) return null;
        var folder = match.Groups["f"].Value;
        List<PlannedStep> steps = [Press(copies ? "ctrl+c" : "ctrl+x"), Open(FolderName(folder)), Press("ctrl+v")];
        if (file is not null) steps.Insert(0, Pick(file.Name));
        return new WebPlan(steps, $"{(copies ? "copy" : "move")} {(file is null ? "this" : $"“{file.Name}”")} to {FolderCalled(folder)}") { Here = true, Final = true };
    }

    private WebPlan? Edits(Spoken words, ScreenSnapshot screen)
    {
        var text = words.Text;
        var process = NewTab.Process(screen).ToLowerInvariant();
        if (ToFolder(text, screen) is { } goes) return goes;
        if (screen.FocusedField is { IsPassword: false } && SignSaid.Match(text) is { Success: true } sign && Signs.TryGetValue(TextNorm.Simplify(sign.Groups["sign"].Value), out var written)) return new WebPlan([Text(written)], $"type “{written}”") { Here = true };
        if (process == "explorer" || NewTab.InTerminal(screen) && process != "code") return null;
        var docs = NewTab.InBrowser(screen) && screen.FocusedApp.WindowTitle.Contains("Google Docs", StringComparison.OrdinalIgnoreCase);
        var (word, code) = (process == "winword", process == "code");
        Match match;
        if (docs || Replaces.Contains(process))
        {
            // In a browser these keys open the history.
            if (FindReplace.IsMatch(text) && Exact("replace", screen) is null) return Do("open find and replace", "ctrl+h");
            if ((match = FoundAndReplaced.Match(text)).Success && !UnfinishedWords.All(match.Groups["b"].Value) && !WebWords.MoreToDo.IsMatch(match.Groups["b"].Value) || (match = ReplaceWith.Match(text)).Success && !Referred.IsMatch(match.Groups["a"].Value) && !UnfinishedWords.All(match.Groups["b"].Value) && !WebWords.MoreToDo.IsMatch(text)
                && (text.Contains("replace", StringComparison.OrdinalIgnoreCase) || match.Groups["all"].Success || match.Groups["where"].Success))
            {
                var (a, b) = (words.AsWritten(match.Groups["a"].Value), words.AsWritten(match.Groups["b"].Value));
                return new WebPlan([Press("ctrl+h"), Text(a), Press("tab"), Press("ctrl+a"), Text(b), Click("Replace all")], $"replace every “{SlmPlanner.Clip(a, 30)}” with “{SlmPlanner.Clip(b, 30)}”") { Here = true, Final = true };
            }
        }
        if ((word || docs || process is "outlook") && AddsComment.IsMatch(text) && process != "outlook") return Do("add a comment", "ctrl+alt+m");
        if ((word || docs || process is "outlook" or "olk" or "powerpnt" or "excel") && AddsLink.IsMatch(text)) return Do("add a link", "ctrl+k");
        if ((word || docs) && CountsWords.IsMatch(text)) return Do("count the words", word ? "ctrl+shift+g" : "ctrl+shift+c");
        if (word && (match = Spacing.Match(text)).Success)
        {
            var n = match.Groups["n"].Value.ToLowerInvariant();
            return n is "single" or "one" or "1" ? Do("set the lines one apart", "ctrl+1") : n is "double" or "two" or "2" ? Do("set the lines two apart", "ctrl+2") : Do("set the lines one and a half apart", "ctrl+5");
        }
        if (word && Highlighted.IsMatch(text) && Exact("text highlight color", screen) is { } marker) return Opens(marker) with { Says = "highlight this" };
        if (word && AllCaps.IsMatch(text)) return Do("put this in capitals", "ctrl+shift+a");
        if (code && (AllCaps.IsMatch(text) || LowerCase.IsMatch(text)))
            return new WebPlan([Press("ctrl+shift+p"), Text(AllCaps.IsMatch(text) ? "Transform to Uppercase" : "Transform to Lowercase"), Press("enter")], AllCaps.IsMatch(text) ? "put this in capitals" : "put this in small letters") { Here = true, Final = true };
        if (code && (match = MovesLine.Match(text)).Success) return Do($"move this line {match.Groups["way"].Value.ToLowerInvariant()}", $"alt+{match.Groups["way"].Value.ToLowerInvariant()}");
        if (word && ((match = MovesLine.Match(text)).Success || (match = MovesParagraph.Match(text)).Success)) return Do($"move this paragraph {match.Groups["way"].Value.ToLowerInvariant()}", $"alt+shift+{match.Groups["way"].Value.ToLowerInvariant()}");

        if (screen.FocusedField is null) return null;
        if ((match = UndoMany.Match(text)).Success && Amount(match.Groups["n"].Value) is >= 1 and <= 20 and var times)
            return new WebPlan([Press(match.Groups["verb"].Value.Equals("undo", StringComparison.OrdinalIgnoreCase) ? "ctrl+z" : "ctrl+y", times)], $"{match.Groups["verb"].Value.ToLowerInvariant()} {times} times") { Here = true };
        if (CutAll.IsMatch(text)) return Do("cut everything", "ctrl+a", "ctrl+x");
        if ((match = PasteAt.Match(text)).Success) return Do($"paste it at the {match.Groups["edge"].Value.ToLowerInvariant()}", IsEnd(match) ? "ctrl+end" : "ctrl+home", "ctrl+v");
        if ((match = CursorAt.Match(text)).Success)
        {
            var line = match.Groups["of"].Value.Equals("line", StringComparison.OrdinalIgnoreCase);
            return Do($"go to the {match.Groups["edge"].Value.ToLowerInvariant()}{(line ? " of the line" : "")}", (line ? "" : "ctrl+") + (IsEnd(match) ? "end" : "home"));
        }
        if (BlankLine.IsMatch(text)) return new WebPlan([Press("enter", 2)], "leave a blank line") { Here = true };
        if ((match = AllAfter.Match(text)).Success)
        {
            var after = match.Groups["way"].Value.ToLowerInvariant() is "after" or "below" or "under";
            return Do($"delete everything {(after ? "after" : "before")} the cursor", after ? "ctrl+shift+end" : "ctrl+shift+home", "backspace");
        }
        if ((match = FirstOf.Match(text)).Success) return Do($"select the first {match.Groups["unit"].Value.ToLowerInvariant()}", FirstKeys(match.Groups["unit"].Value));
        if (!(match = UnitDone.Match(text)).Success) return null;
        var (unit, which) = (match.Groups["unit"].Value.ToLowerInvariant(), match.Groups["which"].Value.ToLowerInvariant());
        var said = text[(text.IndexOf(' ') + 1)..];
        var first = which.EndsWith("first", StringComparison.Ordinal);
        switch (match.Groups["verb"].Value.ToLowerInvariant())
        {
            case "duplicate" or "repeat":
                return unit != "line" || which.Length > 0 ? null : code ? Do("duplicate this line", "alt+shift+down") : Do("duplicate this line", "home", "shift+end", "ctrl+c", "end", "enter", "ctrl+v");
            case "copy":
                return Keys() is { } copied ? Do($"copy {said}", [.. copied, "ctrl+c"]) : null;
            case "cut":
                return Keys() is { } cut ? Do($"cut {said}", [.. cut, "ctrl+x"]) : null;
            default:
                if (code && unit == "line" && which.Length == 0) return Do("delete this line", "ctrl+shift+k");
                if (first && unit == "line") return Do("delete the first line", "ctrl+home", "shift+down", "backspace");
                // The other ones have a key of their own (Editing).
                return (unit == "paragraph" || unit == "word" && which.Length == 0 || first) && Keys() is { } gone ? Do($"delete {said}", [.. gone, "backspace"]) : null;
        }

        string[]? Keys() => first ? FirstKeys(unit) : Select(match) is { } selected ? [.. selected.Steps.Select(s => s.Text("keys")!)] : null;
    }

    private static string[] FirstKeys(string unit) => unit.ToLowerInvariant() switch
    {
        "line" => ["ctrl+home", "shift+end"],
        "word" => ["ctrl+home", "ctrl+shift+right"],
        _ => ["ctrl+home", "ctrl+shift+down"],
    };

    private static bool IsEnd(Match match) => match.Groups["edge"].Value.ToLowerInvariant() is "end" or "bottom";
}
