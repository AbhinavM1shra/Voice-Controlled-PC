using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Dictation;
using Assistant.Understand.Routing;
using Assistant.Understand.Text;

namespace Assistant.Understand;

/// <summary>
/// 29 Dec 2026: "select everything and copy it", "save this and close it", "zoom in twice, then scroll down": orders of which each
/// is known to the grammar or read from its words, one after the other as one plan. The model was asked for them, and of 47 such
/// sentences 11 needed no model before. <see cref="Chain"/> comes first: it takes those that are the grammar's alone.
/// </summary>
public sealed partial class UnderstandPipeline
{
    private const RegexOptions Loosely = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>What may stand before an order that follows another: "and after that also ...".</summary>
    private static readonly Regex Follows = new("^(?:(?:and|then|also|next(?! (?:one|tab|page|video|song|track|slide|sheet|line|result|match|chapter|episode|e?-?mails?|mails?|message|story|article|post|photo|picture|image|clip|item|product|window|app|cell|row|column|paragraph|sentence|word|section|step|link|heading|file|folder|field|box|desktop|day|week|month|year|time|channel|chat|comment|button|option|question|level|change|error|problem)\\b)|now|finally|lastly|afterwards?|after (?:that|this)|once (?:that|it) is done|please|just|maybe|actually|basically|you know|okay|ok|hey|like(?= (?:please |just )?(?:open|play|search|go|click|press|type|write|close|scroll|show|find|turn|put|make|start|take|look|switch)\\b))\\b,? )+", Loosely);

    /// <summary>"Add 25 and 40": one sum.</summary>
    private static readonly Regex Sums = new("^(?:(?:add|subtract|multiply|divide) (?:\\d|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thir|fif|twent|fort|hundred)|calculate|compute|work out|sum(?: up)?|what(?:'s| is)|how much is|plus|minus|times)", Loosely);

    /// <summary>"Open the start menu and search for paint": what is typed there is looked for.</summary>
    private static readonly Regex LooksFor = new("^(?:search(?: up)?(?: for)?|look(?: up| for)|find|type(?: in)?|write|enter) (?<x>.{2,40})$", Loosely);

    /// <summary>"Turn off wifi and bluetooth": what the second is to be done with stands before the first.</summary>
    private static readonly Regex SharedVerb = new("^(?<verb>(?:turn|switch) (?:on|off)|enable|disable|open up|open|close|launch|start|make (?:it|this|that)|show(?: me)?|hide|minimi[sz]e|maximi[sz]e|click on|click|press|scroll|mute|unmute) \\w", Loosely);

    /// <summary>"Go to the next tab and close it".</summary>
    private static readonly Regex DoesIt = new("^(?<verb>close|pin|duplicate|mute|reload|refresh|bookmark) (?:it|this|that)(?: one)?$", Loosely);

    /// <summary>"Close this tab and open a new one".</summary>
    private static readonly Regex SayOne = new("^(?<verb>[a-z]+(?: (?:to|up))?) (?<which>(?:an? |the |my )?(?:new|next|previous|last|first|second|other|another|blank|empty)) one$", Loosely);
    private static readonly Regex OneOfWhat = new("\\b(?<noun>tab|window|document|file|folder|e?-?mail|note|line|paragraph|sentence|slide|video|page)\\b(?!.*\\b(?:tab|window|document|file|folder|e?-?mail|note|line|paragraph|sentence|slide|video|page)\\b)", Loosely);

    /// <summary>"Open the terminal and clear it": what "it" is.</summary>
    private static readonly Regex HasIt = new("\\b(?:it|this|that|them)\\b", Loosely);
    private static readonly Regex Object = new("^(?:open up|open|go to|go back to|switch to|show(?: me)?|select|find|start|launch|close|save|copy|play) (?<what>(?:the|my|this|that) [\\w' -]{2,40})$", Loosely);

    /// <summary>"Reply to this and say thank you": in a field that the order before has opened, it is what to write.</summary>
    private static readonly Regex SaysThis = new("^(?:say|write|tell (?:him|her|them)|type)(?: that)? (?<x>.{2,})$", Loosely);
    private static readonly Regex OpensToWrite = new("\\b(?:reply|respond|answer|compose|new (?:e?-?mail|mail|message|note|chat)|chat|conversation|message|write to)\\b", Loosely);

    private static readonly Regex SendsIt = new("^(?:send|submit|post)(?: (?:it|this|that|now|the (?:e-?mail|mail|message|reply|answer)))*$", Loosely);

    /// <summary>"Open the email from Asha and reply".</summary>
    private static readonly Regex AloneButton = new("^(?:reply|reply all|forward|archive|delete|download|edit|snooze)$", Loosely);

    /// <summary>Keys that open a window in which the user has something to choose: printing, opening and saving under a name. What was to come after it is not for that window.</summary>
    private static readonly HashSet<string> AsksFirst = new(StringComparer.Ordinal) { "ctrl+p", "f12", "ctrl+shift+s", "ctrl+o" };
    /// <summary>The same for the emojis, what was copied and the part of the screen for a picture. They stay open, so the plan ends there: "put in an emoji and send" sent the message without one.</summary>
    private static readonly HashSet<string> ShowsChoice = new(StringComparer.Ordinal) { "win+period", "win+v", "shift+win+s", "win+shift+s" };
    private static readonly Regex Attaches = new("^(?:attach|upload|browse|choose (?:a )?file|insert file)\\b", Loosely);

    /// <summary>"Find invoice and go to the next one".</summary>
    private static readonly Regex NextFound = new("^(?:(?:go|jump|move|skip) to |find |show(?: me)? )?(?:the )?next(?: (?:one|match|result|place|hit))?$", Loosely);

    /// <summary>"Open Chrome and open in a new tab": the tab, as nothing was named to open in it.</summary>
    private static readonly Regex JustATab = new("^(?:open|go|do (?:it|that)|start|make)?(?: (?:it|this|that|up))? ?in (?:a|another) (?:new |separate )?tab$", Loosely);

    /// <summary>"Search youtube for jazz music and play the first one": it is there once the page is.</summary>
    private static readonly Regex TheNth = new("^(?:open(?: up)?|play|click(?: on)?|tap(?: on)?|select|choose|pick|go to|go into|show(?: me)?|view|watch|read|visit|start|check(?: out)?) (?:the |my )?(?:very )?(?:first|second|third|fourth|fifth|sixth|top|latest|newest|last|most recent) (?:\\w+ )?(?:one|e?-?mail|message|video|result|link|song|clip|item|product|article|story|post|page|website|site|image|picture|photo|movie|playlist|chat|file)(?: in (?:a|another) (?:new |separate )?tab| (?:to|for) me| out loud| aloud| out)?$", Loosely);

