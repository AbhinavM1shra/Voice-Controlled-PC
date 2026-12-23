namespace Assistant.Understand.Assist.V2;

/// <summary>
/// "Is this a goal?" (slm.goal_lane, 22 Dec 2026). "Open the letter" says the step; "i'm on a plane now" says only
/// what is so, and the short planner, which is told never to add a step that was not said, answers it with nothing.
/// A one-token question, asked when the plan has come to nothing: do the words leave the steps to the PC? Where
/// that is not settled, two more: do they tell what is happening to the person now,
/// and is there something the PC can do about it? Only a sure yes counts; anything
/// else, and no answer, is today's path.
/// </summary>
public static class GoalCheck
{
    /// <summary>How sure "they leave the steps to the PC" must be.</summary>
    public const double Sure = 0.6;

    /// <summary>How long the answer may take, in ms.</summary>
    public const int WaitMs = 2000;

    /// <summary>How sure the remark check may be of a "no" before the words are left alone. Lower than <see cref="RemarkCheck.Sure"/>: there the words gave a plan too.</summary>
    public const double Remark = 0.3;

    /// <summary>
    /// The remark check takes a situation for a remark ("i'm on a plane now", a sure no). It is overruled when the words
    /// are this surely about the person and now, and the first question is not against it (<see cref="Leaning"/>).
    /// </summary>
    public const double SureNow = 0.85;

    public const double Leaning = 0.35;

    /// <summary>
    /// And the PC must have something for it. "About themselves and now" is true of a plane and of a coffee break; only
    /// one of them is something the PC can do anything about (22 Dec 2026).
    /// </summary>
    public const double Helps = 0.4;

    public const string System = "Someone who cannot use a mouse or keyboard talks to their Windows PC, and also talks to other people near it. Answer yes when they want something to be so, or tell what is happening to them or around them right now that the PC can help with, and leave the steps to the PC: what they are doing next, a problem they have now, something to get ready, find, arrange or sort out. Answer no when they say the step itself (open, close, go to, click, type, press, save, scroll, a volume or a setting by its name), ask a question, make small talk, want text written, or only tell something: about other people, the past, an opinion, a complaint nothing on a PC can change. One word.";

    public static readonly IReadOnlyList<(string User, string Assistant)> Turns =
    [
        ("open the letter", "no"), ("the kids are doing their homework next to me", "yes"), ("my cousin has a new screen", "no"),
        ("make the window bigger", "no"), ("get everything ready for my online class", "yes"), ("the class went on for hours", "no"),
        ("turn the sound down a bit", "no"), ("i keep missing my messages", "yes"), ("the kids did well at school", "no"),
        ("click the send button", "no"), ("help me choose a new bicycle", "yes"), ("he fell off his bicycle", "no"),
        ("i've just sat down on the train", "yes"), ("the train was full this morning", "no"),
        ("go back to my note", "no"), ("who invented the telephone", "no"), ("write me a poem about rain", "no"), ("save it as budget", "no"),
        ("she sent me a long message", "no"), ("get me the sound recorder", "no"), ("the letters are a blur without my glasses", "yes"),
        ("prices are going up everywhere", "no"), ("tell the landlord the heating is broken", "yes"), ("sort these songs into some kind of order", "yes"), ("scroll down a little", "no"),
    ];

    public const string NowSystem = "Someone talks near their Windows PC. Is it about themselves and now? Answer yes when they tell their own situation this minute, something they or the people with them are about to do, have just done or need now, or a problem in front of them. Answer no when it is about another time, about someone who is not with them, about things in general, or an opinion. One word.";

