using System.Text.RegularExpressions;

namespace Assistant.Understand.Text;

/// <summary>
/// 29 Dec 2026: the same order in the words that the commands are written in: "scroll little down" is "scroll a little down", "off the
/// bluetooth" is "turn off the bluetooth", "refresh it once" is "refresh it", "take a printout" is "print this". English as it is spoken in
/// India, by people in a hurry and by angry ones. Tried only when the words as they were said are no command (<see cref="Order"/>), so a
/// button or a file of that name comes first.
/// </summary>
public static class Reworded
{
    private const RegexOptions Loosely = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>What begins an order. After "again", "you can" or "try to" there must be one.</summary>
    private const string Verbs = "(?:add|answer|archive|attach|bookmark|bring|cancel|center|change|check|clear|click|close|come|compose|connect|copy|create|cut|decrease|delete|disable|disconnect|double click|download|duplicate|enable|erase|exit|expand|find|forward|full ?screen|get|give|go|hide|highlight|increase|insert|install|jump|keep|launch|like|lock|log|lower|make|mark|maximi[sz]e|minimi[sz]e|move|mute|open|paste|pause|pin|play|power|press|print|put|quit|raise|redo|reduce|refresh|reload|remove|rename|reopen|reply|restart|restore|resume|return|rewind|right click|save|scroll|search|select|set|share|shift|show|shut|sign|silence|skip|slow|sort|speed|split|start|stop|subscribe|switch|take|tap|toggle|turn|undo|unmute|unsubscribe|uninstall|update|upload|use|view|watch|zoom)";
    private const string Switches = "(?:wi ?-?fi|internet|net|blue ?tooth|night light|dark mode|dark theme|light mode|air ?plane mode|aeroplane mode|flight mode|do not disturb|battery saver|power saver|(?:mobile )?hotspot|sub ?titles?|captions?|sound|volume|speakers?|narrator|magnifier)";
    private const string Film = "(?:it|this|that|(?:the |this |that )?(?:video|song|music|movie|film|clip|audio|track))";

    /// <summary>Words that are to be written, sent or searched for stay as they are.</summary>
    private static readonly Regex OfText = new("^(?:please |kindly )?(?:type|write|enter|dictate|say|tell|message|text|ping|reply|respond|answer|note|jot|google|search|look (?:for|up)|find|send|e-?mail|remind|translate|define|explain|calculate|replace)\\b", Loosely);

    private const string Complaint = "(?:(?:(?:it|this|that|everything)|(?:the |my |this )?(?<what>volume|sound|music|video|song|audio|movie|speakers?|screen|display|brightness|laptop|text|font|letters?|words?|writing|page|picture)) (?:is|are|was|looks?|sounds?|seems?|feels?)|it's|its|that's|this's)"
        + "(?: (?:a bit|a little|way|much|far|just|still|really|so|very|extremely|too|all))* (?<how>loud|noisy|high|quiet|silent|soft|low|bright|dark|dim|small|tiny|big|large|huge)";

    private static string Complains(Match said)
    {
        var (what, how) = (said.Groups["what"].Value.ToLowerInvariant(), said.Groups["how"].Value.ToLowerInvariant());
        if (how is "small" or "tiny" or "big" or "large" or "huge")
            return $"make {(what is "text" or "font" or "writing" or "page" || what.StartsWith("letter", StringComparison.Ordinal) || what.StartsWith("word", StringComparison.Ordinal) ? "the " + what : "it")} {(how is "small" or "tiny" ? "bigger" : "smaller")}";
        var light = how is "bright" or "dark" or "dim" || what is "brightness" or "screen" or "display";
        return $"turn the {(light ? "brightness" : "volume")} {(how is "loud" or "noisy" or "high" or "bright" ? "down" : "up")}";
    }

    private static (Regex, Func<Match, string>) Rule(string said, string order)
    {
        var pattern = new Regex(said, Loosely);
        return (pattern, match => match.Result(order));
    }

    private static (Regex, Func<Match, string>) Rule(string said, Func<Match, string> order) => (new Regex(said, Loosely), order);