    private static readonly Regex OpensFound = new("^(?:open(?: up)?|read|play|click(?: on)?|show(?: me)?|watch|view|see|check(?: out)?|go to) (?:it|that|that one|this|(?:his|her|their|the) (?:chat|conversation|profile|contact|channel|page))$", Loosely);
    private static readonly Regex AsksWhat = new("^ask (?!(?:it|me|him|her|them|us|chat ?gpt|claude|gemini|copilot|perplexity|grok|deep ?seek)\\b)(?<x>.{4,})$", Loosely);

    /// <summary>"Play the first video in full screen": two orders without an "and".</summary>
    private static readonly Regex InFullScreen = new("^(?<x>(?:play|watch|open|start|show(?: me)?) .{3,}?),? (?:in|on|with) (?:a )?full ?screen(?: mode)?$", Loosely);

    /// <summary>What ends a text that is typed, with no "then" before it: "type hello and press enter", "... and save it".</summary>
    private static readonly Regex EndsText = new("^(?:(?:press|hit|tap|click)(?: on)?(?: the)? (?:enter|return|send|save|tab|escape|space|backspace|okay|ok|submit|search|button)\\b|(?:send|submit|post|save) (?:it|this|that|the (?:file|document|note|message|e?-?mail|mail|changes))\\b"
        + "|(?:close|minimi[sz]e) (?:it|this|that|this (?:window|app|file|tab|document))$|(?:select|copy|cut) (?:it|this|that|all|everything)$|(?:(?:go to|start|add|make) (?:the |an? )?)?(?:next|new) (?:line|paragraph)\\b|make (?:it|this|that) (?:bold|italic|underlined?|bigger|smaller)$|undo(?: (?:it|this|that))?$)", Loosely);
    private static readonly Regex TypesText = new("^(?:type|write|note down|jot down|enter|key in|input|put) ", Loosely);

    /// <summary>"Go to bluetooth and turn it on": what is to be turned on.</summary>
    private static readonly Regex Switches = new("^(?:(?:turn|switch|put) (?:it|that|this) (?<state>on|off)|(?:turn|switch|put) (?<state>on|off) (?:it|that|this)|(?<verb>enable|disable) (?:it|that|this))$", Loosely);
    private static readonly Regex CanBeSwitched = new("\\b(?<x>blue ?tooth|wi-?fi|wireless|air ?plane mode|flight mode|night light|battery saver|energy saver|dark mode|(?:mobile )?hot ?spot|do not disturb|focus assist)\\b", Loosely);

    /// <summary>"Create a folder called bills and open it": it is chosen once it has its name.</summary>
    private static readonly Regex MakesFolder = new("^(?:create|make|add)\\b.* (?:folder|directory)\\b", Loosely);
    private static readonly Regex IntoIt = new("^(?:open(?: up)?|go (?:in|into|inside|to)|enter|step into) (?:it|that|this|(?:the|that) (?:new )?folder)$", Loosely);

    /// <summary>"Open google docs and create a new document": Google's own address for one.</summary>
    private static readonly Regex MakesNew = new("^(?:create|make|open|start|begin|add|write)(?: me)? (?:an? |another )?(?:(?:new|blank|empty) )+(?:one|doc|document|file|sheet|spreadsheet|presentation|slides?|slideshow|deck|form|survey|google \\w+)$", Loosely);

    /// <summary>"... and open the Wikipedia link": it is on the page that comes first.</summary>
    private static readonly Regex NamesThing = new("^(?:open(?: up)?|click(?: on)?|tap(?: on)?|select|go to|press|choose|play|read|check(?: out)?|show(?: me)?|watch) (?:the |my |on (?:the )?)?(?:[\\w'&.-]+ ){1,6}(?:link|result|web ?site|site|page|article|video|button|tab|option|menu|section|image|picture|story|post|product|channel|playlist|chat|conversation|e?-?mail|mail|message|folder|file)$", Loosely);

    private static readonly Regex NumberWord = new("^(?:\\d[\\d,.]*%?|zero|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|(?:thir|four|fif|six|seven|eigh|nine)teen|(?:twen|thir|for|fif|six|seven|eigh|nine)ty(?:-\\w+)?|hundred|thousand|lakhs?|crores?|million|billion|half|quarter)$", Loosely);

    private static readonly Regex Plays = new("^(?:play|watch|listen to|put on) ", Loosely);
    private static readonly Regex SomeMusic = new("\\b(?:some|music|songs?|videos?|playlist|jazz|lo-?fi|beats|trailer|movie|album|first|second|third|next|last|it|this|that)\\b", Loosely);

    private const int MostWords = 60, MostReadings = 32, MostParts = 8, MostRepairs = 6;

    /// <summary>How long the orders of one sentence may be compared by their sound. What takes longer, on a page with 1,500 links, is for the model.</summary>
    private static readonly TimeSpan MostForSounds = TimeSpan.FromMilliseconds(350);

    /// <summary>"Scroll down and play the third video": the third one there.</summary>
    private static readonly Regex Scrolls = new("^(?:keep )?(?:scroll|page (?:up|down)|go (?:up|down|further|lower)|move (?:up|down))", Loosely);

    /// <summary>What is in front after the orders so far, as far as that is known.</summary>
    /// <param name="Site">The address of the website that was opened, if one was.</param>
    /// <param name="Moved">Another window or page is in front than the one that was read, so nothing is known of what it shows.</param>
    /// <param name="Opened">Something was opened: what the next order names need not be there yet.</param>
    private sealed record Scene(ScreenSnapshot Screen, string? Site = null, bool Moved = false, bool Opened = false);

    /// <summary>The plan of an utterance that is several orders, or null: a part of it is none.</summary>
    private WebPlan? Several(SpeechResult speech, ScreenSnapshot screen)
    {
        if (_config.MaxChainedCommands < 2 || _config.ChainConnectors.Count == 0) return null;
        IReadOnlyList<WordInfo> words = speech.Words.Count > 0 ? speech.Words
            : [.. speech.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new WordInfo(w, null, null, null))];
        if (words.Count is < 3 or > MostWords) return null;