    public static readonly IReadOnlyList<(string User, string Assistant)> NowTurns =
    [
        ("i've just sat down on the train", "yes"), ("the train was full this morning", "no"), ("my cousin has a new screen", "no"),
        ("the kids are doing their homework next to me", "yes"), ("the kids did well at school", "no"),
        ("my guests will be here any minute", "yes"), ("our guests stayed for a week", "no"), ("the printer at work is always broken", "no"),
        ("i keep missing my messages", "yes"), ("prices are going up everywhere", "no"),
        ("tell the landlord the heating is broken", "yes"), ("the landlord never picks up", "no"), ("i've just been given a new keyboard", "yes"),
        ("he fell off his bicycle", "no"), ("get everything ready for my online class", "yes"), ("the class went on for hours", "no"),
    ];

    public const string HelpsSystem = "Someone talks near their Windows PC, sometimes to it and sometimes to other people. Could the PC do something about it right now that they would be glad of? Answer yes when it can: show or find something out, write something, make it quieter, louder, brighter or easier to see, save power, connect something, remind them, hide things, play something. Answer no when nothing on the PC helps: they say where they are going, how they feel, what they did, what they think of how something looks, what others are like, or what things cost. One word.";

    public static readonly IReadOnlyList<(string User, string Assistant)> HelpsTurns =
    [
        ("i've just sat down on the train", "yes"), ("the train was full this morning", "no"), ("i'll be back from the shops by three", "no"),
        ("the kids are doing their homework next to me", "yes"), ("the kids did well at school", "no"), ("i keep missing my messages", "yes"),
        ("my knee is playing up", "no"), ("the letters are a blur without my glasses", "yes"), ("the new logo looks like a potato", "no"),
        ("the sun is right on my screen", "yes"), ("i do love a cup of tea", "no"), ("everyone in the carriage can hear my laptop", "yes"),
        ("i've always hated this font", "no"), ("prices are going up everywhere", "no"), ("our neighbour is moving away and i never said goodbye", "yes"),
        ("i think i'll have an early night", "no"), ("the touchpad jumps about under my hand", "yes"), ("my cousin has a new screen", "no"),
        ("we're painting the hall and have no ideas", "yes"), ("he talks far too much", "no"),
    ];

    public static SlmRequest HelpsRequest(string heard) => new(HelpsSystem, heard, 1, heard, "", [], SlmAsk.GoalHelps) { Turns = HelpsTurns };

    public static SlmRequest Request(string heard) => new(System, heard, 1, heard, "", [], SlmAsk.Goal) { Turns = Turns };

    public static SlmRequest NowRequest(string heard) => new(NowSystem, heard, 1, heard, "", [], SlmAsk.GoalNow) { Turns = NowTurns };

    /// <summary>
    /// How sure the last look at a finished plan must be ("would they be glad to see these steps?") where the
    /// remark check was overruled: "the neighbours are drilling again" got a note about the neighbours (22 Dec 2026).
    /// </summary>
    public const double Serves = 0.65;

    /// <summary>The same for every other goal: only a plan that is clearly no help is dropped ("keep this page for later" closed the page).</summary>
    public const double ServesAtAll = 0.35;

    /// <summary>How sure the first question must be to outrank a command's plan that opens what nobody named.</summary>
    public const double ClearCut = 0.7;

    public const string ServesSystem = "Someone near a Windows PC said something, and the PC worked out some steps by itself. Would they be glad to see the PC do these steps now? Answer yes when the steps change or show something that helps with exactly what they said. Answer no when they were only telling something and the steps just note it down, change something unrelated, or cannot do anything about it. One word.";

