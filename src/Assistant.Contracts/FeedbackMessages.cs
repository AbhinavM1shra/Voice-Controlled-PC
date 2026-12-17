namespace Assistant.Contracts;

// ---- Feedback experiment 1 (15 Dec 2026, dictation only) -----------------------------------
// Written only when Assistant.Voice runs with --feedback, and only to
// demo/output/feedback/<session>.jsonl. These carry the words dictated, so they never go to the
// utterance log. See CONTRACT-CHANGES.md "Feedback experiment".

/// <summary>feedback.session event: the session started or ended.</summary>
public enum FeedbackEvent { Start, End }

/// <summary>How unsure the model was of a word: red below feedback.red_below, yellow below feedback.yellow_below.</summary>
public enum Doubt { None, Yellow, Red }

/// <summary>
/// feedback.utterance would_drop_reason (round 2, 15 Dec 2026): the rule that would have kept the dictation
/// from being typed without --feedback. Noise: dropped (one or two words heard below
/// thresholds.noise_dictation_below). Unsure: held (three words or more below thresholds.unsure_dictation_below).
/// </summary>
public enum WouldDropReason { Noise, Unsure }

/// <summary>feedback.action action: what happened to one typed word.</summary>
public enum FeedbackActionKind
{
    /// <summary>The word was selected in the app (from the panel or a mark); the tester's next key decides.</summary>
    Selected,
    /// <summary>The word is gone from the text (an extra word).</summary>
    Deleted,
    /// <summary>The word was typed over: after holds the new text.</summary>
    Replaced,
    /// <summary>The word is still there, somewhere else in the text.</summary>
    Moved,
    /// <summary>The tester said the word is wrong but left the text (panel ✗ or the mark hotkey).</summary>
    MarkedWrong,
    /// <summary>The tester said a coloured word is right: a false alarm (panel ✓).</summary>
    MarkedRight,
    /// <summary>Nothing done: the text at the word's place was not the word any more.</summary>
    TextMoved,
    /// <summary>
    /// Gone with other words in one edit: words of two or more dictations at once (select all,
    /// delete), or the field left empty (a chat message sent). A wipe, not a correction; after
    /// holds what was typed over it, if anything. Round 3: also the words of a one-line field (an
    /// address bar, a search box) used up by Enter or a website opened, or typed over as a whole. After a
    /// deleted for the same word, it takes that correction back.
    /// </summary>
    Cleared,
    /// <summary>
    /// Round 3 (17 Dec 2026): a dictation of three words or fewer was typed over the word while it was selected
    /// from the panel: the tester said the right word. after: what was typed; by_utterance_id: that dictation.
    /// </summary>
    ReplacedByDictation,
    /// <summary>Round 3: the same with a longer dictation: the word was most likely still selected by accident. Not a correction.</summary>
    Overwritten,
}

/// <summary>feedback.action how: where the action came from.</summary>
public enum FeedbackHow
{
    /// <summary>A click or button in the feedback panel.</summary>
    Panel,
    /// <summary>A click on a mark drawn over the text.</summary>
    Mark,
    /// <summary>The tester edited the text in the app directly.</summary>
    Edit,
    /// <summary>The mark hotkey on a selection in the app.</summary>
    Hotkey,
}

/// <summary>feedback.session: one at start, one at end, with the settings in force.</summary>
public sealed record FeedbackSession : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.FeedbackSession;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    /// <summary>The run id the other logs use ("20261215-103801-4f2a").</summary>
    public required string Session { get; init; }
    public required FeedbackEvent Event { get; init; }
    /// <summary>Wall clock, as the other logs write it.</summary>
    public required string Time { get; init; }
    public required double RedBelow { get; init; }
    public required double YellowBelow { get; init; }
    public required int RecentUtterances { get; init; }
    public required string MarkHotkey { get; init; }
    /// <summary>Round 3, step 3: understand.yaml hotwords.extra were among Block 4's hotwords (--extra-hotwords). Absent in logs from before.</summary>
    public bool ExtraHotwords { get; init; }
}

/// <summary>A word as Block 4 heard it.</summary>
/// <param name="IsLastWord">The utterance's last word (the listening test, 11 Dec: errors cluster there). Recorded, never coloured by.</param>
public sealed record FeedbackHeardWord(string W, double? Conf, bool IsLastWord);