        var (ands, all) = (Cuts(unsaid: false), Cuts(unsaid: true));
        if (all.Count == 0) return null;
        var (cuts, readings, repairs, alikeFrom, isSent, asksModel, guesses, left) = (ands, 0, 0, 2.0, false, false, false, false);
        WebPlan? already = null;
        var (askFrom, sureFrom) = (_config.Thresholds.MisheardAskFrom, _config.Thresholds.MisheardSureFrom);
        var held = speech.Activation == Activation.PushToTalk && askFrom < 1;
        var bySound = new System.Diagnostics.Stopwatch();
        var parts = Try(ands)
            // "Go to youtube search for jazz and play the first one": nobody says "and" each time.
            ?? (all.Count > ands.Count ? Try(all) : null)
            // "Open the first story, then scroll down": which one is meant is asked first.
            ?? Try(all, guess: true);
        // "Skip this ad and then make it full screen": there is none to skip, which no model has to find out.
        if (parts is null && Refused() is { } refused) return refused;
        parts = parts
            // One misheard word would lose the whole sentence: the order that it sounds like, which is asked about first.
            ?? (held ? Try(all, alike: sureFrom) : null)
            // An order that cannot be read is for the model, on the screen that those before it have left: it gets one order
            // to plan and not four, and sees what it is for.
            ?? (_config.AskPerOrder && Escalation.CanPlan ? Try(ands, model: true) : null)
            ?? (held ? Try(all, alike: askFrom) : null);
        if (parts is null) return null;
        if (parts.Count == 0) return already;
        if (parts.Count < 2 && !isSent && !left && already is null) return null;
        var plan = Joined(parts);
        return left ? plan with { LetsChoose = true, Says = $"{plan.Says} (say the rest after that)" } : plan;

        List<WebPlan>? Try(List<(int End, int Next)> at, double alike = 2, bool model = false, bool guess = false)
        {
            if (at.Count == 0) return null;
            (cuts, readings, repairs, alikeFrom, isSent, asksModel, guesses, left, already) = (at, 0, 0, alike, false, model, guess, false, null);
            return From(0, 0, null, "", new Scene(screen));
        }

        // Its first order is one that can be read, and that cannot be done now.
        WebPlan? Refused() => all.Where(c => IsOrder(TextNorm.Simplify(words[c.Next].W)))
            .Select(c => Escalation.ReadAsSaid(Spoken(Order(0, c.End)) with { Activation = speech.Activation }, Order(0, c.End), screen, () => Site?.Invoke(screen))).FirstOrDefault(p => p is { Nothing: not null, Already: false });

        // These words without what only leads up to the order, or "" when there is nothing else.
        string Order(int from, int end)
        {
            var said = Follows.Replace(string.Join(' ', words.Skip(from).Take(end - from).Select(w => w.W)).Trim().TrimEnd(',', ';', '.', '!', '?'), "").Trim();
            if (TypesText.IsMatch(said)) return said;
            var held = speech.Activation == Activation.PushToTalk;
            return Polite.IsAll(said) ? "" : Follows.Replace(Polite.Order(said, held), "").Trim();
        }

        // Where a part may end, and the next begin.
        List<(int End, int Next)> Cuts(bool unsaid)
        {
            var found = new List<(int End, int Next)>();
            for (var i = 1; i < words.Count; i++)
            {
                var next = i;
                while (next < words.Count && _config.ChainConnectors.Contains(TextNorm.Simplify(words[next].W))) next++;
                if (next >= words.Count) break;
                // "Line one hundred and twenty".
                if (next == i + 1 && NumberWord.IsMatch(words[i - 1].W) && NumberWord.IsMatch(words[next].W)) continue;
                if (next == i && words[i - 1].W[^1] is not (',' or ';' or '.' or '?' or '!') && !AfterPause(i) && !(unsaid && BeginsOrder.IsMatch(string.Join(' ', words.Skip(i).Take(3).Select(w => w.W))))) continue;
                found.Add((i, next));
                i = next;
            }
            return found;
        }

        List<WebPlan>? From(int from, int before, WebPlan? last, string lastWords, Scene scene)
        {
            var ends = cuts.Where(c => c.End > from).Append((End: words.Count, Next: words.Count));
            if (Sums.IsMatch(Follows.Replace(string.Join(' ', words.Skip(from).Take(4).Select(w => w.W)), ""))) ends = ends.Reverse();
            foreach (var (end, next) in ends)
            {
                if (before == 0 && end == words.Count) continue; // as a whole it is nothing
                if (before + 1 >= MostParts && end < words.Count) continue;
                if (++readings > MostReadings) return null;
                var said = Order(from, end);
                // "Tell Ravi I will be late and send it": it is sent as it is.
                if (end == words.Count && SendsIt.IsMatch(said) && last?.Steps[^1] is { Tool: SlmPlanner.Click } sends && (sends.Text("name") ?? "").StartsWith("send", StringComparison.OrdinalIgnoreCase))
                {
                    isSent = true;
                    return [];
                }
                if (said.Length == 0) continue;
                // "Type I left the keys and the door open": a text goes on, unless what comes next can only be an order.
                if (before == 1 && TypesText.IsMatch(lastWords) && last?.Steps[^1].Tool == SlmPlanner.TypeText && !EndsBefore(from) && !EndsText.IsMatch(said)) continue;
                List<WebPlan> read = [];
                var (then, lastSaid, done) = (scene, lastWords, 0);
                var full = InFullScreen.Match(said);
                foreach (var order in full.Success ? [full.Groups["x"].Value, "make it full screen"] : (string[])[said])
                {
                    var one = order;
                    if ((Part(ref one, read.LastOrDefault() ?? last, lastSaid, then, speech.Activation, guesses) ?? ByItsSound(ref one, read.LastOrDefault() ?? last, lastSaid, then) ?? ForModel(one, read.LastOrDefault() ?? last, from)) is not { } part) break;
                    done++;
                    if (part.Already)
                    {
                        // "Go to Word and make this bold", in Word.
                        (already, lastSaid) = (part, one);
                        continue;
                    }
                    // "Type hello and press enter": no full stop that nobody said.
                    if (end < words.Count && part.Steps is [{ Tool: SlmPlanner.TypeText } typed] && typed.Text("text") is [.., not '.', '.'] whole && words[end - 1].W[^1] != '.') part = part with { Steps = [new(typed.Tool, new JsonObject { ["text"] = whole[..^1] })], Says = $"type “{SlmPlanner.Clip(whole[..^1], 60)}”" };
                    if (last is not null || read.Count > 0) part = part with { Steps = LaterPart(part.Steps, one) };
                    read.Add(part);
                    (then, lastSaid) = (After(then, part), one);
                }
                if (done < (full.Success ? 2 : 1)) continue;
                // "Take a screenshot, open paint and paste it": the whole screen at once, as nobody can choose a part of it in between.
                if (end < words.Count && read.Count > 0 && KeysOf(read[^1].Steps[^1]) is "shift+win+s" or "win+shift+s") read[^1] = new WebPlan([new PlannedStep(SlmPlanner.PressKeys, new JsonObject { ["keys"] = "win+print_screen" })], "take a picture of the whole screen") { Here = true };
                if (end == words.Count) return read;
                // "Print this and then close it": the user has to choose there first, so the plan ends with it.
                if (read.Count > 0 && (LetsChoose(read[^1]) || StopsThere(read[^1]) || Leaves(read[^1])))
                {
                    left = true;
                    return read;
                }
                if (From(next, before + done, read.LastOrDefault() ?? last, lastSaid, then) is { } rest) return [.. read, .. rest];
            }
            return null;
        }