    /// <summary>One after the other, each on what the one before has left.</summary>
    private static readonly (Regex Said, Func<Match, string> Order)[] Rules =
    [
        // What only shows a mood, or that somebody is spoken to.
        Rule("\\b(?:the |a )?(?:fucking?|fuckin|fuck|freaking|frigging|bloody|god ?damn(?:ed)?|damn(?:ed)?|hell|heck) (?=\\w)", ""),
        Rule("(?<=\\b(?:this|that|the)) (?:shit|crap|stupid thing|bullshit)$", ""),
        Rule("^(?:do one thing|one thing|actually|basically|listen|bro|brother|dude|buddy|boss|bhai|yaar|man|sir|hey bro|see) (?=(?:(?:just|now|then|also|please|you) )*" + Verbs + "\\b)", ""),
        Rule("^(?:(?:and|now|then|so|just|please) )*(?:(?:once )?again|once more|first(?: of all)?|firstly|next|after (?:that|this)|now|then|also|directly|quickly|immediately|simply|slowly|kindly|please) (?=" + Verbs + "\\b)", ""),
        Rule("^(?:you (?:can |just |may |should |have to |need to |must |now )*|try (?:to |and )|start to |i am asking you to |i said |i told you to |i am telling you to )(?=" + Verbs + "\\b)", ""),
        Rule("(?<=\\w) (?:bro|brother|dude|buddy|boss|bhai|yaar|sir|na|only|once|one time|now itself|right away|immediately|at once|asap|(?<!\\bthe )first|then|also|properly|fastly)$", ""),
        Rule("\\b(here|this \\w+|that \\w+|the same \\w+) itself\\b", "$1"),

        // "One" for "a", and what is left out.
        Rule("\\bone more (?=[a-z])", "another "),
        Rule("\\b(?<!\\b(?:the|this|that|first|second|last|next|page|line|tab|number|option) )one (?=(?:new|blank|empty|fresh|e-?mail|mail|message|folder|file|document|tab|window|note|screen ?shot|photo|picture|terminal|line (?:gap|space|break)|(?:word|excel|power ?point|text) (?:document|doc|file|sheet|presentation))\\b)", "a "),
        Rule("^(?=(?:scroll|go|move|come|zoom|increase|decrease|reduce|raise|lower|turn|make|take|bring|put|slow|speed|dim|brighten|volume|sound|brightness|little|bit|play|rewind|forward|fast|shift|keep|set|skip|jump|up|down)\\b)(.*?)(?<!\\b(?:a|an|the|this|that|very|as) )\\blittle(?: bit)?(?= |$)", "$1a little"),
        Rule("^(?=(?:scroll|go|move|come|zoom|increase|decrease|reduce|raise|lower|turn|make|take|bring|put|slow|speed|dim|brighten|volume|sound|brightness|bit|play|rewind|forward|fast|shift|skip|jump|up|down)\\b)(.*?)(?<!\\b(?:a|little|tiny|the|this|that|small|good|last|next|first|every) )\\bbit(?= |$)", "$1a bit"),
        Rule("\\ba little (more|further|again)$", "a little"),
        Rule("^(scroll|go|move|page) (up|down) (?:slowly|gently|slightly)$", "$1 $2 a little"),
        Rule("^((?:go|scroll|move|zoom|page|refresh|reload|undo|redo|skip|press|click|switch|next|previous|turn|copy|paste)\\b.*\\w) (?:again|once again|one more time)$", "$1"),
        Rule("^(?:turn|put|bring|take) (?:the )?(volume|sound|brightness) (?:all the way|fully|completely|right) (up|down)$|^(?:turn|put|bring|take) (?:up|down)? ?(?:the )?(volume|sound|brightness) (?:all the way|fully|completely|right) (up|down)$", m => $"set the {(m.Groups[1].Success ? m.Groups[1] : m.Groups[3]).Value} to {((m.Groups[2].Success ? m.Groups[2] : m.Groups[4]).Value.Equals("up", StringComparison.OrdinalIgnoreCase) ? "full" : "minimum")}"),
        Rule("^sign (in|up|out) (?:to|for|of|from|with) (?:my |the |this |an? )?(?:account|website|site|page|app)$|^(?:sign|log) me (in|up|out)$", m => $"sign {(m.Groups[1].Success ? m.Groups[1] : m.Groups[2]).Value}"),
        Rule("^(?:what|which)(?: (?:apps|windows|programs|applications|things|all))+ (?:are|is|have i got|do i have)(?: all)? (?:open|opened|running)(?: (?:right now|now|currently|at the moment|here))?$", "show all windows"),

        // A complaint, and what is to be done about it: "the screen is too dark, turn it up" turned the sound up as well.
        Rule($"^{Complaint}(?: (?:so|and|then|please|now|just|can you|could you|will you))*(?: (?:turn|put|make|bring|set|get|do) (?:it|this|that|the \\w+)(?: (?:a little|a bit|much|more|very))*(?: (?:up|down|louder|quieter|brighter|darker|dimmer|lower|higher|bigger|smaller|larger|softer|big|small|large|loud|quiet|bright|dark|better|less|more|normal))?| (?:lower|reduce|raise|increase|decrease|fix|change|dim|brighten|adjust) (?:it|this|that|the \\w+))(?: (?:a little|a bit|more|up|down|for me|please|now))*$", Complains),
        Rule("^i (?:can't|cant|can not|cannot|can hardly|can barely) hear (?:it|this|that|you|anything|a thing|the \\w+)(?: (?:so|and|then|please|now|just))* (?:(?:turn|put|make|bring) (?:it|this|that|the \\w+)|(?:raise|increase) (?:it|this|that|the \\w+))(?: (?:a little|a bit|more|up|louder|loud))*$", "turn the volume up"),
        Rule("^(?:the |this |my )?(text|font|letters?|writing|words?|page) (?:is|are|looks?) (?:(?:a bit|a little|way|much|far|just|still) )*too (small|tiny|big|large|huge)$", m => $"make the {m.Groups[1].Value} {(m.Groups[2].Value.ToLowerInvariant() is "small" or "tiny" ? "bigger" : "smaller")}"),

        // "On the bluetooth", "wifi on", "close the wifi".
        Rule($"^(?:make |put |switch |keep )?(on|off) (?:the |my )?({Switches}|video|music|song)$", "turn $1 $2"),
        Rule($"^(?:stop|close|shut|shut down|cut|end|remove|cancel) (?:the |my )?({Switches})$", "turn off $1"),
        Rule($"^(?:start|open up|begin|activate|run) (?:the |my )?({Switches})$", "turn on $1"),
        Rule("^(?:off|close|stop|shut|cut|end|turn off) (?:the |this |that |my )?(song|music|audio|playback)$", "pause the $1"),
        Rule("^turn on (?:the |my )?(song|music)$", "play the $1"),

        // The way round that other languages have it: "chrome open", "volume increase", "this tab close".
        Rule("^(?:the )?(?:screen |system |laptop |computer )?(volume|sound|brightness)(?: level)? (increase|decrease|reduce|raise|lower|up|down|high|low|more|less|full)(?= |$)", m => Levels(m.Groups[1].Value, m.Groups[2].Value)),
        Rule($"^(?!(?:{Verbs}|i|you|he|she|it|we|they|what|which|who|how|why|when|where|is|are|am|was|were|did|does|don't|dont|not|never|let|leave|will|would|can|can't|could|should|to|for|and|or|if|type|write|say|have|has|had|about|as)\\b)((?:\\S+ ){{0,3}}?\\S+) (open|close|minimi[sz]e|maximi[sz]e|refresh|reload|delete|mute|unmute|pause|print|save|copy|paste)$", "$2 $1"),

        // Up and down, the end and the start.
        Rule("^(?:come|get)(?= (?:up|down|back|to|out|ahead|forward|a little|a bit|further|more)\\b)", "go"),
        Rule("^return(?: back)?(?= (?:to|from)\\b)|^return back\\b|^(?:reverse|revert) back\\b|^go to back$", "go back"),
        Rule("^((?:keep )?(?:scroll(?:ing)?|go|move|jump|page))(?: to)?(?: the)? (?:down ?wards?|down ?sides?|below|beneath|lower|to down)(?= |$)", "$1 down"),
        Rule("^((?:keep )?(?:scroll(?:ing)?|go|move|jump|page))(?: to)?(?: the)? (?:up ?wards?|up ?sides?|above|upper|to up)(?= |$)", "$1 up"),
        Rule("^(?:scroll|go|move|jump)(?: (?:fully|completely|entirely|totally|full|all|straight|right))? (up|down)(?: (?:fully|completely|entirely|totally|full|till? the end|to the last))?$", m => m.Value.Split(' ').Length < 3 ? m.Value : $"go to the {(IsUp(m) ? "top" : "bottom")}"),
        Rule("^((?:scroll|go|move|jump|come|keep scrolling|select|play|skip)\\b.*?) (?:till|until|upto|up to|up till) (?=\\w)", "$1 to "),
        Rule("\\b(?:the )?(?:very )?(?:last|ending|end part|bottom most(?: part)?|bottom-most) of (?:the |this |that )?(?=(?:page|document|file|list|video|chat|line|text)\\b)", "the end of the "),
        Rule("\\b(?:the )?(?:very )?(?:starting|beginning|start|first|top most(?: part)?|top-most) of (?:the |this |that )?(?=(?:page|document|file|list|video|chat|line|text)\\b)", "the start of the "),
        Rule("^((?:scroll|go|move|jump)(?: (?:up|down|back))?) to (?:the )?(?:very )?(?:last|ending|extreme end|bottom most)$", "$1 to the end"),
        Rule("^((?:scroll|go|move|jump)(?: (?:up|down|back))?) to (?:the )?(?:very )?(?:first|starting|top most)$", "$1 to the start"),
        Rule("\\bfrom (?:the )?(?:very )?(?:starting|beginning|start|first)$", "from the start"),
        Rule("\\b(?:in|at) (?:the )?starting(?= of\\b|$)", "at the start"),

        // Out of a folder or a page.
        Rule("^(?:go|move|get|back) out (?:of|from) (?:this|the|that) (?:folder|directory)$|^go back (?:from|out of) (?:this|the|that) (?:folder|directory)$", "go up one folder"),
        Rule("^(?:go|move|get) out(?: (?:of|from) (?:this|the|that|here|it)(?: (?:page|web ?page|web ?site|site|screen|video|link))?)?$|^go back from (?:this|the|that|here)(?: (?:page|web ?page|web ?site|site|screen|video|link))?$", "go back"),
        Rule("^(?:go|move|enter) (?:in|inside|into|in to|inside of|within)(?: to)? (?=(?:the |my |this |that )?\\w)", "go to "),
        Rule("^shift(?: over| back)? to ", "switch to "),
        Rule("^(?:shift|move|put|keep) (?:(?:it|this|that)(?: window)?|the window|my window) (?:to |on |at )?(?:the )?(left|right)(?: (?:side|half))?$", "snap this window to the $1"),

        // Sizes, sound and speed.
        Rule("^zoom (?:it|this|that|(?:the|this) (?:page|screen|picture|photo|image|text|web ?site))(?: (in|out))?(?: (a little|a bit|more|again))?$", m => $"zoom {(m.Groups[1].Success ? m.Groups[1].Value : "in")}{(m.Groups[2].Success ? " " + m.Groups[2].Value : "")}"),
        Rule("^(?:do|make|have) (?:the |a )?zoom (in|out)\\b", "zoom $1"),
        Rule("^zoom(?= (?:a little|a bit|more|again|further)$)", "zoom in"),
        Rule("^(increase|decrease|reduce|enlarge) (?:the )?size of (?:the |this |these |my )?(text|font|letters?|words?|writing|page|window|screen)$", m => $"make the {m.Groups[2].Value} {(m.Groups[1].Value.StartsWith("de", StringComparison.OrdinalIgnoreCase) || m.Groups[1].Value.StartsWith("re", StringComparison.OrdinalIgnoreCase) ? "smaller" : "bigger")}"),
        Rule("^(?:make|put|keep|set|turn) (?:the )?(volume|sound|brightness)(?: level)?(?: (?:a little|a bit|more|very|to))* (low|high|less|more|down|up|full)$", m => Levels(m.Groups[1].Value, m.Groups[2].Value)),
        Rule("^(increase|raise|decrease|reduce|lower) (?:the )?(volume|sound|brightness) (?:fully|completely|to full|to the full|to maximum|full)$", m => $"set the {m.Groups[2].Value} to {(m.Groups[1].Value.ToLowerInvariant() is "increase" or "raise" ? "full" : "zero")}"),
        Rule($"^(?:make|get|play|run|keep|turn) ({Film}|things|everything|(?:the |my |this |these )(?:\\w+ )?\\w+)(?: (?:(a little|a bit|much|slightly|way|some ?what)|more|very))? (slow|fast|big|large|small|loud|quiet|dim|bright|dark|tiny)$", m => $"make {m.Groups[1].Value}{(m.Groups[2].Success ? " a little" : "")} {More(m.Groups[3].Value)}"),
        Rule($"^(?:make|put|keep|set|do|turn) (?:{Film}|(?:the |my |this )?(?:laptop|pc|computer|phone|system|volume)) (?:on |in |to |into |at )?(?:the )?(mute|silent|silence|un ?mute|pause|play)(?: mode)?$|^(?:put|keep|go|turn) (?:on|to|in|into) (mute|silent|silence|pause)(?: mode)?$|^(silent)(?: mode)?$", m => (m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value).ToLowerInvariant() is "silent" or "silence" ? "mute" : m.Groups[1].Value + m.Groups[2].Value),

        // A video.
        Rule($"^(?:take|put|bring|move|push|pull|drag|get|run|send) {Film} (back|backwards?|ahead|forwards?|front|behind)(?: by)? (.+? (?:seconds?|minutes?|secs?|mins?))$", m => $"go {Way(m.Groups[1].Value)} {m.Groups[2].Value}"),
        Rule($"^(?:take|put|bring|move|push|pull|drag|get|run|send) {Film} (?:by )?(.+? (?:seconds?|minutes?|secs?|mins?)) (back|backwards?|ahead|forwards?|front|behind)$", m => $"go {Way(m.Groups[2].Value)} {m.Groups[1].Value}"),
        Rule($"^(forward|rewind|fast ?forward|skip|seek) {Film} (?:by |for )?(.+? (?:seconds?|minutes?|secs?|mins?))$", "$1 $2"),
        Rule("^(\\w+(?: \\w+)?) (seconds?|minutes?|secs?|mins?) (back|ahead|forwards?|backwards?)$", "go $1 $2 $3"),
        Rule("^(?:skip|jump|forward) (a little|a bit|some)(?: (?:more|part|portion))?$", "skip ahead $1"),
        Rule("\\b(\\w+) sec(s?)\\b(?=$| (?:back|ahead|forward))", "$1 second$2"),
        Rule("\\b(\\w+) min(s?)\\b(?=$| (?:back|ahead|forward))", "$1 minute$2"),
        Rule($"^(?:play|start|run|watch|put|repeat) ({Film}) (?:once more|one more time|once again|another time|again from the start|from the start(?: again)?)$|^repeat ({Film})$", "restart the video"),

        // "Do full screen", "do it bold".
        Rule("^do (?:the |a |an )?(?=(?:full ?screen|mute|unmute|pause|play|scroll|copy|paste|save|print|undo|redo|close|open|minimi[sz]e|maximi[sz]e|zoom|refresh|reload|select|delete|cut|search|click|like|log ?in|log ?out|sign ?in|sign ?out|subscribe|share|download|restart|shut ?down|screen ?shot|stop|start|skip|back|right click|double click|bold|underline|highlight)\\b)", ""),
        Rule("^do (it|this|that|the (?:text|volume|brightness|screen|page|video|window|font|sound|heading|title)) (?=\\w)", "make $1 "),
        Rule("^(?:(?:turn|switch|put) (on|off) (?:the )?|(?:make |put |use )?(?:all )?)(?:capital letters|capitals|capital lock|caps)(?: (on|off))?$", m => (m.Groups[1].Success ? m.Groups[1] : m.Groups[2]) is { Success: true } s ? $"turn {s.Value.ToLowerInvariant()} caps lock" : m.Value),
        Rule("^screen ?shot$|^(?:take|click|do) (?:the |this )?screen ?shots?$", "take a screenshot"),

        // Text.
        Rule("^(select|copy|cut|delete|erase|remove|clear|highlight|mark) (?:the |this |my |all the |all )?(?:full|complete|entire|whole|total) (?:text|document|page|note|file|thing|contents?|matter|mail|e-?mail|message)$", "$1 everything"),
        Rule("^(select|copy|cut|delete|erase|remove|clear) (?:the |this |my )?(?:full|complete|entire|whole|total) (paragraph|line|sentence|word)$", "$1 this $2"),
        Rule("^(?:go|move|jump|take me|shift) (?:to |on |in |on to )?(?:the )?(?:next|new|below) line$|^next line$", "start a new line"),
        Rule("^(?:give|leave|put(?: in)?|add|insert|make|keep) (?:me )?(?:an? |one )?(?:(?:blank |empty )?line (?:gaps?|spac(?:e|ing)|break)|gap(?: of (?:one|a) line)?|gap (?:here|in between)|blank line|empty line)(?: (?:here|in between|between))?$", "leave a blank line"),
        Rule("^(?:leave|skip) (?:an? |one )?line(?: (?:here|in between|between))?$", "leave a blank line"),
        Rule("^(?:give|put(?: in)?|add|insert|leave) (?:me )?(?:an? |one )?space(?: here)?$", "space"),
        Rule("^(?:give|put(?: in)?|add|insert|leave) (?:me )?(?:an? |one )?tab(?: space)?(?: here)?$", "tab"),
        Rule("^(?:take|give|get|make|pull)(?: me)?(?: out)? (?:an? |the |one )?(?:print ?outs?|print|hard ?copy)(?: out)?(?: (?:of|for) (?:it|this|that|(?:this|the|my) (?:page|document|file|sheet|mail|e-?mail)))?$", "print this"),

        // Files.
        Rule("^(?:show|arrange|sort|put|keep|order|list|organi[sz]e|see|view|open)(?: me)?(?: (?:the|these|all|my|this|it|them|everything))*(?: (?:files?|folders?|items?|list))*(?: (?:in|on|by|with))?(?: the)? (date|name|size|type|time)[- ]?wise(?: order)?$", "sort by $1"),
        Rule("^(?:arrange|sort|order|organi[sz]e|list|show)(?: me)?(?: (?:the|these|all|my|this|it|them|everything))*(?: (?:files?|folders?|items?|list))* (?:according to|as per|based on|with|in order of|in the order of) (?:the |their )?(date|name|size|type|time)(?: order)?$", "sort by $1"),
        Rule("^(?:arrange|sort|order|organi[sz]e|list|show)(?: me)?(?: (?:the|these|all|my|this|it|them|everything))*(?: (?:files?|folders?|items?|list))* (?:alphabetically|in (?:an? |the )?alphabetical order|alphabet[- ]?wise|a to z)$", "sort by name"),
        Rule("^(save .*?)\\b(?:with|by|under|in|having) (?:the |a )?name(?: (?:of|as|is|called))? (?=\\S)", "$1as "),
        Rule("(?<=^.*\\b(?:folder|directory|file|document)\\b.*) (?:with|by|under|having|of) (?:the |a )?name(?: (?:of|as|is|called))? (?=\\S)", " called "),
        Rule("^((?:create|make|add|start|open)(?: me)?) (?=(?:new |empty )?folder\\b)", "$1 a "),
        Rule("^(?:open|show me|show|go to|take me to) (?:the |my )?folder (?:where|in which|that has|with|containing) (?:all )?(?:the |my )*([a-z]+(?: ?shots)?)(?: (?:are|is|get|gets|are being|is being|go))?(?: (?:saved|kept|stored|in|there|located|to))*$", "open my $1 folder"),
        Rule("^((?:open|start|launch) (?:microsoft )?(?:word|excel|power ?point)) and (?:start|open|create|make) (?:an? )?(?:new |blank |empty )+(?:document|file|one|workbook|sheet|presentation)$", m => $"open a new {m.Groups[1].Value[(m.Groups[1].Value.LastIndexOf(' ') + 1)..]} document"),
        Rule("^what(?:'s| is| all is|'s all)?(?: there)? in (?:the |my )?(downloads?|documents?|pictures?|videos?|music)(?: folder)?$", "open my $1 folder"),

        // What belongs to what.
        Rule("\\b(?:the )?settings? (?:of|for) (?:the |my )?(\\w+(?: \\w+){0,2})$", "$1 settings"),
        Rule("\\b(?:the |my )?(?:downloads?|downloaded files) (?:of|in|from) (?:the |my |google )?(chrome|edge|browser|brave|firefox)$", "$1 downloads page"),
        Rule("\\b(?:the |my )?(?:history) (?:of|in|from) (?:the |my |google )?(chrome|edge|browser|brave|firefox)$", "$1 history"),
        Rule("\\b(?:the |my )?(bookmarks|favou?rites) (?:of|in|from) (?:the |my |google )?(?:chrome|edge|browser|brave|firefox)$|\\b(?:chrome|edge|browser|brave|firefox) (bookmarks|favou?rites)$", "$1$2"),
        Rule("\\b(?:weather|temperature|climate)(?: (?:forecast|report|update|condition))? of (?:the )?(?=\\w)", "weather in "),
        Rule("^(?:show(?: me)?|tell(?: me)?|check|open|what is|what's)(?: the)? (?!(?:the|today|tomorrow|this|current)\\b)([a-z]+(?: [a-z]+)?)(?:'s)? weather$", "weather in $1"),
        Rule("\\b(how much|what is(?: the| my)?|what's(?: the| my)?|check(?: the| my)?|show(?: me)?(?: the| my)?|tell(?: me)?(?: the| my)?) charging\\b", "$1 battery"),
        Rule("\\b(chat|conversation)s? of\\b", "$1 with"),
        Rule("^((?:open(?: up)?|go to|visit|show(?: me)?|take me to)) (?:the )?(?:official )?(?:web ?site|site|web ?page|home ?page) (?:of|for) (?:the )?(.+)$", "$1 $2 website"),
    ];

