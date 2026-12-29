using System.Globalization;
using System.Text.RegularExpressions;
using Assistant.Understand.Config;

namespace Assistant.Understand.Assist.Chat;

/// <summary>
/// The last questions and answers (understand.yaml chat.history_turns), so "and in winter?" follows on. In memory
/// only, never logged; forgotten after chat.history_idle_min without a question.
/// </summary>
public sealed class ChatHistory(ChatConfig config, Func<DateTimeOffset>? now = null)
{
    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.Now);
    private readonly LinkedList<(string User, string Assistant)> _turns = new();
    private readonly Lock _gate = new();
    private DateTimeOffset _last = DateTimeOffset.MinValue;

    /// <summary>When the last answer was given (MinValue: none yet, or forgotten).</summary>
    public DateTimeOffset LastAnswerAt
    {
        get
        {
            lock (_gate) return _last;
        }
    }

    public IReadOnlyList<(string User, string Assistant)> Turns
    {
        get
        {
            lock (_gate)
            {
                ForgetIfIdle();
                return [.. _turns];
            }
        }
    }

    public void Add(string user, string assistant)
    {
        if (config.HistoryTurns <= 0) return;
        lock (_gate)
        {
            ForgetIfIdle();
            _turns.AddLast((user, assistant));
            while (_turns.Count > config.HistoryTurns) _turns.RemoveFirst();
            _last = _now();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _turns.Clear();
            _last = DateTimeOffset.MinValue;
        }
    }

    /// <summary>"Think more" (21 Dec 2026): the last answer to <paramref name="user"/> is taken out, so it does not steer the new one.</summary>
    public string? Forget(string user)
    {
        lock (_gate)
        {
            for (var turn = _turns.Last; turn is not null; turn = turn.Previous)
            {
                if (turn.Value.User != user) continue;
                _turns.Remove(turn);
                return turn.Value.Assistant;
            }
            return null;
        }
    }

    private void ForgetIfIdle()
    {
        if (_turns.Count > 0 && _now() - _last > TimeSpan.FromMinutes(config.HistoryIdleMin)) _turns.Clear();
    }
}

/// <summary>A request that writes free text (an answer, a note): not a plan, so no step lines and no tools.</summary>
/// <param name="Temperature">understand.yaml chat.temperature.</param>
public sealed record SlmChatRequest(string SystemPrompt, IReadOnlyList<(string User, string Assistant)> Turns, string UserPrompt, int MaxTokens, double Temperature)
{
    /// <summary>For the log and fakes: what kind of request it is ("answer", "compose", "rewrite").</summary>
    public string Purpose { get; init; } = "";

    /// <summary>
    /// "Think more" (21 Dec 2026): the model thinks first, in up to this many tokens on top of <see cref="MaxTokens"/>.
    /// Null: thinking off, as every other answer.
    /// </summary>
    public int? Think { get; init; }
}

/// <summary>
/// The two requests behind the chat steps (21 Dec 2026). The planner only labels a part of a sentence (reply
/// QUESTION, compose WHAT, rewrite HOW); these write the answer or the text, on the same model, with their own
/// short system part so the server can keep each one read.
/// </summary>
public static partial class ChatPrompts
{
    /// <summary>reply: what the person said to the PC is answered on the bar (and read aloud with chat.speak).</summary>
    public const string AnswerSystem = """
        You are the voice assistant on this Windows PC, talking with someone who cannot use a mouse or keyboard. Answer what they say to you in one to three short sentences, warmly and plainly, as you would speak: no lists, no markdown, no emoji.
        You cannot look anything up: if they ask for something live (weather, news, prices, scores, traffic), say you can't check that from here. Do not make up facts you are unsure of.
        Never say you have done something on the PC: other steps do that, and you only talk.
        """;