        // "Open amazon and such for shoes", "open settings and turn on light light".
        WebPlan? ByItsSound(ref string said, WebPlan? last, string lastSaid, Scene then)
        {
            if (alikeFrom > 1 || ++repairs > MostRepairs || bySound.Elapsed > MostForSounds) return null;
            bySound.Start();
            try { return Alike(ref said, last, lastSaid, then); }
            finally { bySound.Stop(); }
        }

        WebPlan? Alike(ref string said, WebPlan? last, string lastSaid, Scene then)
        {
            var heard = Polite.Order(said, held: true);
            var phrase = _misheard.Of(heard, then.Screen, alikeFrom) is { } known && !LosesAName(heard, known.Phrase) && Types(known.Phrase) is not null ? known : null;
            var other = _misheardWords.Of(heard, then.Screen, alikeFrom, word => words.Where(w => TextNorm.Parts(w.W).Contains(word)).Select(w => w.Conf ?? 1).DefaultIfEmpty(1).Min(), Types);
            if ((other is not null && (phrase is null || other.Likeness > phrase.Likeness) ? other : phrase) is not { } alike || alike.OnlyTheApp && alikeFrom >= sureFrom) return null;
            var meant = alike.Phrase;
            // "Be quiet" sounds like "play quiet"; what is to be played has to sound like it as well.
            if (Plays.IsMatch(meant) && !Plays.IsMatch(said) && !SomeMusic.IsMatch(meant)) return null;
            if (Part(ref meant, last, lastSaid, then, speech.Activation) is not { Already: false } plan) return null;
            // Any words can be searched for on a page, so only the "search" itself may be misheard: "there type running shoes" was no "find type running choose".
            if (plan.Steps is [{ Tool: SlmPlanner.SearchPage } search] && (alikeFrom < sureFrom || !said.EndsWith(search.Text("query")!, StringComparison.OrdinalIgnoreCase))) return null;
            said = meant;
            return plan with { Sure = alike.Said };

            string? Types(string phrase) => bySound.Elapsed <= MostForSounds && Part(ref phrase, last, lastSaid, then, speech.Activation) is { Already: false } plan ? Written(plan) : null;
        }

