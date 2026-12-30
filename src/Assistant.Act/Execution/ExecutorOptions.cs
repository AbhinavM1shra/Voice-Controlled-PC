using Assistant.Contracts;

namespace Assistant.Act.Execution;

/// <summary>Block 10 timings and where it logs.</summary>
public sealed record ExecutorOptions
{
    /// <summary>A handler that takes longer ends with status timeout, error app_not_responding.</summary>
    public TimeSpan ActionTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>open_app waits up to 8 s for the window, so it gets longer.</summary>
    public TimeSpan OpenAppTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long an intent waits for a yes after needs_confirm.</summary>
    public TimeSpan ConfirmWindow { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 28 Dec 2026: true while somebody speaks or their words are being worked out. The question then waits a second
    /// longer, up to <see cref="ConfirmExtensions"/> times: a "yes" begun in the ninth second came after its question was dropped.
    /// Null: <see cref="ConfirmWindow"/> is all there is.
    /// </summary>
    public Func<bool>? Answering { get; init; }

    public int ConfirmExtensions { get; init; } = 10;

    public TimeSpan ConfirmExtension { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How many results with an undo step the journal keeps.</summary>
    public int UndoJournalSize { get; init; } = 20;

    /// <summary>JSON-lines log of every result; null: no log. Default: logs/act-log.jsonl in the repo.</summary>
    public string? LogPath { get; init; } = ActLog.DefaultPath();

    /// <summary>type_text types one character at a time (25 ms each), so it gets this much more per character.</summary>
    public TimeSpan TypingTimePerChar { get; init; } = TimeSpan.FromMilliseconds(40);

    /// <summary>20 Dec 2026: the window a snapshot was read from (the live screen model), so dictation can go back to it; null: not known.</summary>
    public Func<int, nint>? WindowOf { get; init; }

    /// <summary>More time for type_text when it may wait for held keys, bring a window back or paste into a remote desktop.</summary>
    public TimeSpan InsertionTime { get; init; }

    /// <summary>And for an app that shows typed text late, or got letters wrong, so that it is typed once more.</summary>
    public TimeSpan SlowAppTime { get; init; }

    public TimeSpan TimeoutFor(IntentAction action) => action switch
    {
        IntentAction.OpenApp or IntentAction.Open or IntentAction.SwitchApp => OpenAppTimeout, // switch_app opens an app that isn't
        // Phase 2: a set, then up to 1.5 s for the read-back to agree (brightness fades in).
        IntentAction.SystemSet => ActionTimeout + TimeSpan.FromSeconds(3),
        _ => ActionTimeout,
    };

    /// <summary>
    /// As <see cref="TimeoutFor(IntentAction)"/>, plus <see cref="TypingTimePerChar"/> for each
    /// character of type_text, and for each character of the last dictation that a delete
    /// ("scratch that": Backspace per character) or a format ("bold that": Shift+Left per character)
    /// goes over. A long dictation used to time out part-way through "scratch that".
    /// </summary>
    public TimeSpan TimeoutFor(Intent intent, TypedRecord? lastTyped = null)
    {
        var timeout = intent.Action == IntentAction.SwitchApp && Handlers.SwitchAppHandler.OrOpens(intent) ? OpenAppTimeout : TimeoutFor(intent.Action);
        if (intent.Action == IntentAction.TypeText
            && intent.Args["text"] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var text))
        {
            timeout += (TypingTimePerChar * text.Length) + InsertionTime + SlowAppTime;
        }
        else if (intent.Action is IntentAction.Delete or IntentAction.Format && lastTyped is not null)
        {
            // Markdown around the text goes over it twice (left, then right).
            timeout += TypingTimePerChar * lastTyped.Chars * 2;
        }
        else if (intent.Action == IntentAction.PressKeys)
        {
            // args.times taps, and brightness through WMI (PowerShell, about 1-2 s): 10 Dec 2026.
            if (intent.Args["times"] is System.Text.Json.Nodes.JsonValue t && t.TryGetValue<int>(out var times) && times > 1)
                timeout += TypingTimePerChar * Math.Min(times, 50);
            if (intent.Args["keys"]?.ToJsonString().Contains("brightness_", StringComparison.Ordinal) == true)
                timeout += TimeSpan.FromSeconds(8);
        }
        return timeout;
    }
}