/// <summary>A token as Block 7 typed it, with the heard words it came from.</summary>
/// <param name="Heard">Indices into heard (Block 7 may join words: "twenty three" -> "23").</param>
/// <param name="Conf">The lowest confidence of its heard words; null when none is known.</param>
public sealed record FeedbackTypedWord(string Text, IReadOnlyList<int> Heard, double? Conf, Doubt Doubt, bool IsLastWord);

/// <summary>Heard words Block 7 left out (fillers, repeats, self-corrections): logged, never shown.</summary>
public sealed record FeedbackDroppedWords(string Text, RemovalKind Kind, IReadOnlyList<int> Heard);

/// <summary>The focused app the words were typed into.</summary>
public sealed record FeedbackApp(string Process, string Name);

/// <summary>feedback.utterance: one per dictation Block 10 was given to type, in dictation mode.</summary>
public sealed record FeedbackUtterance : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.FeedbackUtterance;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    public required string Session { get; init; }
    public required int UtteranceId { get; init; }
    public required int IntentId { get; init; }
    public required FeedbackApp App { get; init; }
    public required EndReason EndReason { get; init; }
    /// <summary>speech.final confidence: the lowest word's.</summary>
    public required double Confidence { get; init; }
    public required IReadOnlyList<FeedbackHeardWord> Heard { get; init; }
    /// <summary>What Block 7 gave Block 10 to type (args.text).</summary>
    public required string TypedText { get; init; }
    /// <summary>Each typed token and where it came from; null when the map could not be made.</summary>
    public required IReadOnlyList<FeedbackTypedWord>? Typed { get; init; }
    public required IReadOnlyList<FeedbackDroppedWords> Dropped { get; init; }
    /// <summary>The decode with hotwords (what was used); null when there was no second decode.</summary>
    public required string? BoostedText { get; init; }
    /// <summary>The same audio decoded without hotwords; null when not decoded.</summary>
    public required string? UnboostedText { get; init; }
    /// <summary>What the decode without hotwords cost; null when not decoded.</summary>
    public required int? UnboostedMs { get; init; }
    /// <summary>Block 10's action.result status for the type_text.</summary>
    public required ActionStatus Status { get; init; }
    /// <summary>
    /// Round 2, step 2: normal mode would have held this dictation back or dropped it; --feedback typed it.
    /// Absent in logs from before round 2 (read as false).
    /// </summary>
    public bool WouldDrop { get; init; }
    /// <summary>Why, when <see cref="WouldDrop"/>; else null.</summary>
    public WouldDropReason? WouldDropReason { get; init; }
    /// <summary>Round 3, step 2: the length of the audio decoded. Null (or absent, in logs from before) when not known; the same for the six below.</summary>
    public int? AudioMs { get; init; }
    /// <summary>Block 2's hard length limit: it cuts here wherever it is.</summary>
    public int? AudioLimitMs { get; init; }
    /// <summary>From this length on, Block 2 cuts at the first short pause.</summary>
    public int? AudioPauseLimitMs { get; init; }
    /// <summary>Audio kept before speech started.</summary>
    public int? AudioBeforeMs { get; init; }
    /// <summary>Audio kept after speech ended.</summary>
    public int? AudioAfterMs { get; init; }
    /// <summary>Audio at the start taken over from the dictation before, which was cut at the limit.</summary>
    public int? AudioCarriedInMs { get; init; }
    /// <summary>Audio left to the dictation after, because this one was cut at the limit.</summary>
    public int? AudioCarriedOutMs { get; init; }
}

/// <summary>feedback.action: one thing the tester did to one typed word.</summary>
public sealed record FeedbackAction : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.FeedbackAction;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    public required string Session { get; init; }
    public required int UtteranceId { get; init; }
    /// <summary>The dictation's intent (one utterance can type more than one).</summary>
    public required int IntentId { get; init; }
    /// <summary>Index into that feedback.utterance's typed words.</summary>
    public required int WordIndex { get; init; }
    public required FeedbackActionKind Action { get; init; }
    public required string? Before { get; init; }
    public required string? After { get; init; }
    public required Doubt Doubt { get; init; }
    public required double? Conf { get; init; }
    /// <summary>Milliseconds from Block 10 typing the word to this action.</summary>
    public required long MsSinceTyped { get; init; }
    public required FeedbackHow How { get; init; }
    /// <summary>Round 3: the dictation typed over the word (replaced_by_dictation, overwritten); null for every other action. Absent in logs from before.</summary>
    public int? ByUtteranceId { get; init; }
}