    private static bool IsUp(Match match) => match.Groups[1].Value.Equals("up", StringComparison.OrdinalIgnoreCase);

    private static string Way(string said) => said.ToLowerInvariant() is "ahead" or "forward" or "forwards" or "front" ? "ahead" : "back";

    private static string Levels(string what, string how) => how.ToLowerInvariant() switch
    {
        "full" => $"set the {what} to full",
        "increase" or "raise" or "up" or "high" or "more" => $"turn the {what} up",
        _ => $"turn the {what} down",
    };

    private static string More(string how) => how.ToLowerInvariant() switch
    {
        "big" or "large" => "bigger", "dim" => "dimmer", "tiny" => "smaller", "slow" or "fast" or "small" or "loud" or "quiet" or "bright" or "dark" => how.ToLowerInvariant() + "er", var other => other,
    };

    /// <summary>These words said in another way, or null when there is none, or when they are to be written, sent or searched for.</summary>
    public static string? Order(string said)
    {
        var words = string.Join(' ', said.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim('"', '“', '”', ',', ';', ':', '!', '?').TrimEnd('.')).Where(w => w.Length > 0));
        if (words.Length == 0 || OfText.IsMatch(words) || Polite.HasMessage(words)) return null;
        var order = words;
        foreach (var (pattern, with) in Rules)
        {
            var next = pattern.Replace(order, m => with(m)).Trim();
            if (next.Length > 0) order = next;
        }
        return order.Equals(words, StringComparison.OrdinalIgnoreCase) ? null : order;
    }
}
