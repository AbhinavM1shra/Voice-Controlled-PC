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

    /// <summary>How many results with an undo step the journal keeps.</summary>
    public int UndoJournalSize { get; init; } = 20;

    /// <summary>JSON-lines log of every result; null: no log. Default: demo/output/act-log.jsonl in the repo.</summary>
    public string? LogPath { get; init; } = ActLog.DefaultPath();

    /// <summary>type_text types one character at a time (25 ms each), so it gets this much more per character.</summary>
    public TimeSpan TypingTimePerChar { get; init; } = TimeSpan.FromMilliseconds(40);

    public TimeSpan TimeoutFor(IntentAction action) => action == IntentAction.OpenApp ? OpenAppTimeout : ActionTimeout;

    /// <summary>As <see cref="TimeoutFor(IntentAction)"/>, plus <see cref="TypingTimePerChar"/> for each character of type_text.</summary>
    public TimeSpan TimeoutFor(Intent intent)
    {
        var timeout = TimeoutFor(intent.Action);
        if (intent.Action == IntentAction.TypeText
            && intent.Args["text"] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var text))
        {
            timeout += TypingTimePerChar * text.Length;
        }
        return timeout;
    }
}
