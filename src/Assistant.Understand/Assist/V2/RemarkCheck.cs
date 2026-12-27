namespace Assistant.Understand.Assist.V2;

/// <summary>
/// "Do these words ask for something?" (19 Dec 2026). The planner answers with steps, and a page of steps and
/// solved requests invites one more: "the room looked empty without it" became "open notepad". Asked on its own,
/// with no steps in sight, the same model tells a remark from a request in 330 of the 334 practice sentences.
/// It is asked at the same time as the plan, and only a sure no stops the plan; no answer, or a late one, does not.
/// </summary>
public static class RemarkCheck
{
    /// <summary>How sure a "no" must be. The surest wrong one on the practice sentences was 0.70 ("i don't need the calculator any more").</summary>
    public const double Sure = 0.75;

    /// <summary>
    /// A "no" from <see cref="Sure"/> up to here is a close call: then the steps are asked about, and not dropped (27 Dec 2026: one sentence said three times in
    /// 11 seconds was dropped, done, and dropped again; near <see cref="Sure"/> a hair decides). Surer than this it is a remark.
    /// </summary>
    public const double Drop = 0.88;

    /// <summary>How long a finished plan waits for the answer.</summary>
    public const int WaitMs = 400;

    public const string System = "Someone who cannot use a mouse or keyboard talks to their Windows PC, and also talks to other people near it. Answer yes when their words ask the PC to do something, ask it a question it can work out, or say something is wrong that a step on the PC would put right now. Answer no when they only tell something: a story, an opinion, a complaint about life, what someone did. One word.";

    public static readonly IReadOnlyList<(string User, string Assistant)> Turns =
    [
        // 23 Dec 2026: "go to youtube" was a sure no. First in the list, where they change the rest least: of the 776 bench
        // sentences (Qwen3-4B int8) 13 requests are stopped instead of 23, and as many remarks as before go through (88, 87).
        ("go to reddit", "yes"), ("the news site was slow this morning", "no"),
        ("open the letter", "yes"), ("my sister opened a shop in town", "no"),
        ("it's too bright in here for my eyes", "yes"), ("the garden looks so bright this time of year", "no"),
        ("i can't hear the video", "yes"), ("the neighbours had a party last night", "no"),
        ("something to write a list in please", "yes"), ("he wrote me a lovely letter", "no"),
        ("where did my window go", "yes"), ("this computer is getting old", "no"),
        ("what is 5 plus 6", "yes"), ("i want to look at my pictures", "yes"),
        ("word is always losing my work", "no"), ("show me what i wrote", "yes"),
    ];

    /// <summary>
    /// Talk and act (21 Dec 2026): with chat on, a question or small talk for the assistant is answered, so it is a
    /// "yes" too; only what is told to someone else is a "no". Still one token: request and question both mean keep the plan.
    /// </summary>
    public const string ChatSystem = "Someone who cannot use a mouse or keyboard talks to their Windows PC's assistant, and also talks to other people near it. Answer yes when their words are for the assistant: they ask the PC to do something, ask the assistant a question or chat with it (a greeting, how it is, a joke), ask it to write something, or say something is wrong that a step on the PC would put right now. Answer no when they only tell something: a story, an opinion, a complaint about life, what someone did. One word.";

    public static readonly IReadOnlyList<(string User, string Assistant)> ChatTurns =
    [
        .. Turns,
        ("how are you doing today", "yes"), ("my brother is doing well at school", "no"),
        ("what's the capital of japan", "yes"), ("write a short poem about rain", "yes"),
    ];

    // One token: with more, the server writes on into the next turn ("nouser").
    public static SlmRequest Request(string heard, bool chat = false) =>
        new(chat ? ChatSystem : System, heard, 1, heard, "", [], SlmAsk.Remark) { Turns = chat ? ChatTurns : Turns };

    /// <summary>A "no" the model is sure of. One without a probability counts: the runtime does not report any.</summary>
    public static bool IsRemark(SlmReply? reply) =>
        reply is not null && reply.Text.Trim().TrimEnd('.').Equals("no", StringComparison.OrdinalIgnoreCase) && (reply.Probability ?? 1) >= Sure;

    /// <summary>Starts the question. It never fails: an error is no answer.</summary>
    public static async Task<bool> AskAsync(ILanguageAssist assist, string heard, CancellationToken ct, bool chat = false, Action<SlmReply?>? answered = null)
    {
        try
        {
            var reply = await assist.CompleteAsync(Request(heard, chat), ct).ConfigureAwait(false);
            answered?.Invoke(reply); // slm.goal_lane asks for a surer answer than a plan does
            return IsRemark(reply);
        }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException or HttpRequestException)
        {
            return false;
        }
    }

    /// <summary>The answer, for a plan that is ready: false when it does not come within <see cref="WaitMs"/>.</summary>
    public static async Task<bool> SettleAsync(Task<bool> asked) =>
        await Task.WhenAny(asked, Task.Delay(WaitMs)).ConfigureAwait(false) == asked && await asked.ConfigureAwait(false);
}
