using System.Text.RegularExpressions;
using Assistant.Contracts;

namespace Assistant.Understand.Text;

/// <summary>
/// 29 Dec 2026: "can you close this window please", "would you mind opening Notepad": an order as people say it to somebody.
/// The commands are written without all that ("close this window"), so what is only polite is taken off first.
/// </summary>
public static class Polite
{
    private static Regex R(string pattern) => new($"^(?:{pattern})(?= |$)", RegexOptions.CultureInvariant);

    // The words are simplified: no capitals, no apostrophes ("i'd" is "id").
    private const string Softly = "(?: (?:please|just|kindly|maybe|possibly|quickly|also|now|go ahead and))*";
    private static readonly Regex Opener = R(
        // The longer ones first: "would you be able to" begins like "would you".
        $"would you be so kind as to|(?:are|would|will) you (?:be )?able to|do you think you (?:could|can)|(?:is|would) it (?:be )?possible to"
        + "|please|kindly|okay|ok|hey|oh|so|well|now|and|then|also|just|alright|go ahead and"
        + $"|(?:can|could|would|will|cant|couldnt|wont) (?:you|we){Softly}|shall we|lets|let us"
        + $"|(?:i want|i need|id like|i would like) you to{Softly}"
        + "|if (?:you can|you could|possible|its possible|you dont mind|you would)|when you can"
        + "|(?:i would|id) (?:be grateful|be glad|be thankful|appreciate it) if you(?: (?:could|would))?|it would be (?:nice|great|good|lovely) if you(?: (?:could|would))?"
        + "|i (?:was wondering|wonder) if you (?:could|can|would)");

    /// <summary>What people say of themselves as well as to the PC, so only with the talk key held: "I want to go back".</summary>
    private static readonly Regex OfMe = R("i (?:want|need|have|would like) to|id like to|i wanna|let me|can i|could i|may i|help me(?: to)?");

    /// <summary>"Would you mind closing this": the order comes with "-ing".</summary>
    private static readonly Regex Minding = R($"(?:would|do) you mind{Softly}");

    private static readonly Regex Closer = new(
        "(?<=[^ ])(?<!\\b(?:and|or|the|to|a)) (?:please|for me|right now|now|thanks(?: a lot)?|thank you(?: very much)?|if (?:you can|you could|possible|you dont mind|(?:that|thats|that is|its|it is) ?(?:alright|all right|okay|ok|possible|fine))|(?:can|could|will|would) you|quickly|real quick|really quickly|mate|okay|ok|alright)$",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// "Reply saying thank you", "tell Asha to call me please": the end is what is to be written, and stays.
    /// "What does it say, please" and "text size to ten please" are no such orders.
    /// </summary>
    public static bool HasMessage(string said) => Message.IsMatch(said);

    private static readonly Regex Message = new("^(?!(?:what|where|who|when|why|how|read|show|find) )(?:.* )?(?:say|saying|says|(?:reply|respond|answer)(?: back)? with) [^ ]"
        + "|^(?:tell|message|text|ping|whats ?app) (?!(?:size|sizes|box|field|align|alignment|wrap|wrapping|colou?r|to|me|this|that|it|the|an?|my) )[^ ]+ (?:[^ ]+ ){2,}[^ ]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The words that are left when what is only polite is off, or null when nothing was: "close this window" of "could you
    /// close this window, please". Every word keeps its confidence and time.
    /// </summary>
    /// <param name="held">The talk key was held: the words are for the PC.</param>
    public static SpeechResult? Request(SpeechResult speech, bool held)
    {
        var words = speech.Words.Count > 0 ? speech.Words : [.. TextNorm.SourceWords(speech).Select(w => new WordInfo(w, null, null, null))];
        return Without(words, held) is { } order ? speech with { Text = string.Join(' ', order.Select(w => w.W)), Words = order } : null;
    }

    private static List<WordInfo>? Without(IReadOnlyList<WordInfo> words, bool held)
    {
        // One simplified word for each word that was heard; "github.com" is written together and stays so.
        var plain = words.Select(w => TextNorm.Simplify(w.W).Replace(' ', '.')).ToList();
        if (plain.Any(w => w.Length == 0)) return null;
        var (from, to) = (0, plain.Count);
        var minding = false;
        while (from < to)
        {
            var left = string.Join(' ', plain[from..to]);
            var match = Minding.Match(left);
            if (match.Success) minding = true;
            else match = Opener.Match(left);
            if (!match.Success && held) match = OfMe.Match(left);
            if (!match.Success) break;
            from += Count(match.Value);
        }
        while (from < to && string.Join(' ', plain[from..to]) is var rest && !HasMessage(rest) && Closer.Match(rest) is { Success: true } end) to -= Count(end.Value);
        if (from >= to || from == 0 && to == plain.Count) return null;
        var kept = words.Skip(from).Take(to - from).ToList();
        if (minding)
        {
            if (!Orders.TryGetValue(plain[from], out var order)) return null;
            kept[0] = kept[0] with { W = order };
        }
        return kept;
    }

    /// <summary>The same for words alone; the words themselves when nothing is only polite.</summary>
    public static string Order(string said, bool held)
    {
        var words = said.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => new WordInfo(w, null, null, null)).Where(w => TextNorm.Simplify(w.W).Length > 0 || w.W is "-" or "+" or "×" or "÷" or "*" or "/" or "=").ToList();
        return Without(words, held) is { } order ? string.Join(' ', order.Select(w => w.W)) : said;
    }

    /// <summary>"Could you please": nothing but polite, so no order yet.</summary>
    public static bool IsAll(string said)
    {
        var left = TextNorm.Simplify(said);
        while (left.Length > 0)
        {
            if (((Regex[])[Minding, Opener, OfMe]).Select(r => r.Match(left).Length).FirstOrDefault(length => length > 0) is not (> 0 and var taken)) return false;
            left = left[taken..].TrimStart();
        }
        return true;
    }

    private static int Count(string words) => words.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>"Closing" is "close".</summary>
    private static readonly IReadOnlyDictionary<string, string> Orders = new[]
    {
        "activate", "add", "browse", "bring", "check", "choose", "clear", "click", "close", "copy", "create", "cut", "delete", "exit", "find", "get", "go", "google", "hide", "highlight", "increase", "launch", "lock", "look", "make", "maximise", "maximize", "minimise", "minimize",
        "move", "mute", "open", "paste", "pause", "play", "press", "print", "put", "quit", "reduce", "refresh", "reload", "remove", "rename", "restore", "resume", "save", "scroll", "search", "select", "send", "set", "show", "shut", "start", "stop", "switch", "take", "tap", "tick",
        "turn", "type", "undo", "unmute", "write", "zoom",
    }.ToDictionary(Doing, StringComparer.Ordinal);

    private static string Doing(string order) => order switch
    {
        "cut" or "get" or "put" or "quit" or "set" or "shut" or "stop" or "tap" => order + order[^1] + "ing",
        _ when order.EndsWith('e') => order[..^1] + "ing",
        _ => order + "ing",
    };
}