        // Not the first: then nothing is known of the sentence, and the model reads the whole. Nor what may be the rest of a text:
        // "tell Ravi that I will come and bring the cake".
        WebPlan? ForModel(string said, WebPlan? last, int from) =>
            asksModel && last is not null && !StopsThere(last) && said.Contains(' ') && !UnfinishedWords.EndsOn(TextNorm.Parts(TextNorm.Simplify(said))) && !WebWords.CutShort.IsMatch(said) && IsOrder(TextNorm.Simplify(said.Split(' ')[0])) && (!Writes(last) || EndsBefore(from)) ? new WebPlan([new PlannedStep(SlmPlanner.AskPart, new JsonObject { [SlmEscalation.WordsArg] = said })], said) { Here = true } : null;
        bool IsOrder(string verb) => _misheard.Verbs.Contains(verb) || AlsoOrders.Contains(verb);
        bool EndsBefore(int from) => from > 0 && (words[from - 1].W[^1] is '.' or '?' or '!' || TextNorm.Simplify(words[from - 1].W) == "then");
        static bool Writes(WebPlan part) => part.Steps[^1].Tool is SlmPlanner.TypeText or SlmPlanner.AskPart || part.Steps.Count > 1 && part.Steps[^2].Tool == SlmPlanner.TypeText;
        static bool LetsChoose(WebPlan part) => part.LetsChoose || part.Steps[^1] is { Tool: SlmPlanner.PressKeys } key && ShowsChoice.Contains(key.Text("keys") ?? "");
        static bool Leaves(WebPlan part) => KeysOf(part.Steps[0]) is "win+x" or "win+l"; // shut down, sleep, lock
        bool AfterPause(int i) => words[i].StartMs is { } start && words[i - 1].EndMs is { } end && start - end >= _config.CommandPauseMs;
    }

    /// <summary>What begins an order of its own, with no "and" before it.</summary>
    private static readonly Regex BeginsOrder = new("^(?:search (?:for|up|youtube|google|amazon|wikipedia)|look (?:for|up)|go (?:to|back)|click|press|play (?:the|some|a|any|it|me|this|that)|scroll (?:up|down|to)|type|open|close (?:it|this|that|the)"
        + "|switch to|select (?:all|everything|the)|copy (?:it|this|that|everything|the)|paste|save (?:it|this|that|the)|send (?:it|this|that|the)|turn (?:it )?(?:on|off|up|down)|make (?:it|this|that)|minimi[sz]e|maximi[sz]e|zoom (?:in|out)"
        + "|mute|unmute|pause|reply|refresh|reload|start (?:the|a|playing)|show me|delete (?:it|this|that|the)|write (?:an?|the|down))\\b", Loosely);

    /// <summary>
    /// What starts an order besides <see cref="MisheardCommand.Verbs"/>, which leaves out what is often a misheard word:
    /// "post this tab" is "close this tab".
    /// </summary>
    private static readonly HashSet<string> AlsoOrders = new(StringComparer.Ordinal)
    {
        "align", "allow", "apply", "approve", "ask", "block", "browse", "center", "centre", "color", "colour", "comment", "confirm", "dismiss", "email", "enter", "fill", "get", "give", "hit", "look", "mail", "message", "navigate",
        "paint", "pick", "post", "refresh", "reload", "reopen", "repeat", "rewind", "swap", "tap", "text", "tick", "unblock", "uncheck", "untick", "use", "visit", "watch",
    };

    /// <summary>One plan of several orders. A page on the way to another is not opened: "open youtube and search for ..." is one address.</summary>
    private static WebPlan Joined(IReadOnlyList<WebPlan> parts)
    {
        var (steps, says) = (parts[0].Steps.ToList(), new List<string> { parts[0].Says });
        foreach (var part in parts.Skip(1))
        {
            var next = part.Steps.ToList();
            var goes = GoesTo(next);
            if (goes is not null && steps.Count > 0 && KeysOf(steps[^1]) == "ctrl+t")
            {
                // "Open a new tab and go to youtube": one tab. Its address goes into the tab that is empty by then, or into this one.
                if (goes != "ctrl+t") next = Unread(next, "ctrl+t");
                steps.RemoveAt(steps.Count - 1);
                says.RemoveAt(says.Count - 1);
            }
            else if (goes == "ctrl+t" && steps.Count > 0 && KeysOf(steps[^1]) == "ctrl+n") next = Unread(next, "ctrl+l"); // the new window has a tab
            else if (goes == "ctrl+t" && steps.Count > 2 && GoesTo(steps[^3..]) == "ctrl+t" && steps[^2].Text("text") == "google.com")
            {
                // "Open google and search for pizza": the address bar does that.
                next = Unread(next, "ctrl+t");
                steps.RemoveRange(steps.Count - 3, 3);
                says.RemoveAt(says.Count - 1);
            }
            else if (goes == "ctrl+l" && steps.Count > 2 && GoesTo(steps[^3..]) is { } before)
            {
                next = Unread(next, before);
                steps.RemoveRange(steps.Count - 3, 3);
                says.RemoveAt(says.Count - 1);
            }
            steps.AddRange(next);
            says.Add(part.Says);
        }
        return new WebPlan(steps, string.Join(", then ", says)) { Here = parts[0].Here && ReferenceEquals(steps[0], parts[0].Steps[0]), Sure = parts.All(p => p.Sure) };

        // Its place in the plan is another now, so it runs as it was read.
        static List<PlannedStep> Unread(List<PlannedStep> part, string first) => [new(SlmPlanner.PressKeys, new JsonObject { ["keys"] = first }), .. part.Skip(1)];
    }

    /// <summary>The key with which these steps go to an address or look something up on the web, or null: they do not.</summary>
    private static string? GoesTo(IReadOnlyList<PlannedStep> steps) =>
        steps.Count > 2 && KeysOf(steps[0]) is "ctrl+t" or "ctrl+l" && steps[1].Tool == SlmPlanner.TypeText && KeysOf(steps[2]) == "enter" ? KeysOf(steps[0]) : null;

    private static string? KeysOf(PlannedStep step) => step.Tool == SlmPlanner.PressKeys ? step.Text("keys") : null;

    /// <summary>What is in front once these steps have run.</summary>
    private Scene After(Scene scene, WebPlan part)
    {
        string? address = null;
        foreach (var step in part.Steps)
        {
            var browser = NewTab.InBrowser(scene.Screen);
            if (step.Tool is SlmPlanner.OpenApp or SlmPlanner.SwitchApp && step.Text("app") is { } app) scene = new Scene(InFront(app, scene.Screen), null, Moved: true, Opened: true);
            // A command of the grammar that stays words: "switch to notepad".
            else if (step.Tool == SlmPlanner.AsSaid && step.Text(SlmEscalation.WordsArg) is { } words && KnownAs(words, scene.Screen, opened: true, out _) is { Pattern.Slot: SlotKind.App, Command.Action: IntentAction.OpenApp or IntentAction.SwitchApp } goes)
                scene = new Scene(InFront(_config.AppAliases.GetValueOrDefault(TextNorm.Simplify(goes.SlotText), goes.SlotText), scene.Screen), null, Moved: true, Opened: true);
            else if (browser && KeysOf(step) is "ctrl+t" or "ctrl+n" or "ctrl+shift+n") scene = Page(scene, "New Tab", null);
            else if (step.Tool == SlmPlanner.TypeText && scene.Screen.FocusedField?.Name == AddressBar) address = step.Text("text");
            else if (browser && address is not null && KeysOf(step) == "enter")
            {
                var place = !address.Contains(' ') && address.Contains('.') ? address : null;
                scene = Page(scene, place is null ? $"{address} - Google Search" : Escalation.SiteCalled(place) ?? place, place ?? "google.com");
            }
            else if (Opens(step)) scene = scene with { Opened = true };
            else if (part.Steps.Count == 1) scene = scene with { Opened = false };
            if (FieldAfter(step) is { } field) scene = scene with { Screen = scene.Screen with { FocusedField = field } };
        }
        return scene;

        static Scene Page(Scene scene, string title, string? site) => new(scene.Screen with
        {
            FocusedApp = scene.Screen.FocusedApp with { WindowTitle = $"{title} - {scene.Screen.FocusedApp.Name}" }, FocusedField = null, Controls = [], ListState = ListState.None,
        }, site, Moved: true, Opened: true);
    }

    private const string AddressBar = "Address and search bar";

    /// <summary>One order of several, or null when it is none. <paramref name="said"/> becomes what it is short for.</summary>
    /// <param name="last">The order before it.</param>
    /// <param name="scene">What is in front when its turn comes.</param>
    private WebPlan? Part(ref string said, WebPlan? last, string lastWords, Scene scene, Activation how, bool guesses = false)
    {
        var screen = scene.Screen;
        Func<string?> host = () => scene.Moved ? scene.Site : Site?.Invoke(screen);
        if (last is null) return Read(said, screen, opened: false, how, host, guesses);
        if (StopsThere(last)) return null;
        if (NextFound.IsMatch(said) && last.Steps.Any(s => s.Tool == SlmPlanner.PressKeys && s.Text("keys") == "ctrl+f")) return new WebPlan([new PlannedStep(SlmPlanner.PressKeys, new JsonObject { ["keys"] = "enter" })], "go to the next one") { Here = true };
        // "Select everything and delete it": the key, which asks first. "Delete it" alone takes back only what was dictated (30 Dec 2026: nothing was deleted).
        if (DeletesIt.IsMatch(said) && (Selects.IsMatch(Follows.Replace(lastWords, "")) || KeysOf(last.Steps[^1]) == "ctrl+a")) return new WebPlan([new PlannedStep(SlmPlanner.PressKeys, new JsonObject { ["keys"] = "delete" })], "delete it") { Here = true };
        var opened = last.Steps.Any(Opens) || scene.Opened;
        // "Open the first email and delete it": its button, which asks first.
        if (opened && DeletesIt.IsMatch(said)) return Words(said = "click delete", screen);
        if (NewTab.InBrowser(screen) && JustATab.IsMatch(said)) said = "open a new tab";
        if (KeysOf(last.Steps[^1]) is "win" && LooksFor.Match(said) is { Success: true } looks) return new WebPlan([new PlannedStep(SlmPlanner.TypeText, new JsonObject { ["text"] = looks.Groups["x"].Value })], $"look for “{looks.Groups["x"].Value}”") { Here = true };
        // "Go to drafts and open the first one": the first of those, and not of the list that is there now.
        if (TheNth.IsMatch(said) && (Scrolls.IsMatch(lastWords) || opened)) return Words(said, screen);
        if (MakesFolder.IsMatch(lastWords) && IntoIt.IsMatch(said)) return new WebPlan([new PlannedStep(SlmPlanner.PressKeys, new JsonObject { ["keys"] = "enter" })], "open it") { Here = true };
        if (Switches.Match(said) is { Success: true } on && CanBeSwitched.Match(lastWords) is { Success: true } what1)
            said = $"turn {(on.Groups["state"].Success ? on.Groups["state"].Value : on.Groups["verb"].Value.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "on" : "off")} {what1.Groups["x"].Value}";
        if (MakesNew.IsMatch(said) && host() is { } docs && WebWords.NewAt(docs) is { } fresh)
            return new WebPlan([new PlannedStep(SlmPlanner.PressKeys, new JsonObject { ["keys"] = "ctrl+l" }), new PlannedStep(SlmPlanner.TypeText, new JsonObject { ["text"] = fresh }), new PlannedStep(SlmPlanner.PressKeys, new JsonObject { ["keys"] = "enter" })], "start a new one") { Here = true };
        // "Search for the email from City Bank and open it": the first thing found.
        if (OpensFound.IsMatch(said) && LooksFor.IsMatch(Follows.Replace(lastWords, "")) && KeysOf(last.Steps[^1]) == "enter" && !last.Steps.Any(s => KeysOf(s) == "ctrl+f"))
            return Words(said = PlainWords.IsMail(screen) ? "open the first email" : host() is { } site && site.Contains("youtube", StringComparison.OrdinalIgnoreCase) ? "play the first video" : "open the first result", screen);
        // "Search for Ravi and open his chat": the list shows it as soon as the name is typed.
        if (OpensFound.IsMatch(said) && LooksFor.Match(Follows.Replace(lastWords, "")) is { Success: true } sought && last.Steps[^1].Tool == SlmPlanner.TypeText && PlainWords.IsChats(screen))
            return Words(said = $"open the chat with {sought.Groups["x"].Value}", screen);
        // "Go to chatgpt and ask what the capital of France is".
        if (AsksWhat.Match(said) is { Success: true } asks && opened) said = $"ask it {asks.Groups["x"].Value}";
        if (lastWords.Contains("tab", StringComparison.OrdinalIgnoreCase) && DoesIt.Match(said) is { Success: true } it) said = $"{it.Groups["verb"].Value} this tab";
        else if (SayOne.Match(said) is { Success: true } one && OneOfWhat.Match(lastWords) is { Success: true } what) said = $"{one.Groups["verb"].Value} {one.Groups["which"].Value} {what.Groups["noun"].Value}";
        if (SaysThis.Match(said) is { Success: true } says && OpensToWrite.IsMatch(lastWords) && SlmEscalation.ToWrite(says.Groups["x"].Value) is { } text)
            return new WebPlan([new PlannedStep(SlmPlanner.TypeText, new JsonObject { ["text"] = text })], $"type “{SlmPlanner.Clip(text, 60)}”") { Here = true };
        // "Reply saying thank you and send it": the button is there once the answer is. Its name is one that asks first.
        if (SendsIt.IsMatch(said) && last.Steps[^1].Tool == SlmPlanner.TypeText && OpensToWrite.IsMatch(lastWords)) return Words(said = "click send", screen);
        if (opened && AloneButton.IsMatch(said)) said += said.StartsWith("reply", StringComparison.OrdinalIgnoreCase) && !said.EndsWith("all", StringComparison.OrdinalIgnoreCase) ? " to it" : " it";
        var others = new List<string>();
        if (SharedVerb.Match(lastWords) is { Success: true } shared && said.Split(' ').Length <= 4)
        {
            var same = $"{shared.Groups["verb"].Value} {said}";
            // "Click Gmail, then Google apps": the button, and no search for "apps".
            if (same.StartsWith("click", StringComparison.OrdinalIgnoreCase) && KnownAs(same, screen, opened: false, out _) is not null) return Words(said = same, screen);
            others.Add(same);
        }
        // Which one is meant is asked when its turn comes, and what cannot be done now may be possible then.
        var read = Read(said, screen, opened, how, host, guesses: true);
        if (SearchesThere.Match(said) is { Success: true } there && (read is null || GoesTo(read.Steps) is not null && !SlmPlanner.IsWebAddress(read.Steps[1].Text("text") ?? "")))
        {
            // "Go to nasa.gov and search for the moon": with that page's own search box, whichever website it is (30 Dec 2026). A website of the list has an address for it.
            if (scene.Moved && NewTab.InBrowser(screen) && (scene.Site is { } site ? !WebWords.IsSearchEngine(site) : last.Steps[^1] is { Tool: SlmPlanner.AskPart } asked && GoesSomewhere.IsMatch(asked.Text(SlmEscalation.WordsArg) ?? "")))
                return new WebPlan([new PlannedStep(SlmPlanner.SearchPage, new JsonObject { ["query"] = there.Groups["x"].Value })], $"search there for “{SlmPlanner.Clip(there.Groups["x"].Value, 60)}”") { Here = true };
            // Which window is open by then only the model knows.
            if (last.Steps[^1].Tool == SlmPlanner.AskPart) return new WebPlan([new PlannedStep(SlmPlanner.AskPart, new JsonObject { [SlmEscalation.WordsArg] = said })], said) { Here = true };
        }
        if (read is { } plan) return plan.Sure ? plan : Words(said, screen);
        if (Escalation.ReadAsSaid(Spoken(said) with { Activation = how }, said, screen, host) is { Nothing: not null }) return Words(said, screen);
        // "Open the email from Asha and reply": the button is in what is opened.
        if (opened && PlainWords.NamesButton(said)) return Words(said, screen);
        if (opened && scene.Moved && NamesThing.IsMatch(said)) return Words(said, screen);
        if (HasIt.IsMatch(said) && Object.Match(lastWords) is { Success: true } named) others.Add(HasIt.Replace(said, named.Groups["what"].Value, 1));
        foreach (var other in others)
        {
            if (Read(other, screen, opened: false, how, host) is not { } meant) continue;
            said = other;
            return meant;
        }
        return null;
    }

    private const string DeleteIt = "(?:delete|remove|erase) (?:it|this|that|them|those|everything|all(?: of (?:it|them))?)";
    private static readonly Regex DeletesIt = new($"^{DeleteIt}$", Loosely), Selects = new("^(?:select|highlight|mark|choose|copy) ", Loosely);
    private static readonly Regex SelectsAndDeletes = new($"\\b(?:select|highlight|mark|choose)\\b.+\\b{DeleteIt}\\b", Loosely);

    /// <summary>"Search for shoes", with no word on where.</summary>
    private static readonly Regex SearchesThere = new("^(?:search(?: up)?(?: for)?|look (?:for|up)|find(?: me)?) (?!out\\b)(?!.*\\b(?:on|in|with) (?:the )?(?:\\w+ )?(?:web|internet|net|google|bing|page|site|website|tab|document|file)$)(?!(?:the )?(?:web|internet|google|bing)\\b)(?<x>.{2,})$", Loosely);
    private static readonly Regex GoesSomewhere = new("^(?:go (?:on )?to|open(?: up)?|visit|take me to|bring up|navigate to) ", Loosely);

    /// <summary>A window in which the user has something to choose is open after it.</summary>
    private static bool StopsThere(WebPlan last) => KeysOf(last.Steps[^1]) is { } keys && AsksFirst.Contains(keys) || last.Steps[^1] is { Tool: SlmPlanner.Click } click && Attaches.IsMatch(click.Text("name") ?? "");

    /// <summary>Where the cursor is after a step that puts it somewhere: "open a new tab and type youtube" is no sentence.</summary>
    private static FocusedField? FieldAfter(PlannedStep step) => (step.Tool, step.Text("keys"), step.Text("name")) switch
    {
        (SlmPlanner.PressKeys, "ctrl+t" or "ctrl+l", _) => new FocusedField(AddressBar, "Edit", FieldKind.PlainText, false),
        (SlmPlanner.PressKeys, "ctrl+f" or "ctrl+h", _) => new FocusedField("Find", "Edit", FieldKind.PlainText, false),
        (SlmPlanner.FocusField, _, { } name) => new FocusedField(name, "Edit", FieldKind.PlainText, false),
        _ => null,
    };

    /// <summary>The screen as far as it is known once this app is in front: nothing of what it shows.</summary>
    private static ScreenSnapshot InFront(string app, ScreenSnapshot screen)
    {
        var name = TextNorm.Simplify(app);
        if (Folders.Contains(name)) (name, app) = ("file explorer", "File Explorer");
        if (TextNorm.Simplify(screen.FocusedApp.Name) == name && !PlainWords.OnDesktop(screen)) return screen;
        // The first of the open windows is the one in front: "go to Notepad ... and back to the calculator" was "the calculator is in front already".
        var windows = screen.OpenWindows ?? [];
        var its = windows.FirstOrDefault(w => TextNorm.Simplify(w.App) == name) ?? new OpenWindow(app, app);
        return screen with
        {
            FocusedApp = new FocusedApp(Processes.GetValueOrDefault(name, name) + ".exe", its.App, its.Title), FocusedField = null, Controls = [], ListState = ListState.None,
            OpenWindows = [its, .. windows.Where(w => !ReferenceEquals(w, its))],
        };
    }

    private static readonly HashSet<string> Folders = new(StringComparer.Ordinal) { "downloads", "documents", "pictures", "music", "videos", "screenshots", "recycle bin", "this pc" };
    private static readonly Dictionary<string, string> Processes = new(StringComparer.Ordinal)
    {
        ["calculator"] = "CalculatorApp", ["notepad"] = "notepad", ["word"] = "WINWORD", ["excel"] = "EXCEL", ["powerpoint"] = "POWERPNT", ["visual studio code"] = "Code", ["vs code"] = "Code",
        ["file explorer"] = "explorer", ["chrome"] = "chrome", ["google chrome"] = "chrome", ["microsoft edge"] = "msedge", ["edge"] = "msedge", ["outlook"] = "olk", ["paint"] = "mspaint", ["settings"] = "SystemSettings",
        ["terminal"] = "WindowsTerminal", ["windows terminal"] = "WindowsTerminal",
    };

    /// <summary>
    /// These words alone, on this screen: a command of the grammar, which stays words until its turn comes, or what
    /// <see cref="PlainWords"/> and <see cref="WebWords"/> make of them.
    /// </summary>
    /// <param name="opened">Something is opened before it, so what it names need not be there yet: "click file and click save as".</param>
    /// <param name="host">Gives the website in front; null: the one of the browser as it is now.</param>
    /// <param name="guesses">A guess at which one is meant is a reading as well (<see cref="WebPlan.Sure"/>).</param>
    private WebPlan? Read(string said, ScreenSnapshot screen, bool opened, Activation how = Activation.PushToTalk, Func<string?>? host = null, bool guesses = false)
    {
        if (TextNorm.Simplify(said) is "stop" or "cancel" or "yes" or "no" or "") return null; // the assistant's own
        var known = KnownAs(said, screen, opened, out var misses);
        // "Open the first email and delete it": its button, where there is one.
        if (known is not null && DeletesIt.IsMatch(said) && Escalation.ReadAsSaid(Spoken(said) with { Activation = how }, said, screen, host ?? (() => Site?.Invoke(screen))) is { Steps: [{ Tool: SlmPlanner.Click }] } button) return button;
        if (known is { Pattern.Slot: not SlotKind.Control }) return Words(said, screen);
        if (Escalation.ReadAsSaid(Spoken(said) with { Activation = how }, said, screen, host ?? (() => Site?.Invoke(screen))) is { } plan) return plan.Already || plan is { Nothing: null, Steps.Count: > 0 } && (plan.Sure || guesses) ? plan : null;
        if (known is not null && (!misses || opened)) return Words(said, screen);
        if (Reworded.Order(said) is { } plainer && KnownAs(plainer, screen, opened, out misses) is not null && (!misses || opened)) return Words(plainer, screen);
        return TypedAs(said, screen) is { } text ? new WebPlan([new PlannedStep(SlmPlanner.TypeText, new JsonObject { ["text"] = text })], $"type “{SlmPlanner.Clip(text, 60)}”") { Here = true } : null;
    }

    /// <summary>One of several orders when its turn comes: a guess too, which is asked about, and what cannot be done now, with the reason.</summary>
    private WebPlan? ReadNow(string said, ScreenSnapshot screen) =>
        Read(said, screen, opened: false, guesses: true) ?? (Escalation.ReadAsSaid(Spoken(said), said, screen, () => Site?.Invoke(screen)) is { Nothing: not null } no ? no : null);

    /// <summary>These words, for when their turn comes. An app to open and a key to press are the same then as now, so they are the planner's own steps, which can be sent as one ("a new tab, the words, Enter").</summary>
    private WebPlan Words(string said, ScreenSnapshot screen) => BindKnown(said, screen) switch
    {
        { Action: IntentAction.OpenApp } open when open.Args["app"]?.GetValue<string>() is { Length: > 0 } app => new([new PlannedStep(SlmPlanner.OpenApp, new JsonObject { ["app"] = app })], said),
        { Action: IntentAction.PressKeys, Args: var args } when args["keys"] is JsonArray { Count: > 0 } keys && args["times"] is null => new([new PlannedStep(SlmPlanner.PressKeys, new JsonObject { ["keys"] = string.Join('+', keys.Select(k => k!.GetValue<string>())) })], said) { Here = true },
        _ => new([new PlannedStep(SlmPlanner.AsSaid, new JsonObject { [SlmEscalation.WordsArg] = said })], said) { Here = true },
    };

    /// <summary>What the grammar makes of a part when its turn comes: its action on the screen as it is then, or null.</summary>
    private BoundStep? BindKnown(string said, ScreenSnapshot screen)
    {
        var words = Spoken(said);
        if (_router.Route(words, screen, State, _clock) is not { AllPass: true, Near: null, Decision.Mode: Mode.Command, Match.Command: { Recovery: null, V2Action: null } } route) return null;
        var intent = _commands.Build(route, words, screen, State, 0, _clock);
        return intent.Kind == IntentKind.Command ? new BoundStep(intent.Action, intent.Target, (JsonObject)intent.Args.DeepClone()) : null;
    }

    /// <summary>The whole of these words is one command of the grammar that acts on a window (no setting of this app, no list).</summary>
    /// <param name="misses">It names a control that is not there.</param>
    private PhraseMatch? KnownAs(string said, ScreenSnapshot screen, bool opened, out bool misses)
    {
        misses = false;
        if (_router.Route(Spoken(said), screen, State, _clock) is not { AllPass: true, NearMiss: false, Near: null, Decision.Mode: Mode.Command, Match: { IsFull: true } match }
            || match.Command is { Recovery: not null } or { V2Action: not null } || PipelineState.IsSetting(match.Command.Action) || ListStateMachine.Handles(match.Command.Action)) return null;
        switch (match.Pattern.Slot)
        {
            case SlotKind.Control:
                var exact = SpokenName.IsCalled(match.SlotText, screen.Controls);
                if (!exact && !opened) return null;
                misses = _commands.FindsNoControl(match, screen);
                return misses ? opened ? match : null : exact ? match : null;
            case SlotKind.App:
                return _config.AppsHere().Contains(TextNorm.Simplify(match.SlotText)) || _config.AppAliases.ContainsKey(TextNorm.Simplify(match.SlotText)) ? match : null;
            default:
                return match;
        }
    }

    /// <summary>"Type hello asha": the text, or null when it is no such order.</summary>
    private string? TypedAs(string said, ScreenSnapshot screen)
    {
        if (!said.StartsWith("type ", StringComparison.OrdinalIgnoreCase) || said.Length < 7) return null;
        var words = Spoken(said);
        var route = _router.Route(words, screen, State, _clock);
        return route.Decision.Mode == Mode.Dictation && _dictation.Build(route, words, screen, 0, _clock).Args["text"]?.GetValue<string>() is { Length: > 0 } text ? text.Trim() : null;
    }

    private SpeechResult Spoken(string said) => new()
    {
        TMs = _clock.NowMs, UtteranceId = 0, Text = said, Confidence = 1, Activation = Activation.PushToTalk, EndReason = EndReason.KeyReleased, Profile = Profile.Default, AudioMs = 0, LatencyMs = 0, Model = "none",
        Words = [.. said.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new WordInfo(w, null, null, 1))],
    };

    private static bool Opens(PlannedStep step) => step.Tool is SlmPlanner.AskPart or SlmPlanner.OpenApp or SlmPlanner.SwitchApp or SlmPlanner.Open or SlmPlanner.Click or SlmPlanner.ClickMark or SlmPlanner.UiSelect or SlmPlanner.AsSaid
        || step.Tool == SlmPlanner.PressKeys && step.Text("keys") is "enter" or "ctrl+o" or "ctrl+n" or "ctrl+t";

    /// <summary>The steps of a part after the first, with its words: they are read again when its turn comes, on the screen as it is then.</summary>
    private static List<PlannedStep> LaterPart(IReadOnlyList<PlannedStep> steps, string said)
    {
        if (steps[0].Tool is SlmPlanner.AsSaid or SlmPlanner.AskPart or SlmPlanner.SearchPage || KeysOf(steps[0]) == "delete") return [.. steps];
        var args = (JsonObject)steps[0].Args.DeepClone();
        args[SlmEscalation.WordsArg] = said;
        args[SlmEscalation.PartStepsArg] = steps.Count;
        return [new(steps[0].Tool, args), .. steps.Skip(1)];
    }
}
