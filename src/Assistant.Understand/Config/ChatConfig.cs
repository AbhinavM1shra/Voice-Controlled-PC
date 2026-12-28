namespace Assistant.Understand.Config;

/// <summary>
/// understand.yaml chat: (21 Dec 2026): talking with the assistant and having it write text, beside the commands.
/// The short planner labels the parts of a sentence (reply QUESTION, compose WHAT, rewrite HOW); separate requests
/// to the same model then answer the question or write the text. The section may be left out (these defaults);
/// enabled: false gives the planner as it was before.
/// </summary>
public sealed record ChatConfig
{
    /// <summary>The reply, compose and rewrite steps.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// The name that marks speech meant for the PC. Hands-free, a question or small talk is answered only when it
    /// starts with this word (or comes soon after an answer); in a text field, only words that start with it are
    /// taken from dictation and planned. Empty: questions are answered only while the talk key is held.
    /// </summary>
    public string AddressWord { get; init; } = "computer";

    /// <summary>Seconds after an answer when small talk needs no address word.</summary>
    public int FollowOnS { get; init; } = 8;

    /// <summary>
    /// Hands-free, a question is answered only when it starts with the address word or comes within
    /// <see cref="FollowOnS"/> of an answer. False (understand.yaml since 21 Dec 2026; run log: "can you tell me
    /// something about brown bears" and "what are polar bears" were held back): answered as with the talk key held.
    /// </summary>
    public bool HandsFreeNeedsAddress { get; init; } = true;

    /// <summary>
    /// chat.repairs: the rules that change the planner's answer after it comes (text that describes text becomes
    /// compose; a typed-back question becomes reply; a writing plan opens no app not named and selects nothing first).
    /// False, to measure what the planner does on its own.
    /// </summary>
    public bool Repairs { get; init; } = true;

    /// <summary>
    /// Speech confidence from which a question-shaped sentence (a question word or the address word first) still goes
    /// to the model, below slm.min_confidence (field log, 21 Dec 2026: hands-free questions at 0.23-0.51 were dropped).
    /// At or above slm.min_confidence: no effect.
    /// </summary>
    public double QuestionMinConfidence { get; init; } = 0.3;

    /// <summary>Past questions and answers sent with a new question (0: none).</summary>
    public int HistoryTurns { get; init; } = 6;

    /// <summary>Minutes without a question before the history is forgotten.</summary>
    public int HistoryIdleMin { get; init; } = 10;

    public int AnswerMaxTokens { get; init; } = 200;

    /// <summary>An answer slower than this is dropped and the bar says so.</summary>
    public int AnswerTimeoutMs { get; init; } = 8000;

    public int ComposeMaxTokens { get; init; } = 400;

    /// <summary>Written text slower than this is not typed, and the bar says so.</summary>
    public int ComposeTimeoutMs { get; init; } = 15000;

    /// <summary>How long a text is when the words give no length.</summary>
    public int ComposeDefaultWords { get; init; } = 120;

    /// <summary>Text longer than this many words is shown and waits for a yes before it is typed (0: never asks).</summary>
    public int ComposeConfirmOverWords { get; init; }

    /// <summary>How long "make it shorter" still applies to the last written text.</summary>
    public int RewriteWithinMin { get; init; } = 5;

    /// <summary>Sampling for answers and written text (Qwen3.5's card for non-thinking use); the planner keeps its own.</summary>
    public double Temperature { get; init; } = 0.7;

    /// <summary>Read answers aloud with the Windows voice; the microphone is ignored while it speaks.</summary>
    public bool Speak { get; init; }

    /// <summary>
    /// "Think more" (21 Dec 2026): saying it answers the last thing said again, with the model thinking first, in up to
    /// this many tokens of thinking (about 20 a second on the Arc GPU: 4096 is three to four minutes at most).
    /// 0: "think more" is planned like any other sentence.
    /// </summary>
    public int ThinkMoreTokens { get; init; } = 4096;

    /// <summary>A thought-over answer slower than this is dropped and the bar says so.</summary>
    public int ThinkMoreTimeoutMs { get; init; } = 300_000;

    /// <summary>"Think more" applies to what was said this many minutes ago at most.</summary>
    public int ThinkMoreWithinMin { get; init; } = 10;

    /// <summary>A request thought over for its steps gives up after this. Until then nothing else can be done, so it is much less than <see cref="ThinkMoreTimeoutMs"/>.</summary>
    public int ThinkMoreStepsMs { get; init; } = 30_000;

    /// <summary>
    /// After a command or question that could not be done or answered, "Should I think more about it? Say yes." is on
    /// the bar, and a yes within this many seconds thinks it over (0: never asked; "think more" still works).
    /// </summary>
    public int ThinkOfferS { get; init; } = 30;

    /// <summary>The address word, lower case, as words; empty when there is none.</summary>
    public IReadOnlyList<string> AddressWords => Text.TextNorm.Parts(Text.TextNorm.Simplify(AddressWord));
}