    /// <summary>compose and rewrite: text the person asked for, typed where the cursor is.</summary>
    public const string WriteSystem = """
        You write text for someone who cannot use a keyboard. It is typed straight into their document or message, in their name, ready to use.
        Write only the text itself: nothing before it ("Here is ..."), nothing after it, no quotes around it.
        Layout, and nothing else: "# " before a title line, "- " before each bullet, "1. " before each numbered item, an empty line between paragraphs. No bold, no other markdown, no emoji unless asked.
        Write in the first person as them, warm and natural. Leave out what you do not know (no [Name] gaps): write around it.
        """;

    /// <summary>The live part of an answer request: the app in front and the time, then the words.</summary>
    public static string AnswerUser(string question, string? app, DateTimeOffset now) =>
        $"It is {now.ToString("dddd d MMMM yyyy, h:mm tt", CultureInfo.InvariantCulture)}." + (app is { Length: > 0 } ? $" In front: {app}." : "") + $"\nThey said: {question}";

    /// <summary>
    /// "Think more": the question again, with the answer that did not satisfy them (none when nothing was answered).
    /// </summary>
    public static string ThinkAgainUser(string question, string? earlier, string? app, DateTimeOffset now) =>
        AnswerUser(question, app, now) + (earlier is { Length: > 0 }
            ? $"\nYou answered before: \"{earlier}\". They asked you to think more, so that answer may be wrong or not what they meant. Think it through carefully, then answer."
            : "\nThey asked you to think more about this. Think it through carefully, then answer.");

    /// <summary>
    /// "Think more" (21 Dec 2026): the person asks for the last thing they said to be thought over: "think more",
    /// "think harder", "computer, think about it again", "can you think more about that", "try harder". The whole
    /// sentence must be the request, so "I think more people will come" is not one. Words as TextNorm.Parts gives them.
    /// </summary>
    public static bool AsksToThinkMore(IReadOnlyList<string> words, IReadOnlyList<string>? address = null)
    {
        var rest = words.Select(w => w.Replace("'", "", StringComparison.Ordinal)).ToList();
        if (address is { Count: > 0 })
        {
            var at = rest.FindIndex(w => w == address[0]);
            if (at is >= 0 and <= 1 && rest.Skip(at).Take(address.Count).SequenceEqual(address, StringComparer.Ordinal)) rest.RemoveRange(at, address.Count);
        }
        rest = [.. rest.Where(w => !ThinkMoreFiller.Contains(w))];
        // "can you", "could you", "i want you to", "i need you to" before it.
        while (rest.Count > 0 && rest[0] is "can" or "could" or "would" or "will" or "you" or "i" or "want" or "need" or "to") rest.RemoveAt(0);
        return rest.Count is > 0 and <= 5 && ThinkMorePhrases.Contains(string.Join(' ', rest));
    }

    /// <summary>An answer to "Should I think more?": true for yes ("yes", "yeah please", "sure", "go ahead"), false for no, else null.</summary>
    public static bool? YesOrNo(IReadOnlyList<string> words)
    {
        var said = string.Join(' ', words.Select(w => w.Replace("'", "", StringComparison.Ordinal)).Where(w => !ThinkMoreFiller.Contains(w) && w is not ("computer" or "thanks" or "thank" or "you")));
        if (said.Length == 0 && words.Count > 0 && words.All(w => w is "ok" or "okay" or "please")) return true; // "okay", "okay please"
        if (Yes.Contains(said) || AsksToThinkMore(words)) return true;
        return No.Contains(said) ? false : null;
    }

    private static readonly HashSet<string> Yes = new(StringComparer.Ordinal)
    {
        "yes", "yeah", "yep", "yup", "sure", "ok", "okay", "go ahead", "do it", "yes do it", "yes go ahead", "yes think", "yes think more",
        "yes think about it", "please do", "yes please do", "of course", "alright", "all right", "go on", "absolutely", "definitely",
    };

    private static readonly HashSet<string> No = new(StringComparer.Ordinal)
    {
        "no", "nope", "nah", "no need", "dont", "dont bother", "never mind", "nevermind", "leave it", "no leave it", "forget it", "no forget it", "no its fine", "its fine", "cancel",
    };