    public static readonly IReadOnlyList<(string User, string Assistant)> ServesTurns =
    [
        (Plan("i've just sat down on the train", "switch do not disturb on; mute on"), "yes"),
        (Plan("my knee is playing up", "open Notepad; keys ctrl+n; compose note about my knee"), "no"),
        (Plan("the letters are a blur without my glasses", "settings text size"), "yes"),
        (Plan("the new logo looks like a potato", "settings display"), "no"),
        (Plan("our neighbour is moving away and i never said goodbye", "open Word; keys ctrl+n; compose goodbye letter to our neighbour"), "yes"),
        (Plan("he talks far too much", "mute on"), "no"),
        (Plan("we're painting the hall and have no ideas", "open Google Chrome; keys ctrl+t; type hallway paint colour ideas; keys enter"), "yes"),
        (Plan("i think i'll have an early night", "switch night light on; brightness 20"), "no"),
        (Plan("the touchpad jumps about under my hand", "settings touchpad"), "yes"),
        (Plan("i've been gardening since eight", "open Word; keys ctrl+n; compose a gardening diary"), "no"),
        (Plan("everyone in the carriage can hear my laptop", "mute on"), "yes"),
        (Plan("there is too much salt in this soup", "settings accessibility"), "no"),
    ];

    private static string Plan(string heard, string steps) => $"They said: {heard}\nThe PC would: {steps}";

    private static bool NotesIt(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(w => w.ToLowerInvariant() is "note" or "notes" or "diary" or "journal" or "log" or "reminder" or "remind");

    /// <summary>Whether the finished plan does something about what was said. No answer is no where the remark check was overruled, and yes elsewhere.</summary>
    public static async Task<bool> ServesAsync(ILanguageAssist assist, string heard, IReadOnlyList<string> steps, bool overruled, CancellationToken ct)
    {
        // Writing a remark down does nothing about it, unless a note is what they spoke of.
        if (overruled && steps.Any(s => s.StartsWith("compose ", StringComparison.OrdinalIgnoreCase) && NotesIt(s)) && !NotesIt(heard)) return false;
        var user = Plan(heard, string.Join("; ", steps));
        try
        {
            var reply = await assist.CompleteAsync(new SlmRequest(ServesSystem, user, 1, heard, "", [], SlmAsk.GoalServes) { Turns = ServesTurns }, ct).ConfigureAwait(false);
            return reply?.Probability is null ? !overruled : Yes(reply) >= (overruled ? Serves : ServesAtAll);
        }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException or HttpRequestException)
        {
            return !overruled;
        }
    }

    /// <summary>How likely a yes is. An answer without a probability, or none, is not sure.</summary>
    public static double Yes(SlmReply? reply) =>
        reply?.Probability is not { } p ? 0 : reply.Text.Trim().TrimEnd('.').ToLowerInvariant() switch { "yes" => p, "no" => 1 - p, _ => 0 };

    /// <summary>The rule: what the two questions and the remark check say together.</summary>
    public static bool Judge(double goal, double now, double remark, double helps) =>
        goal >= Sure && remark < Remark || now >= SureNow && goal >= Leaning && helps >= Helps;

    /// <summary>Starts the questions. It never fails: an error is no.</summary>
    /// <param name="clearCut">There is a command's plan already: only the first question counts, and it must be surer.</param>
    /// <returns>Whether it is a goal, and whether that overruled the remark check.</returns>
    public static async Task<(bool Goal, bool Overruled)> AskAsync(ILanguageAssist assist, string heard, Task<double> remark, CancellationToken ct, bool clearCut = false)
    {
        try
        {
            var no = await remark.ConfigureAwait(false);
            var goal = Yes(await assist.CompleteAsync(Request(heard), ct).ConfigureAwait(false));
            if (clearCut) return (goal >= ClearCut && no < Remark, false);
            // The other questions are asked only when they can change the answer.
            if (Judge(goal, 0, no, 0) || !Judge(goal, 1, no, 1)) return (Judge(goal, 0, no, 0), false);
            var now = assist.CompleteAsync(NowRequest(heard), ct);
            var helps = assist.CompleteAsync(HelpsRequest(heard), ct);
            await Task.WhenAll(now, helps).ConfigureAwait(false);
            return (Judge(goal, Yes(await now.ConfigureAwait(false)), no, Yes(await helps.ConfigureAwait(false))), true);
        }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException or HttpRequestException)
        {
            return (false, false);
        }
    }
}