/// <summary>understand.yaml chat, as written.</summary>
public sealed class ChatYaml
{
    public bool? Enabled { get; set; }
    public string? AddressWord { get; set; }
    public int? FollowOnS { get; set; }
    public bool? HandsFreeNeedsAddress { get; set; }
    public bool? Repairs { get; set; }
    public double? QuestionMinConfidence { get; set; }
    public int? HistoryTurns { get; set; }
    public int? HistoryIdleMin { get; set; }
    public int? AnswerMaxTokens { get; set; }
    public int? AnswerTimeoutMs { get; set; }
    public int? ComposeMaxTokens { get; set; }
    public int? ComposeTimeoutMs { get; set; }
    public int? ComposeDefaultWords { get; set; }
    public int? ComposeConfirmOverWords { get; set; }
    public int? RewriteWithinMin { get; set; }
    public double? Temperature { get; set; }
    public bool? Speak { get; set; }
    public int? ThinkMoreTokens { get; set; }
    public int? ThinkMoreTimeoutMs { get; set; }
    public int? ThinkMoreWithinMin { get; set; }
    public int? ThinkMoreStepsMs { get; set; }
    public int? ThinkOfferS { get; set; }

    public static ChatConfig ToConfig(ChatYaml? y)
    {
        var d = new ChatConfig();
        if (y is null) return d;
        static int Range(int? value, int fallback, int min, int max, string name) =>
            value is null ? fallback : value >= min && value <= max ? value.Value : throw new InvalidDataException($"chat.{name} must be {min} to {max}.");
        return new ChatConfig
        {
            Enabled = y.Enabled ?? d.Enabled,
            AddressWord = y.AddressWord?.Trim() ?? d.AddressWord,
            FollowOnS = Range(y.FollowOnS, d.FollowOnS, 0, 120, "follow_on_s"),
            HandsFreeNeedsAddress = y.HandsFreeNeedsAddress ?? d.HandsFreeNeedsAddress,
            Repairs = y.Repairs ?? d.Repairs,
            QuestionMinConfidence = y.QuestionMinConfidence is null ? d.QuestionMinConfidence
                : y.QuestionMinConfidence is >= 0 and <= 1 ? y.QuestionMinConfidence.Value : throw new InvalidDataException("chat.question_min_confidence must be 0 to 1."),
            HistoryTurns = Range(y.HistoryTurns, d.HistoryTurns, 0, 20, "history_turns"),
            HistoryIdleMin = Range(y.HistoryIdleMin, d.HistoryIdleMin, 1, 240, "history_idle_min"),
            AnswerMaxTokens = Range(y.AnswerMaxTokens, d.AnswerMaxTokens, 20, 2000, "answer_max_tokens"),
            AnswerTimeoutMs = Range(y.AnswerTimeoutMs, d.AnswerTimeoutMs, 500, 120_000, "answer_timeout_ms"),
            ComposeMaxTokens = Range(y.ComposeMaxTokens, d.ComposeMaxTokens, 20, 4000, "compose_max_tokens"),
            ComposeTimeoutMs = Range(y.ComposeTimeoutMs, d.ComposeTimeoutMs, 500, 300_000, "compose_timeout_ms"),
            ComposeDefaultWords = Range(y.ComposeDefaultWords, d.ComposeDefaultWords, 10, 2000, "compose_default_words"),
            ComposeConfirmOverWords = Range(y.ComposeConfirmOverWords, d.ComposeConfirmOverWords, 0, 10_000, "compose_confirm_over_words"),
            RewriteWithinMin = Range(y.RewriteWithinMin, d.RewriteWithinMin, 0, 120, "rewrite_within_min"),
            Temperature = y.Temperature is null ? d.Temperature : y.Temperature is >= 0 and <= 2 ? y.Temperature.Value : throw new InvalidDataException("chat.temperature must be 0 to 2."),
            Speak = y.Speak ?? d.Speak,
            ThinkMoreTokens = y.ThinkMoreTokens is 0 ? 0 : Range(y.ThinkMoreTokens, d.ThinkMoreTokens, 256, 32_768, "think_more_tokens (or 0)"),
            ThinkMoreTimeoutMs = Range(y.ThinkMoreTimeoutMs, d.ThinkMoreTimeoutMs, 10_000, 1_800_000, "think_more_timeout_ms"),
            ThinkMoreWithinMin = Range(y.ThinkMoreWithinMin, d.ThinkMoreWithinMin, 1, 240, "think_more_within_min"),
            ThinkMoreStepsMs = Range(y.ThinkMoreStepsMs, d.ThinkMoreStepsMs, 5_000, 300_000, "think_more_steps_ms"),
            ThinkOfferS = Range(y.ThinkOfferS, d.ThinkOfferS, 0, 600, "think_offer_s"),
        };
    }
}