    private static readonly HashSet<string> ThinkMoreFiller = new(StringComparer.Ordinal) { "please", "hey", "ok", "okay", "now", "just", "a", "bit", "little", "some" };

    private static readonly HashSet<string> ThinkMorePhrases = new(StringComparer.Ordinal)
    {
        "think more", "think harder", "think again", "think longer", "think deeper", "think it over", "think it through",
        "think about it", "think about it more", "think about it again", "think about that", "think about that more", "think about that again",
        "think more about it", "think more about that", "think harder about it", "think harder about that",
        "think properly", "think carefully", "think properly about it", "think carefully about it", "think it through properly",
        "try harder", "try again and think", "reason it out", "reason about it",
    };

    /// <summary>The live part of a compose request: where it goes, how long, and what to write.</summary>
    public static string ComposeUser(string what, string heard, string? app, int defaultWords)
    {
        var words = WordsAsked(what) ?? WordsAsked(heard);
        var length = words is { } n ? $"About {n} words." : $"Short: about {defaultWords} words or fewer unless it needs less.";
        return (app is { Length: > 0 } ? $"It goes into: {app}.\n" : "") + $"{length}\nThey asked for: {what}\nTheir words: {heard}";
    }

    /// <summary>Words a question starts with ("what", "can", "tell me"): such a sentence is worth answering when nothing else comes of it.</summary>
    private static readonly HashSet<string> QuestionStarts = new(StringComparer.Ordinal)
    {
        "what", "whats", "who", "whos", "where", "wheres", "when", "why", "how", "hows", "which", "whose",
        "is", "are", "can", "could", "would", "will", "do", "does", "did", "should", "shall", "tell", "explain", "define", "describe",
    };

    /// <summary>Words a request for written text starts with.</summary>
    private static readonly HashSet<string> WriteStarts = new(StringComparer.Ordinal) { "write", "compose", "draft" };

    /// <summary>
    /// The shape of a sentence (21 Dec 2026, field log: questions read as "type it all", as settings, or as nothing):
    /// "question" when it starts with a question word, "write" when it asks for text to be written, else null. A
    /// leading address word ("computer, ...") and "please" are skipped. Words as TextNorm.Parts gives them.
    /// </summary>
    public static string? Shape(IReadOnlyList<string> words, IReadOnlyList<string>? address = null)
    {
        var start = 0;
        while (start < words.Count && words[start] is "please" or "hey" or "ok" or "okay") start++;
        if (address is { Count: > 0 } && words.Count - start > address.Count && address.SequenceEqual(words.Skip(start).Take(address.Count), StringComparer.Ordinal)) start += address.Count;
        while (start < words.Count && words[start] is "please" or "hey" or "ok" or "okay") start++;
        if (start >= words.Count) return null;
        var first = words[start].Replace("'", "", StringComparison.Ordinal);
        // "can you write me an essay", "could you please draft a reply" (run log, 21 Dec 2026): a request to write.
        if (first is "can" or "could" or "would" or "will" && start + 2 < words.Count && words[start + 1] == "you"
            && words.Skip(start + 2).SkipWhile(w => w is "please" or "just").FirstOrDefault() is { } verb && WriteStarts.Contains(verb)) return "write";
        if (QuestionStarts.Contains(first) || TalkStarts(words, start)) return "question";
        return WriteStarts.Contains(first) ? "write" : null;
    }

    /// <summary>
    /// slm.think_for: talk (21 Dec 2026): words that may hold a question, small talk or a request to write, in any part
    /// ("open calculator and tell me a riddle"): their shape, or a part after "and" / "then" with that shape, or a
    /// writing word anywhere. Plain commands ("open chrome and search for youtube") are not.
    /// </summary>
    public static bool LooksLikeTalk(IReadOnlyList<string> words, IReadOnlyList<string>? address = null)
    {
        if (Shape(words, address) is not null || words.Any(WriteStarts.Contains)) return true;
        for (var i = 0; i < words.Count - 1; i++)
            if (words[i] is "and" or "then" && Shape(words.Skip(i + 1).ToList()) is not null) return true;
        return false;
    }

