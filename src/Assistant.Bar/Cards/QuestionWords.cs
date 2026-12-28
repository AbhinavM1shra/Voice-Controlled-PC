namespace Assistant.Bar;

/// <summary>What the card with a question says. The button at the right says what it does, and not only "Yes".</summary>
/// <param name="Say">What can be said to answer.</param>
public sealed record QuestionWords(string Title, string Text, string No, string Yes, string Say = "Say “yes” or “no”")
{
    public IReadOnlyList<string> Steps { get; init; } = [];

    /// <summary>What there is to know before a yes, in a box of its own; empty: nothing.</summary>
    public string Note { get; init; } = "";

    /// <summary>A line under the buttons; empty: none.</summary>
    public string Hint { get; init; } = "";

    /// <summary>The left button has the words typed, and doesn't only close the card.</summary>
    public bool NoTypesIt { get; init; }

    /// <param name="isOutlined">The button it is about has a line around it on the screen.</param>
    public static QuestionWords Of(Asks asks, bool isOutlined)
    {
        var words = asks.Steps.Count > 1
            ? new QuestionWords($"Do these {asks.Steps.Count} steps?", "Your yes covers all of them.", "Cancel", $"Yes, do all {asks.Steps.Count}") { Steps = asks.Steps }
            : asks.Why switch
            {
                AskWhy.CloseWindow => new(asks.App.Length > 0 ? $"Close {asks.App}?" : "Close this window?", "This closes the window in front.", "Keep it open", "Yes, close it"),
                AskWhy.Quit => new($"{asks.Does}?", "The microphone and camera go off.", "Keep it on", "Yes, quit"),
                AskWhy.DidYouMean => new($"Did you mean “{Small(asks.Does)}”?", $"It heard “{asks.Heard}”.", "No", "Yes"),
                AskWhy.DoOrType => new("Do that, or type it?", asks.Heard.Length > 0 ? $"It heard “{asks.Heard}”." : "It can be a command, or words to type.", "Type it", "Yes, do it", "Say “yes” or “type that”")
                {
                    NoTypesIt = true, Hint = asks.Learns ? "Say yes and it won’t ask about these words again." : "",
                },
                AskWhy.WrittenText => new("Type this text?", $"It is {asks.Words} words long{(asks.App.Length > 0 ? $", and goes to {asks.App}" : "")}.", "Cancel", "Yes, type it"),
                AskWhy.Risky when asks.Button.Length > 0 => Click(asks, isOutlined),
                AskWhy.Risky => new($"{asks.Does}?", $"This presses the keys{In(asks)}.", "Cancel", "Yes, press them"),
                _ => new($"{asks.Does}?", asks.Heard.Length > 0 ? $"It heard “{asks.Heard}”, but it isn’t sure." : "It isn’t sure that it heard you right.", "No", "Yes"),
            };
        return asks.WasUnclear ? words with { Note = "That yes wasn’t clear enough. Say “yes” or “no”, or click a button." } : words;
    }

    private static QuestionWords Click(Asks asks, bool isOutlined)
    {
        var text = $"This clicks {asks.Button}{In(asks)}.{(isOutlined ? " The button is outlined on your screen." : "")}";
        // The words of the button, when it is one of these and nothing more.
        return asks.Button.ToLowerInvariant() switch
        {
            "send" => new("Send this?", text, "Cancel", "Yes, send"),
            "delete" => new("Delete this?", text, "Cancel", "Yes, delete"),
            _ => new($"Click {asks.Button}?", text, "Cancel", "Yes, click it"),
        };
    }

    private static string In(Asks asks) => asks.App.Length > 0 ? $" in {asks.App}" : "";

    private static string Small(string words) => words.Length > 0 ? char.ToLowerInvariant(words[0]) + words[1..] : words;
}