    /// <summary>
    /// Talk that starts without a question word (run log, 21 Dec 2026: "good morning", "I want to know ..."
    /// were neither commands nor questions). Thanks are left out: "thanks for the update" is said to other people.
    /// </summary>
    private static bool TalkStarts(IReadOnlyList<string> words, int start)
    {
        string At(int i) => start + i < words.Count ? words[start + i].Replace("'", "", StringComparison.Ordinal) : "";
        return At(0) switch
        {
            "hello" or "hi" or "hiya" => true,
            "good" => At(1) is "morning" or "afternoon" or "evening" or "night",
            "i" => (At(1) is "want" or "wanna" && (At(2) is "to" ? At(3) : At(2)) is "know" or "ask" or "understand")
                || At(1) is "wonder" or "wondered",
            "id" => At(1) is "like" or "love" && At(2) is "to" && At(3) is "know" or "ask" or "understand",
            _ => false,
        };
    }

    /// <summary>
    /// "a thank-you note for my party", "an email to my boss": words that describe text to write, not the text
    /// itself ("the meeting is moved to friday"). Field log, 21 Dec 2026: "write a ..." was typed as it was said.
    /// </summary>
    public static bool DescribesText(string text) => DescribedText().IsMatch(text.Trim());

    [GeneratedRegex(@"^(?:(?:a|an|some|me a|me an|me some|me)\s+)?(?:[\w'-]+\s+){0,3}?(?:note|notes|email|e-mail|mail|letter|message|poem|story|list|speech|reply|response|paragraph|essay|summary|card|invitation|invite|apology|haiku|limerick|joke|toast|post|tweet|caption|bio|description|ideas|thank you|thank-you|wishes|greeting|announcement|agenda|recipe|review|cover letter)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DescribedText();

    /// <summary>The whole compose request, as the planner's compose step sends it (and bench compose).</summary>
    public static SlmChatRequest ComposeRequest(Config.ChatConfig chat, string what, string heard, string? app)
    {
        var words = WordsAsked(what) ?? WordsAsked(heard) ?? chat.ComposeDefaultWords;
        return new(WriteSystem, [], ComposeUser(what, heard, app, chat.ComposeDefaultWords), TokensFor(words, chat.ComposeMaxTokens), chat.Temperature) { Purpose = "compose" };
    }

    /// <summary>The live part of a rewrite request: the text as it was, and the change.</summary>
    public static string RewriteUser(string text, string how, string heard) =>
        $"The text you wrote:\n{text}\n\nChange it: {how}\nTheir words: {heard}\nWrite the whole text again with the change, in the same layout.";

    /// <summary>The live part of a request to go on: the text as it stands, and what is to come after it.</summary>
    public static string AddUser(string text, string what, string heard) =>
        $"The text so far:\n{text}\n\nAdd to it: {what}\nTheir words: {heard}\nWrite only the new part, which comes right after that text. Do not repeat the text or its title.";

    /// <summary>"200 words", "a hundred words", "50-word": the length asked for.</summary>
    public static int? WordsAsked(string text)
    {
        var m = WordCount().Match(text);
        if (!m.Success) return null;
        var number = m.Groups[1].Value.ToLowerInvariant();
        return int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 10, 2000)
            : number switch { "fifty" => 50, "a hundred" or "one hundred" or "hundred" => 100, "two hundred" => 200, "three hundred" => 300, _ => null };
    }

    /// <summary>The token room for that many words: about 1.4 tokens a word with layout, and some to spare.</summary>
    public static int TokensFor(int words, int max) => Math.Min(max, 40 + (int)(words * 1.6));

    [GeneratedRegex(@"\b(\d{2,4}|fifty|a hundred|one hundred|hundred|two hundred|three hundred)[ -]words?\b", RegexOptions.IgnoreCase)]
    private static partial Regex WordCount();
}
